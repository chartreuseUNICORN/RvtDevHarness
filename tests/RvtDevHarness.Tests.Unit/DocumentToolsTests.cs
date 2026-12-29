using System;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The <c>revit_doc_*</c> tools (WP-DOC): the exact <c>rvtharness doc</c> vectors each builds, and the
    /// "exactly one target" refusal (exit 7) that must happen before the CLI runs. The runner's environment
    /// factory throws and counts, so a refusal that reached the CLI fails loudly, and a valid call is proven to
    /// get past validation (it reaches the factory, which surfaces as exit 1 "Unhandled error").
    /// </summary>
    [TestFixture]
    public class DocumentToolsTests
    {
        private int _factoryCalls;

        private CliToolRunner Runner()
        {
            _factoryCalls = 0;
            return new CliToolRunner(
                repo =>
                {
                    _factoryCalls++;
                    throw new InvalidOperationException("runner must not be called");
                },
                null,
                auditLog: null);
        }

        private static JsonElement Structured(CallToolResult result) => result.StructuredContent!.Value;

        private void AssertRefusedWithoutRunning(CallToolResult result, string expectedMessage)
        {
            Assert.That(_factoryCalls, Is.EqualTo(0), "the CLI environment factory must never be invoked");
            Assert.That(result.IsError, Is.True);
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(7));
            Assert.That(Structured(result).GetProperty("stderr").GetString(), Does.Contain(expectedMessage));
        }

        private void AssertReachedTheRunner(CallToolResult result)
        {
            Assert.That(_factoryCalls, Is.EqualTo(1), "a valid call must reach the CLI");
            Assert.That(Structured(result).GetProperty("exitCode").GetInt32(), Is.EqualTo(1));
        }

        // ---- arg builders ----

        [Test]
        public void List_WithNoOptions_EmitsVerbAndJson()
        {
            Assert.That(DocumentToolArgs.List(null, null), Is.EqualTo(new[] { "doc", "list", "--json" }));
        }

        [Test]
        public void List_WithPidAndTimeout_EmitsTimeoutThenPid()
        {
            Assert.That(
                DocumentToolArgs.List(1234, 20),
                Is.EqualTo(new[] { "doc", "list", "--json", "--timeout", "20", "--pid", "1234" }));
        }

        [Test]
        public void Recent_WithNoOptions_EmitsVerbAndJson()
        {
            Assert.That(DocumentToolArgs.Recent(null, null), Is.EqualTo(new[] { "doc", "recent", "--json" }));
        }

        [Test]
        public void Recent_WithPidAndTimeout_EmitsTimeoutThenPid()
        {
            Assert.That(
                DocumentToolArgs.Recent(42, 5),
                Is.EqualTo(new[] { "doc", "recent", "--json", "--timeout", "5", "--pid", "42" }));
        }

        [Test]
        public void Open_WithPath_EmitsPath()
        {
            Assert.That(
                DocumentToolArgs.Open(@"C:\m\a.rvt", null, null, null),
                Is.EqualTo(new[] { "doc", "open", "--json", "--path", @"C:\m\a.rvt" }));
        }

        [Test]
        public void Open_WithIndexPidAndTimeout_EmitsFullVector()
        {
            Assert.That(
                DocumentToolArgs.Open(null, 2, 1234, 600),
                Is.EqualTo(new[] { "doc", "open", "--json", "--index", "2", "--timeout", "600", "--pid", "1234" }));
        }

        [Test]
        public void Build_Open_RelativePath_IsNotRewrittenByTheBuilder()
        {
            Assert.That(
                DocumentToolArgs.Open(@"models\a.rvt", null, null, null),
                Is.EqualTo(new[] { "doc", "open", "--json", "--path", @"models\a.rvt" }));
        }

        [Test]
        public void Switch_WithTitle_EmitsTitle()
        {
            Assert.That(
                DocumentToolArgs.Switch(null, "a", null, null),
                Is.EqualTo(new[] { "doc", "switch", "--json", "--title", "a" }));
        }

        [Test]
        public void Switch_WithPathPidAndTimeout_EmitsFullVector()
        {
            Assert.That(
                DocumentToolArgs.Switch(@"C:\m\a.rvt", null, 7, 30),
                Is.EqualTo(new[] { "doc", "switch", "--json", "--path", @"C:\m\a.rvt", "--timeout", "30", "--pid", "7" }));
        }

        [Test]
        public void Close_WithPath_EmitsPath()
        {
            Assert.That(
                DocumentToolArgs.Close(@"C:\m\b.rvt", null, null, null),
                Is.EqualTo(new[] { "doc", "close", "--json", "--path", @"C:\m\b.rvt" }));
        }

        [Test]
        public void Close_WithTitlePidAndTimeout_EmitsFullVector()
        {
            Assert.That(
                DocumentToolArgs.Close(null, "b", 9, 10),
                Is.EqualTo(new[] { "doc", "close", "--json", "--title", "b", "--timeout", "10", "--pid", "9" }));
        }

        [Test]
        public void Builders_NeverEmitRevitVersion()
        {
            var all = new[]
            {
                DocumentToolArgs.List(1, 1), DocumentToolArgs.Recent(1, 1), DocumentToolArgs.Open("p", null, 1, 1),
                DocumentToolArgs.Switch(null, "t", 1, 1), DocumentToolArgs.Close("p", null, 1, 1),
            };
            foreach (var args in all)
            {
                Assert.That(args, Has.No.Member("--revit-version"));
            }
        }

        // ---- exactly-one validation ----

        [Test]
        public void Open_WithNeitherPathNorIndex_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocOpen(runner, null, null);

            AssertRefusedWithoutRunning(result, "revit_doc_open needs exactly one of 'path' or 'index'.");
        }

        [Test]
        public void Open_WithBothPathAndIndex_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocOpen(runner, @"C:\m\a.rvt", 1);

            AssertRefusedWithoutRunning(result, "revit_doc_open needs exactly one of 'path' or 'index'.");
        }

        [Test]
        public void Open_WithABlankPathAndNoIndex_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocOpen(runner, "   ", null);

            AssertRefusedWithoutRunning(result, "revit_doc_open needs exactly one of 'path' or 'index'.");
        }

        [Test]
        public void Switch_WithNeitherPathNorTitle_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocSwitch(runner, null, null);

            AssertRefusedWithoutRunning(result, "revit_doc_switch needs exactly one of 'path' or 'title'.");
        }

        [Test]
        public void Switch_WithBothPathAndTitle_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocSwitch(runner, @"C:\m\a.rvt", "a");

            AssertRefusedWithoutRunning(result, "revit_doc_switch needs exactly one of 'path' or 'title'.");
        }

        [Test]
        public void Close_WithNeitherPathNorTitle_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocClose(runner, null, null);

            AssertRefusedWithoutRunning(result, "revit_doc_close needs exactly one of 'path' or 'title'.");
        }

        [Test]
        public void Close_WithBothPathAndTitle_ReturnsExitSevenWithoutRunning()
        {
            var runner = Runner();

            var result = DocumentTools.RevitDocClose(runner, @"C:\m\b.rvt", "b");

            AssertRefusedWithoutRunning(result, "revit_doc_close needs exactly one of 'path' or 'title'.");
        }

        // ---- absolute-path rule (audit M4) ----

        [TestCase(@"models\a.rvt")]
        [TestCase("a.rvt")]
        [TestCase(@"C:a.rvt")]
        [TestCase(@"\m\a.rvt")]
        [TestCase(@"..\a.rvt")]
        public void RelativePath_ReturnsExitSevenWithoutRunning_OnEveryPathTool(string path)
        {
            var runner = Runner();
            AssertRefusedWithoutRunning(DocumentTools.RevitDocOpen(runner, path, null), "path must be absolute");

            runner = Runner();
            AssertRefusedWithoutRunning(DocumentTools.RevitDocSwitch(runner, path, null), "path must be absolute");

            runner = Runner();
            AssertRefusedWithoutRunning(DocumentTools.RevitDocClose(runner, path, null), "path must be absolute");
        }

        [TestCase(@"C:\m\a.rvt")]
        [TestCase(@"\\srv\share\a.rvt")]
        public void AbsolutePath_ReachesTheRunner(string path)
        {
            AssertReachedTheRunner(DocumentTools.RevitDocOpen(Runner(), path, null));
            AssertReachedTheRunner(DocumentTools.RevitDocSwitch(Runner(), path, null));
        }

        [Test]
        public void Open_WithOnlyIndex_PassesValidationAndReachesTheRunner()
        {
            var runner = Runner();

            AssertReachedTheRunner(DocumentTools.RevitDocOpen(runner, null, 1));
        }

        [Test]
        public void Switch_WithOnlyTitle_PassesValidationAndReachesTheRunner()
        {
            var runner = Runner();

            AssertReachedTheRunner(DocumentTools.RevitDocSwitch(runner, null, "a"));
        }

        [Test]
        public void Close_WithOnlyPath_PassesValidationAndReachesTheRunner()
        {
            var runner = Runner();

            AssertReachedTheRunner(DocumentTools.RevitDocClose(runner, @"C:\m\b.rvt", null));
        }

        [Test]
        public void List_AlwaysReachesTheRunner()
        {
            var runner = Runner();

            AssertReachedTheRunner(DocumentTools.RevitDocList(runner));
        }
    }
}
