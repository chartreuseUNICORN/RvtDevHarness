using System.IO;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The <c>stdio</c> command line is written by a human into an MCP client's configuration file, so a
    /// malformed value must be rejected loudly rather than silently ignored - a mistyped <c>--pid</c> that
    /// parsed as "no preference" would quietly bridge to the wrong Revit session.
    /// </summary>
    [TestFixture]
    public class BridgeOptionsTests
    {
        [Test]
        public void TryParse_WithNoArguments_DefaultsToDiscoveryAndTheCurrentDirectory()
        {
            var ok = BridgeOptions.TryParse(new string[0], out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.RevitPid, Is.Null);
            Assert.That(options.Repo, Is.Null);
        }

        [Test]
        public void TryParse_WithPidAndRepo_ParsesBoth()
        {
            var ok = BridgeOptions.TryParse(new[] { "--pid", "9876", "--repo", @"C:\repo" }, out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.RevitPid, Is.EqualTo(9876));
            Assert.That(options.Repo, Is.EqualTo(@"C:\repo"));
        }

        [Test]
        public void TryParse_WithARelativeRepo_MakesItAbsolute()
        {
            // The checked-in project .mcp.json spells the repo as "${CLAUDE_PROJECT_DIR:-.}", so a client
            // that does not define that variable launches the bridge with "--repo .". That value is
            // forwarded as a working directory, so it must be absolute before it leaves the parser.
            var ok = BridgeOptions.TryParse(new[] { "--repo", "." }, out var options, out var error);

            Assert.That(ok, Is.True, error);
            Assert.That(options.Repo, Is.EqualTo(Path.GetFullPath(".")));
            Assert.That(Path.IsPathRooted(options.Repo), Is.True);
        }

        [TestCase("0")]
        [TestCase("-1")]
        [TestCase("abc")]
        [TestCase("")]
        public void TryParse_WithABadPid_IsRejected(string pid)
        {
            var ok = BridgeOptions.TryParse(new[] { "--pid", pid }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void TryParse_WithAnUnknownOption_IsRejected()
        {
            var ok = BridgeOptions.TryParse(new[] { "--port", "7500" }, out _, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
        }
    }
}
