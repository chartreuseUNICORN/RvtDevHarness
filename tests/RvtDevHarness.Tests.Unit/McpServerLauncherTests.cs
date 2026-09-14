using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The human-ribbon-only MCP server launcher. Every external effect is a seam, so the whole decision
    /// tree - install check, port choice, the exact child command line, the retry after an immediate
    /// exit, the health timeout, and what lands in the session stamp - is exercised here without
    /// spawning a process or binding a port.
    ///
    /// The stamp is the security-relevant output: <c>mcpPort</c> tells the MCP stdio bridge where to
    /// connect, so a port must be published ONLY after the child actually answered /healthz, and must be
    /// cleared on every stop - a stale port would aim the bridge at whatever binds that port next.
    /// </summary>
    [TestFixture]
    public class McpServerLauncherTests
    {
        private const int RevitPid = 4242;
        private const string ExePath = @"C:\harness\mcp\RvtDevHarness.Mcp.exe";

        private string _stampDir = string.Empty;
        private string? _originalBaseDirOverride;
        private List<string> _messages = new List<string>();
        private List<StartCall> _starts = new List<StartCall>();

        [SetUp]
        public void SetUp()
        {
            _stampDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_stampDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _stampDir;
            _messages = new List<string>();
            _starts = new List<StartCall>();
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            if (Directory.Exists(_stampDir))
            {
                Directory.Delete(_stampDir, recursive: true);
            }
        }

        private string StampPath => Path.Combine(_stampDir, RevitPid + ".json");

        [Test]
        public void Status_IsNotInstalled_AndStartRefuses_WhenTheExeIsMissing()
        {
            var launcher = Build(fileExists: _ => false);

            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.NotInstalled));
            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Is.Empty, "nothing may be spawned when the exe is not installed");
            Assert.That(_messages, Has.Exactly(1).Contains("rvtharness install-mcp"));
        }

        [Test]
        public void Status_IsStopped_WhenInstalledButNotRunning()
        {
            var launcher = Build();

            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(launcher.IsRunning, Is.False);
            Assert.That(launcher.Port, Is.Zero);
        }

        [Test]
        public void Start_PicksTheFirstFreePortAndBuildsTheChildCommandLine()
        {
            var launcher = Build(portIsFree: port => port != 51200);

            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts, Has.Count.EqualTo(1));
            Assert.That(_starts[0].ExePath, Is.EqualTo(ExePath));
            Assert.That(_starts[0].Arguments, Is.EqualTo("serve --port 51201 --pid 4242"));
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Running));
            Assert.That(launcher.Port, Is.EqualTo(51201));
        }

        [Test]
        public void Start_AppendsTheQuotedRepo_WhenOneIsConfigured()
        {
            var launcher = Build(repo: @"C:\r");

            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts, Has.Count.EqualTo(1));
            Assert.That(_starts[0].Arguments, Is.EqualTo("serve --port 51200 --pid 4242 --repo \"C:\\r\""));
        }

        /// <summary>
        /// Belt and braces on top of McpLauncherConfig's own refusal: the config object is settable, so
        /// the launcher re-checks before quoting a repo onto the command line.
        /// </summary>
        [Test]
        public void Start_DropsTheRepo_WhenItContainsAQuoteCharacter()
        {
            var launcher = Build(repo: "C:\\r\" --evil");

            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts[0].Arguments, Is.EqualTo("serve --port 51200 --pid 4242"));
            Assert.That(_messages, Has.Exactly(1).Contains("quote character"));
        }

        [Test]
        public void Start_RetriesOnAnotherPort_WhenTheChildExitsImmediately()
        {
            var dead = new FakeChild { HasExited = true, ExitCode = 7 };
            var alive = new FakeChild();
            var queue = new Queue<FakeChild>(new[] { dead, alive });

            var launcher = Build(startProcess: (_, __) => queue.Dequeue());

            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts, Has.Count.EqualTo(2));
            Assert.That(_starts[0].Arguments, Does.Contain("--port 51200"));
            Assert.That(_starts[1].Arguments, Does.Contain("--port 51201"),
                "the retry must step past the port the first child died on");
            Assert.That(launcher.Port, Is.EqualTo(51201));
            Assert.That(_messages, Has.Exactly(1).Contains("exit code 7"));
        }

        [Test]
        public void Start_Fails_WhenEveryAttemptExitsImmediately()
        {
            var launcher = Build(startProcess: (_, __) => new FakeChild { HasExited = true, ExitCode = 1 });

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Has.Count.EqualTo(3), "exactly three attempts, on three different ports");
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(File.Exists(StampPath), Is.False, "a failed start must not publish a port");
        }

        [Test]
        public void Start_KillsTheChildAndPublishesNothing_WhenHealthNeverAnswers()
        {
            var child = new FakeChild();
            var launcher = Build(
                startProcess: (_, __) => child,
                healthOk: _ => false,
                sleep: (_, __) => false);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(child.KillCount, Is.EqualTo(1), "a child that never came up must not be left running");
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(launcher.Port, Is.Zero);
            Assert.That(File.Exists(StampPath), Is.False, "no mcpPort may reach the stamp for a start that failed");
            Assert.That(_messages, Has.Exactly(1).Contains("did not answer /healthz"));
        }

        [Test]
        public void Start_PollsHealthUntilTheChildAnswers()
        {
            var healthCalls = 0;
            var sleeps = new List<int>();
            var launcher = Build(
                healthOk: _ => ++healthCalls >= 3,
                sleep: (delayMs, _) => { sleeps.Add(delayMs); return true; });

            Assert.That(launcher.Start(), Is.True);
            Assert.That(healthCalls, Is.EqualTo(3));
            Assert.That(sleeps, Is.EqualTo(new[] { 200, 200 }));
        }

        [Test]
        public void Start_PublishesThePortToTheSessionStampOnlyAfterHealthAnswers()
        {
            var launcher = Build();

            Assert.That(launcher.Start(), Is.True);

            var onDisk = File.ReadAllText(StampPath);
            Assert.That(onDisk, Does.Contain("\"mcpPort\":51200"));
            Assert.That(SessionStamp.TryLoad(RevitPid)!.McpPort, Is.EqualTo(51200));
        }

        [Test]
        public void Start_IsANoOpWhenAlreadyRunning()
        {
            var launcher = Build();

            Assert.That(launcher.Start(), Is.True);
            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts, Has.Count.EqualTo(1), "a second click must not spawn a second server");
        }

        [Test]
        public void Start_Fails_WhenNoPortInTheRangeIsFree()
        {
            var launcher = Build(portIsFree: _ => false);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Is.Empty);
            Assert.That(_messages, Has.Exactly(1).Contains("no free loopback port"));
        }

        [Test]
        public void Start_Fails_WithoutThrowing_WhenTheProcessCannotBeStarted()
        {
            var launcher = Build(startProcess: (_, __) => throw new InvalidOperationException("access denied"));

            Assert.That(launcher.Start(), Is.False);
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
        }

        [Test]
        public void Start_Fails_WhenTheProcessFactoryReturnsNull()
        {
            var launcher = Build(startProcess: (_, __) => null);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
        }

        [Test]
        public void Stop_KillsTheChildAndClearsThePortInTheStamp()
        {
            var child = new FakeChild();
            var launcher = Build(startProcess: (_, __) => child);

            Assert.That(launcher.Start(), Is.True);
            launcher.Stop();

            Assert.That(child.KillCount, Is.EqualTo(1));
            Assert.That(child.WaitCalls, Is.EqualTo(new[] { 2000 }));
            Assert.That(launcher.IsRunning, Is.False);
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(launcher.Port, Is.Zero);
            Assert.That(SessionStamp.TryLoad(RevitPid)!.McpPort, Is.Zero);
        }

        [Test]
        public void Stop_DoesNotThrow_WhenNothingIsRunning()
        {
            var launcher = Build();

            Assert.That(() => launcher.Stop(), Throws.Nothing);
            Assert.That(SessionStamp.TryLoad(RevitPid)!.McpPort, Is.Zero,
                "the stamp is cleared unconditionally so a stale port can never survive a stop");
        }

        [Test]
        public void Stop_IsIdempotent()
        {
            var child = new FakeChild();
            var launcher = Build(startProcess: (_, __) => child);

            launcher.Start();
            launcher.Stop();
            launcher.Stop();

            Assert.That(child.KillCount, Is.EqualTo(1), "the child must not be killed twice");
        }

        [Test]
        public void StartAfterStop_SpawnsAFreshChild()
        {
            var launcher = Build(startProcess: (_, __) => new FakeChild());

            Assert.That(launcher.Start(), Is.True);
            launcher.Stop();
            Assert.That(launcher.Start(), Is.True);

            Assert.That(_starts, Has.Count.EqualTo(2));
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Running));
        }

        [Test]
        public void Status_FallsBackToStopped_WhenTheChildExitsOnItsOwn()
        {
            var child = new FakeChild();
            var launcher = Build(startProcess: (_, __) => child);

            Assert.That(launcher.Start(), Is.True);
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Running));

            child.HasExited = true;

            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(launcher.IsRunning, Is.False);
            Assert.That(launcher.Port, Is.Zero);
        }

        /// <summary>
        /// A child that outlived its own executable must still be stoppable from the ribbon, so
        /// <c>IsRunning</c> deliberately does not consult the install check that <c>Status</c> does.
        /// </summary>
        [Test]
        public void IsRunning_StaysTrue_WhenTheExeDisappearsUnderARunningChild()
        {
            var installed = true;
            var launcher = Build(fileExists: _ => installed);

            Assert.That(launcher.Start(), Is.True);
            installed = false;

            Assert.That(launcher.IsRunning, Is.True);
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.NotInstalled));
        }

        [Test]
        public void Start_DoesNotThrow_WhenThePortProbeThrows()
        {
            var launcher = Build(portIsFree: _ => throw new InvalidOperationException("probe exploded"));

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Is.Empty);
        }

        [Test]
        public void Constructor_RejectsMissingSeams()
        {
            Assert.That(
                () => new McpServerLauncher(
                    Config(null), RevitPid, new SessionStamp { Pid = RevitPid }, null!, (_, __) => null, _ => true, _ => true, Log),
                Throws.InstanceOf<ArgumentNullException>());
        }

        private static McpLauncherConfig Config(string? repo) => new McpLauncherConfig
        {
            ExePath = ExePath,
            BasePort = 51200,
            Repo = repo,
            ConfigPath = @"C:\harness\mcp.json",
        };

        private Action<string, Exception?> Log => (message, _) => _messages.Add(message);

        /// <summary>
        /// A launcher whose seams all succeed by default: the exe exists, every port is free, the child
        /// starts and stays alive, and /healthz answers on the first poll. Each test overrides only the
        /// seam it is about.
        /// </summary>
        private McpServerLauncher Build(
            Func<int, bool>? portIsFree = null,
            Func<string, string, IChildProcess?>? startProcess = null,
            Func<int, bool>? healthOk = null,
            Func<string, bool>? fileExists = null,
            Func<int, int, bool>? sleep = null,
            string? repo = null)
        {
            var stamp = new SessionStamp
            {
                Pid = RevitPid,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                ShimHash = "deadbeef",
                StartedUtcTicks = 1,
            };

            var inner = startProcess ?? ((_, __) => new FakeChild());

            return new McpServerLauncher(
                Config(repo),
                RevitPid,
                stamp,
                portIsFree ?? (_ => true),
                (exePath, arguments) =>
                {
                    _starts.Add(new StartCall(exePath, arguments));
                    return inner(exePath, arguments);
                },
                healthOk ?? (_ => true),
                fileExists ?? (_ => true),
                Log,
                sleep ?? ((_, __) => true));
        }

        private sealed class StartCall
        {
            public StartCall(string exePath, string arguments)
            {
                ExePath = exePath;
                Arguments = arguments;
            }

            public string ExePath { get; }

            public string Arguments { get; }
        }

        private sealed class FakeChild : IChildProcess
        {
            private readonly List<int> _waitCalls = new List<int>();

            public bool HasExited { get; set; }

            public int? ExitCode { get; set; }

            public int KillCount { get; private set; }

            public int[] WaitCalls => _waitCalls.ToArray();

            public void Kill()
            {
                KillCount++;
                HasExited = true;
            }

            public bool WaitForExit(int ms)
            {
                _waitCalls.Add(ms);
                return true;
            }
        }
    }
}
