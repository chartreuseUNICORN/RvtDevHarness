using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The per-session bearer secret (Phase 1 item 2). Every directory is a fresh temp dir passed as the
    /// required <c>sessionDir</c> argument; nothing here touches %LOCALAPPDATA%\RvtDevHarness. The suite
    /// runs on Windows only (the ACL assertions read real NTFS security descriptors).
    /// </summary>
    [TestFixture]
    public class SessionSecretTests
    {
        // 64 distinct-ish lower-case hex characters so a swap at any index is visible.
        private const string Tok = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        private const int Pid = 4242;

        private string _dir = string.Empty;
        private List<string> _logs = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "rvt-ss-" + Guid.NewGuid().ToString("N"));
            _logs = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_dir))
                {
                    Directory.Delete(_dir, recursive: true);
                }
            }
            catch (Exception)
            {
                // temp dir; best effort
            }
        }

        private void Log(string message, Exception? ex) => _logs.Add(message + (ex == null ? string.Empty : " | " + ex.GetType().Name + ": " + ex.Message));

        // -------- generate / encode --------

        [Test]
        public void Generate_Is64LowerHex_AndTwoSecretsDiffer()
        {
            var a = SessionSecret.Generate();
            var b = SessionSecret.Generate();

            Assert.That(a.Reveal(), Does.Match("^[0-9a-f]{64}$"));
            Assert.That(b.Reveal(), Does.Match("^[0-9a-f]{64}$"));
            Assert.That(a.Reveal(), Is.Not.EqualTo(b.Reveal()));
            Assert.That(SessionSecret.HexLength, Is.EqualTo(64));
            Assert.That(SessionSecret.ByteLength, Is.EqualTo(32));
            Assert.That(SessionSecret.HeaderName, Is.EqualTo("X-RvtHarness-Token"));
        }

        [Test]
        public void ToString_IsNotOverridden_SoItNeverLeaksTheToken()
        {
            var s = SessionSecret.FromHex(Tok);

            Assert.That(s.ToString(), Is.EqualTo(typeof(SessionSecret).ToString()));
            Assert.That(s.ToString(), Does.Not.Contain(Tok.Substring(0, 8)));
        }

        [TestCase("")]
        [TestCase("abc")]
        [TestCase("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]   // 63
        [TestCase("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")] // 65
        [TestCase("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]   // upper-case
        [TestCase("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]   // non-hex
        [TestCase("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde ")]   // space
        public void FromHex_RejectsWrongLengthUpperCaseAndNonHex(string hex)
        {
            Assert.Throws<ArgumentException>(() => SessionSecret.FromHex(hex));
        }

        [Test]
        public void FromHex_RejectsNull()
        {
            Assert.Throws<ArgumentException>(() => SessionSecret.FromHex(null!));
        }

        [Test]
        public void FromHex_AcceptsExactly64LowerHex_AndRevealsIt()
        {
            Assert.That(SessionSecret.FromHex(Tok).Reveal(), Is.EqualTo(Tok));
        }

        // -------- constant-time compare --------

        public static IEnumerable<TestCaseData> CompareRows()
        {
            yield return new TestCaseData(Tok, Tok, true).SetName("equal");
            yield return new TestCaseData("1" + Tok.Substring(1), Tok, false).SetName("first-char-differs");
            yield return new TestCaseData(Tok.Substring(0, 63) + "e", Tok, false).SetName("last-char-differs");
            yield return new TestCaseData(Tok.Substring(0, 31) + "0" + Tok.Substring(32), Tok, false).SetName("middle-char-differs");
            yield return new TestCaseData(Tok.Substring(0, 63), Tok, false).SetName("shorter-by-one");
            yield return new TestCaseData(Tok + "0", Tok, false).SetName("longer-by-one");
            yield return new TestCaseData(Tok.Substring(0, 32), Tok, false).SetName("prefix-of-secret");
            yield return new TestCaseData(Tok + Tok, Tok, false).SetName("secret-twice");
            yield return new TestCaseData(string.Empty, Tok, false).SetName("empty-provided");
            yield return new TestCaseData(null, Tok, false).SetName("null-provided");
            yield return new TestCaseData(Tok, null, false).SetName("null-expected");
            yield return new TestCaseData(null, null, false).SetName("both-null");
            yield return new TestCaseData(string.Empty, string.Empty, false).SetName("both-empty-is-not-a-secret");
            yield return new TestCaseData(Tok, string.Empty, false).SetName("empty-expected");
            yield return new TestCaseData(" " + Tok, Tok, false).SetName("leading-space");
            yield return new TestCaseData(Tok + " ", Tok, false).SetName("trailing-space");
            yield return new TestCaseData(Tok.ToUpperInvariant(), Tok, false).SetName("upper-cased");
            yield return new TestCaseData(Tok + ", " + Tok, Tok, false).SetName("comma-joined-duplicate");
        }

        [TestCaseSource(nameof(CompareRows))]
        public void FixedTimeEquals_Rows(string? provided, string? expected, bool result)
        {
            Assert.That(SessionSecret.FixedTimeEquals(provided, expected), Is.EqualTo(result));
        }

        // Matches compares against the instance's own secret, so only the rows whose expected side is Tok apply.
        public static IEnumerable<TestCaseData> MatchesRows() =>
            CompareRows().Where(r => (string?)r.Arguments[1] == Tok);

        [TestCaseSource(nameof(MatchesRows))]
        public void Matches_DelegatesToFixedTimeEquals_AgainstTheSecret(string? provided, string? expected, bool result)
        {
            Assert.That(SessionSecret.FromHex(Tok).Matches(provided), Is.EqualTo(result));
        }

        // -------- publish --------

        [Test]
        public void Publish_WritesExactly64Bytes_NoNewline_EqualToReveal()
        {
            var secret = SessionSecret.Publish(_dir, Pid, Log);

            Assert.That(secret, Is.Not.Null);
            var path = SessionSecret.PathFor(_dir, Pid);
            var bytes = File.ReadAllBytes(path);
            Assert.That(bytes.Length, Is.EqualTo(64));
            Assert.That(bytes, Is.EqualTo(Encoding.ASCII.GetBytes(secret!.Reveal())));
            Assert.That(bytes, Does.Not.Contain((byte)'\n'));
            Assert.That(bytes, Does.Not.Contain((byte)'\r'));
            Assert.That(bytes.Take(3).ToArray(), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "no BOM");
            Assert.That(secret.Reveal(), Does.Match("^[0-9a-f]{64}$"));
        }

        [Test]
        public void Publish_FileName_IsPidDotToken_AndNoJsonFileCreated()
        {
            SessionSecret.Publish(_dir, Pid, Log);

            Assert.That(Path.GetFileName(SessionSecret.PathFor(_dir, Pid)), Is.EqualTo("4242.token"));
            Assert.That(File.Exists(Path.Combine(_dir, "4242.token")), Is.True);
            Assert.That(Directory.GetFiles(_dir, "*.json"), Is.Empty, "the session-stamp scanners glob *.json and must never see the token file");
            Assert.That(Directory.GetFiles(_dir), Has.Length.EqualTo(1));
        }

        [Test]
        public void Publish_FileAcl_OneAceForCurrentUser_Protected()
        {
            SessionSecret.Publish(_dir, Pid, Log);

            FileSecurity fs = new FileInfo(SessionSecret.PathFor(_dir, Pid)).GetAccessControl();
            var sid = WindowsIdentity.GetCurrent().User;

            Assert.That(fs.AreAccessRulesProtected, Is.True, "inheritance must be cut so no inherited ACE exists");
            var rules = fs.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            Assert.That(rules, Has.Count.EqualTo(1));
            Assert.That(rules[0].IdentityReference, Is.EqualTo(sid));
            Assert.That(rules[0].AccessControlType, Is.EqualTo(AccessControlType.Allow));
            Assert.That(rules[0].IsInherited, Is.False);
            Assert.That(rules[0].FileSystemRights & FileSystemRights.FullControl, Is.EqualTo(FileSystemRights.FullControl));
        }

        [Test]
        public void Publish_CreatesAMissingDirectory()
        {
            var nested = Path.Combine(_dir, "a", "b");

            var secret = SessionSecret.Publish(nested, Pid, Log);

            Assert.That(secret, Is.Not.Null);
            Assert.That(File.Exists(SessionSecret.PathFor(nested, Pid)), Is.True);
        }

        [Test]
        public void Publish_ReplacesStaleFile()
        {
            Directory.CreateDirectory(_dir);
            var path = SessionSecret.PathFor(_dir, Pid);
            File.WriteAllText(path, "stale");

            var secret = SessionSecret.Publish(_dir, Pid, Log);

            Assert.That(secret, Is.Not.Null);
            Assert.That(File.ReadAllText(path), Is.EqualTo(secret!.Reveal()));
            Assert.That(File.ReadAllText(path), Does.Match("^[0-9a-f]{64}$"));
            var fs = new FileInfo(path).GetAccessControl();
            Assert.That(fs.AreAccessRulesProtected, Is.True);
            Assert.That(fs.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count, Is.EqualTo(1));
        }

        [Test]
        public void Publish_Twice_GivesTwoDifferentTokens_AndTheLastWins()
        {
            var first = SessionSecret.Publish(_dir, Pid, Log);
            var second = SessionSecret.Publish(_dir, Pid, Log);

            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That(second!.Reveal(), Is.Not.EqualTo(first!.Reveal()));
            Assert.That(File.ReadAllText(SessionSecret.PathFor(_dir, Pid)), Is.EqualTo(second.Reveal()));
        }

        [Test]
        public void Publish_StaleFileHeldOpen_ReturnsNull_AndLeavesIt()
        {
            Directory.CreateDirectory(_dir);
            var path = SessionSecret.PathFor(_dir, Pid);
            File.WriteAllText(path, "stale");

            SessionSecret? secret;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                secret = SessionSecret.Publish(_dir, Pid, Log);
            }

            Assert.That(secret, Is.Null, "a stale file that cannot be deleted is never reused: fail closed");
            Assert.That(_logs, Is.Not.Empty);
            Assert.That(_logs.Any(l => l.StartsWith("SESSION SECRET:")), Is.True);
            Assert.That(File.ReadAllText(path), Is.EqualTo("stale"), "the stale file is left exactly as it was");
        }

        [Test]
        public void Publish_UnusableDirectory_ReturnsNullNotThrow()
        {
            Directory.CreateDirectory(_dir);
            var aFile = Path.Combine(_dir, "iam-a-file");
            File.WriteAllText(aFile, "x");

            SessionSecret? secret = null;
            Assert.DoesNotThrow(() => secret = SessionSecret.Publish(aFile, Pid, Log));

            Assert.That(secret, Is.Null);
            Assert.That(_logs, Has.Count.EqualTo(1));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Publish_NullOrEmptyDir_ThrowsArgumentException(string? dir)
        {
            Assert.Throws<ArgumentException>(() => SessionSecret.Publish(dir!, Pid, Log));
            Assert.That(_logs, Is.Empty);
        }

        [Test]
        public void Publish_ToleratesAThrowingLogger()
        {
            SessionSecret? secret = null;
            Assert.DoesNotThrow(() => secret = SessionSecret.Publish(_dir, Pid, (m, e) => throw new InvalidOperationException("log sink broke")));

            Assert.That(secret, Is.Not.Null);
        }

        [Test]
        public void Publish_NeverLogsTheTokenOrAPrefix()
        {
            // Success run.
            var secret = SessionSecret.Publish(_dir, Pid, Log);
            Assert.That(secret, Is.Not.Null);
            var token = secret!.Reveal();

            // Failure runs: held-open stale file, and an unusable directory.
            var heldDir = Path.Combine(_dir, "held");
            Directory.CreateDirectory(heldDir);
            var heldPath = SessionSecret.PathFor(heldDir, Pid);
            File.WriteAllText(heldPath, "stale");
            using (new FileStream(heldPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                SessionSecret.Publish(heldDir, Pid, Log);
            }

            var aFile = Path.Combine(_dir, "iam-a-file");
            File.WriteAllText(aFile, "x");
            SessionSecret.Publish(aFile, Pid, Log);
            SessionSecret.Delete(_dir, Pid, Log);

            Assert.That(_logs, Has.Count.GreaterThanOrEqualTo(3));
            foreach (var line in _logs)
            {
                Assert.That(line, Does.Not.Contain(token), line);
                Assert.That(line, Does.Not.Contain(token.Substring(0, 8)), line);
                Assert.That(Regex.IsMatch(line, "[0-9a-f]{64}"), Is.False, "no 64-hex string of any kind in a log line: " + line);
            }

            Assert.That(_logs.Any(l => l.Contains("token file written to")), Is.True, "the success line names the path");
        }

        // -------- delete --------

        [Test]
        public void Delete_RemovesFile()
        {
            SessionSecret.Publish(_dir, Pid, Log);
            Assert.That(File.Exists(SessionSecret.PathFor(_dir, Pid)), Is.True);

            SessionSecret.Delete(_dir, Pid, Log);

            Assert.That(File.Exists(SessionSecret.PathFor(_dir, Pid)), Is.False);
        }

        [Test]
        public void Delete_MissingFile_DoesNotThrow()
        {
            Assert.DoesNotThrow(() => SessionSecret.Delete(_dir, Pid, Log));
            Directory.CreateDirectory(_dir);
            Assert.DoesNotThrow(() => SessionSecret.Delete(_dir, Pid, Log));
        }

        [Test]
        public void Delete_HeldOpenFile_LogsAndDoesNotThrow()
        {
            SessionSecret.Publish(_dir, Pid, Log);
            _logs.Clear();
            var path = SessionSecret.PathFor(_dir, Pid);

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.DoesNotThrow(() => SessionSecret.Delete(_dir, Pid, Log));
            }

            Assert.That(_logs, Has.Count.EqualTo(1));
            Assert.That(File.Exists(path), Is.True);
        }

        // -------- WithoutToken --------

        [Test]
        public void WithoutToken_RemovesTokenMember_KeepsTheRest()
        {
            var json = "{\"v\":2,\"op\":\"run\",\"token\":\"" + Tok + "\",\"id\":\"a\"}";

            var result = SessionSecret.WithoutToken(json);

            Assert.That(result, Is.Not.Null);
            Assert.That(result, Does.Not.Contain(Tok));
            Assert.That(result, Does.Not.Contain("token"));
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(result!)!;
            Assert.That(parsed["op"], Is.EqualTo("run"));
            Assert.That(parsed["id"], Is.EqualTo("a"));
            Assert.That(parsed["v"], Is.EqualTo(2L));
            Assert.That(parsed.ContainsKey("token"), Is.False);
        }

        [Test]
        public void WithoutToken_NoTokenKey_ReturnsTheInputUnchanged()
        {
            var json = "{ \"v\" : 2,  \"op\":\"run\", \"id\":\"a\" }";

            Assert.That(SessionSecret.WithoutToken(json), Is.SameAs(json));
        }

        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("\"a string\"")]
        [TestCase("42")]
        [TestCase("null")]
        [TestCase("")]
        [TestCase("{\"a\":")]
        public void WithoutToken_UnparseableOrNotAnObject_ReturnsNull(string json)
        {
            Assert.That(SessionSecret.WithoutToken(json), Is.Null);
        }

        [Test]
        public void WithoutToken_Null_ReturnsNull()
        {
            Assert.That(SessionSecret.WithoutToken(null), Is.Null);
        }

        [Test]
        public void WithoutToken_NestedTokenMembersAreNotTouched()
        {
            var json = "{\"op\":\"run\",\"args\":{\"token\":\"keep\"}}";

            Assert.That(SessionSecret.WithoutToken(json), Is.SameAs(json));
        }
    }
}
