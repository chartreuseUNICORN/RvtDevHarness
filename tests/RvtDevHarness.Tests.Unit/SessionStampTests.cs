using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class SessionStampTests
    {
        private string _tempDir = string.Empty;
        private string? _originalBaseDirOverride;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _originalBaseDirOverride = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _tempDir;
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
        public void SaveAndTryLoad_RoundTrips()
        {
            var stamp = new SessionStamp
            {
                Pid = 1234,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                ShimHash = "deadbeef",
                StartedUtcTicks = 638000000000000000L,
                CanConstructCommandData = true,
            };

            stamp.Save();
            var loaded = SessionStamp.TryLoad(1234);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded!.Pid, Is.EqualTo(1234));
            Assert.That(loaded.RevitVersion, Is.EqualTo("2024"));
            Assert.That(loaded.ShimVersion, Is.EqualTo("1.0.0"));
            Assert.That(loaded.ShimHash, Is.EqualTo("deadbeef"));
            Assert.That(loaded.StartedUtcTicks, Is.EqualTo(638000000000000000L));
            Assert.That(loaded.CanConstructCommandData, Is.True);
        }

        [Test]
        public void TryLoad_ReturnsNull_WhenMissing()
        {
            var loaded = SessionStamp.TryLoad(99999);
            Assert.That(loaded, Is.Null);
        }

        [Test]
        public void TryLoad_ReturnsNull_WhenCorrupt()
        {
            Directory.CreateDirectory(SessionStamp.SessionDir);
            File.WriteAllText(Path.Combine(SessionStamp.SessionDir, "555.json"), "{not valid json");

            var loaded = SessionStamp.TryLoad(555);

            Assert.That(loaded, Is.Null);
        }

        [Test]
        public void ListAll_SkipsCorruptFiles()
        {
            var good = new SessionStamp { Pid = 111, RevitVersion = "2024", ShimVersion = "1.0", ShimHash = "aaa", StartedUtcTicks = 1, CanConstructCommandData = false };
            good.Save();

            Directory.CreateDirectory(SessionStamp.SessionDir);
            File.WriteAllText(Path.Combine(SessionStamp.SessionDir, "222.json"), "not json at all");

            var all = SessionStamp.ListAll().ToList();

            Assert.That(all.Count, Is.EqualTo(1));
            Assert.That(all[0].Pid, Is.EqualTo(111));
        }

        [Test]
        public void Delete_RemovesSessionFile()
        {
            var stamp = new SessionStamp { Pid = 777, RevitVersion = "2024", ShimVersion = "1.0", ShimHash = "aaa", StartedUtcTicks = 1, CanConstructCommandData = false };
            stamp.Save();

            SessionStamp.Delete(777);

            Assert.That(SessionStamp.TryLoad(777), Is.Null);
        }
    }
}
