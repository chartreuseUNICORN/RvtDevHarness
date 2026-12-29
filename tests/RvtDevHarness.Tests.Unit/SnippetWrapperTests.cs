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
        public void Preview_WrapsTheBodyInATransactionWithTheSilentRollbackFailurePolicy()
        {
            var code = Preview("DoWork();", "demo");

            Assert.That(code, Does.Contain("No active document for --transaction."));
            Assert.That(code, Does.Contain("using (var t = new Transaction(doc, \"demo\"))"));
            Assert.That(code, Does.Contain("var opts = t.GetFailureHandlingOptions();"));
            Assert.That(code, Does.Contain("opts.SetClearAfterRollback(true);"));
            Assert.That(code, Does.Contain("opts.SetDelayedMiniWarnings(false);"));
            Assert.That(code, Does.Contain("opts.SetFailuresPreprocessor(new __Failures(failures));"));
            Assert.That(code, Does.Contain("t.SetFailureHandlingOptions(opts);"));
            Assert.That(code, Does.Contain("t.Start();"));
            // The body is inserted verbatim, exactly as eval inserts it — same snippet contract (§3).
            Assert.That(code, Does.Contain("DoWork();"));
            Assert.That(code, Does.Contain("var status = t.Commit();"));
        }

        [Test]
        public void Preview_FailurePreprocessor_RecordsRollsBackSilentlyAndDeletesWarnings()
        {
            var code = Preview("DoWork();", "demo");

            Assert.That(code, Does.Contain("private sealed class __Failures : IFailuresPreprocessor"));
            Assert.That(code, Does.Contain("public FailureProcessingResult PreprocessFailures(FailuresAccessor a)"));
            Assert.That(code, Does.Contain("var failures = new List<string>();"));
            Assert.That(code, Does.Contain("m.GetSeverity()"));
            Assert.That(code, Does.Contain("m.GetDescriptionText()"));
            Assert.That(code, Does.Contain("m.GetFailingElementIds()"));
            Assert.That(code, Does.Contain("a.DeleteWarning(m);"));
            Assert.That(code, Does.Contain("FailureSeverity.Error"));
            Assert.That(code, Does.Contain("FailureSeverity.DocumentCorruption"));
            Assert.That(code, Does.Contain("FailureProcessingResult.ProceedWithRollBack"));
            Assert.That(code, Does.Contain("FailureProcessingResult.Continue"));
            // Revit only rolls back silently if failures are cleared before ProceedWithRollBack returns.
            Assert.That(code, Does.Contain("o.SetClearAfterRollback(true);"));
            Assert.That(code, Does.Contain("a.SetFailureHandlingOptions(o);"));
        }

        [Test]
        public void Preview_FailurePreprocessor_UsesIntegerValueOnR23AndValueElsewhere()
        {
            // Revit 2023's ElementId is 32-bit only (no .Value); the scratch project defines R23 for it.
            // The non-R23 line must stay exactly as it was.
            var code = Preview("DoWork();", "demo").Replace("\r\n", "\n");

            const string r23 = "                    foreach (var id in m.GetFailingElementIds()) { ids.Add(id.IntegerValue.ToString()); }";
            const string original = "                    foreach (var id in m.GetFailingElementIds()) { ids.Add(id.Value.ToString()); }";
            Assert.That(code, Does.Contain("#if R23\n" + r23 + "\n#else\n" + original + "\n#endif\n"));
        }

        [Test]
        public void Preview_ReportsARevitRefusalWithTheFixedPrefix()
        {
            var code = Preview("DoWork();", "demo");

            Assert.That(code, Does.Contain("if (status != TransactionStatus.Committed)"));
            Assert.That(code, Does.Contain("result = \"" + SnippetWrapper.RefusedPrefix + " \" + string.Join(\" | \", failures);"));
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
        public void Eval_IsUnchangedByThePreviewAddition()
        {
            var code = Eval("DoWork();", "make walls");

            Assert.That(code, Does.Not.Contain("HarnessPreview"));
            Assert.That(code, Does.Not.Contain("IFailuresPreprocessor"));
            Assert.That(code, Does.Not.Contain("__Failures"));
            Assert.That(code, Does.Not.Contain("SetClearAfterRollback"));
            Assert.That(code, Does.Not.Contain("TransactionStatus"));
            Assert.That(code, Does.Not.Contain(SnippetWrapper.RefusedPrefix));
            Assert.That(code, Does.Not.Contain("failures"));
            // The plain eval wrapper still commits and defaults its result exactly as before.
            Assert.That(code, Does.Contain("t.Commit();"));
            Assert.That(code, Does.Contain("if (result == null) result = \"ok\";"));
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
