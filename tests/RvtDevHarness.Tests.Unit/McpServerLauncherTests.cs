using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        /// <summary>A well-formed FAKE session token (64 lower-case hex); never a real secret.</summary>
        private static readonly string Hex = new string('a', 64);

        private string _stampDir = string.Empty;
        private string? _originalBaseDirOverride;
        private List<string> _messages = new List<string>();
        private List<Exception?> _exceptions = new List<Exception?>();
        private List<StartCall> _starts = new List<StartCall>();

        [SetUp]
        public void SetUp()
        {
            _stampDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_stampDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _stampDir;
            _messages = new List<string>();
            _exceptions = new List<Exception?>();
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

        [TestCase("portIsFree")]
        [TestCase("tokenSource")]
        public void Constructor_RejectsMissingSeams(string missing)
        {
            Func<int, bool>? portIsFree = missing == "portIsFree" ? null : (_ => true);
            Func<string?>? tokenSource = missing == "tokenSource" ? null : (() => null);

            Assert.That(
                () => new McpServerLauncher(
                    Config(null), RevitPid, new SessionStamp { Pid = RevitPid }, portIsFree!, (_, __, ___) => null, _ => true, _ => true, Log,
                    tokenSource!),
                Throws.InstanceOf<ArgumentNullException>().With.Property("ParamName").EqualTo(missing));
        }

        // ---- WP-1.3c-i: the session token reaches the child only through its environment ----

        [Test]
        public void Start_PassesTheTokenToTheChildSeam_AndKeepsArgvClean()
        {
            var launcher = Build();

            Assert.That(launcher.Start(), Is.True);
            Assert.That(_starts, Has.Count.EqualTo(1));
            Assert.That(_starts[0].Token, Is.EqualTo(Hex));
            Assert.That(_starts[0].Arguments, Is.EqualTo("serve --port 51200 --pid 4242"));
            Assert.That(_starts[0].Arguments, Does.Not.Contain(Hex));
            Assert.That(_starts[0].ExePath, Does.Not.Contain(Hex));
        }

        [Test]
        public void Start_NoSecret_FailsClosed()
        {
            var probed = 0;
            var launcher = Build(portIsFree: _ => { probed++; return true; }, tokenSource: () => null);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Is.Empty, "nothing may be spawned without a session secret");
            Assert.That(probed, Is.Zero, "no port may be probed without a session secret");
            Assert.That(launcher.Status, Is.EqualTo(McpServerStatus.Stopped));
            Assert.That(File.Exists(StampPath), Is.False, "no mcpPort may reach the stamp");
            Assert.That(_messages, Has.Exactly(1).Contains("no usable session secret"));
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.Contain("none available"));
        }

        [TestCase("")]
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]   // 63
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]  // 64 upper
        [TestCase("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]  // 64 non-hex
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")] // Hex + newline
        [TestCase(" aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // space + Hex
        public void Start_MalformedToken_FailsClosed(string token)
        {
            var launcher = Build(tokenSource: () => token);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_starts, Is.Empty);
            Assert.That(File.Exists(StampPath), Is.False);
        }

        // WP-1.9a: exactly one fail-closed line, true for every cause (it no longer blames token-file
        // publication), and never the rejected value itself.
        [TestCase("")]
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]   // 63
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]  // 64 upper
        [TestCase("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]  // 64 non-hex
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")] // Hex + newline
        [TestCase(" aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // space + Hex
        public void Start_MalformedToken_LogsOneSourceNeutralLine(string token)
        {
            var launcher = Build(tokenSource: () => token);

            Assert.That(launcher.Start(), Is.False);
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.Contain("no usable session secret (malformed)"));
            if (token.Length > 0)
            {
                Assert.That(_messages[0], Does.Not.Contain(token));
            }

            Assert.That(_messages[0], Does.Not.Contain("token file could not be published"));
        }

        [Test]
        public void Start_MalformedTokenRows_HaveTheIntendedShape()
        {
            // Guards the hand-typed [TestCase] literals above against a miscount.
            Assert.That(Hex.Length, Is.EqualTo(64));
            Assert.That(new string('a', 63), Is.EqualTo("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.That(new string('a', 65), Is.EqualTo("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.That(new string('A', 64), Is.EqualTo("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
            Assert.That(new string('g', 64), Is.EqualTo("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg"));
            Assert.That(Hex + "\n", Is.EqualTo("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n"));
            Assert.That(" " + Hex, Is.EqualTo(" aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        }

        [Test]
        public void Start_TokenSourceThrows_FailsClosed()
        {
            // The message carries the (fake) token: neither it nor the exception object may reach the log.
            var launcher = Build(tokenSource: () => throw new InvalidOperationException("boom-" + Hex));

            bool started = true;
            Assert.That(() => started = launcher.Start(), Throws.Nothing);
            Assert.That(started, Is.False);
            Assert.That(_starts, Is.Empty);
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.Contain("reading it threw InvalidOperationException"));
            Assert.That(_messages, Has.None.Contains("boom"));
            Assert.That(_messages, Has.None.Contains(Hex));
            Assert.That(_exceptions, Has.Count.EqualTo(1));
            Assert.That(_exceptions, Is.All.Null, "no exception object may be handed to the log sink");
        }

        [Test]
        public void Start_NeverLogsOrStampsTheToken()
        {
            // Success run.
            var ok = Build();
            Assert.That(ok.Start(), Is.True);
            Assert.That(File.ReadAllText(StampPath), Does.Not.Contain(Hex));
            ok.Stop();

            // No-secret run.
            Assert.That(Build(tokenSource: () => null).Start(), Is.False);

            // Child-exits-immediately run (every attempt).
            Assert.That(Build(startProcess: (_, __) => new FakeChild { HasExited = true, ExitCode = 3 }).Start(), Is.False);

            Assert.That(_messages, Is.Not.Empty);
            Assert.That(_messages, Has.None.Contains(Hex));
        }

        [Test]
        public void Start_AlreadyRunning_DoesNotRequireOrReadTheToken()
        {
            string? current = Hex;
            var reads = 0;
            var launcher = Build(tokenSource: () => { reads++; return current; });

            Assert.That(launcher.Start(), Is.True);
            current = null;

            Assert.That(launcher.Start(), Is.True, "the idempotent branch runs before the token check");
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(_starts, Has.Count.EqualTo(1));
        }

        [Test]
        public void ApplyChildEnvironment_SetsOnlyTheTokenVariable()
        {
            var psi = new ProcessStartInfo { FileName = ExePath, UseShellExecute = false, Arguments = "serve" };
            var before = Snapshot(psi.EnvironmentVariables);

            McpServerLauncher.ApplyChildEnvironment(psi, Hex);

            Assert.That(psi.EnvironmentVariables["RVTHARNESS_TOKEN"], Is.EqualTo(Hex));
            Assert.That(psi.Arguments, Is.EqualTo("serve"));
            Assert.That(psi.FileName, Is.EqualTo(ExePath));

            var after = Snapshot(psi.EnvironmentVariables);
            after.Remove("RVTHARNESS_TOKEN");
            before.Remove("RVTHARNESS_TOKEN");
            Assert.That(after, Is.EquivalentTo(before), "no other variable may be added or removed");
        }

        [Test]
        public void ApplyChildEnvironment_Overrides_AnInheritedValue()
        {
            var psi = new ProcessStartInfo { UseShellExecute = false };
            psi.EnvironmentVariables["RVTHARNESS_TOKEN"] = "stale";

            McpServerLauncher.ApplyChildEnvironment(psi, Hex);

            Assert.That(psi.EnvironmentVariables["RVTHARNESS_TOKEN"], Is.EqualTo(Hex));
        }

        [Test]
        public void ApplyChildEnvironment_RefusesShellExecute()
        {
            var psi = new ProcessStartInfo { UseShellExecute = true };

            var ex = Assert.Throws<InvalidOperationException>(() => McpServerLauncher.ApplyChildEnvironment(psi, Hex));
            Assert.That(ex!.Message, Does.Not.Contain(Hex));
        }

        [Test]
        public void CreateStartInfo_PutsTheTokenOnlyInTheEnvironmentBlock()
        {
            // Builds the start info only; nothing is spawned.
            var psi = McpServerLauncher.CreateStartInfo(ExePath, "serve --port 51200 --pid 4242", Hex);

            Assert.That(psi.EnvironmentVariables["RVTHARNESS_TOKEN"], Is.EqualTo(Hex));
            Assert.That(psi.Arguments, Is.EqualTo("serve --port 51200 --pid 4242"));
            Assert.That(psi.Arguments, Does.Not.Contain(Hex));
            Assert.That(psi.FileName, Is.EqualTo(ExePath));
            Assert.That(psi.UseShellExecute, Is.False);
            Assert.That(psi.CreateNoWindow, Is.True);
            Assert.That(psi.RedirectStandardOutput, Is.True);
            Assert.That(psi.RedirectStandardError, Is.True);
        }

        [Test]
        public void TokenEnvVar_IsRvtharnessToken()
        {
            Assert.That(McpServerLauncher.TokenEnvVar, Is.EqualTo("RVTHARNESS_TOKEN"));
        }

        private static Dictionary<string, string?> Snapshot(System.Collections.Specialized.StringDictionary env)
        {
            var copy = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in env.Keys)
            {
                copy[key] = env[key];
            }

            return copy;
        }

        private static McpLauncherConfig Config(string? repo) => new McpLauncherConfig
        {
            ExePath = ExePath,
            BasePort = 51200,
            Repo = repo,
            ConfigPath = @"C:\harness\mcp.json",
        };

        private Action<string, Exception?> Log => (message, ex) =>
        {
            _messages.Add(message);
            _exceptions.Add(ex);
        };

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
            string? repo = null,
            Func<string?>? tokenSource = null)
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
                (exePath, arguments, token) =>
                {
                    _starts.Add(new StartCall(exePath, arguments, token));
                    return inner(exePath, arguments);
                },
                healthOk ?? (_ => true),
                fileExists ?? (_ => true),
                Log,
                tokenSource ?? (() => Hex),
                sleep ?? ((_, __) => true));
        }

        private sealed class StartCall
        {
            public StartCall(string exePath, string arguments, string token)
            {
                ExePath = exePath;
                Arguments = arguments;
                Token = token;
            }

            public string ExePath { get; }

            public string Arguments { get; }

            public string Token { get; }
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
