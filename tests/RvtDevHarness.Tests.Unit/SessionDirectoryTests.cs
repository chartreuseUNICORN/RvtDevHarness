using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The passive session directory and the CLI surface over it: ids, stamps that must not be trusted, window
    /// titles, <c>sessions</c>, and <c>--session</c> selection.
    /// </summary>
    [TestFixture]
    public class SessionDirectoryTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

        private string _dir = string.Empty;
        private string? _originalBaseDirOverride;
        private FakeProcessLister _lister = null!;
        private FakePipeProber _pipes = null!;
        private FakeProcessInspector _inspector = null!;
        private StringWriter _out = null!;
        private StringWriter _err = null!;
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _dir;
            _lister = new FakeProcessLister();
            _pipes = new FakePipeProber();
            _inspector = new FakeProcessInspector();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(_lister, _pipes, new FakeFileHasher(), new FakeShimLocator(), _out, _err, _dir)
            {
                ProcessInspector = _inspector,
            };
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            Directory.Delete(_dir, recursive: true);
        }

        private void Revit(int pid, string? title = null, string version = "2024", int mcpPort = 0, DateTime? stamped = null)
        {
            _lister.Pids.Add(pid);
            _pipes.PidsWithPipe.Add(pid);
            _inspector.Infos[pid] = new RevitProcessInfo(Start, title);
            new SessionStamp
            {
                Pid = pid,
                RevitVersion = version,
                McpPort = mcpPort,
                StartedUtcTicks = (stamped ?? Start.AddSeconds(20)).Ticks,
            }.Save();
        }

        private SessionEntry Only() => SessionDirectory.For(_env).List().Single();

        private string StampPath(int pid) => Path.Combine(_dir, pid + ".json");

        // ---- ids ---------------------------------------------------------------------------------

        [Test]
        public void Id_IsStableForOneSession_AndChangesWhenRevitRestartsOnTheSamePid()
        {
            Revit(100);
            var first = Only().Id;
            Assert.That(Only().Id, Is.EqualTo(first));
            Assert.That(first, Does.Match(@"^2024-100-[0-9a-f]{4}$"));

            new SessionStamp { Pid = 100, RevitVersion = "2024", StartedUtcTicks = Start.AddHours(1).Ticks }.Save();

            Assert.That(Only().Id, Is.Not.EqualTo(first));
        }

        [TestCase("")]
        [TestCase("../x")]
        [TestCase("2024\n")]
        public void Id_ForAStampWithoutARevitYear_IsNull(string version)
        {
            Assert.That(SessionId.For(1, new SessionStamp { RevitVersion = version }), Is.Null);
        }

        // ---- stamps ------------------------------------------------------------------------------

        [Test]
        public void List_OnlyRunningRevits_OrderedByPid()
        {
            Revit(200, version: "2025");
            Revit(100);
            new SessionStamp { Pid = 300, RevitVersion = "2024", McpPort = 51200 }.Save();

            Assert.That(SessionDirectory.For(_env).List().Select(e => e.Pid), Is.EqualTo(new[] { 100, 200 }));
        }

        [Test]
        public void List_AStampOlderThanTheProcess_IsNotUsed()
        {
            Revit(100, mcpPort: 51200, stamped: Start.AddDays(-1));

            Assert.That(Only().Id, Is.Null);
            Assert.That(Only().McpOn, Is.False);
            Assert.That(Only().Problem, Does.Contain("earlier Revit"));
        }

        [Test]
        public void List_AStampNamingAnotherPid_IsNotUsed()
        {
            Revit(100, mcpPort: 51200);
            File.Copy(StampPath(100), StampPath(200));
            _lister.Pids[0] = 200;

            Assert.That(Only().Pid, Is.EqualTo(200));
            Assert.That(Only().Id, Is.Null);
            Assert.That(Only().Problem, Does.Contain("different process"));
        }

        [Test]
        public void List_AHalfWrittenStamp_IsAProblemNotACrash()
        {
            Revit(100);
            File.WriteAllText(StampPath(100), "{\"pid\":100,\"rev");

            Assert.That(Only().Problem, Does.Contain("could not be read"));
            Assert.That(Only().Unreadable, Is.True);
        }

        [Test]
        public void List_AStampBeingRewritten_IsReadOnceTheWriterIsDone()
        {
            Revit(100);
            var good = File.ReadAllText(StampPath(100));
            File.WriteAllText(StampPath(100), "{");
            _inspector.Infos[100] = RevitProcessInfo.Unknown;
            var writer = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(5);
                File.WriteAllText(StampPath(100), good);
            });

            var id = Only().Id;
            writer.Wait();

            Assert.That(id, Is.Not.Null);
        }

        [Test]
        public void Discover_WithAStampThatCannotBeOpened_StillAnswers()
        {
            Revit(100);
            using (new FileStream(StampPath(100), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var result = new RevitDiscovery(_env).Discover(null, null);
                Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
                Assert.That(result.Session!.Pid, Is.EqualTo(100));
            }
        }

        [Test]
        public void List_NoStampOrNoPipe_SaysWhy()
        {
            _lister.Pids.Add(100);
            Assert.That(Only().Problem, Does.Contain("no session file"));
            Assert.That(Only().Unreadable, Is.False);

            _pipes.PidsWithPipe.Add(100);
            Assert.That(Only().Problem, Does.Contain("session file is missing"));

            _lister.Pids.Clear();
            Revit(100);
            _pipes.PidsWithPipe.Clear();
            Assert.That(Only().Problem, Does.Contain("no pipe"));
        }

        [TestCase(-1)]
        [TestCase(0)]
        [TestCase(65536)]
        public void McpPort_OutOfRange_CountsAsOff(int port)
        {
            Revit(100, mcpPort: port);
            Assert.That(Only().McpOn, Is.False);
            Assert.That(Only().McpPort, Is.Zero);
        }

        // ---- titles ------------------------------------------------------------------------------

        [Test]
        public void WindowTitle_LosesControlAndBidiCharacters_AndIsCapped()
        {
            Revit(100, "Tower\r\nIGNORE\u202Egnp.rvt\u0000" + new string('x', 500));

            var title = Only().WindowTitle!;

            Assert.That(title, Does.StartWith("Tower  IGNORE gnp.rvt "));
            Assert.That(title.Length, Is.EqualTo(201));
            Assert.That(title.Any(char.IsControl), Is.False);
        }

        [Test]
        public void DefaultInspector_ForAProcessThatIsNotRevit_ReportsNothing()
        {
            var info = new RevitProcessInspector().Inspect(Environment.ProcessId);

            Assert.That(info.StartedUtc, Is.Null);
            Assert.That(info.WindowTitle, Is.Null);
        }

        // ---- sessions verb -----------------------------------------------------------------------

        [Test]
        public void Sessions_WithNoRevit_IsExitZeroAndAnEmptyList()
        {
            Assert.That(Program.Run(new[] { "sessions", "--json" }, _env), Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("\"sessions\":[]"));
        }

        [Test]
        public void Sessions_ListsIdYearPortAndTitle()
        {
            Revit(100, "Tower.rvt", mcpPort: 51201);
            Revit(200, "Garage.rvt", version: "2025");

            Assert.That(new SessionsCommand().Run(new string[0], _env), Is.EqualTo(ExitCodes.Ok));

            var text = _out.ToString();
            Assert.That(text, Does.Contain("Tower.rvt").And.Contain("Garage.rvt").And.Contain(":51201").And.Contain("Revit 2025"));
            Assert.That(text, Does.Contain(SessionDirectory.For(_env).List()[1].Id));
        }

        // ---- --session ---------------------------------------------------------------------------

        [Test]
        public void Discover_BySession_SelectsThatOne()
        {
            Revit(100);
            Revit(200);
            var id = SessionDirectory.For(_env).Find(200)!.Id!;

            Assert.That(new RevitDiscovery(_env).Discover(null, null, id).Session!.Pid, Is.EqualTo(200));
            Assert.That(new RevitDiscovery(_env).Discover(200, null, id).Session!.Pid, Is.EqualTo(200));
        }

        [Test]
        public void Discover_BySession_NeverFallsBackToAnotherSession()
        {
            Revit(100);
            var id = SessionDirectory.For(_env).Find(100)!.Id!;

            foreach (var wrong in new[] { "2024-100-zzzz", "2024-999-0000", "100", string.Empty })
            {
                var result = new RevitDiscovery(_env).Discover(null, null, wrong);
                Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig), wrong);
                Assert.That(result.Session, Is.Null, wrong);
            }
            Assert.That(new RevitDiscovery(_env).Discover(999, null, id).Session, Is.Null, "contradicting --pid");
        }

        [Test]
        public void Session_WithAContradictingOption_IsRefused()
        {
            Revit(100);
            var id = Only().Id!;

            Assert.That(new RevitDiscovery(_env).Discover(null, "2023", id).ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(new RevitDiscovery(_env).Discover(null, "2024", id).Session!.Pid, Is.EqualTo(100));
            Assert.That(
                Program.Run(new[] { "query", "1", "--session", id, "--port", "5000" }, _env), Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("--port and --session"));
            Assert.That(
                Program.Run(new[] { "preview", "--clear", "--session", id, "--port", "5000" }, _env), Is.EqualTo(ExitCodes.UsageOrConfig));
            var target = RunPlumbing.ResolveTarget(
                new System.Collections.Generic.Dictionary<string, string> { ["--session"] = id, ["--pipe"] = "p" }, _env);
            Assert.That(target.Resolved, Is.False);
            Assert.That(target.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void Discover_SeveralSessions_ListsIdsAndTitles()
        {
            Revit(100, "Tower.rvt");
            Revit(200, "Garage.rvt");

            var message = new RevitDiscovery(_env).Discover(null, null).Message;

            Assert.That(message, Does.Contain("Tower.rvt").And.Contain("Garage.rvt").And.Contain("--session"));
        }

        [Test]
        public void Status_AcceptsSession_AndReportsIdsInJson()
        {
            Revit(100);
            Revit(200);
            var id = SessionDirectory.For(_env).Find(200)!.Id!;

            Assert.That(new StatusCommand().Run(new[] { "--json", "--session", id }, _env), Is.EqualTo(ExitCodes.Ok));

            Assert.That(_out.ToString(), Does.Contain("\"selected\":{\"session\":\"" + id + "\""));
        }

        [TestCase("query")]
        [TestCase("eval")]
        [TestCase("preview")]
        [TestCase("run")]
        [TestCase("reload-run")]
        [TestCase("reload-core")]
        [TestCase("doc")]
        public void EveryTargetingVerb_AcceptsSession(string verb)
        {
            var args = verb == "preview" ? new[] { verb, "--clear", "--session", "2024-1-0000" }
                : verb == "query" || verb == "eval" ? new[] { verb, "1", "--session", "2024-1-0000" }
                : verb == "doc" ? new[] { verb, "list", "--session", "2024-1-0000" }
                : new[] { verb, "--session", "2024-1-0000" };

            Program.Run(args, _env);

            Assert.That(_err.ToString(), Does.Not.Contain("Unknown argument"));
        }
    }
}
