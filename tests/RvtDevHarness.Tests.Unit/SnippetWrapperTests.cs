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

        [Test]
        public void Query_Expression_IsAssignedToResult()
        {
            var code = Query("doc.Title");

            Assert.That(code, Does.Contain("result = (doc.Title);"));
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
        public void Eval_WithoutTransaction_InsertsBodyVerbatimAndDoesNotOpenATransaction()
        {
            var code = Eval("result = 1;", null);

            Assert.That(code, Does.Contain("result = 1;"));
            Assert.That(code, Does.Not.Contain("new Transaction("));
        }

        [Test]
        public void Eval_WithTransaction_WrapsStartCommitAndDefaultsResult()
        {
            var code = Eval("DoWork();", "make walls");

            Assert.That(code, Does.Contain("No active document for --transaction."));
            Assert.That(code, Does.Contain("using (var t = new Transaction(doc, \"make walls\"))"));
            Assert.That(code, Does.Contain("t.Start();"));
            Assert.That(code, Does.Contain("DoWork();"));
            Assert.That(code, Does.Contain("t.Commit();"));
            Assert.That(code, Does.Contain("if (result == null) result = \"ok\";"));
        }

        [Test]
        public void Eval_TransactionName_IsEscapedAsACSharpLiteral()
        {
            var code = Eval("DoWork();", "he said \"hi\"\\then\r\nleft");

            Assert.That(code, Does.Contain("new Transaction(doc, \"he said \\\"hi\\\"\\\\then\\r\\nleft\")"));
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
