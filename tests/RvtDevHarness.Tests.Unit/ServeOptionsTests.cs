using System.IO;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The shim's ribbon launcher spawns the MCP server with a generated command line, so the parser's
    /// accepted shape is a contract between two processes: pin it.
    /// </summary>
    [TestFixture]
    public class ServeOptionsTests
    {
        [Test]
        public void TryParse_WithPortPidAndRepo_ParsesAllThree()
        {
            var ok = ServeOptions.TryParse(
                new[] { "--port", "31245", "--pid", "9876", "--repo", @"C:\repo" }, out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.Port, Is.EqualTo(31245));
            Assert.That(options.RevitPid, Is.EqualTo(9876));
            Assert.That(options.Repo, Is.EqualTo(@"C:\repo"));
        }

        [Test]
        public void TryParse_WithOnlyPort_LeavesPidZeroAndRepoNull()
        {
            var ok = ServeOptions.TryParse(new[] { "--port", "0" }, out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.Port, Is.EqualTo(0));
            Assert.That(options.RevitPid, Is.EqualTo(0));
            Assert.That(options.Repo, Is.Null);
        }

        [Test]
        public void TryParse_WithARelativeRepo_MakesItAbsolute()
        {
            // Repo becomes a CliEnvironment.WorkingDirectory, so a relative value would be re-resolved
            // against whatever directory the consumer happens to sit in.
            var ok = ServeOptions.TryParse(new[] { "--port", "0", "--repo", "." }, out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.Repo, Is.EqualTo(Path.GetFullPath(".")));
            Assert.That(Path.IsPathRooted(options.Repo), Is.True);
        }

        [Test]
        public void TryParse_WithoutPort_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--pid", "1" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("--port"));
        }

        [Test]
        public void TryParse_WithNonNumericPort_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--port", "abc" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("abc"));
        }

        [Test]
        public void TryParse_WithOutOfRangePort_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--port", "70000" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("70000"));
        }

        [Test]
        public void TryParse_WithNegativePid_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--port", "1", "--pid", "-3" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("--pid"));
        }

        [Test]
        public void TryParse_WithUnknownOption_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--port", "1", "--nope" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("--nope"));
        }

        [Test]
        public void TryParse_WithPortMissingItsValue_Fails()
        {
            var ok = ServeOptions.TryParse(new[] { "--port" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("--port"));
        }
    }
}
