using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// WP-1.3a: the CLI's token lookup (file first, env fallback, strict file read, pid resolution). Every test
    /// runs against a temp session directory and the <see cref="SessionToken.EnvOverride"/> hook - never the
    /// real %LOCALAPPDATA%\RvtDevHarness and never the developer's real RVTHARNESS_TOKEN.
    /// </summary>
    [TestFixture]
    public class SessionTokenTests
    {
        private static readonly string Hex = new string('a', 64);
        private static readonly string OtherHex = new string('b', 64);

        private string _dir = string.Empty;
        private string? _originalBaseDir;
        private Func<string, string?>? _originalEnv;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "rvt-st-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _originalBaseDir = SessionStamp.BaseDirOverride;
            _originalEnv = SessionToken.EnvOverride;
            SessionStamp.BaseDirOverride = _dir;
            SessionToken.EnvOverride = _ => null;
        }

        [TearDown]
        public void TearDown()
        {
            SessionStamp.BaseDirOverride = _originalBaseDir;
            SessionToken.EnvOverride = _originalEnv;
            try { Directory.Delete(_dir, recursive: true); } catch (Exception) { /* best effort */ }
        }

        private static Func<string, string?> NoEnv => _ => null;

        private static Func<string, string?> Env(string value) =>
            n => n == SessionToken.EnvVarName ? value : null;

        private string TokenPath(int pid) => Path.Combine(_dir, SessionToken.FileNameFor(pid));

        private void WriteToken(int pid, string content)
        {
            File.WriteAllBytes(TokenPath(pid), new UTF8Encoding(false).GetBytes(content));
        }

        // 1. IsWellFormed ---------------------------------------------------------------------------------

        [Test]
        public void IsWellFormed_64LowerHex_True()
        {
            Assert.That(SessionToken.IsWellFormed(Hex), Is.True);
            Assert.That(SessionToken.IsWellFormed("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"), Is.True);
        }

        [Test]
        public void IsWellFormed_BadShapes_False()
        {
            Assert.That(SessionToken.IsWellFormed(new string('a', 63)), Is.False, "63 chars");
            Assert.That(SessionToken.IsWellFormed(new string('a', 65)), Is.False, "65 chars");
            Assert.That(SessionToken.IsWellFormed(new string('A', 64)), Is.False, "upper-case");
            Assert.That(SessionToken.IsWellFormed(new string('g', 64)), Is.False, "non-hex letter");
            Assert.That(SessionToken.IsWellFormed(string.Empty), Is.False, "empty");
            Assert.That(SessionToken.IsWellFormed(null), Is.False, "null");
            Assert.That(SessionToken.IsWellFormed(Hex + "\n"), Is.False, "trailing newline");
            Assert.That(SessionToken.IsWellFormed(" " + Hex.Substring(1)), Is.False, "leading space, 64 chars");
            Assert.That(SessionToken.IsWellFormed(" " + Hex), Is.False, "leading space, 65 chars");
            Assert.That(SessionToken.IsWellFormed("﻿" + Hex.Substring(1)), Is.False, "BOM char, 64 chars");
        }

        // 2-4. Resolve: file ------------------------------------------------------------------------------

        [Test]
        public void Resolve_FileOk_ReturnsTokenFromFile()
        {
            WriteToken(4242, Hex);

            var l = SessionToken.Resolve(4242, _dir, NoEnv);

            Assert.That(l.Source, Is.EqualTo("file"));
            Assert.That(l.Token, Is.EqualTo(Hex));
            Assert.That(l.Problem, Is.Null);
        }

        [Test]
        public void Resolve_FileMissing_NoEnv_SendsNoToken()
        {
            var l = SessionToken.Resolve(4242, _dir, NoEnv);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Source, Is.EqualTo("none"));
            Assert.That(l.Problem, Does.Contain("not found"));
            Assert.That(l.Problem, Does.Contain(TokenPath(4242)));
            Assert.That(l.Describe(), Does.Contain("no token was sent"));
        }

        private static byte[] Bytes(string s) => new UTF8Encoding(false).GetBytes(s);

        [Test]
        public void Resolve_MalformedFile_TrailingNewline()
        {
            AssertMalformed(Bytes(Hex + "\n"));
        }

        [Test]
        public void Resolve_MalformedFile_Bom()
        {
            // EF BB BF + 61 hex chars = 64 bytes: passes the length check, fails the hex check.
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF };
            var all = new byte[64];
            Array.Copy(bytes, all, 3);
            for (var i = 3; i < 64; i++) all[i] = (byte)'a';
            AssertMalformed(all);
        }

        [Test]
        public void Resolve_MalformedFile_Short63()
        {
            AssertMalformed(Bytes(new string('a', 63)));
        }

        [Test]
        public void Resolve_MalformedFile_Long65()
        {
            AssertMalformed(Bytes(new string('a', 65)));
        }

        [Test]
        public void Resolve_MalformedFile_UpperCase()
        {
            AssertMalformed(Bytes(new string('A', 64)));
        }

        [Test]
        public void Resolve_MalformedFile_NonHexOfLength64()
        {
            AssertMalformed(Bytes(new string('Z', 64)));
        }

        [Test]
        public void Resolve_MalformedFile_Empty()
        {
            AssertMalformed(new byte[0]);
        }

        [Test]
        public void Resolve_MalformedFile_HugeFile_RejectedByLengthWithoutReading()
        {
            AssertMalformed(new byte[4 * 1024 * 1024]);
        }

        private void AssertMalformed(byte[] content)
        {
            File.WriteAllBytes(TokenPath(4242), content);

            var l = SessionToken.Resolve(4242, _dir, NoEnv);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Source, Is.EqualTo("none"));
            Assert.That(l.Problem, Does.Contain("malformed"));
            // The content must never be echoed.
            Assert.That(l.Problem, Does.Not.Contain("ZZZZ"));
            Assert.That(l.Describe(), Does.Not.Contain("ZZZZ"));
        }

        // 5. Resolve: precedence ---------------------------------------------------------------------------

        [Test]
        public void Resolve_MalformedFile_EnvValid_UsesEnv()
        {
            WriteToken(4242, new string('Z', 64));

            var l = SessionToken.Resolve(4242, _dir, Env(OtherHex));

            Assert.That(l.Source, Is.EqualTo("env"));
            Assert.That(l.Token, Is.EqualTo(OtherHex));
        }

        [Test]
        public void Resolve_ValidFile_EnvDifferent_FileWins()
        {
            WriteToken(4242, Hex);

            var l = SessionToken.Resolve(4242, _dir, Env(OtherHex));

            Assert.That(l.Source, Is.EqualTo("file"));
            Assert.That(l.Token, Is.EqualTo(Hex));
        }

        [Test]
        public void Resolve_EnvMalformed_IsIgnored()
        {
            var l = SessionToken.Resolve(null, _dir, Env("not-a-token-xyz"));

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Source, Is.EqualTo("none"));
            Assert.That(l.Problem, Does.Contain("ignored"));
            Assert.That(l.Problem, Does.Not.Contain("not-a-token-xyz"));
        }

        [Test]
        public void Resolve_NullPid_EnvOnly()
        {
            WriteToken(4242, Hex);

            var l = SessionToken.Resolve(null, _dir, Env(OtherHex));

            Assert.That(l.Source, Is.EqualTo("env"));
            Assert.That(l.Token, Is.EqualTo(OtherHex));
            Assert.That(l.Describe(), Does.Contain("env RVTHARNESS_TOKEN"));
        }

        [Test]
        public void Resolve_NullPid_NoEnv_NamesTheReason()
        {
            var l = SessionToken.Resolve(null, _dir, NoEnv);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Problem, Is.EqualTo("no session pid is known and RVTHARNESS_TOKEN is not set"));
        }

        [Test]
        public void Resolve_NonPositivePid_SkipsTheFile()
        {
            WriteToken(0, Hex);

            var l = SessionToken.Resolve(0, _dir, NoEnv);

            Assert.That(l.Token, Is.Null);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Resolve_NullOrEmptyDir_Throws(string? dir)
        {
            Assert.Throws<ArgumentException>(() => SessionToken.Resolve(4242, dir!, NoEnv));
        }

        // 6. ForPipe ---------------------------------------------------------------------------------------

        [Test]
        public void ForPipe_RvtharnessPid_ReadsThePidFile()
        {
            WriteToken(4242, Hex);

            var l = SessionToken.ForPipe("rvtharness.4242");

            Assert.That(l.Source, Is.EqualTo("file"));
            Assert.That(l.Token, Is.EqualTo(Hex));
        }

        [TestCase("rvtharness.4242x")]
        [TestCase("rvtharness.-4242")]
        [TestCase("rvtharness.4242\n")]
        [TestCase("..\\rvtharness.4242")]
        [TestCase("rvtharness.12345678901")]
        [TestCase("rvtharness.0")]
        [TestCase("")]
        public void ForPipe_NamesThatAreNotRvtharnessPid_NeverTouchTheFile(string pipeName)
        {
            WriteToken(4242, Hex);
            WriteToken(0, Hex);

            var l = SessionToken.ForPipe(pipeName);

            Assert.That(l.Source, Is.EqualTo("none"), pipeName);
            Assert.That(l.Token, Is.Null);
        }

        [Test]
        public void ForPipe_TestPipeName_NeverTouchesTheFile()
        {
            WriteToken(4242, Hex);

            var l = SessionToken.ForPipe("rvtharness-test-" + Guid.NewGuid().ToString("N"));

            Assert.That(l.Source, Is.EqualTo("none"));
            Assert.That(l.Token, Is.Null);
        }

        [Test]
        public void ForPipe_CustomName_FallsBackToEnv()
        {
            SessionToken.EnvOverride = Env(OtherHex);

            var l = SessionToken.ForPipe("my-custom-pipe");

            Assert.That(l.Source, Is.EqualTo("env"));
            Assert.That(l.Token, Is.EqualTo(OtherHex));
        }

        // 7. ForPort ---------------------------------------------------------------------------------------

        [Test]
        public void ForPort_OneStamp_ReadsThatPidsFile()
        {
            new SessionStamp { Pid = 4242, HttpPort = 51111 }.Save();
            WriteToken(4242, Hex);

            var l = SessionToken.ForPort(51111);

            Assert.That(l.Source, Is.EqualTo("file"));
            Assert.That(l.Token, Is.EqualTo(Hex));
        }

        [Test]
        public void ForPort_TwoStampsSamePort_NeverGuesses()
        {
            new SessionStamp { Pid = 4242, HttpPort = 51111 }.Save();
            new SessionStamp { Pid = 4243, HttpPort = 51111 }.Save();
            WriteToken(4242, Hex);
            WriteToken(4243, OtherHex);

            var l = SessionToken.ForPort(51111);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Problem, Does.Contain("no unique session stamp"));
        }

        [Test]
        public void ForPort_ZeroStamps_EnvValid_UsesEnv()
        {
            SessionToken.EnvOverride = Env(OtherHex);

            var l = SessionToken.ForPort(51111);

            Assert.That(l.Source, Is.EqualTo("env"));
            Assert.That(l.Token, Is.EqualTo(OtherHex));
        }

        [Test]
        public void ForPort_ZeroStamps_NoEnv_NoToken()
        {
            var l = SessionToken.ForPort(51111);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Problem, Does.Contain("no unique session stamp advertises port 51111"));
        }

        [Test]
        public void ForPort_PortZero_IsNoSecret()
        {
            // httpPort 0 means "HTTP disabled": a stamp advertising 0 must never be matched to a token.
            new SessionStamp { Pid = 4242, HttpPort = 0 }.Save();
            WriteToken(4242, Hex);

            var l = SessionToken.ForPort(0);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Source, Is.EqualTo("none"));
        }

        [Test]
        public void ForPort_StampWithoutTokenFile_ReportsNotFound()
        {
            new SessionStamp { Pid = 4242, HttpPort = 51111 }.Save();

            var l = SessionToken.ForPort(51111);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Problem, Does.Contain("not found"));
        }

        // 8. Pins against the shim constants -----------------------------------------------------------------

        [Test]
        public void HeaderName_EqualsShimConstant()
        {
            Assert.That(SessionToken.HeaderName, Is.EqualTo(SessionSecret.HeaderName));
            Assert.That(SessionToken.HeaderName, Is.EqualTo("X-RvtHarness-Token"));
        }

        [Test]
        public void FileNameFor_EqualsShimPathForFileName()
        {
            Assert.That(SessionToken.FileNameFor(4242), Is.EqualTo(Path.GetFileName(SessionSecret.PathFor("d", 4242))));
            Assert.That(SessionToken.FileNameFor(4242), Is.EqualTo("4242.token"));
        }

        [Test]
        public void HexLength_EqualsShimConstant()
        {
            Assert.That(SessionToken.HexLength, Is.EqualTo(SessionSecret.HexLength));
        }

        [Test]
        public void EnvVarName_IsRvtharnessToken()
        {
            Assert.That(SessionToken.EnvVarName, Is.EqualTo("RVTHARNESS_TOKEN"));
        }

        // 9. Messages ----------------------------------------------------------------------------------------

        [Test]
        public void UnauthorizedMessage_ContainsLockstepAdvice_AndNoToken()
        {
            var l = new TokenLookup { Token = Hex, Source = "file" };

            var message = SessionToken.UnauthorizedMessage(l);

            Assert.That(message, Does.Contain("lockstep"));
            Assert.That(message, Does.Contain("install-shim"));
            Assert.That(message, Does.Contain("--pid"));
            Assert.That(message, Does.Contain("sessions\\<pid>.token"));
            Assert.That(message, Does.Not.Contain(Hex));
        }

        [Test]
        public void Describe_NeverContainsTheToken_ForAnySource()
        {
            foreach (var source in new[] { "file", "env", "caller", "none" })
            {
                var l = new TokenLookup { Token = Hex, Source = source, Problem = "some problem" };
                Assert.That(l.Describe(), Does.Not.Contain(Hex), source);
            }
        }

        [Test]
        public void VersionHint_NamesThisCliProtocolVersion()
        {
            Assert.That(SessionToken.VersionHint, Does.Contain("protocol v" + ProtocolConstants.Version));
            Assert.That(SessionToken.VersionHint, Does.Contain("lockstep"));
        }

        // 10. Links ------------------------------------------------------------------------------------------

        [Test]
        public void Resolve_LinkedTokenFile_IsRefused()
        {
            var target = Path.Combine(_dir, "real-token.txt");
            File.WriteAllBytes(target, new UTF8Encoding(false).GetBytes(Hex));
            try
            {
                File.CreateSymbolicLink(TokenPath(4242), target);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is PlatformNotSupportedException)
            {
                Assert.Ignore("Cannot create a symbolic link without privilege on this machine (" + ex.GetType().Name + ").");
            }

            var l = SessionToken.Resolve(4242, _dir, NoEnv);

            Assert.That(l.Token, Is.Null);
            Assert.That(l.Problem, Does.Contain("link"));
            Assert.That(l.Problem, Does.Contain("refused"));
        }
    }
}
