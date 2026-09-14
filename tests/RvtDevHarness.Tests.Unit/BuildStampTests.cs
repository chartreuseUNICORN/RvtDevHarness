using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class BuildStampTests
    {
        private string _tempDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void TryReadSidecar_ReadsStampValue()
        {
            var assemblyPath = Path.Combine(_tempDir, "Foo.dll");
            var sidecarPath = Path.Combine(_tempDir, "Foo.stamp.json");
            File.WriteAllText(sidecarPath, "{\"stamp\":\"abc-123\"}");

            var stamp = BuildStamp.TryReadSidecar(assemblyPath);

            Assert.That(stamp, Is.EqualTo("abc-123"));
        }

        [Test]
        public void TryReadSidecar_ReturnsNull_WhenMissing()
        {
            var assemblyPath = Path.Combine(_tempDir, "Foo.dll");

            var stamp = BuildStamp.TryReadSidecar(assemblyPath);

            Assert.That(stamp, Is.Null);
        }

        [Test]
        public void TryReadSidecar_ReturnsNull_WhenCorrupt()
        {
            var assemblyPath = Path.Combine(_tempDir, "Foo.dll");
            var sidecarPath = Path.Combine(_tempDir, "Foo.stamp.json");
            File.WriteAllText(sidecarPath, "{not valid json");

            var stamp = BuildStamp.TryReadSidecar(assemblyPath);

            Assert.That(stamp, Is.Null);
        }

        [Test]
        public void TryReadAssemblyMetadata_ReturnsNull_ForAssemblyWithoutTheAttribute()
        {
            // The stamped-assembly half of this is not covered here: the sample add-in (the only
            // stamped assembly the build produces) is deliberately NOT referenced by this test
            // project, so no stamped DLL is present in the test bin. Covered live instead.
            var stamp = BuildStamp.TryReadAssemblyMetadata(typeof(object).Assembly);

            Assert.That(stamp, Is.Null);
        }

        [Test]
        public void TryReadAssemblyMetadata_ReturnsNull_ForNullAssembly_AndDoesNotThrow()
        {
            Assert.That(() => BuildStamp.TryReadAssemblyMetadata(null!), Throws.Nothing);
            Assert.That(BuildStamp.TryReadAssemblyMetadata(null!), Is.Null);
        }

        [TestCase(null, null, false)]
        [TestCase("", "", false)]
        [TestCase("abc", null, false)]
        [TestCase(null, "abc", false)]
        [TestCase("abc", "", false)]
        [TestCase("abc", "def", false)]
        [TestCase("abc", "abc", true)]
        public void IsMatch_TruthTable(string? sidecar, string? loaded, bool expected)
        {
            Assert.That(BuildStamp.IsMatch(sidecar, loaded), Is.EqualTo(expected));
        }
    }
}
