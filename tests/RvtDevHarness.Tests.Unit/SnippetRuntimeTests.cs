using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Compiles and RUNS the generated wrapper against <see cref="FakeRevitApi"/>, then reads its answer as the CLI does:
    /// what an agent is told must match what happened to the model.
    /// </summary>
    [TestFixture]
    public class SnippetRuntimeTests
    {
        private sealed class Outcome
        {
            public FakeRevitApi.Run Run { get; set; } = null!;
            public PipeClientResult Result { get; set; } = null!;
            public SnippetFeedback Feedback { get; set; } = null!;
            public SnippetDiagnostic Only => Feedback.Diagnostics.Single();
        }

        private static Outcome Execute(
            SnippetKind kind, string source, string? transaction = "T", bool rollBackOnWarning = false, Action<dynamic>? prepare = null)
        {
            var run = FakeRevitApi.Execute(SnippetWrapper.Generate(source, kind, null, transaction, rollBackOnWarning), prepare);

            // What the shim makes of a return value and of an exception.
            var result = new PipeClientResult();
            if (run.Thrown != null)
            {
                result.ExitCode = ExitCodes.Failure;
                result.Error = new ErrorResponse { Code = ErrorCodes.Exception, Message = run.Thrown.Message, Stack = run.Thrown.ToString() };
            }
            else if (kind == SnippetKind.Preview)
            {
                result.Preview = new PreviewResultResponse { State = "awaiting-human", Message = ResultSerializer.ToMessage(run.Value) };
            }
            else
            {
                result.Result = new RunResultResponse { Ok = true, Message = ResultSerializer.ToMessage(run.Value) };
            }

            Assert.That((int)run.App.Application.Listeners, Is.Zero, "an event handler was left behind");
            Assert.That((List<string>)run.Doc.Dialogs, Is.Empty, "Revit would have shown a dialog");
            return new Outcome { Run = run, Result = result, Feedback = SnippetFeedback.FromResult(kind, result, source) };
        }

        [Test]
        public void Eval_AnEarlyReturn_StillCommits()
        {
            var o = Execute(SnippetKind.Eval, "doc.Add();\nif (doc.Title != null) return \"early\";\nresult = 1;");
            Assert.That((int)o.Run.Doc.Elements, Is.EqualTo(1));
            Assert.That(o.Result.Result!.Message, Is.EqualTo("early"));
            Assert.That(o.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(o.Feedback.Diagnostics, Is.Empty);
        }

        [Test]
        public void Eval_AnErrorAtCommit_FailsTheCallAndKeepsNothing()
        {
            var o = Execute(SnippetKind.Eval, "doc.Add(); doc.Post(\"warning\", \"slightly off axis\", 5); doc.Post(\"error\", \"Can't make wall\", 7);");
            Assert.That((int)o.Run.Doc.Elements, Is.Zero);
            Assert.That(o.Result.Error!.Message, Does.Contain("Can't make wall"));
            Assert.That(o.Result.Error.Stack, Does.Not.Contain(SnippetFeedback.DetailsMarker));
            Assert.That(o.Feedback.Change, Is.EqualTo("rolled_back"));
            Assert.That(o.Feedback.Diagnostics.Select(d => d.Severity), Is.EqualTo(new[] { "error", "warning" }), "the reason comes first");
            Assert.That(o.Feedback.Diagnostics[0].Stage, Is.EqualTo("revit"));
            Assert.That(o.Feedback.Diagnostics[0].Transaction, Is.EqualTo("T"));
            Assert.That(o.Feedback.Diagnostics[0].ElementIds, Is.EqualTo(new[] { 7L }));
        }

        [Test]
        public void Eval_Warnings_AreReportedOncePerKindAndTheChangeIsKept()
        {
            var o = Execute(SnippetKind.Eval, "doc.Add(); for (var i = 1; i <= 3; i++) doc.Post(\"warning\", \"overlap\", i); result = \"done\";");
            Assert.That((int)o.Run.Doc.Elements, Is.EqualTo(1));
            Assert.That((List<string>)o.Run.Doc.Warnings, Has.Count.EqualTo(3), "the user still sees them in the model");
            Assert.That(o.Result.Result!.Message, Is.EqualTo("done"));
            Assert.That(o.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(o.Only.Severity, Is.EqualTo("warning"));
            Assert.That(o.Only.Count, Is.EqualTo(3));
            Assert.That(o.Only.ElementIds, Is.EqualTo(new[] { 1L, 2L, 3L }));
            Assert.That(o.Feedback.Total, Is.EqualTo(3));
        }

        [Test]
        public void Eval_OnWarningRollback_UndoesTheChangeAndFails()
        {
            var o = Execute(SnippetKind.Eval, "doc.Add(); doc.Post(\"warning\", \"overlap\", 1);", rollBackOnWarning: true);
            Assert.That((int)o.Run.Doc.Elements, Is.Zero);
            Assert.That(o.Feedback.Change, Is.EqualTo("rolled_back"));
            Assert.That(o.Result.Error!.Message, Does.Contain("overlap"));
        }

        [Test]
        public void Eval_AnException_NamesTheLineAndSurvivesARollbackThatThrows()
        {
            var o = Execute(
                SnippetKind.Eval, "doc.Add();\nvar s = (string)null;\nresult = s.Length;", prepare: doc => doc.RollBackThrows = true);
            Assert.That((int)o.Run.Doc.Elements, Is.Zero);
            Assert.That(o.Feedback.Change, Is.EqualTo("rolled_back"));
            Assert.That(o.Only.Stage, Is.EqualTo("exception"));
            Assert.That(o.Only.Code, Is.EqualTo("NullReferenceException"));
            Assert.That(o.Only.Line, Is.EqualTo(3));
            Assert.That(o.Only.Source, Is.EqualTo("result = s.Length;"));
        }

        private const string OwnTransaction =
            "using (var t = new Transaction(doc, \"mine\")) {{ t.Start(); doc.Add(); {0} t.Commit(); }}\nresult = \"done\";";

        [Test]
        public void Eval_ATransactionTheSnippetOpened_IsWatchedToo()
        {
            var clean = Execute(SnippetKind.Eval, string.Format(OwnTransaction, string.Empty), transaction: null);
            Assert.That(clean.Feedback.Change, Is.EqualTo("kept"));

            var warned = Execute(SnippetKind.Eval, string.Format(OwnTransaction, "doc.Post(\"warning\", \"overlap\", 1);"), transaction: null);
            Assert.That(warned.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(warned.Only.Transaction, Is.EqualTo("mine"));

            var refused = Execute(SnippetKind.Eval, string.Format(OwnTransaction, "doc.Post(\"error\", \"no\", 1);"), transaction: null);
            Assert.That((int)refused.Run.Doc.Elements, Is.Zero);
            Assert.That(refused.Result.Error, Is.Not.Null, "the snippet ignored the status; the call must still fail");
            Assert.That(refused.Feedback.Change, Is.EqualTo("rolled_back"));
        }

        [Test]
        public void Eval_AnExceptionAfterTheSnippetsOwnCommit_SaysPartWasKept()
        {
            var o = Execute(
                SnippetKind.Eval, string.Format(OwnTransaction, string.Empty) + "\nthrow new InvalidOperationException(\"late\");", transaction: null);
            Assert.That((int)o.Run.Doc.Elements, Is.EqualTo(1));
            Assert.That(o.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(o.Feedback.Next, Does.Contain("WAS kept"));
        }

        [Test]
        public void Eval_ThatChangesNothing_SaysSo()
        {
            foreach (var transaction in new[] { null, "T" })
            {
                var o = Execute(SnippetKind.Eval, "result = 5;", transaction);
                Assert.That(o.Result.Result!.Message, Is.EqualTo("5"));
                Assert.That(o.Feedback.Change, Is.EqualTo("none"));
            }
        }

        [Test]
        public void Eval_AChangeOutsideATransaction_ReportsRevitsOwnMessage()
        {
            var o = Execute(SnippetKind.Eval, "doc.Add();", transaction: null);
            Assert.That(o.Only.Message, Is.EqualTo("Modification of the document is forbidden."));
            Assert.That(o.Feedback.Change, Is.EqualTo("none"));
        }

        [Test]
        public void Query_ReturnsItsValue_AndNamesTheLineOfAnExceptionInsideALazySequence()
        {
            Assert.That(Execute(SnippetKind.Query, "doc.Title", null).Result.Result!.Message, Is.EqualTo("Project1"));

            var o = Execute(SnippetKind.Query, "var zero = 0;\nreturn new[] { 1 }\n  .Select(x => x / zero);", null);
            Assert.That(o.Only.Code, Is.EqualTo("DivideByZeroException"));
            Assert.That(o.Only.Line, Is.EqualTo(3));
            Assert.That(o.Feedback.Change, Is.EqualTo("none"));
        }

        private const string LazyTransaction =
            "return new[] { 1 }.Select(i => { using (var t = new Transaction(doc, \"m\")) { t.Start(); doc.Add(); " +
            "doc.Post(\"warning\", \"overlap\", 1); t.Commit(); } return i; });";

        [Test]
        public void Eval_ALazyResultThatEditsTheModel_IsWatched()
        {
            var o = Execute(SnippetKind.Eval, LazyTransaction, transaction: null);
            Assert.That((int)o.Run.Doc.Elements, Is.EqualTo(1));
            Assert.That(o.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(o.Only.Message, Is.EqualTo("overlap"));
        }

        [Test]
        public void Eval_ALazyResult_RunsInsideTheTransaction()
        {
            var edits = Execute(SnippetKind.Eval, "return new[] { 1, 2 }.Select(i => { doc.Add(); return i; });");
            Assert.That((int)edits.Run.Doc.Elements, Is.EqualTo(2));
            Assert.That(edits.Feedback.Change, Is.EqualTo("kept"));

            var throws = Execute(SnippetKind.Eval, "var zero = 0; doc.Add(); return new[] { 1 }.Select(i => i / zero);");
            Assert.That((int)throws.Run.Doc.Elements, Is.Zero);
            Assert.That(throws.Feedback.Change, Is.EqualTo("rolled_back"));
        }

        [Test]
        public void Preview_AChangeInAnotherDocument_IsReportedAsKept()
        {
            const string edit = "using (var t = new Transaction(doc.Other, \"o\")) { t.Start(); doc.Other.Add(); t.Commit(); } result = 1;";
            Assert.That(Execute(SnippetKind.Preview, "doc.Add(); result = 1;").Feedback.Change, Is.EqualTo("none"));

            var other = Execute(SnippetKind.Preview, edit);
            Assert.That(other.Feedback.Change, Is.EqualTo("kept"));
            Assert.That(other.Result.Preview!.Message, Is.EqualTo("1"));
            Assert.That(other.Feedback.Next, Does.Contain("another open document"));
        }

        [Test]
        public void Preview_TheShimCouldNotUndo_IsNotReportedAsNothingKept()
        {
            var result = new PipeClientResult
            {
                ExitCode = ExitCodes.Failure,
                Error = new ErrorResponse { Code = ErrorCodes.Exception, Message = "preview group was not rolled back; nothing registered" },
            };
            var feedback = SnippetFeedback.FromResult(SnippetKind.Preview, result, "doc.Add();");
            Assert.That(feedback.Change, Is.EqualTo("unknown"));
            Assert.That(feedback.Next, Does.StartWith("It is not known"));
        }

        [TestCase(false, "none")]
        [TestCase(true, "unknown")]
        public void Eval_ALostConnection_IsUnknown_ButARefusedOneIsNot(bool mayHaveRun, string change)
        {
            var result = new PipeClientResult { ExitCode = ExitCodes.NoShimPipe, MayHaveRun = mayHaveRun };
            Assert.That(SnippetFeedback.FromResult(SnippetKind.Eval, result, "x").Change, Is.EqualTo(change));
        }

        [Test]
        public void Preview_WithNoWarning_ReturnsExactlyWhatTheSnippetReturned()
        {
            var o = Execute(SnippetKind.Preview, "doc.Add(); return \"ok then\";");
            Assert.That(o.Run.Value, Is.EqualTo("ok then"));
        }

        [Test]
        public void Preview_WarningsAreReported()
        {
            var o = Execute(SnippetKind.Preview, "doc.Add(); doc.Post(\"warning\", \"overlap\", 1); result = \"made it\";");
            Assert.That(o.Result.Preview!.Message, Is.EqualTo("made it"));
            Assert.That(o.Only.Severity, Is.EqualTo("warning"));
        }

        [Test]
        public void Preview_ARefusal_KeepsThePrefixTheKernelMatches_AndCarriesTheDetails()
        {
            const string source = "doc.Add(); doc.Post(\"error\", \"a | b\", 7);";
            var run = FakeRevitApi.Execute(SnippetWrapper.Generate(source, SnippetKind.Preview, null, "T"));
            var text = (string)run.Value!;
            Assert.That(text, Does.StartWith(SnippetWrapper.RefusedPrefix + " Error: a | b [7] | " + SnippetFeedback.DetailsMarker));

            // The core splits a refusal on " | " into the failure list.
            var preview = new PreviewResultResponse { State = "previewed-refused", Message = text };
            preview.Failures.AddRange(text.Substring(SnippetWrapper.RefusedPrefix.Length).Split(new[] { " | " }, StringSplitOptions.None).Select(p => p.Trim()));
            var feedback = SnippetFeedback.FromResult(SnippetKind.Preview, new PipeClientResult { Preview = preview }, source);

            Assert.That(preview.Failures, Has.None.Contains(SnippetFeedback.DetailsMarker));
            Assert.That(preview.Message, Does.Not.Contain(SnippetFeedback.DetailsMarker));
            Assert.That(feedback.Diagnostics.Single().Message, Is.EqualTo("a | b"));
            Assert.That(feedback.Next, Does.StartWith("Nothing was kept"));
        }
    }
}
