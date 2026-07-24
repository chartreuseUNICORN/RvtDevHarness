using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class RevitDiscoveryTests
    {
        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;
        private FakeProcessLister _processLister = new FakeProcessLister();
        private FakePipeProber _pipeProber = new FakePipeProber();
        private FakeFileHasher _fileHasher = new FakeFileHasher();
        private FakeShimLocator _shimLocator = new FakeShimLocator();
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
            _fileHasher = new FakeFileHasher();
            _shimLocator = new FakeShimLocator();
            _env = new CliEnvironment(_processLister, _pipeProber, _fileHasher, _shimLocator,
                new StringWriter(), new StringWriter(), _tempDir);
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

        private static SessionStamp SaveStamp(int pid, string revitVersion, string shimHash = "", bool canConstruct = true)
        {
            var stamp = new SessionStamp
            {
                Pid = pid,
                RevitVersion = revitVersion,
                ShimVersion = "1.0.0",
                ShimHash = shimHash,
                StartedUtcTicks = 1,
                CanConstructCommandData = canConstruct,
            };
            stamp.Save();
            return stamp;
        }

        [Test]
        public void NoRevitRunning_ReturnsNoRevit()
        {
            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoRevit));
            Assert.That(result.Session, Is.Null);
            Assert.That(result.Candidates, Is.Empty);
        }

        [Test]
        public void RevitRunning_NoPipe_ReturnsNoShimPipe()
        {
            _processLister.Pids.Add(111);

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(result.Session, Is.Null);
        }

        [Test]
        public void OneCandidate_NoSelector_SelectsIt()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Session, Is.Not.Null);
            Assert.That(result.Session!.Pid, Is.EqualTo(111));
        }

        [Test]
        public void PidArg_NotACandidate_ReturnsUsageOrConfigListingCandidates()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);

            var result = new RevitDiscovery(_env).Discover(222, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Message, Does.Contain("222"));
            Assert.That(result.Message, Does.Contain("111"));
        }

        [Test]
        public void PidArg_ValidCandidate_SelectsIt()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);

            var result = new RevitDiscovery(_env).Discover(222, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Session!.Pid, Is.EqualTo(222));
        }

        [Test]
        public void RevitVersionArg_MatchesOne_SelectsIt()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);
            SaveStamp(111, "2024");
            SaveStamp(222, "2025");

            var result = new RevitDiscovery(_env).Discover(null, "2024");

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Session!.Pid, Is.EqualTo(111));
        }

        [Test]
        public void RevitVersionArg_MatchesZero_ReturnsUsageOrConfig()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, "2024");

            var result = new RevitDiscovery(_env).Discover(null, "2023");

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void RevitVersionArg_MatchesMany_ReturnsUsageOrConfig()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);
            SaveStamp(111, "2024");
            SaveStamp(222, "2024");

            var result = new RevitDiscovery(_env).Discover(null, "2024");

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
        }

        [Test]
        public void MultipleCandidates_NoSelector_ReturnsUsageOrConfigListingPidAndVersion()
        {
            _processLister.Pids.Add(111);
            _processLister.Pids.Add(222);
            _pipeProber.PidsWithPipe.Add(111);
            _pipeProber.PidsWithPipe.Add(222);
            SaveStamp(111, "2024");
            SaveStamp(222, "2025");

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Message, Does.Contain("111"));
            Assert.That(result.Message, Does.Contain("2024"));
            Assert.That(result.Message, Does.Contain("222"));
            Assert.That(result.Message, Does.Contain("2025"));
        }

        [Test]
        public void Staleness_HashMismatch_ReturnsShimStale()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, "2024", shimHash: "aaa");
            _shimLocator.PathsByVersion["2024"] = @"C:\shim\2024\RvtDevHarness.Shim.dll";
            _fileHasher.HashesByPath[@"C:\shim\2024\RvtDevHarness.Shim.dll"] = "bbb";

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.ShimStale));
        }

        [Test]
        public void Staleness_MatchingHash_ReturnsOk()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, "2024", shimHash: "aaa");
            _shimLocator.PathsByVersion["2024"] = @"C:\shim\2024\RvtDevHarness.Shim.dll";
            _fileHasher.HashesByPath[@"C:\shim\2024\RvtDevHarness.Shim.dll"] = "aaa";

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
        }

        [Test]
        public void Staleness_MissingStamp_IsNotStale()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            // No stamp saved for 111.

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
        }

        [Test]
        public void Staleness_MissingDeployedDll_IsNotStale()
        {
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);
            SaveStamp(111, "2024", shimHash: "aaa");
            // _shimLocator has no entry for "2024" -> DeployedShimDllPath returns null.

            var result = new RevitDiscovery(_env).Discover(null, null);

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
        }

        [Test]
        public void DeadPidStamp_IsDeletedDuringDiscover_RunningPidStampIsKept()
        {
            SaveStamp(111, "2024"); // running
            SaveStamp(999, "2024"); // not running
            _processLister.Pids.Add(111);
            _pipeProber.PidsWithPipe.Add(111);

            new RevitDiscovery(_env).Discover(null, null);

            Assert.That(SessionStamp.TryLoad(999), Is.Null);
            Assert.That(SessionStamp.TryLoad(111), Is.Not.Null);
        }
    }
}
