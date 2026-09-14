using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Mcp;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The stdio bridge's "where do I dial" decision. Every seam is injected, so these tests cover the
    /// exact predicate that decides whether an outbound loopback connection is attempted at all: the pid
    /// must be a live Revit process AND carry a stamp AND that stamp must name a plausible port.
    /// </summary>
    [TestFixture]
    public class SessionLocatorTests
    {
        private static SessionLocator Build(
            IEnumerable<int> livePids,
            IEnumerable<int> stampPids,
            Dictionary<int, SessionStamp?> stamps)
        {
            var lister = new FakeProcessLister();
            lister.Pids.AddRange(livePids);

            return new SessionLocator(
                lister,
                pid => stamps.TryGetValue(pid, out var stamp) ? stamp : null,
                () => stampPids);
        }

        private static SessionStamp Stamp(int pid, int mcpPort)
        {
            return new SessionStamp { Pid = pid, RevitVersion = "2024", McpPort = mcpPort };
        }

        [Test]
        public void Locate_NoLiveRevit_ReportsNothingActive()
        {
            var locator = Build(
                livePids: new int[0],
                stampPids: new[] { 100 },
                stamps: new Dictionary<int, SessionStamp?> { [100] = Stamp(100, 7500) });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.False);
            Assert.That(location.Problem, Is.EqualTo(SessionLocator.NothingActive));
        }

        [Test]
        public void Locate_OneLiveSessionWithPort_IsFound()
        {
            var locator = Build(
                livePids: new[] { 100 },
                stampPids: new[] { 100 },
                stamps: new Dictionary<int, SessionStamp?> { [100] = Stamp(100, 7500) });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.True);
            Assert.That(location.Pid, Is.EqualTo(100));
            Assert.That(location.McpPort, Is.EqualTo(7500));
            Assert.That(location.Problem, Is.Null);
        }

        [Test]
        public void Locate_TwoCandidatesWithoutPreferredPid_NamesBothAndAsksForPid()
        {
            var locator = Build(
                livePids: new[] { 100, 200 },
                stampPids: new[] { 100, 200 },
                stamps: new Dictionary<int, SessionStamp?>
                {
                    [100] = Stamp(100, 7500),
                    [200] = Stamp(200, 7501),
                });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.False);
            Assert.That(location.Problem, Does.Contain("100"));
            Assert.That(location.Problem, Does.Contain("200"));
            Assert.That(location.Problem, Does.Contain("--pid"));
        }

        [Test]
        public void Locate_PreferredPidAmongSeveral_SelectsThatSession()
        {
            var locator = Build(
                livePids: new[] { 100, 200 },
                stampPids: new[] { 100, 200 },
                stamps: new Dictionary<int, SessionStamp?>
                {
                    [100] = Stamp(100, 7500),
                    [200] = Stamp(200, 7501),
                });

            var location = locator.Locate(200);

            Assert.That(location.Found, Is.True);
            Assert.That(location.Pid, Is.EqualTo(200));
            Assert.That(location.McpPort, Is.EqualTo(7501));
        }

        [Test]
        public void Locate_PreferredPidNotACandidate_ReportsThatPidHasNoServer()
        {
            var locator = Build(
                livePids: new[] { 100 },
                stampPids: new[] { 100 },
                stamps: new Dictionary<int, SessionStamp?> { [100] = Stamp(100, 7500) });

            var location = locator.Locate(999999);

            Assert.That(location.Found, Is.False);
            Assert.That(location.Problem, Does.Contain("999999"));
            Assert.That(location.Problem, Does.Contain("no active MCP server"));
        }

        [Test]
        public void Locate_StampForADeadPid_IsIgnored()
        {
            // The stamp is on disk and names a port, but the process lister does not report the pid: a
            // stale stamp must never cause a connection attempt.
            var locator = Build(
                livePids: new[] { 100 },
                stampPids: new[] { 100, 200 },
                stamps: new Dictionary<int, SessionStamp?>
                {
                    [100] = Stamp(100, 7500),
                    [200] = Stamp(200, 7501),
                });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.True);
            Assert.That(location.Pid, Is.EqualTo(100));
        }

        [Test]
        public void Locate_StampWithMcpPortZero_IsIgnored()
        {
            // mcpPort 0 is how the shim records "the ribbon MCP Server button is off".
            var locator = Build(
                livePids: new[] { 100, 200 },
                stampPids: new[] { 100, 200 },
                stamps: new Dictionary<int, SessionStamp?>
                {
                    [100] = Stamp(100, 0),
                    [200] = Stamp(200, 7501),
                });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.True);
            Assert.That(location.Pid, Is.EqualTo(200));
        }

        [TestCase(-1)]
        [TestCase(65536)]
        [TestCase(int.MaxValue)]
        public void Locate_StampWithOutOfRangePort_IsIgnored(int badPort)
        {
            var locator = Build(
                livePids: new[] { 100 },
                stampPids: new[] { 100 },
                stamps: new Dictionary<int, SessionStamp?> { [100] = Stamp(100, badPort) });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.False);
            Assert.That(location.Problem, Is.EqualTo(SessionLocator.NothingActive));
        }

        [Test]
        public void Locate_MissingStampForALivePid_IsIgnored()
        {
            var locator = Build(
                livePids: new[] { 100 },
                stampPids: new[] { 100 },
                stamps: new Dictionary<int, SessionStamp?> { [100] = null });

            var location = locator.Locate(null);

            Assert.That(location.Found, Is.False);
        }

        [Test]
        public void ListPids_DirectoryWithStampsAndJunk_ReturnsOnlyPositiveIntegerNames()
        {
            var dir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "1234.json"), "{}");
                File.WriteAllText(Path.Combine(dir, "not-a-pid.json"), "{}");
                File.WriteAllText(Path.Combine(dir, "-5.json"), "{}");
                File.WriteAllText(Path.Combine(dir, "readme.txt"), "ignored");

                var pids = new List<int>(SessionStampFiles.ListPids(dir));

                Assert.That(pids, Is.EqualTo(new[] { 1234 }));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void ListPids_MissingDirectory_ReturnsEmpty()
        {
            var dir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", System.Guid.NewGuid().ToString("N"));

            Assert.That(new List<int>(SessionStampFiles.ListPids(dir)), Is.Empty);
        }
    }
}
