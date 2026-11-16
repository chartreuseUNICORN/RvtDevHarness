using System;
using System.Reflection;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="PythonHostRegistry"/> (WP-1.5a, link-compiled): the in-memory
    /// holder of the Python host delegate and its self-asserted identity. A fresh registry per test and an
    /// injected clock, so nothing here depends on process-wide state. The bridge's static registry is reset
    /// anyway in SetUp/TearDown so a failure here can never leak a registration into another fixture.
    /// </summary>
    [TestFixture]
    public class PythonHostRegistryTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);

        private static readonly Func<string, string, string, string> Echo = (op, json, runId) => json;

        private PythonHostRegistry _registry = null!;

        [SetUp]
        public void SetUp()
        {
            PythonBridge.ResetForTests();
            _registry = new PythonHostRegistry();
        }

        [TearDown]
        public void TearDown() => PythonBridge.ResetForTests();

        // ---- Register ---------------------------------------------------------------------------------

        [Test]
        public void Register_FirstRegistration_IsAccepted_GenerationOne_PreviousNull()
        {
            var result = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a.extension", Now);

            Assert.That(result.Accepted, Is.True);
            Assert.That(result.Previous, Is.Null);
            Assert.That(result.SameIdentity, Is.False);
            Assert.That(result.Current, Is.Not.Null);
            Assert.That(result.Current!.Generation, Is.EqualTo(1));
            Assert.That(result.Current.Dispatch, Is.SameAs(Echo));
            Assert.That(_registry.Current, Is.SameAs(result.Current));
        }

        [Test]
        public void Register_Replacement_LastWins_ReturnsPrevious_GenerationIncrements()
        {
            Func<string, string, string, string> second = (op, json, runId) => op;

            var first = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a.extension", Now);
            var replaced = _registry.Register(second, "CPython 3.12|C:\\ext\\b.extension", Now.AddMinutes(1));

            Assert.That(replaced.Accepted, Is.True);
            Assert.That(replaced.Previous, Is.SameAs(first.Current));
            Assert.That(replaced.Current!.Generation, Is.EqualTo(2));
            Assert.That(replaced.SameIdentity, Is.False);
            Assert.That(_registry.Current, Is.SameAs(replaced.Current));
            Assert.That(_registry.Current!.Dispatch, Is.SameAs(second));
            Assert.That(_registry.Current.Identity.Engine, Is.EqualTo("CPython 3.12"));

            var third = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b.extension", Now.AddMinutes(2));
            Assert.That(third.Current!.Generation, Is.EqualTo(3));
            Assert.That(third.SameIdentity, Is.True);
        }

        [Test]
        public void Register_NullDelegate_Refused_RegistryUnchanged()
        {
            var first = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a.extension", Now);

            var refused = _registry.Register(null, "IronPython 3.4|C:\\ext\\other.extension", Now);

            Assert.That(refused.Accepted, Is.False);
            Assert.That(refused.Current, Is.Null);
            Assert.That(refused.Previous, Is.Null);
            Assert.That(_registry.Current, Is.SameAs(first.Current));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   \t\r\n ")]
        [TestCase("|")]
        [TestCase("  |  ")]
        public void Register_NullEmptyWhitespaceIdentity_Refused(string? identity)
        {
            var refusedOnEmpty = _registry.Register(Echo, identity, Now);
            Assert.That(refusedOnEmpty.Accepted, Is.False);
            Assert.That(_registry.Current, Is.Null);

            var first = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a.extension", Now);
            var refusedOnExisting = _registry.Register(Echo, identity, Now);
            Assert.That(refusedOnExisting.Accepted, Is.False);
            Assert.That(_registry.Current, Is.SameAs(first.Current));
        }

        // ---- TryParseIdentity -------------------------------------------------------------------------

        [TestCase("IronPython 3.4|C:\\x\\ext", "IronPython 3.4", "C:\\x\\ext")]
        [TestCase("C:\\x", "", "C:\\x")]
        [TestCase("a|b|c", "a", "b|c")]
        [TestCase("  IronPython 3.4  |  C:\\x  ", "IronPython 3.4", "C:\\x")]
        public void TryParseIdentity_SplitsAtFirstPipe(string raw, string engine, string path)
        {
            Assert.That(PythonHostRegistry.TryParseIdentity(raw, Now, out var identity), Is.True);
            Assert.That(identity.Engine, Is.EqualTo(engine));
            Assert.That(identity.ExtensionPath, Is.EqualTo(path));
        }

        [Test]
        public void TryParseIdentity_ControlCharacters_NeverSurviveInEitherField()
        {
            Assert.That(PythonHostRegistry.TryParseIdentity("x\r\ny|p\0q", Now, out var identity), Is.True);

            foreach (var field in new[] { identity.Engine, identity.ExtensionPath })
            {
                // Ordinal char search: a culture-aware string Contains ignores NUL under ICU.
                Assert.That(field.IndexOf((char)13), Is.EqualTo(-1));
                Assert.That(field.IndexOf((char)10), Is.EqualTo(-1));
                Assert.That(field.IndexOf((char)0), Is.EqualTo(-1));
            }

            Assert.That(identity.Engine, Is.EqualTo("x__y"));
            Assert.That(identity.ExtensionPath, Is.EqualTo("p_q"));
        }

        [Test]
        public void TryParseIdentity_LongPath_TruncatedTo260()
        {
            Assert.That(PythonHostRegistry.TryParseIdentity("IronPython|" + new string('p', 500), Now, out var identity), Is.True);
            Assert.That(identity.ExtensionPath.Length, Is.EqualTo(260));
        }

        [Test]
        public void TryParseIdentity_LongEngine_TruncatedTo64()
        {
            Assert.That(PythonHostRegistry.TryParseIdentity(new string('e', 100) + "|C:\\x", Now, out var identity), Is.True);
            Assert.That(identity.Engine.Length, Is.EqualTo(64));
            Assert.That(identity.ExtensionPath, Is.EqualTo("C:\\x"));
        }

        [Test]
        public void TryParseIdentity_RegisteredAtUtc_IsTheCallersClock()
        {
            Assert.That(PythonHostRegistry.TryParseIdentity("IronPython 3.4|C:\\x", Now, out var identity), Is.True);
            Assert.That(identity.RegisteredAtUtc, Is.EqualTo(Now));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \u2028 ")]
        public void TryParseIdentity_EmptyAfterSanitising_ReturnsFalse_NonNullIdentity(string? raw)
        {
            Assert.That(PythonHostRegistry.TryParseIdentity(raw, Now, out var identity), Is.False);
            Assert.That(identity, Is.Not.Null);
        }

        // ---- Sanitize ---------------------------------------------------------------------------------

        [Test]
        public void Sanitize_IsIdempotent_AndMapsU2028U0085U007F()
        {
            var raw = "  a\u2028b\u0085c\u007Fd\u2029e\tf\0g\r\n ";

            var once = PythonHostRegistry.Sanitize(raw, 100);

            Assert.That(once, Is.EqualTo("a_b_c_d_e_f_g"));
            Assert.That(PythonHostRegistry.Sanitize(once, 100), Is.EqualTo(once));
        }

        [TestCase('\u200E')]
        [TestCase('\u200F')]
        [TestCase('\u202A')]
        [TestCase('\u202B')]
        [TestCase('\u202C')]
        [TestCase('\u202D')]
        [TestCase('\u202E')]
        [TestCase('\u2066')]
        [TestCase('\u2067')]
        [TestCase('\u2068')]
        [TestCase('\u2069')]
        public void Sanitize_MapsBidiControls_ToUnderscore(char c)
        {
            Assert.That(PythonHostRegistry.Sanitize("a" + c + "b", 100), Is.EqualTo("a_b"));
        }

        [Test]
        public void Sanitize_MapsEveryC1Control_ToUnderscore()
        {
            for (var c = 0x80; c <= 0x9F; c++)
            {
                Assert.That(PythonHostRegistry.Sanitize("a" + (char)c + "b", 100), Is.EqualTo("a_b"), "U+" + c.ToString("X4"));
            }

            Assert.That(PythonHostRegistry.Sanitize("a\u009Bb", 100), Is.EqualTo("a_b"), "CSI");
        }

        [Test]
        public void Sanitize_ExistingMappings_Unchanged()
        {
            for (var c = 0; c < 0x20; c++)
            {
                Assert.That(PythonHostRegistry.Sanitize("a" + (char)c + "b", 100), Is.EqualTo("a_b"), "U+" + c.ToString("X4"));
            }

            foreach (var c in new[] { '\u007F', '\u0085', '\u2028', '\u2029' })
            {
                Assert.That(PythonHostRegistry.Sanitize("a" + c + "b", 100), Is.EqualTo("a_b"), "U+" + ((int)c).ToString("X4"));
            }
        }

        [Test]
        public void Sanitize_NeighbouringSafeChars_AreNotMapped()
        {
            // NBSP is embedded: Trim() may remove a lone one, which says nothing about the mapping range.
            foreach (var safe in new[] { "a\u00A0b", "a\u200Db", "a\u202Fb", "a\u2065b", "a\u206Ab", "a\u00FFb", "aéb", "日本" })
            {
                Assert.That(PythonHostRegistry.Sanitize(safe, 100), Is.EqualTo(safe));
            }
        }

        [Test]
        public void Sanitize_BidiAndC1_AreIdempotent()
        {
            var once = PythonHostRegistry.Sanitize("\u202Eevil\u009B\u2066x", 100);

            Assert.That(PythonHostRegistry.Sanitize(once, 100), Is.EqualTo(once));
            Assert.That(once, Is.EqualTo("_evil_" + "_x"));
            Assert.That(once.IndexOf('\u202E'), Is.EqualTo(-1));
            Assert.That(once.IndexOf('\u009B'), Is.EqualTo(-1));
            Assert.That(once.IndexOf('\u2066'), Is.EqualTo(-1));
        }

        [Test]
        public void TryParseIdentity_HostileEngineAndPath_StoredWithoutBidiOrC1()
        {
            Assert.That(PythonHostRegistry.TryParseIdentity("py\u202Ethon|C:\\x\u009By\u2067z", Now, out var identity), Is.True);

            Assert.That(identity.Engine, Is.EqualTo("py_thon"));
            Assert.That(identity.ExtensionPath, Is.EqualTo("C:\\x_y_z"));
        }

        [TestCase(null, 10, "")]
        [TestCase("abc   def", 4, "abc")]
        [TestCase("abcdef", 0, "")]
        [TestCase("abcdef", -5, "")]
        [TestCase("  abc  ", 10, "abc")]
        public void Sanitize_TruncatesAndTrims_AndIsIdempotent(string? raw, int max, string expected)
        {
            var once = PythonHostRegistry.Sanitize(raw, max);

            Assert.That(once, Is.EqualTo(expected));
            Assert.That(PythonHostRegistry.Sanitize(once, max), Is.EqualTo(once));
        }

        // ---- SameIdentity -----------------------------------------------------------------------------

        [TestCase("IronPython 3.4|C:\\ext\\a", "IronPython 3.4|C:\\ext\\a", true)]
        [TestCase("IronPython 3.4|C:\\ext\\a", "ironpython 3.4|C:\\ext\\a", false)]
        [TestCase("IronPython 3.4|C:\\ext\\a", "IronPython 3.4|c:\\ext\\a", false)]
        [TestCase("IronPython 3.4|C:\\ext\\a", "CPython 3.12|C:\\ext\\b", false)]
        public void SameIdentity_TrueOnlyWhenEngineAndPathEqual(string first, string second, bool same)
        {
            _registry.Register(Echo, first, Now);

            var result = _registry.Register(Echo, second, Now);

            Assert.That(result.Accepted, Is.True);
            Assert.That(result.SameIdentity, Is.EqualTo(same));
        }

        // ---- ReplacementLine --------------------------------------------------------------------------

        [Test]
        public void ReplacementLine_Same_SaysSelfAsserted_NotExpectedAfterReload()
        {
            var first = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            var second = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);

            var line = PythonHostRegistry.ReplacementLine(second.Previous!, second.Current!, second.SameIdentity);

            Assert.That(line, Does.StartWith("SECURITY:"));
            Assert.That(line, Is.EqualTo(
                "SECURITY: Python host REPLACED (generation 1 -> 2): was 'IronPython 3.4|C:\\ext\\a', now " +
                "'IronPython 3.4|C:\\ext\\a'; same identity (the identity is self-asserted: this is not proof that " +
                "the same extension registered)."));
            Assert.That(line, Does.Not.Contain("expected after a pyRevit Reload"));
            Assert.That(first.Current, Is.SameAs(second.Previous));
        }

        [Test]
        public void ReplacementLine_ReSanitisesBothRegistrations_EvenIfRewrittenByReflection()
        {
            var first = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current!;
            var second = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b", Now).Current!;
            RewriteFields(first, "evil\r\n[INF] forged\u0085\u009B\u202E", new string('p', 5000) + "\u2067");
            RewriteFields(second, "evil2\u2028\u2067\u009B", "C:\\x\r\n" + new string('q', 5000));

            var line = PythonHostRegistry.ReplacementLine(first, second, false);

            Assert.That(line, Does.StartWith("SECURITY:"));
            foreach (var bad in new[] { (char)13, (char)10, (char)0x85, (char)0x9B, (char)0x2028, (char)0x202E, (char)0x2067 })
            {
                Assert.That(line.IndexOf(bad), Is.EqualTo(-1), "U+" + ((int)bad).ToString("X4"));
            }

            Assert.That(line.Length, Is.LessThan(2 * (64 + 260) + 200));
        }

        private static void RewriteFields(PythonHostRegistry.Registration registration, string engine, string path)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PythonHostRegistry.Registration).GetField("_engine", flags)!.SetValue(registration, engine);
            typeof(PythonHostRegistry.Registration).GetField("_extensionPath", flags)!.SetValue(registration, path);
        }

        [Test]
        public void ReplacementLine_Different_ContainsDIFFERENT()
        {
            _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            var second = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b", Now);

            var line = PythonHostRegistry.ReplacementLine(second.Previous!, second.Current!, second.SameIdentity);

            Assert.That(line, Does.StartWith("SECURITY:"));
            Assert.That(line, Is.EqualTo(
                "SECURITY: Python host REPLACED (generation 1 -> 2): was 'IronPython 3.4|C:\\ext\\a', now " +
                "'CPython 3.12|C:\\ext\\b'; DIFFERENT identity - an extension other than the previous host registered itself."));
        }

        [Test]
        public void ReplacementLine_HostileIdentity_StaysOneLine()
        {
            _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            var second = _registry.Register(Echo, "evil\r\n2026-11-09 [INF] forged|C:\\x\u2028y", Now);

            var line = PythonHostRegistry.ReplacementLine(second.Previous!, second.Current!, second.SameIdentity);

            Assert.That(line.IndexOf((char)13), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)10), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x2028), Is.EqualTo(-1));
        }

        // ---- Immutable identity (WP-1.5a F1) ----------------------------------------------------------

        [Test]
        public void Registration_Identity_ReturnsFreshCopyEachRead()
        {
            _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            var stored = _registry.Current!;

            var copy = stored.Identity;
            copy.Engine = "forged\r\nengine";
            copy.ExtensionPath = "forged\r\npath";
            copy.RegisteredAtUtc = DateTime.MinValue;

            Assert.That(stored.Identity, Is.Not.SameAs(copy));
            Assert.That(stored.Identity, Is.Not.SameAs(stored.Identity));
            Assert.That(stored.Identity.Engine, Is.EqualTo("IronPython 3.4"));
            Assert.That(stored.Identity.ExtensionPath, Is.EqualTo("C:\\ext\\a"));
            Assert.That(stored.Identity.RegisteredAtUtc, Is.EqualTo(Now));

            var next = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            Assert.That(next.SameIdentity, Is.True, "the stored identity was not rewritten by the mutation");
            var line = PythonHostRegistry.ReplacementLine(next.Previous!, next.Current!, next.SameIdentity);
            Assert.That(line, Does.Contain("was 'IronPython 3.4|C:\\ext\\a'"));
            Assert.That(line, Does.Not.Contain("forged"));
        }

        // ---- ClearIf / ReplaceIf (WP-1.5a F4, WP-1.5c N1/N2) ------------------------------------------

        [Test]
        public void ClearIf_Matching_Clears_ReturnsTrue()
        {
            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current;

            Assert.That(_registry.ClearIf(a), Is.True);
            Assert.That(_registry.Current, Is.Null);
            Assert.That(_registry.ClearIf(a), Is.False, "a second ClearIf finds nothing to clear");
        }

        [Test]
        public void ClearIf_OtherRegistration_LeavesSlot_ReturnsFalse()
        {
            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current;
            var b = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b", Now).Current;

            Assert.That(_registry.ClearIf(a), Is.False);
            Assert.That(_registry.Current, Is.SameAs(b));
        }

        [Test]
        public void ClearIf_Null_ReturnsFalse()
        {
            Assert.That(_registry.ClearIf(null), Is.False, "empty slot, null expected: nothing was cleared");
            Assert.That(_registry.Current, Is.Null);

            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current;

            Assert.That(_registry.ClearIf(null), Is.False);
            Assert.That(_registry.Current, Is.SameAs(a));
        }

        [Test]
        public void ReplaceIf_Matching_Swaps_AndNextGenerationIsNotReused()
        {
            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current!;
            var b = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b", Now).Current!;
            Assert.That(a.Generation, Is.EqualTo(1));
            Assert.That(b.Generation, Is.EqualTo(2));

            Assert.That(_registry.ReplaceIf(b, a), Is.True);
            Assert.That(_registry.Current, Is.SameAs(a));

            var c = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);
            Assert.That(c.Current!.Generation, Is.EqualTo(3));
            Assert.That(c.Previous, Is.SameAs(a));
        }

        [Test]
        public void ReplaceIf_Stale_ReturnsFalse_SlotUnchanged()
        {
            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current!;
            var b = _registry.Register(Echo, "CPython 3.12|C:\\ext\\b", Now).Current!;

            Assert.That(_registry.ReplaceIf(a, null), Is.False);
            Assert.That(_registry.Current, Is.SameAs(b));
            Assert.That(_registry.ReplaceIf(null, a), Is.False, "null expects an empty slot");
            Assert.That(_registry.Current, Is.SameAs(b));
        }

        [Test]
        public void ReplaceIf_NullReplacement_Clears()
        {
            var a = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current!;

            Assert.That(_registry.ReplaceIf(a, null), Is.True);
            Assert.That(_registry.Current, Is.Null);
        }

        // ---- FirstRegistrationLine (WP-1.5c F2) -------------------------------------------------------

        [Test]
        public void FirstRegistrationLine_IsSecurityPrefixed_OneLine()
        {
            var current = _registry.Register(Echo, "evil\r\n2026-11-09 [INF] forged|C:\\x\u2028y\u0085z\u2029w", Now).Current!;

            var line = PythonHostRegistry.FirstRegistrationLine(current);

            Assert.That(line, Does.StartWith("SECURITY:"));
            Assert.That(line, Does.Contain("generation 1"));
            Assert.That(line, Does.Contain("self-asserted"));
            Assert.That(line.IndexOf((char)13), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)10), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x2028), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x2029), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x85), Is.EqualTo(-1));
        }

        [Test]
        public void FirstRegistrationLine_ReSanitisesStoredFields_EvenIfRewrittenByReflection()
        {
            var current = _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now).Current!;
            RewriteFields(current, "evil\r\n[INF] forged\u202E", new string('p', 5000));

            var line = PythonHostRegistry.FirstRegistrationLine(current);

            Assert.That(line, Does.StartWith("SECURITY:"));
            Assert.That(line.IndexOf((char)13), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)10), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x2028), Is.EqualTo(-1));
            Assert.That(line.IndexOf((char)0x202E), Is.EqualTo(-1));
            Assert.That(line, Does.Contain("|" + new string('p', PythonHostRegistry.MaxExtensionPathLength) + "'"));
        }

        // ---- Clear / never invokes --------------------------------------------------------------------

        [Test]
        public void Clear_ReturnsTrueOnlyWhenSomethingWasRegistered()
        {
            Assert.That(_registry.Clear(), Is.False);

            _registry.Register(Echo, "IronPython 3.4|C:\\ext\\a", Now);

            Assert.That(_registry.Clear(), Is.True);
            Assert.That(_registry.Current, Is.Null);
            Assert.That(_registry.Clear(), Is.False);
        }

        [Test]
        public void Registry_NeverInvokesTheDelegate()
        {
            var calls = 0;
            Func<string, string, string, string> counting = (op, json, runId) =>
            {
                calls++;
                return json;
            };

            _registry.Register(counting, "IronPython 3.4|C:\\ext\\a", Now);
            _registry.Register(counting, "IronPython 3.4|C:\\ext\\a", Now);
            _ = _registry.Current;
            _registry.Clear();
            _registry.Register(counting, "CPython 3.12|C:\\ext\\b", Now);

            Assert.That(calls, Is.EqualTo(0));
        }
    }
}
