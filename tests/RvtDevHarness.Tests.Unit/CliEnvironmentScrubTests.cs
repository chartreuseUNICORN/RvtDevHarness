using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.3c-i: the CLI's external-process runner strips the session token variable from every child
    /// it spawns (<c>dotnet build</c>/<c>dotnet test</c>, MSBuild tasks, test code), so a token held by
    /// the CLI or the MCP <c>serve</c> process is never inherited further. Pure dictionary tests: no
    /// process is spawned and the real process environment is never read or written, except the
    /// <c>CreateStartInfo</c> scrub test, which sets a FAKE value and restores the original in <c>finally</c>.
    /// </summary>
    [TestFixture]
    public class CliEnvironmentScrubTests
    {
        private const string FakeToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        [Test]
        public void Removes_TheVariable()
        {
            var env = new Dictionary<string, string?>
            {
                ["RVTHARNESS_TOKEN"] = FakeToken,
                ["PATH"] = @"C:\bin",
            };

            ProcessRunner.ScrubChildEnvironment(env);

            Assert.That(env.ContainsKey("RVTHARNESS_TOKEN"), Is.False);
            Assert.That(env.Values, Has.None.EqualTo(FakeToken));
            Assert.That(SessionToken.EnvVarName, Is.EqualTo("RVTHARNESS_TOKEN"));
        }

        [Test]
        public void Removes_AnyCasing()
        {
            // An ordinal (case-sensitive) dictionary can hold several casings at once; all must go.
            var env = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["rvtharness_token"] = FakeToken,
                ["RvtHarness_Token"] = FakeToken,
                ["RVTHARNESS_TOKEN"] = FakeToken,
                ["TEMP"] = @"C:\t",
            };

            ProcessRunner.ScrubChildEnvironment(env);

            Assert.That(env.Keys, Is.EquivalentTo(new[] { "TEMP" }));
        }

        [Test]
        public void Leaves_OtherVariablesAlone()
        {
            var env = new Dictionary<string, string?>
            {
                ["PATH"] = @"C:\bin",
                ["RVTHARNESS_TOKEN_X"] = "x",
                ["XRVTHARNESS_TOKEN"] = "y",
                ["EMPTY"] = null,
                ["RVTHARNESS_TOKEN"] = FakeToken,
            };

            ProcessRunner.ScrubChildEnvironment(env);

            Assert.That(env.Keys, Is.EquivalentTo(new[] { "PATH", "RVTHARNESS_TOKEN_X", "XRVTHARNESS_TOKEN", "EMPTY" }));
            Assert.That(env["PATH"], Is.EqualTo(@"C:\bin"));
            Assert.That(env["RVTHARNESS_TOKEN_X"], Is.EqualTo("x"));
            Assert.That(env["XRVTHARNESS_TOKEN"], Is.EqualTo("y"));
            Assert.That(env["EMPTY"], Is.Null);
        }

        [Test]
        public void NoVariable_IsANoOp()
        {
            var env = new Dictionary<string, string?> { ["PATH"] = @"C:\bin" };

            Assert.That(() => ProcessRunner.ScrubChildEnvironment(env), Throws.Nothing);
            Assert.That(env.Keys, Is.EquivalentTo(new[] { "PATH" }));

            var empty = new Dictionary<string, string?>();
            Assert.That(() => ProcessRunner.ScrubChildEnvironment(empty), Throws.Nothing);
            Assert.That(empty, Is.Empty);
        }

        [Test]
        public void NullDictionary_Throws()
        {
            Assert.That(() => ProcessRunner.ScrubChildEnvironment(null!), Throws.ArgumentNullException);
        }

        // ---- WP-1.9c: the start info Run launches carries the scrub (spawn-free) ----------------------

        [Test]
        public void CreateStartInfo_ScrubsTheTokenFromTheChildEnvironment()
        {
            var original = Environment.GetEnvironmentVariable(SessionToken.EnvVarName);
            try
            {
                Environment.SetEnvironmentVariable(SessionToken.EnvVarName, FakeToken);

                // Sanity: the planted variable reaches an unscrubbed start info's environment block.
                var unscrubbed = new ProcessStartInfo().Environment;
                Assert.That(unscrubbed.Keys.Any(k => string.Equals(k, SessionToken.EnvVarName, StringComparison.OrdinalIgnoreCase)), Is.True);
                var n = unscrubbed.Count;

                var psi = ProcessRunner.CreateStartInfo("dotnet", "build", null);

                Assert.That(psi.Environment.Keys.Any(k => string.Equals(k, SessionToken.EnvVarName, StringComparison.OrdinalIgnoreCase)), Is.False);
                Assert.That(psi.Environment.Values, Has.None.EqualTo(FakeToken));
                Assert.That(psi.Environment.Count, Is.EqualTo(n - 1), "every other variable survives");
            }
            finally
            {
                Environment.SetEnvironmentVariable(SessionToken.EnvVarName, original);
            }
        }

        [Test]
        public void CreateStartInfo_SetsTheDocumentedSpawnShape()
        {
            var psi = ProcessRunner.CreateStartInfo("dotnet", "build x.csproj", @"C:\x");

            Assert.That(psi.FileName, Is.EqualTo("dotnet"));
            Assert.That(psi.Arguments, Is.EqualTo("build x.csproj"));
            Assert.That(psi.WorkingDirectory, Is.EqualTo(@"C:\x"));
            Assert.That(psi.UseShellExecute, Is.False, "a shell-executed start would ignore the scrubbed environment block");
            Assert.That(psi.CreateNoWindow, Is.True);
            Assert.That(psi.RedirectStandardOutput, Is.True);
            Assert.That(psi.RedirectStandardError, Is.True);

            var defaulted = ProcessRunner.CreateStartInfo("dotnet", "build", null);
            Assert.That(defaulted.WorkingDirectory, Is.EqualTo(Environment.CurrentDirectory));
        }
    }
}
