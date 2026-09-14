using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class StatusCommandTests
    {
        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakePipeProber _pipeProber = new FakePipeProber();
        private FakeHttpTransport _http = new FakeHttpTransport();
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;

            _processLister = new FakeProcessLister();
            _pipeProber = new FakePipeProber();
            _http = new FakeHttpTransport();
            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(_processLister, _pipeProber, new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir)
            {
                HttpTransport = _http,
            };
        }

        /// <summary>Publishes one session stamp for <paramref name="pid"/> with the given HTTP port.</summary>
        private static void SaveStamp(int pid, int httpPort)
        {
            new SessionStamp
            {
                Pid = pid,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                CanConstructCommandData = true,
                HttpPort = httpPort,
            }.Save();
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDirOverride;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void NoRevit_ReturnsExitCode2()
        {
            var exitCode = new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.NoRevit));
        }

        [Test]
        public void Json_EmitsParseableJsonWithExpectedKeys()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);

            var exitCode = new StatusCommand().Run(new[] { "--json" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.ContainsKey("exitCode"), Is.True);
            Assert.That(parsed.ContainsKey("sessions"), Is.True);
            Assert.That(parsed.ContainsKey("selected"), Is.True);
            Assert.That(parsed.ContainsKey("configPath"), Is.True);
            Assert.That(parsed.ContainsKey("configProblems"), Is.True);

            var selected = parsed["selected"] as Dictionary<string, object?>;
            Assert.That(selected, Is.Not.Null);
            Assert.That(selected!["pid"], Is.EqualTo(111L));
        }

        [Test]
        public void UnknownFlag_ReturnsUsageOrConfig()
        {
            var exitCode = new StatusCommand().Run(new[] { "--bogus" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void InvalidPidValue_ReturnsUsageOrConfig()
        {
            var exitCode = new StatusCommand().Run(new[] { "--pid", "not-a-number" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void SessionWithHttpPort_IsDescribedWithThePortAndProbedForGateAndGuard()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingResult = new PingResultResponse { Ok = true, Pid = 111, GateOpen = true, SaveGuardActive = false };

            var exitCode = new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            var output = _out.ToString();
            Assert.That(output, Does.Contain("http=55001"));
            Assert.That(output, Does.Contain("Gate: OPEN   Save/Sync guard: OFF"));
            Assert.That(_http.PingCalls, Is.EqualTo(1));
            Assert.That(_http.LastPort, Is.EqualTo(55001));
            Assert.That(_http.LastTimeout, Is.EqualTo(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public void SessionWithoutHttpPort_ShowsHttpNoneAndIsNotProbed()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 0);

            new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(_out.ToString(), Does.Contain("http=none"));
            Assert.That(_http.PingCalls, Is.EqualTo(0));
        }

        [Test]
        public void PingFailure_IsReportedButDoesNotChangeTheExitCode()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingProblem = "HTTP listener not reachable on port 55001: refused";

            var exitCode = new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("HTTP ping failed: HTTP listener not reachable on port 55001: refused"));
        }

        [Test]
        public void Json_CarriesHttpPortAndTheProbedGateState()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingResult = new PingResultResponse { Ok = true, Pid = 111, GateOpen = false, SaveGuardActive = true };

            new StatusCommand().Run(new[] { "--json" }, _env);

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            var selected = parsed!["selected"] as Dictionary<string, object?>;
            Assert.That(selected!["httpPort"], Is.EqualTo(55001L));
            Assert.That(selected["gateOpen"], Is.EqualTo(false));
            Assert.That(selected["saveGuardActive"], Is.EqualTo(true));
        }

        [Test]
        public void CoreLoaded_PrintsTheCoreLineAndItsStatusEntries()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingResult = new PingResultResponse
            {
                Ok = true,
                Pid = 111,
                CoreLoaded = true,
                CoreAssembly = @"C:\core\RvtDevHarness.Core.dll",
                CoreStamp = "core-s1",
                CoreContractVersion = 1,
                CoreAlcLeaks = 2,
                CoreStatus = new Dictionary<string, object?>
                {
                    ["coreVersion"] = "1.0.0",
                    ["requestsHandled"] = 7L,
                    ["nested"] = new Dictionary<string, object?> { ["a"] = 1L },
                },
            };

            new StatusCommand().Run(Array.Empty<string>(), _env);

            var output = _out.ToString();
            Assert.That(output, Does.Contain(
                @"Core: loaded  C:\core\RvtDevHarness.Core.dll  stamp core-s1  contract v1  alcLeaks 2"));
            Assert.That(output, Does.Contain("  coreVersion: 1.0.0"));
            Assert.That(output, Does.Contain("  requestsHandled: 7"));
            Assert.That(output, Does.Contain("  nested: {\"a\":1}"));
        }

        [Test]
        public void CoreNotLoaded_PrintsTheReloadCoreHint()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingResult = new PingResultResponse { Ok = true, Pid = 111, CoreLoaded = false };

            new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(_out.ToString(), Does.Contain("Core: none (run rvtharness reload-core)"));
        }

        [Test]
        public void Json_CarriesTheCoreFields()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, httpPort: 55001);
            _http.PingResult = new PingResultResponse
            {
                Ok = true,
                Pid = 111,
                CoreLoaded = true,
                CoreAssembly = "core.dll",
                CoreStamp = "core-s1",
                CoreContractVersion = 1,
                CoreAlcLeaks = 0,
                CoreStatus = new Dictionary<string, object?> { ["coreVersion"] = "1.0.0" },
            };

            new StatusCommand().Run(new[] { "--json" }, _env);

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            var selected = parsed!["selected"] as Dictionary<string, object?>;
            Assert.That(selected!["coreLoaded"], Is.EqualTo(true));
            Assert.That(selected["coreAssembly"], Is.EqualTo("core.dll"));
            Assert.That(selected["coreStamp"], Is.EqualTo("core-s1"));
            Assert.That(selected["coreContractVersion"], Is.EqualTo(1L));
            Assert.That(selected["coreAlcLeaks"], Is.EqualTo(0L));
            var coreStatus = selected["coreStatus"] as Dictionary<string, object?>;
            Assert.That(coreStatus!["coreVersion"], Is.EqualTo("1.0.0"));
        }

        /// <summary>The kernel-owned pendingChange bag, as the ping codec hands it back (longs, lists, bags).</summary>
        private static Dictionary<string, object?> AwaitingHumanPendingChange()
        {
            return new Dictionary<string, object?>
            {
                ["state"] = "awaiting-human",
                ["selectedIndex"] = 1L,
                ["optionCount"] = 2L,
                ["ageSeconds"] = 12L,
                ["options"] = new List<object?>
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = "cs-1", ["label"] = "north wall", ["added"] = 3L, ["modified"] = 0L, ["deleted"] = 0L,
                    },
                    new Dictionary<string, object?>
                    {
                        ["id"] = "cs-2", ["label"] = "south wall", ["added"] = 1L, ["modified"] = 2L, ["deleted"] = 1L,
                    },
                },
                ["lastResolved"] = new Dictionary<string, object?>
                {
                    ["id"] = "cs-0", ["label"] = "first try", ["state"] = "accepted-diverged", ["divergence"] = "+1 added",
                },
            };
        }

        [Test]
        public void PendingChange_PrintsEachOptionTheSelectionMarkerAgeAndLastResolved()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, 55001);
            _http.PingResult = new PingResultResponse
            {
                Ok = true,
                Pid = 111,
                PendingChange = AwaitingHumanPendingChange(),
            };

            new StatusCommand().Run(Array.Empty<string>(), _env);

            var output = _out.ToString();
            Assert.That(output, Does.Contain("Pending change: awaiting-human"));
            Assert.That(output, Does.Contain("    option 1/2: \"north wall\" (+3 ~0 -0) [cs-1]"));
            Assert.That(output, Does.Contain("  * option 2/2: \"south wall\" (+1 ~2 -1) [cs-2]"));
            Assert.That(output, Does.Contain("  age: 12s"));
            Assert.That(output, Does.Contain("  last: first try -> accepted-diverged [+1 added]"));
        }

        [Test]
        public void PendingChange_MissingFromAnOlderShim_PrintsNotAvailable()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, 55001);
            _http.PingResult = new PingResultResponse { Ok = true, Pid = 111 };

            new StatusCommand().Run(Array.Empty<string>(), _env);

            Assert.That(_out.ToString(), Does.Contain("Pending change: (n/a)"));
        }

        [Test]
        public void Json_CarriesPendingChangeVerbatimAndNullWhenAbsent()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, 55001);
            _http.PingResult = new PingResultResponse
            {
                Ok = true,
                Pid = 111,
                PendingChange = AwaitingHumanPendingChange(),
            };

            new StatusCommand().Run(new[] { "--json" }, _env);

            var parsed = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            var selected = parsed!["selected"] as Dictionary<string, object?>;
            var pending = selected!["pendingChange"] as Dictionary<string, object?>;
            Assert.That(pending, Is.Not.Null);
            Assert.That(pending!["state"], Is.EqualTo("awaiting-human"));
            Assert.That(pending["selectedIndex"], Is.EqualTo(1L));

            _out = new StringWriter();
            _env = new CliEnvironment(_processLister, _pipeProber, new FakeFileHasher(), new FakeShimLocator(),
                _out, _err, _tempDir)
            {
                HttpTransport = _http,
            };
            _http.PingResult = new PingResultResponse { Ok = true, Pid = 111 };

            new StatusCommand().Run(new[] { "--json" }, _env);

            var second = JsonCodec.Parse(_out.ToString().Trim()) as Dictionary<string, object?>;
            var secondSelected = second!["selected"] as Dictionary<string, object?>;
            Assert.That(secondSelected!.ContainsKey("pendingChange"), Is.True);
            Assert.That(secondSelected["pendingChange"], Is.Null);
        }

        [Test]
        public void PidSelector_SelectsMatchingSession()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);

            var exitCode = new StatusCommand().Run(new[] { "--pid", "222" }, _env);

            Assert.That(exitCode, Is.EqualTo(ExitCodes.Ok));
        }
    }
}
