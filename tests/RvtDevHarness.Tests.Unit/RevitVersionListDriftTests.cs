using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free drift guard: every csproj that carries the per-Revit-year Configuration list must list
    /// exactly Debug R23..R27, and carry one PropertyGroup per year whose TargetFramework agrees with
    /// <see cref="RevitVersionMap.TfmFor"/> and whose DefineConstants has the year's R-symbol. Adding a
    /// Revit year therefore fails here until every listed project is updated.
    /// </summary>
    [TestFixture]
    public class RevitVersionListDriftTests
    {
        // Literal on purpose: the expected set must not be derived from the files under test.
        private static readonly string[] ExpectedConfigs = { "Debug R23", "Debug R24", "Debug R25", "Debug R26", "Debug R27" };
        private static readonly string[] ExpectedYears = { "2023", "2024", "2025", "2026", "2027" };

        public static IEnumerable<TestCaseData> Sources()
        {
            yield return new TestCaseData("SnippetProject const").SetArgDisplayNames("SnippetProject const");
            yield return new TestCaseData(Path.Combine("templates", "Snippet.csproj.template")).SetArgDisplayNames("templates/Snippet.csproj.template");
            yield return new TestCaseData(Path.Combine("src", "RvtDevHarness.Shim", "RvtDevHarness.Shim.csproj")).SetArgDisplayNames("Shim.csproj");
            yield return new TestCaseData(Path.Combine("src", "RvtDevHarness.Core", "RvtDevHarness.Core.csproj")).SetArgDisplayNames("Core.csproj");
            yield return new TestCaseData(Path.Combine("samples", "RvtDevHarness.SampleAddin", "RvtDevHarness.SampleAddin.csproj")).SetArgDisplayNames("SampleAddin.csproj");
            yield return new TestCaseData(Path.Combine("tests", "h1-fixtures", "core", "H1Fixtures.Core", "H1Fixtures.Core.csproj")).SetArgDisplayNames("H1Fixtures.Core.csproj");
            yield return new TestCaseData(Path.Combine("tests", "h1-fixtures", "impl", "H1Fixtures.Impl", "H1Fixtures.Impl.csproj")).SetArgDisplayNames("H1Fixtures.Impl.csproj");
            yield return new TestCaseData(Path.Combine("tests", "h1-fixtures", "impl", "H1Fixtures.ReservedName", "H1Fixtures.ReservedName.csproj")).SetArgDisplayNames("H1Fixtures.ReservedName.csproj");
            yield return new TestCaseData(Path.Combine("tests", "h1-fixtures", "impl", "H1Fixtures.ShimProbe", "H1Fixtures.ShimProbe.csproj")).SetArgDisplayNames("H1Fixtures.ShimProbe.csproj");
        }

        private static XDocument Load(string source)
        {
            var text = source == "SnippetProject const"
                ? DotnetBuildSnippetCompiler.SnippetProject
                : File.ReadAllText(Path.Combine(RepoSource.RepoRoot, source));
            return XDocument.Parse(text);
        }

        [TestCaseSource(nameof(Sources))]
        public void ConfigurationsAndYearGroupsMatchTheSupportedRevitYears(string source)
        {
            var doc = Load(source);
            var configurations = doc.Descendants("Configurations").Select(e => e.Value).FirstOrDefault();
            Assert.That(configurations, Is.Not.Null, source + ": no <Configurations> element.");

            var actual = new HashSet<string>(
                configurations!.Split(';').Select(c => c.Trim()).Where(c => c.StartsWith("Debug R", StringComparison.Ordinal)));
            var expected = new HashSet<string>(ExpectedConfigs);

            Assert.That(
                actual.SetEquals(expected),
                Is.True,
                source + ": Debug R* configurations drifted. Missing: [" + string.Join(", ", expected.Except(actual)) +
                "]; unexpected: [" + string.Join(", ", actual.Except(expected)) + "].");

            foreach (var year in ExpectedYears)
            {
                var condition = "'$(RevitVersion)' == '" + year + "'";
                var groups = doc.Descendants("PropertyGroup")
                    .Where(g => (string?)g.Attribute("Condition") == condition)
                    .ToList();
                Assert.That(groups, Has.Count.EqualTo(1), source + ": expected exactly one PropertyGroup with Condition " + condition + ".");

                var group = groups[0];
                var tfm = group.Element("TargetFramework")?.Value;
                Assert.That(tfm, Is.EqualTo(RevitVersionMap.TfmFor(year)), source + ": TargetFramework for " + year + ".");

                var defines = group.Element("DefineConstants")?.Value ?? string.Empty;
                Assert.That(defines, Does.Contain("R" + year.Substring(2)), source + ": DefineConstants for " + year + ".");
            }
        }
    }
}
