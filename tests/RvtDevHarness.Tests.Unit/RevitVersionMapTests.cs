using System;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class RevitVersionMapTests
    {
        [TestCase("2019", "net48")]
        [TestCase("2023", "net48")]
        [TestCase("2024", "net48")]
        [TestCase("2025", "net8.0-windows")]
        [TestCase("2026", "net8.0-windows")]
        [TestCase("2027", "net10.0-windows")]
        [TestCase("2028", "net10.0-windows")]
        [TestCase("2030", "net10.0-windows")]
        public void TfmFor_MapsYearToFramework(string version, string expected)
        {
            Assert.That(RevitVersionMap.TfmFor(version), Is.EqualTo(expected));
        }

        [Test]
        public void ExpandTokens_Tfm_ForRevit2027_IsNet10()
        {
            Assert.That(RevitVersionMap.ExpandTokens("bin/{tfm}", "2027"), Is.EqualTo("bin/net10.0-windows"));
        }

        [TestCase("2024", "24")]
        [TestCase("2025", "25")]
        [TestCase("2019", "19")]
        public void ShortFor_ReturnsLastTwoDigits(string version, string expected)
        {
            Assert.That(RevitVersionMap.ShortFor(version), Is.EqualTo(expected));
        }

        [TestCase("2024", "Debug R24")]
        [TestCase("2025", "Debug R25")]
        [TestCase("2026", "Debug R26")]
        public void DefaultConfigurationFor_BuildsDebugRnn(string version, string expected)
        {
            Assert.That(RevitVersionMap.DefaultConfigurationFor(version), Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("abcd")]
        [TestCase("202")]
        [TestCase("20244")]
        [TestCase("20a4")]
        public void TfmFor_ThrowsOnNonYear(string version)
        {
            Assert.Throws<ArgumentException>(() => RevitVersionMap.TfmFor(version));
        }

        // Verifier finding: a 4-digit non-Revit year ("1999" -> "Debug R99", "3000" -> "Debug R00")
        // previously passed validation and built a bogus configuration with exit 0. Years outside
        // MinSupportedYear..MaxSupportedYear must be rejected exactly like non-years.
        [TestCase("1999")]
        [TestCase("2018")]
        [TestCase("2100")]
        [TestCase("3000")]
        [TestCase("0001")]
        public void TfmFor_ThrowsOnOutOfRangeYear(string version)
        {
            Assert.Throws<ArgumentException>(() => RevitVersionMap.TfmFor(version));
        }

        [Test]
        public void ExpandTokens_OutOfRangeYear_LeavesRvAndTfmUnresolved()
        {
            var expanded = RevitVersionMap.ExpandTokens("bin/{rv}/{tfm}", "1999");
            Assert.That(RevitVersionMap.FindUnresolvedTokens(expanded), Is.EqualTo(new[] { "{rv}", "{tfm}" }));
        }

        [Test]
        public void ShortFor_ThrowsOnNonYear()
        {
            Assert.Throws<ArgumentException>(() => RevitVersionMap.ShortFor("nope"));
        }

        [Test]
        public void ExpandTokens_Configuration_SubstitutesVersionTokens()
        {
            Assert.That(RevitVersionMap.ExpandTokens("Debug R{rv}", "2025"), Is.EqualTo("Debug R25"));
        }

        [Test]
        public void ExpandTokens_AssemblyPath_SubstitutesAllTokens()
        {
            var expandedConfig = RevitVersionMap.ExpandTokens("Debug R{rv}", "2025");
            var result = RevitVersionMap.ExpandTokens(
                "bin/{configuration}/{tfm}/{revitVersion}/App.dll", "2025", expandedConfig);

            Assert.That(result, Is.EqualTo("bin/Debug R25/net8.0-windows/2025/App.dll"));
        }

        [Test]
        public void ExpandTokens_2024_UsesNet48()
        {
            var result = RevitVersionMap.ExpandTokens("bin/{tfm}/App.dll", "2024");
            Assert.That(result, Is.EqualTo("bin/net48/App.dll"));
        }

        [Test]
        public void ExpandTokens_ConfigurationToken_LeftUnresolvedWhenNoConfigurationProvided()
        {
            var result = RevitVersionMap.ExpandTokens("bin/{configuration}/App.dll", "2025");
            Assert.That(result, Is.EqualTo("bin/{configuration}/App.dll"));
        }

        [Test]
        public void ExpandTokens_UnknownToken_LeftUntouched()
        {
            var result = RevitVersionMap.ExpandTokens("bin/{typo}/{tfm}/App.dll", "2025");
            Assert.That(result, Is.EqualTo("bin/{typo}/net8.0-windows/App.dll"));
        }

        [Test]
        public void ExpandTokens_BadVersion_LeavesVersionDependentTokens()
        {
            var result = RevitVersionMap.ExpandTokens("{revitVersion}/{rv}/{tfm}", "nope");
            // {revitVersion} is the raw string; {rv}/{tfm} cannot resolve for a non-year and stay literal.
            Assert.That(result, Is.EqualTo("nope/{rv}/{tfm}"));
        }

        [Test]
        public void FindUnresolvedTokens_ReturnsRemainingBraces()
        {
            var tokens = RevitVersionMap.FindUnresolvedTokens("bin/{typo}/{configuration}/App.dll");
            Assert.That(tokens, Is.EquivalentTo(new[] { "{typo}", "{configuration}" }));
        }

        [Test]
        public void FindUnresolvedTokens_Empty_WhenFullyExpanded()
        {
            Assert.That(RevitVersionMap.FindUnresolvedTokens("bin/Debug R25/net8.0-windows/App.dll"), Is.Empty);
        }
    }
}
