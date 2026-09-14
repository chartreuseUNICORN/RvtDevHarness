using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;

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
            public string Name => "overlap";
            public bool SawOverlap { get; private set; }
            public ManualResetEventSlim FirstEntered { get; } = new ManualResetEventSlim(false);
            public ManualResetEventSlim Release { get; } = new ManualResetEventSlim(false);

            public int Run(string[] args, CliEnvironment env)
            {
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
            var runner = new CliToolRunner(Env, null);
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
            var runner = new CliToolRunner(Env, null);
            var command = new FakeCommand();

            runner.Run(command, new[] { "fake", "--json", "--pid", "7" }, null);

            Assert.That(command.LastArgs, Is.EqualTo(new[] { "--json", "--pid", "7" }));
        }

        [Test]
        public void Run_WithRepoArgument_PassesItToTheEnvironmentFactory()
        {
            var repo = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            var runner = new CliToolRunner(Env, null);
            var command = new FakeCommand();

            runner.Run(command, new string[0], repo);

            Assert.That(command.LastWorkingDirectory, Is.EqualTo(repo));
        }

        [Test]
        public void Run_WithNoRepoArgument_FallsBackToTheDefaultRepo()
        {
            var defaultRepo = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", "default");
            var runner = new CliToolRunner(Env, defaultRepo);
            var command = new FakeCommand();

            runner.Run(command, new string[0], null);

            Assert.That(command.LastWorkingDirectory, Is.EqualTo(defaultRepo));
        }

        [Test]
        public void Run_WhenTheCommandThrows_ReportsExitCodeOneAndTheMessage()
        {
            var runner = new CliToolRunner(Env, null);
            var command = new FakeCommand { Throw = new InvalidOperationException("boom") };

            var outcome = runner.Run(command, new string[0], null);

            Assert.That(outcome.ExitCode, Is.EqualTo(1));
            Assert.That(outcome.Stderr, Does.Contain("boom"));
        }

        [Test]
        public void Run_WhenTheEnvironmentFactoryThrows_ReportsExitCodeOne()
        {
            var runner = new CliToolRunner(_ => throw new IOException("no repo"), null);

            var outcome = runner.Run(new FakeCommand(), new string[0], null);

            Assert.That(outcome.ExitCode, Is.EqualTo(1));
            Assert.That(outcome.Stderr, Does.Contain("no repo"));
        }

        [Test]
        public void Run_WithTwoConcurrentCalls_SerializesThem()
        {
            var runner = new CliToolRunner(Env, null);
            var command = new OverlapDetectingCommand();

            var first = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(command.FirstEntered.Wait(TimeSpan.FromSeconds(5)), Is.True, "the first call never entered Run");

            var second = Task.Run(() => runner.Run(command, new string[0], null));
            Assert.That(second.Wait(TimeSpan.FromMilliseconds(300)), Is.False, "the second call was not blocked behind the first");

            command.Release.Set();
            Assert.That(Task.WaitAll(new[] { first, second }, TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(command.SawOverlap, Is.False);
        }

        [Test]
        public void ToCallToolResult_WithZeroExitCode_IsNotAnErrorAndCarriesStdout()
        {
            var result = CliToolRunner.ToCallToolResult(new ToolOutcome(0, "hello", string.Empty));

            Assert.That(result.IsError, Is.False);
            Assert.That(Text(result), Is.EqualTo("hello"));
            Assert.That(result.StructuredContent!.Value.GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
            Assert.That(result.StructuredContent!.Value.GetProperty("stdout").GetString(), Is.EqualTo("hello"));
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
