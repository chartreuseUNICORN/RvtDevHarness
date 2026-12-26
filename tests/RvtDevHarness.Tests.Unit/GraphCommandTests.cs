using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Graph;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The way from the extraction's files to an agent's answer: catch-up into the shared SQLite file, the <c>rvtharness graph</c> verb
    /// and the MCP tools over it. The files are written by the real <see cref="BatchWriter"/>.
    /// </summary>
    [TestFixture]
    public class GraphCommandTests
    {
        // Above any real process id on Windows or Linux, so the test never meets a live pipe or session.
        private const int Pid = 2000000011;

        private const string Idle = "{\"state\":\"idle\",\"generation\":1,\"pendingDeltaIds\":0,\"stale\":{\"needsRebuild\":false,\"deltaFailing\":false,\"journalOff\":false}}";

        private static readonly DateTime SessionStart = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

        private string _tmp = "";
        private string _root = "";
        private string? _sessionDir;
        private Func<string, string?>? _tokenEnv;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private FakeProcessLister _processes = new FakeProcessLister();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tmp = Path.Combine(Path.GetTempPath(), "rvtgraphcmd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tmp);
            _root = GraphService.SessionRoot(_tmp, Pid);
            _sessionDir = SessionStamp.BaseDirOverride;
            _tokenEnv = SessionToken.EnvOverride;
            SessionStamp.BaseDirOverride = Path.Combine(_tmp, "sessions");
            SessionToken.EnvOverride = _ => null;
            new SessionStamp { Pid = Pid, RevitVersion = "2024", StartedUtcTicks = SessionStart.Ticks }.Save();

            _out = new StringWriter();
            _err = new StringWriter();
            _processes = new FakeProcessLister();
            _processes.Pids.Add(Pid);
            var pipes = new FakePipeProber();
            pipes.PidsWithPipe.Add(Pid);
            _env = new CliEnvironment(_processes, pipes, new FakeFileHasher(), new FakeShimLocator(), _out, _err, _tmp, _tmp, _tmp)
            {
                ProcessInspector = new FakeProcessInspector(),
            };
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _sessionDir;
            SessionToken.EnvOverride = _tokenEnv;
            try { Directory.Delete(_tmp, recursive: true); } catch (Exception) { /* best effort */ }
        }

        // ---- fixtures ----------------------------------------------------------------------------------------------

        private static GraphNode Node(string uid, string kind, string name, string? category = null) => new GraphNode
        {
            Key = GraphKeys.NodeKey("d1", uid), Kind = kind, Document = "d1", Uid = uid, Name = name, Category = category,
            Props = new Dictionary<string, object?>(),
        };

        private static GraphDeltaRecord Upsert(string uid, string name) => GraphDeltaRecord.UpsertNode(Node(uid, GraphNodeKinds.Element, name, "Ducts"));

        private static void Publish(BatchWriter writer, DateTime created, params string[] ducts)
        {
            using (var g = writer.BeginGeneration())
            {
                g.WriteNode(Node(GraphKeys.DocumentUid, GraphNodeKinds.Document, "Doc"), -1);
                foreach (var duct in ducts) g.WriteNode(Node(duct, GraphNodeKinds.Element, "Duct " + duct, "Ducts"), -1);
                g.Complete(new List<GraphDocumentInfo> { new GraphDocumentInfo("d1", "Doc", false) }, created);
            }
        }

        private int Run(params string[] args) => Cli.Program.Run(new[] { "graph" }.Concat(args).ToArray(), _env);

        private static DocCliFakeServer Core(string status) => new DocCliFakeServer(line =>
        {
            var request = PipeRequest.Parse(line!);
            return new CoreResultResponse { Id = request.Id, Op = request.Op, Ok = true, Data = status }.Encode();
        }, PipeNaming.ForPid(Pid));

        private string[] Names(string? json = null)
        {
            using (var doc = JsonDocument.Parse(json ?? _out.ToString()))
            {
                return doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r[1].GetString()!).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            }
        }

        private GraphService Service() => new GraphService(_root, SessionStart);

        private const string FindDucts = "{\"category\":\"Ducts\"}";

        // ---- the shared file ---------------------------------------------------------------------------------------

        [Test]
        public void Call_FollowsScansAndEdits_AndKeepsThePlaceInTheFile()
        {
            var writer = new BatchWriter(_root);
            Publish(writer, SessionStart.AddMinutes(1), "a");
            Assert.That(Names(Service().Call("find", FindDucts).Json), Is.EqualTo(new[] { "Duct a" }));

            writer.WriteDelta(new[] { Upsert("b", "Duct b") });
            writer.WriteDelta(new[] { Upsert("a", "Duct a2") });
            Assert.That(Names(Service().Call("find", FindDucts).Json), Is.EqualTo(new[] { "Duct a2", "Duct b" }));

            using (var store = new SqliteGraphStore(Path.Combine(_root, GraphService.FileName)))
            {
                Assert.That(store.ReadPosition(), Is.EqualTo(new GraphPosition(1, "2026-01-01T08:01:00Z", 2)));
                var before = store.Generation;
                Service().Call("find", FindDucts);
                Assert.That(store.Generation, Is.EqualTo(before), "nothing new, nothing written");
            }

            Publish(writer, SessionStart.AddMinutes(2), "c");
            Assert.That(Names(Service().Call("find", FindDucts).Json), Is.EqualTo(new[] { "Duct c" }));
        }

        [Test]
        public void ApplyAt_FromAnOldPosition_ChangesNothing()
        {
            using (var store = new SqliteGraphStore(Path.Combine(_tmp, "x.db")))
            {
                var one = new GraphPosition(1, "2026-01-01T08:01:00Z", 0);
                store.LoadAt(new[] { Node("a", GraphNodeKinds.Element, "new") }, new GraphEdge[0], GraphPosition.None, one);
                var two = one with { DeltaSeq = 2 };
                store.ApplyAt(new[] { Upsert("a", "newer") }, one, two);

                Assert.Throws<GraphPositionChangedException>(() => store.ApplyAt(new[] { Upsert("a", "older") }, one, one with { DeltaSeq = 1 }));
                Assert.Throws<GraphPositionChangedException>(() => store.LoadAt(new GraphNode[0], new GraphEdge[0], GraphPosition.None, one));

                Assert.That(store.ReadPosition(), Is.EqualTo(two));
                Assert.That(new GraphToolbox(store).Call("find", "{\"ids\":[\"a\"]}"), Does.Contain("newer"));
            }
        }

        [Test]
        public void Call_ManyAtOnce_AllGiveTheFinalState()
        {
            var writer = new BatchWriter(_root);
            Publish(writer, SessionStart.AddMinutes(1), "a");
            for (var i = 0; i < 30; i++) writer.WriteDelta(new[] { Upsert("a", "version " + i) });

            var answers = new string[8];
            Parallel.For(0, answers.Length, new ParallelOptions { MaxDegreeOfParallelism = answers.Length }, i => answers[i] = Service().Call("find", FindDucts).Json);

            foreach (var answer in answers) Assert.That(Names(answer), Is.EqualTo(new[] { "version 29" }));
        }

        [Test]
        public void Call_IgnoresTheScanOfAnEarlierRevitWithTheSameId()
        {
            var writer = new BatchWriter(_root);
            Publish(writer, SessionStart.AddDays(-1), "old");
            Assert.That(new GraphService(_root, null).Call("find", FindDucts).Ok, Is.True, "loads the old scan into the file");

            Assert.That(Service().Call("find", FindDucts).Json, Does.Contain(GraphService.NotScanned));

            Publish(writer, SessionStart.AddMinutes(1), "new");
            Assert.That(Names(Service().Call("find", FindDucts).Json), Is.EqualTo(new[] { "Duct new" }));
        }

        [Test]
        public void Call_ReplacesADamagedFile()
        {
            Publish(new BatchWriter(_root), SessionStart.AddMinutes(1), "a");
            File.WriteAllText(Path.Combine(_root, GraphService.FileName), new string('x', 5000));

            Assert.That(Names(Service().Call("find", FindDucts).Json), Is.EqualTo(new[] { "Duct a" }));
        }

        [Test]
        public void Call_KeepsAnsweringWhenAnEditCannotBeLoaded_AndSaysSo()
        {
            var writer = new BatchWriter(_root);
            Publish(writer, SessionStart.AddMinutes(1), "a");
            writer.WriteDelta(new[] { Upsert("b", "Duct b") });
            File.WriteAllText(Path.Combine(_root, "gen-1", GraphBatchFormat.DeltaFileName(2)), "not json\n");

            var answer = Service().Call("find", FindDucts);

            Assert.That(Names(answer.Json), Is.EqualTo(new[] { "Duct a", "Duct b" }));
            Assert.That(answer.Note, Does.Contain("scan again"));
        }

        [Test]
        public void DeleteEndedSessions_RemovesOnlyEndedProcesses()
        {
            var all = Path.GetDirectoryName(_root)!;
            foreach (var name in new[] { "41", "42", "notes" }) Directory.CreateDirectory(Path.Combine(all, name, "gen-1"));

            GraphService.DeleteEndedSessions(_tmp, () => new[] { 42 });

            Assert.That(Directory.GetDirectories(all).Select(Path.GetFileName), Is.EquivalentTo(new[] { "42", "notes" }));
        }

        // ---- the verb ----------------------------------------------------------------------------------------------

        [TestCase("")]
        [TestCase("frobnicate")]
        [TestCase("find|{}|--args|{}")]
        [TestCase("find|--file|missing.json")]
        [TestCase("find|--timeout|0")]
        [TestCase("status|--wait")]
        [TestCase("scan|{}")]
        [TestCase("find|--pipe|some-pipe")]
        public void BadArguments_Exit7(string joined)
        {
            Assert.That(Run(joined.Length == 0 ? new string[0] : joined.Split('|')), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_out.ToString(), Is.Empty);
            Assert.That(_err.ToString(), Is.Not.Empty);
        }

        [Test]
        public void Tools_AreTheToolboxTools()
        {
            using (var store = new SqliteGraphStore(Path.Combine(_tmp, "x.db")))
            {
                Assert.That(GraphCommand.Tools, Is.EqualTo(new GraphToolbox(store).Tools));
            }
        }

        [Test]
        public void Tool_AnswersFromTheFile_WithoutANoteWhenUpToDate()
        {
            Publish(new BatchWriter(_root), SessionStart.AddMinutes(1), "a");
            using (var server = Core(Idle))
            {
                Assert.That(Run("find", FindDucts), Is.EqualTo(ExitCodes.Ok), _err.ToString());
                Assert.That(server.ReceivedLine, Does.Contain("core.graph.status"));
            }

            Assert.That(Names(), Is.EqualTo(new[] { "Duct a" }));
            Assert.That(_err.ToString(), Is.Empty);
        }

        [Test]
        public void Tool_AnswersWhileRevitIsBusy_WithANote()
        {
            Publish(new BatchWriter(_root), SessionStart.AddMinutes(1), "a");
            File.WriteAllText(Path.Combine(_tmp, "q.json"), FindDucts);

            Assert.That(Run("find", "--file", "q.json"), Is.EqualTo(ExitCodes.Ok));

            Assert.That(Names(), Is.EqualTo(new[] { "Duct a" }));
            Assert.That(_err.ToString(), Does.Contain("recent edits may be missing"));
        }

        [Test]
        public void Tool_Refusal_IsAFailureWithTheReason()
        {
            Publish(new BatchWriter(_root), SessionStart.AddMinutes(1), "a");
            Assert.That(Run("find", "{\"nonsense\":1}"), Is.EqualTo(ExitCodes.Failure));
            Assert.That(_out.ToString(), Does.StartWith("{\"error\":"));
        }

        [Test]
        public void Tool_BeforeAnyScan_SaysHowToScan_AndCreatesNothing()
        {
            Assert.That(Run("overview"), Is.EqualTo(ExitCodes.Failure));
            Assert.That(_err.ToString(), Does.Contain("revit_graph_scan"));
            Assert.That(Directory.Exists(_root), Is.False);
        }

        [Test]
        public void Tool_DuringTheFirstScan_SaysItIsRunning()
        {
            using (Core("{\"state\":\"building\",\"counts\":{\"nodes\":1200,\"edges\":3}}"))
            {
                Assert.That(Run("overview"), Is.EqualTo(ExitCodes.Failure));
            }

            Assert.That(_err.ToString(), Does.Contain("still running (1200 nodes"));
        }

        [TestCase("\"state\":\"building\"", "scan before it")]
        [TestCase("\"state\":\"idle\",\"stale\":{\"journalOff\":true}", "scan again")]
        [TestCase("\"state\":\"idle\",\"stale\":{\"needsRebuild\":true}", "scan again")]
        [TestCase("\"state\":\"idle\",\"lastError\":\"disk full\",\"stale\":{\"deltaFailing\":true}", "disk full")]
        [TestCase("\"state\":\"idle\",\"pendingDeltaIds\":7", "7 changed elements")]
        public void FreshnessNote_SaysWhatIsMissing(string status, string expected)
        {
            Assert.That(GraphCommand.FreshnessNote((Dictionary<string, object?>)JsonCodec.Parse("{" + status + "}")!), Does.Contain(expected));
        }

        [Test]
        public void Scan_SendsTheBuildRequest_AndClearsEndedSessions()
        {
            var ended = GraphService.SessionRoot(_tmp, 41);
            Directory.CreateDirectory(ended);
            using (var server = Core("{\"state\":\"started\",\"generation\":1}"))
            {
                Assert.That(Run("scan"), Is.EqualTo(ExitCodes.Ok), _err.ToString());
                Assert.That(server.ReceivedLine, Does.Contain("core.graph.build"));
            }

            Assert.That(_out.ToString(), Does.Contain("\"started\""));
            Assert.That(Directory.Exists(ended), Is.False);
        }

        // ---- the MCP tools -----------------------------------------------------------------------------------------

        private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

        [Test]
        public void McpArguments()
        {
            Assert.That(GraphToolArgs.Tool("find", Json("{ \"a\": 1 }"), 20, "2024-5-abcd"),
                Is.EqualTo(new[] { "graph", "find", "--args", "{ \"a\": 1 }", "--timeout", "20", "--session", "2024-5-abcd" }));
            Assert.That(GraphToolArgs.Tool("find", Json("\"{\\\"a\\\":1}\""), null, null), Is.EqualTo(new[] { "graph", "find", "--args", "{\"a\":1}" }),
                "an object sent as a string");
            Assert.That(GraphToolArgs.Tool("find", Json("\"--pipe\""), null, null), Is.EqualTo(new[] { "graph", "find", "--args", "\"--pipe\"" }),
                "a string never becomes an option");
            Assert.That(GraphToolArgs.Tool("overview", null, null, null), Is.EqualTo(new[] { "graph", "overview" }));
            Assert.That(GraphToolArgs.Scan("start", null), Is.EqualTo(new[] { "graph", "scan" }));
            Assert.That(GraphToolArgs.Scan("status", "2024-5-abcd"), Is.EqualTo(new[] { "graph", "status", "--session", "2024-5-abcd" }));
        }

        [Test]
        public void McpDescriptions_FitWhatClaudeCodeShows()
        {
            foreach (var tool in new RvtDevHarness.Mcp.StaticCatalog().Tools().Where(t => t.Name.StartsWith("revit_graph", StringComparison.Ordinal)))
            {
                Assert.That(tool.Description!.Length, Is.LessThan(2000), tool.Name);
                Assert.That(tool.InputSchema.GetProperty("properties").TryGetProperty("pid", out _), Is.False, tool.Name);
            }
        }

        [Test]
        public void McpTool_AnswersFromTheFile_AndRefusesUnknownTools()
        {
            Publish(new BatchWriter(_root), SessionStart.AddMinutes(1), "a");
            var runner = new CliToolRunner(_ => _env, null, auditLog: null);

            var result = GraphTools.RevitGraph(runner, "find", Json(FindDucts));
            Assert.That(result.IsError, Is.False);
            Assert.That(Names(result.StructuredContent!.Value.GetProperty("stdout").GetString()), Is.EqualTo(new[] { "Duct a" }));

            Assert.That(GraphTools.RevitGraph(runner, "--pipe").StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(GraphTools.RevitGraphScan(runner, "guide").StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void McpServerOfAnotherRevit_RefusesTheGraphVerb_AndTheAuditLogHidesTheArguments()
        {
            Assert.That(SessionPin.Applies("graph"), Is.True);
            Assert.That(McpAuditLog.Redact(new[] { "graph", "sql", "--args", "{\"query\":\"select 1\"}" }), Is.EqualTo(new[] { "graph", "sql", "--args", "<len=20>" }));
        }
    }
}
