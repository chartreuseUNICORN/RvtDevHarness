using System;
using NUnit.Framework;
using RvtDevHarness.Core;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The core's run/query/eval handler: body parsing and the <see cref="HotLoadOutcome"/> → wire
    /// response mapping. The mapping is asserted field by field because it must stay byte-identical to
    /// what <c>HarnessEventHandler.BuiltInRunWork</c> produced before the kernel/core split — the CLI
    /// (and its canary check) reads every one of these fields.
    /// </summary>
    [TestFixture]
    public class RunHandlerTests
    {
        [Test]
        public void Handle_WellFormedButNotARunRequest_UsesTheExactTransportMessage()
        {
            var kernel = new FakeHarnessKernel();
            var body = new PipeRequest { Op = Ops.Ping, Id = "p9" }.Encode();

            var error = RunHandler.Handle(kernel, Ops.Run, body, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("malformed request: expected a run/query/eval request"));
            Assert.That(error.Id, Is.EqualTo("p9"), "the parsed id is still the id of the reply");
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [TestCase("")]
        [TestCase("not json at all")]
        [TestCase("{\"op\":")]
        public void Handle_UnparseableBody_IsAMalformedRequestErrorNotAThrow(string body)
        {
            var kernel = new FakeHarnessKernel();

            var response = RunHandler.Handle(kernel, Ops.Run, body, null);

            var error = response as ErrorResponse;
            Assert.That(error, Is.Not.Null, "got: " + response.Encode());
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Does.StartWith("malformed request: "));
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void Handle_TheTransportsOpOverridesTheBodys()
        {
            var kernel = new FakeHarnessKernel();
            // A body claiming "run" arriving on the /query path must be dispatched and echoed as "query".
            var body = new RunRequest { Op = Ops.Run, Id = "x", AssemblyPath = "a.dll", FullClassName = "C" }.Encode();

            var result = RunHandler.Handle(kernel, Ops.Query, body, null) as RunResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Op, Is.EqualTo(Ops.Query));
            Assert.That(kernel.LastOpLabel, Is.EqualTo(Ops.Query));
        }

        [Test]
        public void Shape_Success_MapsEveryFieldOntoTheRunResult()
        {
            var outcome = new HotLoadOutcome
            {
                Success = true,
                Ok = true,
                Message = "Title=Project1",
                RevitResultName = "Succeeded",
                Stamp = "s1",
                DurationMs = 42,
                AlcLeaks = 0,
                ImplFolder = @"C:\tmp\x",
            };

            var result = RunHandler.Shape(Ops.Query, outcome) as RunResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Op, Is.EqualTo(Ops.Query));
            Assert.That(result.Ok, Is.True);
            Assert.That(result.RevitResult, Is.EqualTo("Succeeded"));
            Assert.That(result.Message, Is.EqualTo("Title=Project1"));
            Assert.That(result.Stamp, Is.EqualTo("s1"));
            Assert.That(result.DurationMs, Is.EqualTo(42));
            Assert.That(result.AlcLeaks, Is.EqualTo(0));
            Assert.That(result.TempFolder, Is.EqualTo(@"C:\tmp\x"));

            // The dispatcher/transport stamps the id; the core deliberately leaves it alone.
            Assert.That(result.Id, Is.EqualTo(string.Empty));
        }

        [Test]
        public void Shape_Success_WithNoStamp_SendsAnEmptyStringNotNull()
        {
            var result = RunHandler.Shape(Ops.Run, new HotLoadOutcome { Success = true, Stamp = null }) as RunResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Stamp, Is.EqualTo(string.Empty));
        }

        [Test]
        public void Shape_Success_WithAlcLeaks_ReportsThemVerbatim()
        {
            var result = RunHandler.Shape(Ops.Run, new HotLoadOutcome { Success = true, AlcLeaks = 3 }) as RunResultResponse;

            Assert.That(result!.AlcLeaks, Is.EqualTo(3), "a pinned old context is stale code, and must reach the CLI");
        }

        [Test]
        public void Shape_Success_WithNoOp_FallsBackToRun()
        {
            var result = RunHandler.Shape(string.Empty, new HotLoadOutcome { Success = true }) as RunResultResponse;

            Assert.That(result!.Op, Is.EqualTo(Ops.Run));
        }

        [Test]
        public void Shape_Failure_BecomesAnErrorResponseKeepingCodeMessageAndStack()
        {
            var outcome = new HotLoadOutcome
            {
                Success = false,
                ErrorCode = ErrorCodes.GateClosed,
                Message = "the transaction gate is closed",
                Stack = "at CommandInvoker.Invoke()",
                Ok = false,
            };

            var error = RunHandler.Shape(Ops.Eval, outcome) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo("gate-closed"));
            Assert.That(error.Message, Is.EqualTo("the transaction gate is closed"));
            Assert.That(error.Stack, Is.EqualTo("at CommandInvoker.Invoke()"));
        }

        [Test]
        public void Shape_Failure_WithNoErrorCode_DefaultsToException()
        {
            var error = RunHandler.Shape(Ops.Run, new HotLoadOutcome { Success = false, Message = "boom" }) as ErrorResponse;

            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
        }

        [Test]
        public void Shape_NullOutcome_IsAnErrorNotANullReference()
        {
            var error = RunHandler.Shape(Ops.Run, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
        }

        [Test]
        public void Handle_LoadFailure_ReachesTheClientAsTheKernelsErrorCode()
        {
            var kernel = new FakeHarnessKernel
            {
                HotLoadResult = new HotLoadOutcome
                {
                    Success = false,
                    ErrorCode = ErrorCodes.LoadFailed,
                    Message = @"Failed to load 'C:\impl\Sample.dll': not found",
                    Stack = "at ImplLoader.Load()",
                },
            };
            var body = new RunRequest { Op = Ops.Run, Id = "r1", AssemblyPath = @"C:\impl\Sample.dll", FullClassName = "C" }.Encode();

            var error = RunHandler.Handle(kernel, Ops.Run, body, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.LoadFailed));
            Assert.That(error.Message, Is.EqualTo(@"Failed to load 'C:\impl\Sample.dll': not found"));
            Assert.That(error.Stack, Is.EqualTo("at ImplLoader.Load()"));
        }

        [Test]
        public void Handle_DefaultTimeout_IsTheProtocolsWhenTheBodyOmitsIt()
        {
            var kernel = new FakeHarnessKernel();
            var body = new RunRequest { Op = Ops.Run, Id = "r1", AssemblyPath = "a.dll", FullClassName = "C" }.Encode();

            RunHandler.Handle(kernel, Ops.Run, body, null);

            Assert.That(kernel.LastTimeoutMs, Is.EqualTo(120000));
        }
    }
}
