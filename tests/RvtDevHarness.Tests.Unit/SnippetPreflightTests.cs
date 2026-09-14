using NUnit.Framework;
using RvtDevHarness.Cli.Snippets;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class SnippetPreflightTests
    {
        [TestCase("doc.Save();", "Save(")]
        [TestCase("doc.SaveAs(path, opts);", "SaveAs(")]
        [TestCase("doc.SynchronizeWithCentral(a, b);", "SynchronizeWithCentral")]
        public void ForbiddenInBothKinds(string source, string token)
        {
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Eval), Has.Some.Contains(token));
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Query), Has.Some.Contains(token));
        }

        [Test]
        public void SaveWithWhitespaceBeforeParen_IsStillCaught()
        {
            Assert.That(SnippetPreflight.Check("doc.Save ();", SnippetKind.Eval), Is.Not.Empty);
        }

        // C# allows whitespace around the member access as well as before the paren, so a pattern
        // anchored on the literal "doc.Save(" would wave "doc . Save ()" straight through.
        [TestCase("doc . Save ();", "Save(")]
        [TestCase("doc	.	SaveAs (path, opts);", "SaveAs(")]
        public void WhitespaceAroundTheMemberAccess_IsStillCaughtForBothKinds(string source, string token)
        {
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Eval), Has.Some.Contains(token));
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Query), Has.Some.Contains(token));
        }

        [TestCase("using (var t = new Transaction(doc, \"x\")) { }", "Transaction")]
        [TestCase("var s = new SubTransaction(doc);", "SubTransaction")]
        [TestCase("var g = new TransactionGroup(doc);", "TransactionGroup")]
        // Delete is matched on the MEMBER, not on the Document receiver, so any receiver is caught.
        [TestCase("Document.Delete(id);", "Delete(")]
        [TestCase("doc.Delete(id);", "Delete(")]
        [TestCase("someOtherThing . Delete (id);", "Delete(")]
        public void ForbiddenInQueryOnly(string source, string token)
        {
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Query), Has.Some.Contains(token));
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Eval), Is.Empty);
        }

        // A read-only query has no business reaching a member by name at run time: that is exactly how a
        // "query" would call Save, open a Transaction, or poke the shim's own gate.
        [TestCase("var m = typeof(Document).GetMethod(\"Save\");", "GetMethod(")]
        [TestCase("m.Invoke(doc, null);", "Invoke(")]
        [TestCase("dynamic d = doc;", "dynamic")]
        public void ReflectionIsForbiddenInQueryOnly(string source, string token)
        {
            var problems = SnippetPreflight.Check(source, SnippetKind.Query);

            Assert.That(problems, Has.Some.Contains(token));
            Assert.That(problems, Has.Some.Contains("may not use reflection"));
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Eval), Is.Empty,
                "eval is gated by the human-controlled transaction gate, so reflection stays available there");
        }

        [Test]
        public void SubTransactionDoesNotAlsoTripThePlainTransactionRule()
        {
            var problems = SnippetPreflight.Check("new SubTransaction(doc);", SnippetKind.Query);

            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0], Does.Contain("SubTransaction"));
        }

        // The harness owns the preview's TransactionGroup; a snippet that opened its own could assimilate
        // or commit around the rollback that makes a dry run a dry run.
        [TestCase("var g = new TransactionGroup(doc);")]
        [TestCase("using (var g = new TransactionGroup(doc, \"x\")) { g.Assimilate(); }")]
        public void PreviewRefusesTransactionGroup(string source)
        {
            var problems = SnippetPreflight.Check(source, SnippetKind.Preview);

            Assert.That(problems, Has.Some.Contains("TransactionGroup"));
            Assert.That(problems, Has.Some.Contains(
                "The harness owns the preview's TransactionGroup; a snippet may not open its own."));
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Eval), Is.Empty);
        }

        // A preview IS an eval, dry-run: same snippet contract (design §3), so the snippet's own
        // Transaction is required rather than forbidden, and the query-only refusals do not apply.
        [TestCase("using (var t = new Transaction(doc, \"x\")) { t.Start(); t.Commit(); }")]
        [TestCase("var s = new SubTransaction(doc);")]
        [TestCase("doc.Delete(id);")]
        [TestCase("var m = typeof(Document).GetMethod(\"Rename\");")]
        [TestCase("dynamic d = doc;")]
        public void PreviewAllowsWhatQueryRefuses(string source)
        {
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Preview), Is.Empty);
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Query), Is.Not.Empty);
        }

        // Saving is never the harness's to do, on any verb — a preview does not get an exception.
        [TestCase("doc.Save();", "Save(")]
        [TestCase("doc.SaveAs(path, opts);", "SaveAs(")]
        [TestCase("doc.SynchronizeWithCentral(a, b);", "SynchronizeWithCentral")]
        public void PreviewStillRefusesSaveAndSync(string source, string token)
        {
            Assert.That(SnippetPreflight.Check(source, SnippetKind.Preview), Has.Some.Contains(token));
        }

        [Test]
        public void CleanPreview_HasNoProblems()
        {
            Assert.That(
                SnippetPreflight.Check("Wall.Create(doc, line, levelId, false);", SnippetKind.Preview),
                Is.Empty);
        }

        [Test]
        public void CaseSensitive_LowercaseSaveIsNotRefused()
        {
            Assert.That(SnippetPreflight.Check("thing.save();", SnippetKind.Eval), Is.Empty);
        }

        [Test]
        public void CleanQuery_HasNoProblems()
        {
            Assert.That(SnippetPreflight.Check("doc.Title", SnippetKind.Query), Is.Empty);
        }

        [Test]
        public void EmptySource_HasNoProblems()
        {
            Assert.That(SnippetPreflight.Check(string.Empty, SnippetKind.Query), Is.Empty);
        }
    }
}
