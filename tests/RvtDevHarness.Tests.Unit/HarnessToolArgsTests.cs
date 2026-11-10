using System.IO;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The MCP tool façade is only as good as the CLI argument vectors it builds, and those vectors are
    /// the one place a wrong option name would silently turn into a usage error at runtime. Every builder
    /// is pinned here, both fully populated and with everything optional omitted.
    /// </summary>
    [TestFixture]
    public class HarnessToolArgsTests
    {
        [Test]
        public void Status_WithPidAndVersion_EmitsJsonAndTarget()
        {
            Assert.That(
                HarnessToolArgs.Status(1234, "2024"),
                Is.EqualTo(new[] { "status", "--json", "--pid", "1234", "--revit-version", "2024" }));
        }

        [Test]
        public void Status_WithNoOptions_EmitsOnlyJson()
        {
            Assert.That(HarnessToolArgs.Status(null, null), Is.EqualTo(new[] { "status", "--json" }));
        }

        [Test]
        public void Query_WithEveryOption_EmitsFullVector()
        {
            var args = HarnessToolArgs.Query("doc.Title", new[] { "a", "b" }, 1234, "2024", 20);

            Assert.That(args, Is.EqualTo(new[]
            {
                "query", "doc.Title", "--json", "--using", "a,b", "--timeout", "20", "--pid", "1234", "--revit-version", "2024",
            }));
        }

        [Test]
        public void Query_WithNullOptions_OmitsThem()
        {
            Assert.That(
                HarnessToolArgs.Query("doc.Title", null, null, null, null),
                Is.EqualTo(new[] { "query", "doc.Title", "--json" }));
        }

        [Test]
        public void Query_WithEmptyUsings_OmitsTheUsingOption()
        {
            Assert.That(
                HarnessToolArgs.Query("doc.Title", new string[0], null, null, null),
                Is.EqualTo(new[] { "query", "doc.Title", "--json" }));
        }

        [Test]
        public void Eval_WithTransaction_EmitsTransactionAfterUsings()
        {
            var args = HarnessToolArgs.Eval("doc.Delete(id);", "Cleanup", new[] { "System.IO" }, 7, "2025", 60);

            Assert.That(args, Is.EqualTo(new[]
            {
                "eval", "doc.Delete(id);", "--json", "--using", "System.IO", "--transaction", "Cleanup",
                "--timeout", "60", "--pid", "7", "--revit-version", "2025",
            }));
        }

        [Test]
        public void Eval_WithoutTransaction_OmitsTheTransactionOption()
        {
            Assert.That(
                HarnessToolArgs.Eval("1+1", null, null, null, null, null),
                Is.EqualTo(new[] { "eval", "1+1", "--json" }));
        }

        [Test]
        public void Preview_WithEveryOption_EmitsLabelAndAppendAfterTheTransaction()
        {
            var args = HarnessToolArgs.Preview(
                "doc.Create.NewFamilyInstance(...);", "Add duct", "wide", append: true,
                usings: new[] { "System.IO" }, pid: 7, revitVersion: "2025", timeoutSeconds: 60);

            Assert.That(args, Is.EqualTo(new[]
            {
                "preview", "doc.Create.NewFamilyInstance(...);", "--json", "--using", "System.IO",
                "--transaction", "Add duct", "--label", "wide", "--append",
                "--timeout", "60", "--pid", "7", "--revit-version", "2025",
            }));
        }

        [Test]
        public void Preview_WithoutAppend_OmitsTheAppendFlag()
        {
            Assert.That(
                HarnessToolArgs.Preview("x();", "T", "eval", append: false, usings: null, pid: null, revitVersion: null, timeoutSeconds: null),
                Is.EqualTo(new[] { "preview", "x();", "--json", "--transaction", "T", "--label", "eval" }));
        }

        [Test]
        public void Preview_WithBlankLabel_OmitsTheLabelOption()
        {
            Assert.That(
                HarnessToolArgs.Preview("x();", "T", "  ", append: false, usings: null, pid: null, revitVersion: null, timeoutSeconds: null),
                Is.EqualTo(new[] { "preview", "x();", "--json", "--transaction", "T" }));
        }

        [Test]
        public void PreviewClear_WithEveryOption_EmitsClearBeforeTheTarget()
        {
            Assert.That(
                HarnessToolArgs.PreviewClear(1234, "2024", 30),
                Is.EqualTo(new[] { "preview", "--clear", "--json", "--timeout", "30", "--pid", "1234", "--revit-version", "2024" }));
        }

        [Test]
        public void PreviewClear_WithNoOptions_EmitsOnlyClearAndJson()
        {
            Assert.That(HarnessToolArgs.PreviewClear(null, null, null), Is.EqualTo(new[] { "preview", "--clear", "--json" }));
        }

        [Test]
        public void Run_WithRebuild_UsesReloadRunVerb()
        {
            Assert.That(
                HarnessToolArgs.Run("Demo", rebuild: true, pid: null, revitVersion: null, timeoutSeconds: null),
                Is.EqualTo(new[] { "reload-run", "Demo", "--json" }));
        }

        [Test]
        public void Run_WithoutRebuild_UsesRunVerb()
        {
            Assert.That(
                HarnessToolArgs.Run("Demo", rebuild: false, pid: 5, revitVersion: "2024", timeoutSeconds: 90),
                Is.EqualTo(new[] { "run", "Demo", "--json", "--timeout", "90", "--pid", "5", "--revit-version", "2024" }));
        }

        [Test]
        public void Run_WithEmptyName_OmitsThePositionalName()
        {
            Assert.That(
                HarnessToolArgs.Run("  ", rebuild: false, pid: null, revitVersion: null, timeoutSeconds: null),
                Is.EqualTo(new[] { "run", "--json" }));
        }

        [Test]
        public void Build_WithName_EmitsPositionalNameAndJson()
        {
            Assert.That(HarnessToolArgs.Build("Demo"), Is.EqualTo(new[] { "build", "Demo", "--json" }));
        }

        [Test]
        public void Build_WithoutName_EmitsOnlyJson()
        {
            Assert.That(HarnessToolArgs.Build(null), Is.EqualTo(new[] { "build", "--json" }));
        }

        [Test]
        public void ReloadCore_WithEveryOption_EmitsFullVector()
        {
            Assert.That(
                HarnessToolArgs.ReloadCore(1234, "2024", 45),
                Is.EqualTo(new[] { "reload-core", "--json", "--timeout", "45", "--pid", "1234", "--revit-version", "2024" }));
        }

        [Test]
        public void ReloadCore_WithNoOptions_EmitsOnlyJson()
        {
            Assert.That(HarnessToolArgs.ReloadCore(null, null, null), Is.EqualTo(new[] { "reload-core", "--json" }));
        }

        [Test]
        public void Test_WithFilterAndProject_EmitsBothTokens()
        {
            Assert.That(
                HarnessToolArgs.Test("Foo", "tests\\Foo\\Foo.csproj"),
                Is.EqualTo(new[] { "test", "-filter", "Foo", "-project", "tests\\Foo\\Foo.csproj" }));
        }

        [Test]
        public void Test_WithNullFilterAndProject_EmitsOnlyTheVerb()
        {
            Assert.That(HarnessToolArgs.Test(null, null), Is.EqualTo(new[] { "test" }));
        }

        [Test]
        public void TryValidateTestFilter_WithSemicolon_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("Foo;rm -rf", out _), Is.False);
        }

        [Test]
        public void TryValidateTestFilter_WithDollarParenInjection_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("$(calc)", out _), Is.False);
        }

        [Test]
        public void TryValidateTestFilter_WithNunitExpression_IsAccepted()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("FullyQualifiedName~Foo", out var error), Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void TryValidateTestProject_WithParentTraversal_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject("..\\x", out _), Is.False);
        }

        [Test]
        public void TryValidateTestProject_WithRootedPath_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject(@"C:\x", out _), Is.False);
        }

        [Test]
        public void TryValidateTestProject_WithRelativeCsproj_IsAccepted()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject("tests\\Foo\\Foo.csproj", out var error), Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void TryValidateTestProject_WithTrailingBackslash_IsAccepted()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject("tests\\Foo\\", out var error), Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void TryValidateTestFilter_WithTrailingNewline_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("Foo\n", out var error), Is.False);
            Assert.That(error, Does.Contain("contains characters outside"));
        }

        [Test]
        public void TryValidateTestProject_WithTrailingNewline_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject("tests\\x\n", out var error), Is.False);
            Assert.That(error, Does.Contain("contains characters outside"));
        }

        [TestCase("-project")]
        [TestCase("-x")]
        [TestCase("--filter")]
        [TestCase("  -x")]
        public void TryValidateTestFilter_WithLeadingDash_IsRejected(string filter)
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter(filter, out var error), Is.False);
            Assert.That(error, Does.Contain("harness_test 'filter' must not start with '-'"));
        }

        [TestCase("-filter")]
        [TestCase("-x\\y")]
        [TestCase(" -x")]
        public void TryValidateTestProject_WithLeadingDash_IsRejected(string project)
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject(project, out var error), Is.False);
            Assert.That(error, Does.Contain("harness_test 'project' must not start with '-'"));
        }

        [Test]
        public void TryValidateTestFilter_WithInteriorDash_IsAccepted()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("FullyQualifiedName~Foo-Bar", out var error), Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void TryValidateTestFilter_At200Chars_IsAcceptedAnd201IsRejectedWithALengthMessage()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter(new string('a', 200), out _), Is.True);
            Assert.That(HarnessToolArgs.TryValidateTestFilter(new string('a', 201), out var error), Is.False);
            Assert.That(error, Is.EqualTo("harness_test 'filter' must be at most 200 characters (got 201)."));
        }

        [Test]
        public void TryValidateTestProject_At260Chars_IsAcceptedAnd261IsRejectedWithALengthMessage()
        {
            Assert.That(HarnessToolArgs.TryValidateTestProject(new string('a', 260), out _), Is.True);
            Assert.That(HarnessToolArgs.TryValidateTestProject(new string('a', 261), out var error), Is.False);
            Assert.That(error, Does.StartWith("harness_test 'project' must be 1–260 characters"));
            Assert.That(error, Does.Not.Contain("contains characters outside"));
        }

        [Test]
        public void ErrorMessages_EchoAtMostEightyCharactersOfTheRejectedValue()
        {
            var longFile = new string('x', 100000);
            Assert.That(HarnessToolArgs.TryResolveLogFile(longFile, out _, out var fileError), Is.False);
            Assert.That(fileError, Does.Contain(new string('x', 80) + "…'"));
            Assert.That(fileError!.Length, Is.LessThan(200));

            var badFilter = new string('x', 150) + ";";
            Assert.That(HarnessToolArgs.TryValidateTestFilter(badFilter, out var filterError), Is.False);
            Assert.That(filterError, Does.Contain(new string('x', 80) + "…'"));
            Assert.That(filterError, Does.Not.Contain(new string('x', 81)));

            var badProject = new string('y', 150) + "%";
            Assert.That(HarnessToolArgs.TryValidateTestProject(badProject, out var projectError), Is.False);
            Assert.That(projectError, Does.Contain(new string('y', 80) + "…'"));
            Assert.That(projectError, Does.Not.Contain(new string('y', 81)));
        }

        [Test]
        public void ErrorMessages_EchoAShortRejectedValueInFull()
        {
            Assert.That(HarnessToolArgs.TryValidateTestFilter("Foo;rm", out var error), Is.False);
            Assert.That(error, Does.EndWith(": 'Foo;rm'."));
        }

        [Test]
        public void TryResolveLogFile_WithShimClefCli_ResolveToMappedNames()
        {
            Assert.That(HarnessToolArgs.TryResolveLogFile("shim", out var shimPath, out _), Is.True);
            Assert.That(shimPath, Is.EqualTo(Path.Combine(HarnessToolArgs.ShimLogDir, "shim.clef")));

            Assert.That(HarnessToolArgs.TryResolveLogFile("clef", out var clefPath, out _), Is.True);
            Assert.That(clefPath, Is.EqualTo(Path.Combine(HarnessToolArgs.ShimLogDir, "shim.clef")));

            Assert.That(HarnessToolArgs.TryResolveLogFile("cli", out var cliPath, out _), Is.True);
            Assert.That(cliPath, Is.EqualTo(Path.Combine(HarnessToolArgs.ShimLogDir, "cli.log")));
        }

        [Test]
        public void TryResolveLogFile_WithNull_ReturnsNullResolvedPath()
        {
            Assert.That(HarnessToolArgs.TryResolveLogFile(null, out var path, out var error), Is.True);
            Assert.That(path, Is.Null);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void TryResolveLogFile_WithDotDotTraversal_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryResolveLogFile("..\\..\\x", out _, out _), Is.False);
        }

        [Test]
        public void TryResolveLogFile_WithAbsoluteWindowsPath_IsRejected()
        {
            Assert.That(HarnessToolArgs.TryResolveLogFile(@"C:\Windows\x", out _, out _), Is.False);
        }

        [Test]
        public void Logs_WithEveryOption_EmitsFullVector()
        {
            Assert.That(
                HarnessToolArgs.Logs(120, errorsOnly: true, sinceRun: true, file: @"C:\logs\x.clef"),
                Is.EqualTo(new[] { "logs", "--tail", "120", "--errors", "--since-run", "--file", @"C:\logs\x.clef" }));
        }

        [Test]
        public void Logs_WithDefaultsOff_OmitsFlagsAndFile()
        {
            Assert.That(
                HarnessToolArgs.Logs(null, errorsOnly: false, sinceRun: false, file: null),
                Is.EqualTo(new[] { "logs" }));
        }

        [Test]
        public void Config_WithValidate_EmitsTheValidateFlag()
        {
            Assert.That(HarnessToolArgs.Config(true), Is.EqualTo(new[] { "config", "--validate" }));
        }

        [Test]
        public void Config_WithoutValidate_EmitsOnlyTheVerb()
        {
            Assert.That(HarnessToolArgs.Config(false), Is.EqualTo(new[] { "config" }));
        }
    }
}
