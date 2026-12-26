using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <see cref="CliToolRunner"/> is the whole trust-free bridge between MCP tool calls and the CLI verbs:
    /// it owns output capture, exit-code shaping and the serialisation that keeps two concurrent tool calls
    /// from racing over last-run.json and the snippet scratch directory.
    /// </summary>
    [TestFixture]
    public class CliToolRunnerTests
    {
        /// <summary>Scripted <see cref="ICommand"/>: echoes to both streams and returns a configured code.</summary>
        private sealed class FakeCommand : ICommand
        {
            public string Name => "fake";
            public int ExitCode { get; set; }
            public string? StdoutLine { get; set; }
            public string? StderrLine { get; set; }
            public Exception? Throw { get; set; }
            public string[]? LastArgs { get; private set; }
            public string? LastWorkingDirectory { get; private set; }

            public int Run(string[] args, CliEnvironment env)
            {
                LastArgs = args;
                LastWorkingDirectory = env.WorkingDirectory;
                if (StdoutLine != null)
                {
                    env.Out.Write(StdoutLine);
                }
                if (StderrLine != null)
                {
                    env.Error.Write(StderrLine);
                }
                if (Throw != null)
                {
                    throw Throw;
                }
                return ExitCode;
            }
        }

        /// <summary>Records whether two invocations were ever inside <see cref="Run"/> at the same time.</summary>
        private sealed class OverlapDetectingCommand : ICommand
        {
            private int _inside;
            private int _entryCount;
            public string Name => "overlap";
            public bool SawOverlap { get; private set; }

            /// <summary>Total number of times <see cref="Run"/> was entered, across all calls (not just concurrent ones).</summary>
            public int EntryCount => Volatile.Read(ref _entryCount);
            public ManualResetEventSlim FirstEntered { get; } = new ManualResetEventSlim(false);
            public ManualResetEventSlim Release { get; } = new ManualResetEventSlim(false);

            public int Run(string[] args, CliEnvironment env)
            {
                Interlocked.Increment(ref _entryCount);
                if (Interlocked.Increment(ref _inside) > 1)
                {
                    SawOverlap = true;
                }

                FirstEntered.Set();
                Release.Wait(TimeSpan.FromSeconds(5));
                Interlocked.Decrement(ref _inside);
                return 0;
            }
        }

        private static CliEnvironment Env(string? repo)
        {
            return new CliEnvironment(
                new FakeProcessLister(),
                new FakePipeProber(),
                new FakeFileHasher(),
                new FakeShimLocator(),
                new StringWriter(),
                new StringWriter(),
                repo ?? Path.GetTempPath());
        }

        [Test]
        public void Run_WithSuccessfulCommand_CapturesStdoutAndExitCode()
        {
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new FakeCommand { ExitCode = 0, StdoutLine = "all good" };

            var outcome = runner.Run(command, new[] { "--json" }, null);

            Assert.That(outcome.ExitCode, Is.EqualTo(0));
            Assert.That(outcome.Stdout, Is.EqualTo("all good"));
            Assert.That(outcome.Stderr, Is.Empty);
            Assert.That(command.LastArgs, Is.EqualTo(new[] { "--json" }));
        }

        [Test]
        public void Run_WithLeadingVerb_StripsItBeforeTheCommandSeesTheArguments()
        {
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new FakeCommand();

            runner.Run(command, new[] { "fake", "--json", "--pid", "7" }, null);

            Assert.That(command.LastArgs, Is.EqualTo(new[] { "--json", "--pid", "7" }));
        }

        [Test]
        public void Run_WithRepoArgument_PassesItToTheEnvironmentFactory()
        {
            var repo = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new FakeCommand();

            runner.Run(command, new string[0], repo);

            Assert.That(command.LastWorkingDirectory, Is.EqualTo(repo));
        }

        [Test]
        public void Run_WithNoRepoArgument_FallsBackToTheDefaultRepo()
        {
            var defaultRepo = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", "default");
            var runner = new CliToolRunner(Env, defaultRepo, auditLog: null);
            var command = new FakeCommand();

            runner.Run(command, new string[0], null);

            Assert.That(command.LastWorkingDirectory, Is.EqualTo(defaultRepo));
        }

        [Test]
        public void Run_WhenTheCommandThrows_ReportsExitCodeOneAndTheMessage()
        {
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new FakeCommand { Throw = new InvalidOperationException("boom") };

            var outcome = runner.Run(command, new string[0], null);

            Assert.That(outcome.ExitCode, Is.EqualTo(1));
            Assert.That(outcome.Stderr, Does.Contain("boom"));
        }

        [Test]
        public void Run_WhenTheEnvironmentFactoryThrows_ReportsExitCodeOne()
        {
            var runner = new CliToolRunner(_ => throw new IOException("no repo"), null, auditLog: null);

            var outcome = runner.Run(new FakeCommand(), new string[0], null);

            Assert.That(outcome.ExitCode, Is.EqualTo(1));
            Assert.That(outcome.Stderr, Does.Contain("no repo"));
        }

        [Test]
        public void Run_WithTwoConcurrentCalls_SerializesThem()
        {
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new OverlapDetectingCommand();

            var first = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(command.FirstEntered.Wait(TimeSpan.FromSeconds(5)), Is.True, "the first call never entered Run");

            var second = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(second.Wait(TimeSpan.FromMilliseconds(300)), Is.False, "the second call was not blocked behind the first");

            command.Release.Set();
            Assert.That(Task.WaitAll(new[] { first, second }, TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(command.SawOverlap, Is.False);
        }

        private static string NewTempAuditDir()
        {
            return Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
        }

        private static void DeleteIfExists(string dir)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void Run_OnSuccess_RecordsOneAuditLineWithTheToolNameAndExitCode()
        {
            var tempDir = NewTempAuditDir();
            try
            {
                var runner = new CliToolRunner(Env, null, new McpAuditLog(tempDir));
                var command = new FakeCommand { ExitCode = 0, StdoutLine = "all good" };

                runner.Run(command, new[] { "fake", "--json" }, null, "revit_query");

                var file = Directory.GetFiles(tempDir).Single();
                var line = File.ReadAllLines(file).Single();
                var root = JsonSerializer.Deserialize<JsonElement>(line);

                Assert.That(root.GetProperty("tool").GetString(), Is.EqualTo("revit_query"));
                Assert.That(root.GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
            }
            finally
            {
                DeleteIfExists(tempDir);
            }
        }

        [Test]
        public void Run_WhenTheCommandThrows_StillRecordsAnAuditLine()
        {
            var tempDir = NewTempAuditDir();
            try
            {
                var runner = new CliToolRunner(Env, null, new McpAuditLog(tempDir));
                var command = new FakeCommand { Throw = new InvalidOperationException("boom") };

                runner.Run(command, new string[0], null, "revit_eval");

                var file = Directory.GetFiles(tempDir).Single();
                var line = File.ReadAllLines(file).Single();
                var root = JsonSerializer.Deserialize<JsonElement>(line);

                Assert.That(root.GetProperty("exitCode").GetInt32(), Is.EqualTo(1));
            }
            finally
            {
                DeleteIfExists(tempDir);
            }
        }

        [Test]
        public void Run_WhenTheEnvironmentFactoryThrows_StillRecordsAnAuditLine()
        {
            var tempDir = NewTempAuditDir();
            try
            {
                var runner = new CliToolRunner(_ => throw new IOException("no repo"), null, new McpAuditLog(tempDir));

                var outcome = runner.Run(new FakeCommand(), new string[0], null, "harness_status");

                Assert.That(outcome.ExitCode, Is.EqualTo(1));

                var file = Directory.GetFiles(tempDir).Single();
                var line = File.ReadAllLines(file).Single();
                var root = JsonSerializer.Deserialize<JsonElement>(line);

                Assert.That(root.GetProperty("exitCode").GetInt32(), Is.EqualTo(1));
            }
            finally
            {
                DeleteIfExists(tempDir);
            }
        }

        [Test]
        public void Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth()
        {
            // No [Timeout]/[CancelAfter]: NUnit's TimeoutAttribute throws "TargetFramework doesn't support
            // timeout on tests" on net8.0 (Thread.Abort no longer exists), and CancelAfterAttribute's
            // cancellation token has to be actively monitored by the test body - it cannot interrupt a
            // blocking synchronous call such as runner.Run. Instead, the one call that could hang forever
            // under the pre-fix behaviour (the refusal) runs on its own task with a bounded Wait, so a
            // regression fails this test instead of hanging the run.
            var runner = new CliToolRunner(Env, null, auditLog: null);
            var command = new OverlapDetectingCommand();

            var first = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(command.FirstEntered.Wait(TimeSpan.FromSeconds(5)), Is.True, "the first call never entered Run");

            var others = new List<Task<ToolOutcome>>();
            for (var i = 0; i < 4; i++)
            {
                others.Add(Task.Run(() => runner.Run(command, new string[0], null)));
            }

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (runner.InFlight != 5 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }
            Assert.That(runner.InFlight, Is.EqualTo(5), "expected five admitted calls (one running, four waiting)");

            var sixth = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(sixth.Wait(TimeSpan.FromSeconds(10)), Is.True,
                "the sixth call must return promptly with a refusal instead of blocking forever on the gate");
            var refusal = sixth.Result;

            Assert.That(refusal.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(refusal.Stderr, Does.Contain("queue is full"));
            Assert.That(command.EntryCount, Is.EqualTo(1), "the sixth call must never have entered the command");

            command.Release.Set();

            var all = new List<Task<ToolOutcome>>(others) { first };
            Assert.That(Task.WaitAll(all.ToArray(), TimeSpan.FromSeconds(5)), Is.True);
            foreach (var task in all)
            {
                Assert.That(task.Result.ExitCode, Is.EqualTo(0));
            }
            Assert.That(command.EntryCount, Is.EqualTo(5));
            Assert.That(runner.InFlight, Is.EqualTo(0));
        }

        [Test]
        public void Run_WithTheSixthConcurrentCall_RecordsTheRefusalWithExitCodeFive()
        {
            // See the no-[Timeout] note on Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth above.
            var tempDir = NewTempAuditDir();
            try
            {
                var runner = new CliToolRunner(Env, null, new McpAuditLog(tempDir));
                var command = new OverlapDetectingCommand();

                var first = Task.Run(() => runner.Run(command, new string[0], null, "revit_eval"));
                Assert.That(command.FirstEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);

                var others = new List<Task<ToolOutcome>>();
                for (var i = 0; i < 4; i++)
                {
                    others.Add(Task.Run(() => runner.Run(command, new string[0], null, "revit_eval")));
                }

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (runner.InFlight != 5 && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(10);
                }
                Assert.That(runner.InFlight, Is.EqualTo(5));

                var sixth = Task.Run(() => runner.Run(command, new string[0], null, "revit_eval"));
                Assert.That(sixth.Wait(TimeSpan.FromSeconds(10)), Is.True,
                    "the sixth call must return promptly with a refusal instead of blocking forever on the gate");
                var refusal = sixth.Result;
                Assert.That(refusal.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));

                command.Release.Set();
                var all = new List<Task<ToolOutcome>>(others) { first };
                Assert.That(Task.WaitAll(all.ToArray(), TimeSpan.FromSeconds(5)), Is.True);

                var file = Directory.GetFiles(tempDir).Single();
                var lines = File.ReadAllLines(file);
                Assert.That(lines, Has.Length.EqualTo(6));

                var refusalLines = lines
                    .Select(l => JsonSerializer.Deserialize<JsonElement>(l))
                    .Where(e => e.GetProperty("exitCode").GetInt32() == 5)
                    .ToArray();
                Assert.That(refusalLines, Has.Length.EqualTo(1));
                Assert.That(refusalLines[0].GetProperty("durationMs").GetInt64(), Is.LessThan(50));
                Assert.That(command.EntryCount, Is.EqualTo(5), "the refused sixth call must never have entered the command");
            }
            finally
            {
                DeleteIfExists(tempDir);
            }
        }

        [Test]
        public void ToCallToolResult_WithZeroExitCode_IsNotAnErrorAndCarriesStdout()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "hello", string.Empty));

            Assert.That(result.IsError, Is.False);
            Assert.That(Text(result), Is.EqualTo("hello"));
            Assert.That(result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
            Assert.That(result.StructuredContent!.Value.GetProperty("output").GetString(), Is.EqualTo("hello"));
        }

        [Test]
        public void ToCallToolResult_WithNonZeroExitCode_IsAnErrorAndAppendsStderr()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(8, "partial", "gate closed"));

            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain("partial"));
            Assert.That(Text(result), Does.Contain("--- stderr ---"));
            Assert.That(Text(result), Does.Contain("gate closed"));
            Assert.That(result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(8));
            Assert.That(result.StructuredContent!.Value.GetProperty("stderr").GetString(), Is.EqualTo("gate closed"));
        }

        [Test]
        public void ToCallToolResult_WithEmptyStderr_OmitsTheSeparator()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "only stdout", string.Empty));

            Assert.That(Text(result), Does.Not.Contain("--- stderr ---"));
        }

        [Test]
        public void ToCallToolResult_WithOkExitCode_SetsExitNameAndOkAndNoError()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "hi", string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("exitName").GetString(), Is.EqualTo("Ok"));
            Assert.That(fields.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(fields.TryGetProperty("error", out _), Is.False);
            Assert.That(fields.TryGetProperty("next", out _), Is.False);
        }

        [Test]
        public void ToCallToolResult_WithGateClosedExitCode_MapsExitNameToGateClosed()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(8, string.Empty, string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("exitName").GetString(), Is.EqualTo("GateClosed"));
            Assert.That(fields.GetProperty("ok").GetBoolean(), Is.False);
        }

        [Test]
        public void ToCallToolResult_WithUnmappedExitCode_ExitNameIsUnknown()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(42, string.Empty, string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("exitName").GetString(), Is.EqualTo("Unknown"));
        }

        [Test]
        public void ToCallToolResult_WithUnauthorizedExitCode_MapsExitNameToUnauthorized()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(10, string.Empty, string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("exitName").GetString(), Is.EqualTo("Unauthorized"));
            Assert.That(fields.GetProperty("ok").GetBoolean(), Is.False);
        }

        [Test]
        public void ToCallToolResult_WithPyHostUnavailableExitCode_MapsExitName()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(11, string.Empty, string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("exitName").GetString(), Is.EqualTo("PyHostUnavailable"));
            Assert.That(fields.GetProperty("ok").GetBoolean(), Is.False);
        }

        [Test]
        public void ServerInstructions_NameExitCodes10And11()
        {
            Assert.That(ServeHost.ServerInstructions,
                Does.Contain("10 unauthorized").And.Contain("11 no Python host").And.Contain("9 core contract mismatch"));
        }

        [Test]
        public void ToCallToolResult_WithShortStdout_IsNotTruncated()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "short", string.Empty));
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("truncated").GetBoolean(), Is.False);
            Assert.That(fields.GetProperty("output").GetString(), Is.EqualTo("short"));
            Assert.That(fields.TryGetProperty("result_id", out _), Is.False);
        }

        [Test]
        public void ToCallToolResult_ALongOutput_IsReadToTheEndWithHarnessResult_AndNothingIsLost()
        {
            var whole = string.Concat(Enumerable.Range(0, 9000).Select(i => i % 7 == 0 ? "\U0001F600" : i + ","));
            var fields = CliToolRunner.ToCallToolResult(new ToolOutcome(0, whole, string.Empty)).StructuredContent!.Value;

            Assert.That(fields.GetProperty("truncated").GetBoolean(), Is.True);
            Assert.That(fields.GetProperty("total_length").GetInt32(), Is.EqualTo(whole.Length));
            Assert.That(fields.GetProperty("next").GetString(), Does.Contain("harness_result"));
            var id = fields.GetProperty("result_id").GetString()!;

            var read = new StringBuilder(fields.GetProperty("output").GetString());
            while (fields.TryGetProperty("next_offset", out var next))
            {
                Assert.That(next.GetInt32(), Is.EqualTo(read.Length));
                Assert.That(fields.GetProperty("truncated").GetBoolean(), Is.True, "there is more to read");
                fields = ResultTool.HarnessResult(id, next.GetInt32()).StructuredContent!.Value;
                Assert.That(Encoding.UTF8.GetByteCount(fields.GetProperty("output").GetString()!), Is.LessThanOrEqualTo(16384));
                read.Append(fields.GetProperty("output").GetString());
            }
            Assert.That(read.ToString(), Is.EqualTo(whole));
            Assert.That(fields.GetProperty("truncated").GetBoolean(), Is.False);

            var tail = ResultTool.HarnessResult(id, -10).StructuredContent!.Value.GetProperty("output").GetString();
            Assert.That(whole, Does.EndWith(tail!));
        }

        [TestCase(int.MinValue)]
        [TestCase(-3)]
        [TestCase(2)]
        [TestCase(int.MaxValue)]
        public void HarnessResult_AnyOffset_IsAnswered(int offset)
        {
            var store = new ResultStore();
            var page = ResultTool.Read(store, store.Add("abc"), offset)!.StructuredContent!.Value;
            Assert.That(page.GetProperty("exitCode").GetInt32(), Is.Zero);
        }

        [Test]
        public void ToCallToolResult_ADocumentRefusal_IsNamedByItsOwnCode()
        {
            var fields = CliToolRunner.ToCallToolResult(
                new ToolOutcome(1, "{\"ok\":false,\"error\":{\"code\":\"not-found\"}}", "Refused")).StructuredContent!.Value;
            Assert.That(fields.GetProperty("error").GetProperty("name").GetString(), Is.EqualTo("not-found"));
        }

        [Test]
        public void HarnessResult_AnUnknownId_SaysToRunTheCallAgain()
        {
            var result = ResultTool.HarnessResult("nope");
            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain("Run the call again"));
        }

        [Test]
        public void ResultStore_KeepsOnlyTheNewest()
        {
            var store = new ResultStore();
            var ids = Enumerable.Range(0, 25).Select(i => store.Add("r" + i)).ToList();
            Assert.That(ids.Count(id => store.Find(id) != null), Is.EqualTo(20));
            Assert.That(store.Find(ids[24]), Is.EqualTo("r24"));
            Assert.That(store.Find(ids[0]), Is.Null);
        }

        [Test]
        public void ToCallToolResult_ALongErrorText_ShowsItsEndAndKeepsAllOfIt()
        {
            var fields = CliToolRunner.ToCallToolResult(
                new ToolOutcome(1, "out", new string('x', 9000) + "the reason")).StructuredContent!.Value;
            Assert.That(fields.GetProperty("stderr").GetString()!.Length, Is.EqualTo(4096));
            Assert.That(fields.GetProperty("stderr").GetString(), Does.EndWith("the reason"));
            Assert.That(fields.GetProperty("total_length").GetInt32(), Is.GreaterThan(9000));
        }

        [TestCase(2, null, "no-revit", "after_user")]
        [TestCase(5, null, "busy", "later")]
        [TestCase(5, "timeout", "timeout", "later")]
        [TestCase(7, null, "bad-arguments", "after_fix")]
        [TestCase(8, "gate-closed", "gate-closed", "after_user")]
        [TestCase(1, null, "failed", "after_fix")]
        public void ToCallToolResult_AFailure_IsNamedAndSaysWhatToDo(int exitCode, string? code, string name, string retry)
        {
            var stdout = code == null ? "not json" : "{\"errorCode\":\"" + code + "\"}";
            var fields = CliToolRunner.ToCallToolResult(new ToolOutcome(exitCode, stdout, string.Empty)).StructuredContent!.Value;
            Assert.That(fields.GetProperty("error").GetProperty("name").GetString(), Is.EqualTo(name));
            Assert.That(fields.GetProperty("error").GetProperty("retry").GetString(), Is.EqualTo(retry));
            Assert.That(fields.GetProperty("next").GetString(), Is.Not.Empty);
        }

        [Test]
        public void CapUtf8_WithSurrogatePairStraddlingTheCap_DoesNotSplitThePair()
        {
            var s = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 5000));

            var (text, truncated) = HarnessToolResult.CapUtf8(s, 16384);

            Assert.That(truncated, Is.True);
            Assert.That(char.IsHighSurrogate(text[text.Length - 1]), Is.False);
            Assert.That(char.IsLowSurrogate(text[text.Length - 1]), Is.True);
            Assert.That(Encoding.UTF8.GetByteCount(text), Is.LessThanOrEqualTo(16384));
        }

        [Test]
        public void Tail_WhenTheCutLandsOnALowSurrogate_StartsOnTheNextChar()
        {
            var s = string.Concat(Enumerable.Repeat("\U0001F600", 9000)) + "z";

            var tail = HarnessToolResult.Tail(s, 4096);

            Assert.That(char.IsLowSurrogate(tail[0]), Is.False);
        }

        [Test]
        public void ToCallToolResult_WithItsOwnOutput_ShowsTheSameInBothChannels_AndNotTheVerbsStdout()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "raw", string.Empty), "shaped", null);
            Assert.That(Text(result), Is.EqualTo("shaped"));
            Assert.That(result.StructuredContent!.Value.GetProperty("output").GetString(), Is.EqualTo("shaped"));
            Assert.That(result.StructuredContent!.Value.GetRawText(), Does.Not.Contain("raw"));
        }

        [Test]
        public void ToCallToolResult_ExtrasNamedLikeEnvelopeKeys_AreOverwritten()
        {
            var extras = new Dictionary<string, object?>
            {
                ["ok"] = "forged",
                ["output"] = "forged",
                ["exitCode"] = 99,
            };

            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "hi", string.Empty), null, extras);
            var fields = result.StructuredContent!.Value;

            Assert.That(fields.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(fields.GetProperty("output").GetString(), Is.EqualTo("hi"));
            Assert.That(fields.GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
        }

        private static string Text(ModelContextProtocol.Protocol.CallToolResult result)
        {
            var blocks = new List<string>();
            foreach (var block in result.Content)
            {
                if (block is ModelContextProtocol.Protocol.TextContentBlock text)
                {
                    blocks.Add(text.Text);
                }
            }
            return string.Join(string.Empty, blocks);
        }
    }
}
