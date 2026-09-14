using System;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Core;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The Revit-free stand-in for the core's <c>PreviewCapturerFactory</c>, compiled ONLY into this
    /// test project. <c>PreviewHandler.cs</c> is link-compiled here (the pattern every Revit-free
    /// core/shim source follows) and it constructs its capturer through this factory precisely so that
    /// the real, Revit-typed <c>ChangeSetCapture</c> — which cannot compile in a project with no Revit
    /// reference — is never named from a linked source. The core assembly compiles its own version of
    /// this type; this one hands back an inert capturer so the handler's routing and shaping can be
    /// driven without Revit.
    /// </summary>
    internal static class PreviewCapturerFactory
    {
        internal static IPreviewCapturer Create() => new InertPreviewCapturer();
    }

    /// <summary>A capturer that records nothing; the kernel is faked, so it is never called.</summary>
    internal sealed class InertPreviewCapturer : IPreviewCapturer
    {
        public void CaptureAfter(object document, PreviewChangeIds ids) { }

        public void CaptureBefore(object document, PreviewChangeIds ids) { }

        public PreviewCaptureResult Result { get; } = new PreviewCaptureResult();
    }
}

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The core's change-preview handler: body parsing, what it hands the kernel, and the
    /// <see cref="PreviewOutcome"/> → wire mapping. The mapping is asserted field by field because the
    /// CLI's preview printer and the MCP tools read every one of these fields; nothing here decides
    /// anything about the dry run itself, which is the kernel's (type-based) business.
    /// </summary>
    [TestFixture]
    public class PreviewHandlerTests
    {
        private static string PreviewBody(string id = "p1", string label = "north", bool append = false)
            => new PreviewRequest
            {
                Id = id,
                AssemblyPath = @"C:\impl\Preview.dll",
                FullClassName = "Preview.Command",
                TimeoutMs = 7000,
                Label = label,
                Append = append,
            }.Encode();

        private static PreviewOutcome SuccessOutcome()
        {
            return new PreviewOutcome
            {
                Invocation = new HotLoadOutcome
                {
                    Success = true,
                    Ok = true,
                    Message = "created 2 walls",
                    Stamp = "2026-09-14T10:00:00Z",
                    DurationMs = 1234,
                    AlcLeaks = 2,
                },
                ChangeSetId = "cs-7",
                State = "awaiting-human",
                OptionIndex = 1,
                OptionCount = 3,
                Ids = new PreviewChangeIds
                {
                    Added = new long[] { 1, 2, 3 },
                    Modified = new long[] { 4, 5 },
                    Deleted = new long[] { 6 },
                },
                Capture = new PreviewCaptureResult
                {
                    Mesh = new PreviewMesh { TriangleCount = 42, OverlayMode = "drawn" },
                    Summary = new Dictionary<string, object?>
                    {
                        ["elements"] = new List<Dictionary<string, object?>>
                        {
                            new Dictionary<string, object?> { ["id"] = 1L, ["kind"] = "added" },
                        },
                    },
                },
            };
        }

        // --- Shape ------------------------------------------------------------------------------

        [Test]
        public void Shape_Success_MapsEveryFieldOntoThePreviewResult()
        {
            var result = PreviewHandler.Shape("north", SuccessOutcome()) as PreviewResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.ChangeSetId, Is.EqualTo("cs-7"));
            Assert.That(result.State, Is.EqualTo("awaiting-human"));
            Assert.That(result.Label, Is.EqualTo("north"), "the label comes from the request, not the outcome");
            Assert.That(result.OptionIndex, Is.EqualTo(1));
            Assert.That(result.OptionCount, Is.EqualTo(3));
            Assert.That(result.Added, Is.EqualTo(3));
            Assert.That(result.Modified, Is.EqualTo(2));
            Assert.That(result.Deleted, Is.EqualTo(1));
            Assert.That(result.Overlay, Is.EqualTo("drawn"));
            Assert.That(result.Triangles, Is.EqualTo(42));
            Assert.That(result.Elements, Has.Count.EqualTo(1));
            Assert.That(result.Elements[0]["kind"], Is.EqualTo("added"));
            Assert.That(result.Message, Is.EqualTo("created 2 walls"));
            Assert.That(result.Stamp, Is.EqualTo("2026-09-14T10:00:00Z"));
            Assert.That(result.DurationMs, Is.EqualTo(1234));
            Assert.That(result.AlcLeaks, Is.EqualTo(2));
            Assert.That(result.Failures, Is.Empty, "a clean dry run has no failures to report");
        }

        [Test]
        public void Shape_WithNoCapture_FallsBackToNoneAndEmptyLists()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = true },
                State = "previewed-empty",
            };

            var result = PreviewHandler.Shape(string.Empty, outcome) as PreviewResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.State, Is.EqualTo("previewed-empty"));
            Assert.That(result.Overlay, Is.EqualTo("none"));
            Assert.That(result.Triangles, Is.Zero);
            Assert.That(result.Added, Is.Zero);
            Assert.That(result.Elements, Is.Empty);
            Assert.That(result.Stamp, Is.EqualTo(string.Empty), "a null stamp goes on the wire as empty, not null");
        }

        [Test]
        public void Shape_WithNoMesh_ReadsTheOverlayModeAndTriangleCountOutOfTheSummary()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = true },
                State = "awaiting-human",
                Capture = new PreviewCaptureResult
                {
                    Mesh = null,
                    Summary = new Dictionary<string, object?>
                    {
                        ["overlay"] = "skipped",
                        ["triangles"] = 0L,
                    },
                },
            };

            var result = PreviewHandler.Shape("big", outcome) as PreviewResultResponse;

            Assert.That(result!.Overlay, Is.EqualTo("skipped"));
            Assert.That(result.Triangles, Is.Zero);
        }

        [Test]
        public void Shape_WithAGarbledElementsBag_DegradesToAnEmptyListInsteadOfThrowing()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = true },
                State = "awaiting-human",
                Capture = new PreviewCaptureResult
                {
                    Summary = new Dictionary<string, object?> { ["elements"] = "not a list at all" },
                },
            };

            var result = PreviewHandler.Shape("x", outcome) as PreviewResultResponse;

            Assert.That(result, Is.Not.Null, "a transport thread must answer, not throw");
            Assert.That(result!.Elements, Is.Empty);
        }

        [Test]
        public void Shape_Refused_SplitsTheWrappersFailureLinesOutOfTheMessage()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome
                {
                    Success = true,
                    Message = "rvtharness-preview-refused: Error: walls overlap [12345] | Error: joins failed",
                },
                State = "previewed-refused",
                ChangeSetId = "cs-9",
            };

            var result = PreviewHandler.Shape("clash", outcome) as PreviewResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.State, Is.EqualTo("previewed-refused"));
            Assert.That(result.Failures, Is.EqualTo(new[]
            {
                "Error: walls overlap [12345]",
                "Error: joins failed",
            }));
            Assert.That(result.Message, Does.StartWith("rvtharness-preview-refused:"),
                "the raw message is still echoed; the split list is presentation on top of it");
        }

        [Test]
        public void Shape_RefusedWithNothingAfterThePrefix_IsAnEmptyFailureList()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = true, Message = "rvtharness-preview-refused: " },
                State = "previewed-refused",
            };

            var result = PreviewHandler.Shape("x", outcome) as PreviewResultResponse;

            Assert.That(result!.Failures, Is.Empty);
        }

        [Test]
        public void Shape_NonRefusedStateCarryingThePrefix_IsLeftAlone()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = true, Message = "rvtharness-preview-refused: nope" },
                State = "awaiting-human",
            };

            var result = PreviewHandler.Shape("x", outcome) as PreviewResultResponse;

            Assert.That(result!.Failures, Is.Empty,
                "the kernel decides the state; the prefix alone must not manufacture failures");
        }

        [Test]
        public void Shape_FailedInvocation_BecomesAnErrorResponseKeepingCodeMessageAndStack()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome
                {
                    Success = false,
                    ErrorCode = ErrorCodes.NotAPreview,
                    Message = "type is not marked [RvtDevHarness.HarnessPreview]",
                    Stack = "at Something()",
                },
                State = "error",
            };

            var error = PreviewHandler.Shape("x", outcome) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NotAPreview));
            Assert.That(error.Message, Is.EqualTo("type is not marked [RvtDevHarness.HarnessPreview]"));
            Assert.That(error.Stack, Is.EqualTo("at Something()"));
        }

        [Test]
        public void Shape_FailedInvocationWithNoCode_StillCarriesAnErrorCode()
        {
            var outcome = new PreviewOutcome
            {
                Invocation = new HotLoadOutcome { Success = false, Message = "boom" },
            };

            var error = PreviewHandler.Shape("x", outcome) as ErrorResponse;

            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
        }

        [Test]
        public void Shape_NullOutcome_IsAnErrorNotANullReference()
        {
            var error = PreviewHandler.Shape("x", null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.Contain("preview"));
        }

        // --- Handle: preview --------------------------------------------------------------------

        [Test]
        public void Handle_Preview_DispatchesWithTheRequestsIdTimeoutPathClassAndLabel()
        {
            var kernel = new FakeHarnessKernel { PreviewResult = SuccessOutcome() };

            var response = PreviewHandler.Handle(kernel, Ops.Preview, PreviewBody("p-42", "north", true), null);

            Assert.That(kernel.DispatchCalls, Is.EqualTo(1));
            Assert.That(kernel.LastOpLabel, Is.EqualTo(Ops.Preview));
            Assert.That(kernel.LastRequestId, Is.EqualTo("p-42"));
            Assert.That(kernel.LastTimeoutMs, Is.EqualTo(7000));
            Assert.That(kernel.PreviewCalls, Is.EqualTo(1));
            Assert.That(kernel.LastAssemblyPath, Is.EqualTo(@"C:\impl\Preview.dll"));
            Assert.That(kernel.LastFullClassName, Is.EqualTo("Preview.Command"));
            Assert.That(kernel.LastPreviewLabel, Is.EqualTo("north"));
            Assert.That(kernel.LastPreviewAppend, Is.True);
            Assert.That(kernel.LastCapturer, Is.Not.Null, "the core supplies the capture, the kernel calls it");
            Assert.That(kernel.LastUiApp, Is.SameAs(kernel.UiApp), "the UIApplication crosses opaquely");

            var result = response as PreviewResultResponse;
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Label, Is.EqualTo("north"));
        }

        [Test]
        public void Handle_Preview_ForwardsOnQueuedToTheKernelDispatch()
        {
            var kernel = new FakeHarnessKernel { InvokeOnQueued = true };
            var acks = 0;

            PreviewHandler.Handle(kernel, Ops.Preview, PreviewBody(), () => acks++);

            Assert.That(acks, Is.EqualTo(1));
        }

        [TestCase("")]
        [TestCase("not json at all")]
        [TestCase("{\"op\":")]
        public void Handle_UnparseableBody_IsAMalformedRequestErrorNotAThrow(string body)
        {
            var kernel = new FakeHarnessKernel();

            var error = PreviewHandler.Handle(kernel, Ops.Preview, body, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.StartWith("malformed request: "));
            Assert.That(kernel.DispatchCalls, Is.Zero, "a body that will not parse must never reach the UI thread");
        }

        [Test]
        public void Handle_WellFormedButNotAPreviewRequest_IsRefusedWithTheExactMessage()
        {
            var kernel = new FakeHarnessKernel();
            var body = new RunRequest { Op = Ops.Run, Id = "r9" }.Encode();

            var error = PreviewHandler.Handle(kernel, Ops.Preview, body, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Message, Is.EqualTo("malformed request: expected a preview request"));
            Assert.That(error.Id, Is.EqualTo("r9"), "the parsed id is still the id of the reply");
            Assert.That(kernel.DispatchCalls, Is.Zero);
            Assert.That(kernel.PreviewCalls, Is.Zero);
        }

        // --- Handle: preview-clear --------------------------------------------------------------

        [Test]
        public void Handle_PreviewClear_WhenSomethingWasPending_SaysSo()
        {
            var kernel = new FakeHarnessKernel { ClearResult = true };
            var body = new PipeRequest { Op = Ops.PreviewClear, Id = "c1" }.Encode();

            var result = PreviewHandler.Handle(kernel, Ops.PreviewClear, body, null) as RunResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Op, Is.EqualTo(Ops.PreviewClear));
            Assert.That(result.Ok, Is.True);
            Assert.That(result.RevitResult, Is.EqualTo("Succeeded"));
            Assert.That(result.Message, Is.EqualTo("pending change set cleared"));
            Assert.That(kernel.ClearCalls, Is.EqualTo(1));
            Assert.That(kernel.LastOpLabel, Is.EqualTo(Ops.PreviewClear));
            Assert.That(kernel.LastRequestId, Is.EqualTo("c1"));
            Assert.That(kernel.PreviewCalls, Is.Zero, "clearing must never run a dry run");
        }

        [Test]
        public void Handle_PreviewClear_WhenNothingWasPending_IsStillASuccess()
        {
            var kernel = new FakeHarnessKernel { ClearResult = false };
            var body = new PipeRequest { Op = Ops.PreviewClear, Id = "c2" }.Encode();

            var result = PreviewHandler.Handle(kernel, Ops.PreviewClear, body, null) as RunResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.True, "clearing nothing is not an error");
            Assert.That(result.Message, Is.EqualTo("nothing was pending"));
            Assert.That(kernel.ClearCalls, Is.EqualTo(1));
        }

        [Test]
        public void Handle_PreviewClear_WithAPreviewShapedBody_StillOnlyClears()
        {
            // The op the TRANSPORT supplied wins: a body cannot relabel itself into a dry run.
            var kernel = new FakeHarnessKernel();

            PreviewHandler.Handle(kernel, Ops.PreviewClear, PreviewBody("p1"), null);

            Assert.That(kernel.ClearCalls, Is.EqualTo(1));
            Assert.That(kernel.PreviewCalls, Is.Zero);
        }
    }
}
