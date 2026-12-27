using System;
using NUnit.Framework;
using RvtDevHarness.Cli.Snippets;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class SnippetWrapperTests
    {
        private static string Query(string source, params string[] usings)
            => SnippetWrapper.Generate(source, SnippetKind.Query, usings, null);

        private static string Eval(string source, string? transaction)
            => SnippetWrapper.Generate(source, SnippetKind.Eval, Array.Empty<string>(), transaction);

        private static string Preview(string source, string? transaction)
            => SnippetWrapper.Generate(source, SnippetKind.Preview, Array.Empty<string>(), transaction);

        [Test]
        public void Query_Expression_IsAssignedToResult()
        {
            var code = Query("doc.Title");

            Assert.That(code.Replace("\r\n", "\n"), Does.Contain("result = (\n#line 1 \"agent-snippet.cs\"\ndoc.Title\n#line default\n            );"));
        }

        [Test]
        public void Query_Statements_AreInsertedVerbatim()
        {
            var code = Query("var n = 1;\nresult = n;");

            Assert.That(code, Does.Contain("var n = 1;"));
            Assert.That(code, Does.Contain("result = n;"));
            Assert.That(code, Does.Not.Contain("result = (var n = 1;"));
        }

        [Test]
        public void Query_ExplicitReturn_IsNotTreatedAsAnExpression()
        {
            var code = Query("return doc.Title;");

            Assert.That(code, Does.Contain("return doc.Title;"));
            Assert.That(code, Does.Not.Contain("result = (return"));
        }

        [Test]
        public void Query_DeclaresAndAppliesTheHarnessQueryAttribute()
        {
            var code = Query("doc.Title");

            // Declared INSIDE the snippet assembly on purpose: the shim matches it by full name, so no
            // shared harness assembly is referenced (the hot-load type-identity boundary).
            Assert.That(code, Does.Contain("namespace RvtDevHarness"));
            Assert.That(code, Does.Contain("public sealed class HarnessQueryAttribute : Attribute"));
            Assert.That(code, Does.Contain("[RvtDevHarness.HarnessQuery]"));
        }

        [Test]
        public void Eval_HasNoHarnessQueryAttribute()
        {
            var code = Eval("result = 1;", null);

            Assert.That(code, Does.Not.Contain("HarnessQueryAttribute"));
            Assert.That(code, Does.Not.Contain("[RvtDevHarness.HarnessQuery]"));
        }

        [Test]
        public void Eval_TransactionName_IsEscapedAsACSharpLiteral()
        {
            var code = Eval("DoWork();", "he said \"hi\"\\then\r\nleft");

            Assert.That(code, Does.Contain("new __SnippetRunner(app, false, \"he said \\\"hi\\\"\\\\then\\r\\nleft\", false)"));
        }

        [Test]
        public void Preview_DeclaresAndAppliesTheHarnessPreviewAttributeOnly()
        {
            var code = Preview("DoWork();", "demo");

            // Declared inside the snippet assembly for the same reason the query marker is: the shim
            // matches RvtDevHarness.HarnessPreviewAttribute by full name, so no harness assembly is
            // referenced from hot-loaded code.
            Assert.That(code, Does.Contain("namespace RvtDevHarness"));
            Assert.That(code, Does.Contain("public sealed class HarnessPreviewAttribute : Attribute"));
            Assert.That(code, Does.Contain("[RvtDevHarness.HarnessPreview]"));
            // A preview is not a query: the two markers must never both land on the same type.
            Assert.That(code, Does.Not.Contain("HarnessQueryAttribute"));
            Assert.That(code, Does.Not.Contain("[RvtDevHarness.HarnessQuery]"));
        }

        [Test]
        public void RefusedPrefix_IsTheLiteralTheKernelMatches()
        {
            // The kernel decides the previewed-refused state by matching this exact text; if it changes
            // here it must change there, so the literal is pinned by a test on both sides.
            Assert.That(SnippetWrapper.RefusedPrefix, Is.EqualTo("rvtharness-preview-refused:"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Preview_WithoutATransactionName_IsRefused(string? transaction)
        {
            var ex = Assert.Throws<ArgumentException>(() => Preview("DoWork();", transaction));

            Assert.That(ex!.Message, Does.Contain("--transaction"));
        }

        [Test]
        public void ExtraUsings_AreEmittedAndDefaultsAreNotDuplicated()
        {
            var code = Query("doc.Title", "Autodesk.Revit.DB.Structure", "System.Text", "System.Linq");

            Assert.That(code, Does.Contain("using Autodesk.Revit.DB.Structure;"));
            Assert.That(code, Does.Contain("using System.Text;"));
            var linqCount = code.Split(new[] { "using System.Linq;" }, StringSplitOptions.None).Length - 1;
            Assert.That(linqCount, Is.EqualTo(1));
        }

        [Test]
        public void AlwaysEmitsTheDuckTypedEntryPointAndScopeBindings()
        {
            var code = Query("doc.Title");

            Assert.That(code, Does.Contain("namespace RvtDevHarness.Eval"));
            Assert.That(code, Does.Contain("public sealed class Snippet"));
            Assert.That(code, Does.Contain("public object Execute(UIApplication app)"));
            Assert.That(code, Does.Contain("var uidoc = app.ActiveUIDocument;"));
            Assert.That(code, Does.Contain("var doc = uidoc == null ? null : uidoc.Document;"));
            Assert.That(code, Does.Contain("object result = null;"));
            Assert.That(code, Does.Contain("return result;"));
            // Nullable is disabled in the scratch project, so no directive may leak into the wrapper.
            Assert.That(code, Does.Not.Contain("#nullable"));
        }

        [Test]
        public void FullClassName_MatchesTheGeneratedType()
        {
            Assert.That(SnippetWrapper.FullClassName, Is.EqualTo("RvtDevHarness.Eval.Snippet"));
        }
    }
}
