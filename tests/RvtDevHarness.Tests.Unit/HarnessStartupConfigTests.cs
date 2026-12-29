using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The startup.json loader. It can start a session MORE permissive than the default (gate open, guard
    /// lifted, MCP started), so the interesting cases are the ones where the file must NOT be believed: every
    /// one of them has to yield ALL defaults (gate closed, guard on, MCP off), never a partial apply, and say so
    /// in exactly one log line that names the file.
    /// </summary>
    [TestFixture]
    public class HarnessStartupConfigTests
    {
        private string _root = string.Empty;
        private List<string> _messages = new List<string>();

        private Action<string, Exception?> Log => (message, _) => _messages.Add(message);

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "RvtDevHarness"));
            _messages = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            StartupJunction.RemoveAll();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private string ConfigPath => Path.Combine(_root, "RvtDevHarness", "startup.json");

        private void WriteConfig(string json) => File.WriteAllText(ConfigPath, json, new UTF8Encoding(false));

        private static void AssertAllDefaults(HarnessStartupConfig config)
        {
            Assert.That(config.TransactionGateOpen, Is.False, "gate closed");
            Assert.That(config.SaveSyncGuardActive, Is.True, "guard on");
            Assert.That(config.McpAutoStart, Is.False, "MCP off");
            Assert.That(config.IsDefault, Is.True);
            Assert.That(config.AppliedFromFile, Is.False);
            Assert.That(config.Source, Is.EqualTo("defaults"));
            Assert.That(config.DescribeNonDefault(), Is.Empty);
        }

        private void AssertOneWholeFileIgnoredLine(string because)
        {
            Assert.That(_messages, Has.Count.EqualTo(1), "exactly one ERROR line");
            Assert.That(_messages[0], Does.Contain("'" + ConfigPath + "'"), "the line names the file");
            Assert.That(_messages[0], Does.Contain(because));
            Assert.That(_messages[0], Does.Contain("the WHOLE file is ignored; using defaults (gate closed, save/sync guard on, MCP off)."));
            Assert.That(_messages[0], Does.Not.StartWith("WARN:"));
        }

        // ---- missing file ----

        [Test]
        public void Load_MissingFile_IsAllDefaults_AndSilent()
        {
            var config = HarnessStartupConfig.Load(_root, Log);

            AssertAllDefaults(config);
            Assert.That(config.ConfigPath, Is.EqualTo(ConfigPath), "the path is reported even when the file is missing");
            Assert.That(_messages, Is.Empty, "a missing startup.json is the normal case and is not a problem to log");
        }

        [Test]
        public void Load_MissingRvtDevHarnessFolder_IsAllDefaults_AndSilent()
        {
            Directory.Delete(Path.Combine(_root, "RvtDevHarness"));

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            Assert.That(_messages, Is.Empty);
        }

        // ---- each key, true and false ----

        [TestCase("transactionGateOpen", true, true, true, false)]
        [TestCase("transactionGateOpen", false, false, true, false)]
        [TestCase("saveSyncGuardActive", true, false, true, false)]
        [TestCase("saveSyncGuardActive", false, false, false, false)]
        [TestCase("mcpAutoStart", true, false, true, true)]
        [TestCase("mcpAutoStart", false, false, true, false)]
        public void Load_EachKey_TakesTheLiteral(string key, bool value, bool gate, bool guard, bool mcp)
        {
            WriteConfig("{ \"" + key + "\": " + (value ? "true" : "false") + " }");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.EqualTo(gate));
            Assert.That(config.SaveSyncGuardActive, Is.EqualTo(guard));
            Assert.That(config.McpAutoStart, Is.EqualTo(mcp));
            Assert.That(config.AppliedFromFile, Is.True);
            Assert.That(config.Source, Is.EqualTo(ConfigPath));
            Assert.That(_messages, Is.Empty);
        }

        [Test]
        public void Load_AllThreeNonDefault_AppliesAllThree()
        {
            WriteConfig("{\"transactionGateOpen\": true, \"saveSyncGuardActive\": false, \"mcpAutoStart\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.True);
            Assert.That(config.SaveSyncGuardActive, Is.False);
            Assert.That(config.McpAutoStart, Is.True);
            Assert.That(config.IsDefault, Is.False);
            Assert.That(_messages, Is.Empty);
        }

        [Test]
        public void Load_EmptyObject_IsAppliedButDefault()
        {
            WriteConfig("{}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.AppliedFromFile, Is.True);
            Assert.That(config.IsDefault, Is.True);
            Assert.That(config.Source, Is.EqualTo(ConfigPath));
            Assert.That(config.DescribeNonDefault(), Is.Empty);
            Assert.That(_messages, Is.Empty);
        }

        // ---- a bad type on ANY known key ignores the WHOLE file ----

        [TestCase("transactionGateOpen", "\"yes\"")]
        [TestCase("transactionGateOpen", "\"true\"")]
        [TestCase("transactionGateOpen", "1")]
        [TestCase("transactionGateOpen", "null")]
        [TestCase("saveSyncGuardActive", "\"false\"")]
        [TestCase("saveSyncGuardActive", "0")]
        [TestCase("saveSyncGuardActive", "[]")]
        [TestCase("mcpAutoStart", "\"true\"")]
        [TestCase("mcpAutoStart", "{}")]
        [TestCase("mcpAutoStart", "1.0")]
        public void Load_BadTypeOnAKnownKey_IgnoresTheWholeFile(string badKey, string badValue)
        {
            // Every OTHER key is set to its permissive value, so a partial apply would show.
            var parts = new List<string>();
            foreach (var pair in new[] { ("transactionGateOpen", "true"), ("saveSyncGuardActive", "false"), ("mcpAutoStart", "true") })
            {
                parts.Add("\"" + pair.Item1 + "\": " + (pair.Item1 == badKey ? badValue : pair.Item2));
            }

            WriteConfig("{" + string.Join(", ", parts) + "}");

            var config = HarnessStartupConfig.Load(_root, Log);

            AssertAllDefaults(config);
            AssertOneWholeFileIgnoredLine("'" + badKey + "' is not the JSON literal true or false");
        }

        [Test]
        public void Load_TwoBadKeys_StillOneLine_NamingBoth()
        {
            WriteConfig("{\"transactionGateOpen\": \"yes\", \"mcpAutoStart\": 1}");

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("'transactionGateOpen', 'mcpAutoStart' are not the JSON literal true or false");
        }

        // ---- not an object / not JSON ----

        [TestCase("[ { \"transactionGateOpen\": true } ]")]
        [TestCase("true")]
        [TestCase("\"transactionGateOpen\"")]
        [TestCase("null")]
        [TestCase("42")]
        public void Load_NonObjectRoot_IgnoresTheWholeFile(string json)
        {
            WriteConfig(json);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is not a JSON object");
        }

        [TestCase("{")]
        [TestCase("{\"transactionGateOpen\": true")]
        [TestCase("{\"transactionGateOpen\": tru}")]
        [TestCase("{\"transactionGateOpen\": True}")]
        [TestCase("{\"transactionGateOpen\": true,}")]
        [TestCase("{\"transactionGateOpen\": true} trailing")]
        [TestCase("")]
        [TestCase("   ")]
        public void Load_InvalidOrTruncatedJson_IgnoresTheWholeFile(string json)
        {
            WriteConfig(json);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is not valid JSON");
        }

        // ---- unknown keys ----

        [Test]
        public void Load_UnknownKey_IsWarnedAndIgnored_TheKnownKeysStillApply()
        {
            WriteConfig("{\"transactionGateOpen\": true, \"TransactionGateOpen\": false, \"gateOpen\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.True, "the exact-case known key applies");
            Assert.That(config.SaveSyncGuardActive, Is.True);
            Assert.That(config.McpAutoStart, Is.False);
            Assert.That(config.AppliedFromFile, Is.True);
            Assert.That(_messages, Has.Count.EqualTo(2), "one WARN line per unknown key");
            Assert.That(_messages, Has.All.StartWith("WARN: HarnessStartupConfig: unknown key '"));
            Assert.That(_messages, Has.All.Contain("'" + ConfigPath + "' ignored (known keys: transactionGateOpen, saveSyncGuardActive, mcpAutoStart)."));
            Assert.That(_messages[0] + _messages[1], Does.Contain("'TransactionGateOpen'").And.Contain("'gateOpen'"));
        }

        [Test]
        public void Load_OnlyAnUnknownKey_IsDefaults_WithOneWarn()
        {
            // A typo of a permissive key can only ever mean "defaults".
            WriteConfig("{\"transactionGateOpne\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.IsDefault, Is.True);
            Assert.That(config.TransactionGateOpen, Is.False);
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.StartWith("WARN: "));
        }

        [Test]
        public void Load_ManyUnknownKeys_AreCappedWithACountLine()
        {
            var keys = Enumerable.Range(0, 13).Select(i => "\"k" + i + "\": true");
            WriteConfig("{" + string.Join(", ", keys) + "}");

            HarnessStartupConfig.Load(_root, Log);

            Assert.That(_messages, Has.Count.EqualTo(HarnessStartupConfig.MaxUnknownKeyLines + 1));
            Assert.That(_messages.Last(), Is.EqualTo("WARN: HarnessStartupConfig: 3 more unknown keys in '" + ConfigPath + "' ignored."));
        }

        [Test]
        public void Load_UnknownKeyWithControlCharacters_CannotForgeALogLine()
        {
            WriteConfig("{\"x\\nSECURITY: forged\\r\\u2028y'z\": true}");

            HarnessStartupConfig.Load(_root, Log);

            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.Not.Contain("\n").And.Not.Contain("\r").And.Not.Contain("\u2028"));
            // \n, \r, U+2028 and the quote each become '?'.
            Assert.That(_messages[0], Does.Contain("'x?SECURITY: forged??y?z'"));
        }

        [Test]
        public void QuoteKey_CutsALongKey()
        {
            var quoted = HarnessStartupConfig.QuoteKey(new string('a', 500));

            Assert.That(quoted.Length, Is.EqualTo(HarnessStartupConfig.MaxQuotedKeyChars + 1));
            Assert.That(quoted, Does.EndWith("…"));
        }

        // ---- encoding ----

        [Test]
        public void Load_Utf8Bom_IsAccepted()
        {
            var body = Encoding.UTF8.GetBytes("{\"transactionGateOpen\": true}");
            File.WriteAllBytes(ConfigPath, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray());

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.True);
            Assert.That(config.AppliedFromFile, Is.True);
            Assert.That(_messages, Is.Empty);
        }

        [Test]
        public void Load_DoubleBom_IsAccepted()
        {
            var body = Encoding.UTF8.GetBytes("{\"mcpAutoStart\": true}");
            File.WriteAllBytes(ConfigPath, new byte[] { 0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF }.Concat(body).ToArray());

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.McpAutoStart, Is.True);
            Assert.That(_messages, Is.Empty);
        }

        // ---- duplicate known keys ignore the WHOLE file (JsonCodec alone would keep the last value) ----

        [TestCase("{\"transactionGateOpen\":\"yes\",\"transactionGateOpen\":true}", "'transactionGateOpen' appears more than once",
            TestName = "Load_DuplicateKey_BadThenTrue_IsAllDefaults")]
        [TestCase("{\"transactionGateOpen\":true,\"transactionGateOpen\":\"yes\"}", "'transactionGateOpen' appears more than once",
            TestName = "Load_DuplicateKey_TrueThenBad_IsAllDefaults")]
        [TestCase("{\"transactionGateOpen\":true,\"transactionGateOpen\":true}", "'transactionGateOpen' appears more than once",
            TestName = "Load_DuplicateKey_SameValueTwice_IsAllDefaults")]
        [TestCase("{\"saveSyncGuardActive\":true, \"saveSyncGuardActive\" : false}", "'saveSyncGuardActive' appears more than once",
            TestName = "Load_DuplicateKey_Guard_WithWhitespaceBeforeTheColon_IsAllDefaults")]
        [TestCase("{\"transactionGateOpen\":false,\"transactionGate\\u004fpen\":true}", "'transactionGateOpen' appears more than once",
            TestName = "Load_DuplicateKey_EscapedSpelling_IsCountedAsTheSameKey")]
        [TestCase("{\"\\u0074ransactionGateOpen\":true,\"transactionGateOpen\":false}", "'transactionGateOpen' appears more than once",
            TestName = "Load_DuplicateKey_EscapedFirstSpelling_IsCountedAsTheSameKey")]
        [TestCase("{\"mcpAutoStart\":true,\"x\":{\"mcpAutoStart\":1},\"mcpAutoStart\":true}", "'mcpAutoStart' appears more than once",
            TestName = "Load_DuplicateKey_AroundANestedObject_IsAllDefaults")]
        [TestCase("{\"transactionGateOpen\":true,\"mcpAutoStart\":true,\"transactionGateOpen\":true,\"mcpAutoStart\":true}",
            "'transactionGateOpen', 'mcpAutoStart' appear more than once", TestName = "Load_TwoDuplicateKeys_AreBothNamed")]
        public void Load_DuplicateKnownKey_IgnoresTheWholeFile(string json, string because)
        {
            WriteConfig(json);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine(because);
        }

        [Test]
        public void Load_AKeyNameInsideAStringValue_IsNotADuplicate()
        {
            WriteConfig("{\"note\": \"\\\"transactionGateOpen\\\": false, transactionGateOpen\", \"transactionGateOpen\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.True);
            Assert.That(_messages, Has.Count.EqualTo(1), "only the unknown-key WARN for 'note'");
            Assert.That(_messages[0], Does.StartWith("WARN:"));
        }

        [Test]
        public void Load_AKnownKeyNestedOnceInsideAnObject_IsNotATopLevelDuplicate()
        {
            WriteConfig("{\"x\": {\"transactionGateOpen\": false, \"arr\": [\"}\", {\"transactionGateOpen\": 1}]}, \"transactionGateOpen\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.TransactionGateOpen, Is.True);
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.StartWith("WARN:"), "the unknown key 'x' only");
        }

        [Test]
        public void Load_DuplicateUnknownKey_IsOnlyWarned()
        {
            WriteConfig("{\"x\": 1, \"x\": 2, \"mcpAutoStart\": true}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.McpAutoStart, Is.True, "an unknown key cannot change any rail, so its repetition is harmless");
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.StartWith("WARN:"));
        }

        [TestCase("{\"transactionGateOpen\":true}", "", TestName = "DuplicateScan_SingleKey_HasNone")]
        [TestCase("{}", "", TestName = "DuplicateScan_EmptyObject_HasNone")]
        [TestCase("{\"a\":[1,2,{\"b\":\"\\\\\"}],\"transactionGateOpen\":true}", "", TestName = "DuplicateScan_EscapedBackslashBeforeAQuote_IsHandled")]
        [TestCase("{\"a\":\"\\\"\",\"transactionGateOpen\":true,\"transactionGateOpen\":false}", "'transactionGateOpen'",
            TestName = "DuplicateScan_EscapedQuoteInAValue_DoesNotHideALaterKey")]
        public void TryFindDuplicateKnownKeys_ScansOnlyTopLevelKeys(string json, string expected)
        {
            var raw = (Dictionary<string, object?>)RvtDevHarness.Protocol.JsonCodec.Parse(json)!;

            Assert.That(HarnessStartupConfig.TryFindDuplicateKnownKeys(json, raw, out var duplicates), Is.True);
            Assert.That(string.Join(", ", duplicates), Is.EqualTo(expected));
        }

        [Test]
        public void TryFindDuplicateKnownKeys_AScanThatDisagreesWithTheParsedObject_IsRefused()
        {
            var raw = new Dictionary<string, object?> { ["transactionGateOpen"] = true, ["extra"] = 1 };

            Assert.That(HarnessStartupConfig.TryFindDuplicateKnownKeys("{\"transactionGateOpen\":true}", raw, out _), Is.False,
                "a distinct key set that differs from the parser's means the scan cannot be trusted");
            Assert.That(HarnessStartupConfig.TryFindDuplicateKnownKeys("[1]", raw, out _), Is.False);
            Assert.That(HarnessStartupConfig.TryFindDuplicateKnownKeys("{\"transactionGateOpen\":true", raw, out _), Is.False);
        }

        // ---- reparse points are refused before anything is opened ----

        [Test]
        public void Load_FileSymbolicLink_IgnoresIt_WithOneErrorLine()
        {
            var target = Path.Combine(_root, "elsewhere.json");
            File.WriteAllText(target, "{\"transactionGateOpen\": true}", new UTF8Encoding(false));
            try
            {
                File.CreateSymbolicLink(ConfigPath, target);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is PlatformNotSupportedException)
            {
                Assert.Ignore("Cannot create a symbolic link without privilege on this machine (" + ex.GetType().Name + ").");
            }

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is a reparse point (symbolic link or junction), not a plain file");
        }

        [Test]
        public void Load_DirectoryJunction_IgnoresIt_AsAReparsePoint()
        {
            var target = Path.Combine(_root, "junction-target");
            Directory.CreateDirectory(target);
            StartupJunction.Create(ConfigPath, target);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is a reparse point (symbolic link or junction), not a plain file");
        }

        // ---- unreadable ----

        [Test]
        public void Load_PathIsADirectory_IgnoresIt_WithOneErrorLine()
        {
            Directory.CreateDirectory(ConfigPath);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is a directory, not a readable file");
        }

        [Test]
        public void Load_FileLockedByAnotherHandle_IgnoresIt_WithOneErrorLine()
        {
            WriteConfig("{\"transactionGateOpen\": true}");

            using (new FileStream(ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            }

            AssertOneWholeFileIgnoredLine("could not read");
        }

        [Test]
        public void Load_FileOverTheSizeLimit_IgnoresIt_WithOneErrorLine()
        {
            var padding = new string(' ', (int)HarnessStartupConfig.MaxFileBytes);
            WriteConfig("{\"transactionGateOpen\": true}" + padding);

            AssertAllDefaults(HarnessStartupConfig.Load(_root, Log));
            AssertOneWholeFileIgnoredLine("is larger than the 65536-byte limit");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase(null)]
        [TestCase("relative\\folder")]
        public void Load_UnusableLocalAppData_NeverReadsARelativePath(string? root)
        {
            var config = HarnessStartupConfig.Load(root!, Log);

            AssertAllDefaults(config);
            Assert.That(config.ConfigPath, Is.Empty);
            Assert.That(_messages, Has.Count.EqualTo(1));
            Assert.That(_messages[0], Does.Contain("%LOCALAPPDATA% is empty or not an absolute path"));
        }

        [Test]
        public void Load_NeverThrows_EvenWhenTheLogSinkThrows()
        {
            WriteConfig("{\"transactionGateOpen\": \"yes\", \"other\": 1}");

            HarnessStartupConfig? config = null;
            Assert.DoesNotThrow(() => config = HarnessStartupConfig.Load(_root, (_, __) => throw new InvalidOperationException("sink")));
            AssertAllDefaults(config!);
        }

        [Test]
        public void Load_NullLogSink_IsTolerated()
        {
            WriteConfig("{");

            HarnessStartupConfig? config = null;
            Assert.DoesNotThrow(() => config = HarnessStartupConfig.Load(_root, null!));
            AssertAllDefaults(config!);
        }

        // ---- the non-default log lines ----

        [Test]
        public void DescribeNonDefault_AllThree_IsTheExactSecurityAndWarnText()
        {
            WriteConfig("{\"transactionGateOpen\": true, \"saveSyncGuardActive\": false, \"mcpAutoStart\": true}");

            var lines = HarnessStartupConfig.Load(_root, Log).DescribeNonDefault();

            Assert.That(lines, Is.EqualTo(new[]
            {
                "SECURITY: " + ConfigPath + " sets transactionGateOpen=true: the transaction gate starts OPEN with no ribbon click; a ribbon click still closes it.",
                "SECURITY: " + ConfigPath + " sets saveSyncGuardActive=false: the save/sync guard starts LIFTED with no ribbon click (Save/SaveAs/SynchronizeWithCentral are not blocked); a ribbon click re-arms it.",
                "WARN: " + ConfigPath + " sets mcpAutoStart=true: the MCP server will be started once Revit has initialized, with no ribbon click.",
            }));
        }

        [TestCase("{\"transactionGateOpen\": true}", "SECURITY: ", "transactionGateOpen=true")]
        [TestCase("{\"saveSyncGuardActive\": false}", "SECURITY: ", "saveSyncGuardActive=false")]
        [TestCase("{\"mcpAutoStart\": true}", "WARN: ", "mcpAutoStart=true")]
        public void DescribeNonDefault_OneKey_IsOneLine(string json, string prefix, string fragment)
        {
            WriteConfig(json);

            var lines = HarnessStartupConfig.Load(_root, Log).DescribeNonDefault();

            Assert.That(lines, Has.Count.EqualTo(1));
            Assert.That(lines[0], Does.StartWith(prefix).And.Contain(fragment).And.Contain(ConfigPath));
        }

        [Test]
        public void DescribeNonDefault_ExplicitDefaults_IsEmpty()
        {
            WriteConfig("{\"transactionGateOpen\": false, \"saveSyncGuardActive\": true, \"mcpAutoStart\": false}");

            var config = HarnessStartupConfig.Load(_root, Log);

            Assert.That(config.AppliedFromFile, Is.True);
            Assert.That(config.DescribeNonDefault(), Is.Empty);
        }

        [Test]
        public void Defaults_IsTheSafeState()
        {
            AssertAllDefaults(HarnessStartupConfig.Defaults("C:\\x\\startup.json"));
        }

        // ---- ribbon tooltip text (Revit-free half) ----

        [Test]
        public void StartupToolTip_AddsTheSuffixOnlyWhenSetByStartupJson()
        {
            Assert.That(RibbonIndicator.StartupToolTipSuffix, Is.EqualTo("(initial state set by startup.json)"));
            Assert.That(RibbonIndicator.StartupToolTip(RibbonIndicator.GateToolTipBase, true),
                Is.EqualTo(RibbonIndicator.GateToolTipBase + " (initial state set by startup.json)"));
            Assert.That(RibbonIndicator.StartupToolTip(RibbonIndicator.SaveGuardToolTipBase, false),
                Is.EqualTo(RibbonIndicator.SaveGuardToolTipBase));
        }
    }
}
