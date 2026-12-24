using System;
using NUnit.Framework;
using RvtDevHarness.Core;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The core's op table, driven Revit-free (the core's sources are link-compiled into this project;
    /// the "UIApplication" crosses <see cref="IHarnessKernel.Dispatch"/> as an opaque object, so nothing
    /// here needs Revit). What these tests pin down: the three run-shaped ops all reach the same handler,
    /// everything else is an honest error with a stable message, and NOTHING escapes as an exception —
    /// a throw on a transport thread would drop the client's connection instead of answering it.
    /// </summary>
    [TestFixture]
    public class CoreRouterTests
    {
        private static string RunBody(string op = Ops.Run, string id = "r1") => new RunRequest
        {
            Op = op,
            Id = id,
            AssemblyPath = @"C:\impl\Sample.dll",
            FullClassName = "Sample.Command",
            TimeoutMs = 5000,
        }.Encode();

        // A GraphOps for routing tests that never build: the writer factory throws if anything starts one.
        private static RvtDevHarness.Core.Graph.GraphOps IdleGraph(FakeHarnessKernel kernel) =>
            new RvtDevHarness.Core.Graph.GraphOps(
                new RvtDevHarness.Core.Graph.KernelGraphDispatcher(kernel),
                () => throw new InvalidOperationException("the writer factory must not run here"),
                new RvtDevHarness.Core.Graph.DeltaJournal(),
                RvtDevHarness.Core.Graph.GraphBuildOptions.Default);

        private static HarnessCore StartedCore(FakeHarnessKernel kernel)
        {
            var core = new HarnessCore();
            core.Start(kernel);
            return core;
        }

        [Test]
        public void ContractVersion_IsTheCompiledInProtocolConstant()
        {
            Assert.That(new HarnessCore().ContractVersion, Is.EqualTo(ProtocolConstants.ContractVersion));
        }

        [TestCase(Ops.Run)]
        [TestCase(Ops.Query)]
        [TestCase(Ops.Eval)]
        public void Route_RunQueryEval_ReachTheRunHandlerAndEchoTheOp(string op)
        {
            var kernel = new FakeHarnessKernel
            {
                HotLoadResult = new HotLoadOutcome { Success = true, Ok = true, Message = "ok" },
            };
            var core = StartedCore(kernel);

            var response = core.HandleRequest(op, RunBody(Ops.Run), null);

            Assert.That(kernel.DispatchCalls, Is.EqualTo(1));
            Assert.That(kernel.InvokeCalls, Is.EqualTo(1));
            var result = response as RunResultResponse;
            Assert.That(result, Is.Not.Null, "expected a run result, got: " + response.Encode());

            // The op the TRANSPORT supplied wins over the body's ("run" in every case above).
            Assert.That(result!.Op, Is.EqualTo(op));
            Assert.That(kernel.LastOpLabel, Is.EqualTo(op));
        }

        [Test]
        public void Route_Preview_ReachesThePreviewHandler()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);
            var body = new PreviewRequest
            {
                Id = "p1",
                AssemblyPath = @"C:\impl\Preview.dll",
                FullClassName = "Preview.Command",
                TimeoutMs = 9000,
                Label = "north",
            }.Encode();

            var response = core.HandleRequest(Ops.Preview, body, null);

            Assert.That(kernel.LastOpLabel, Is.EqualTo(Ops.Preview));
            Assert.That(kernel.PreviewCalls, Is.EqualTo(1));
            Assert.That(kernel.InvokeCalls, Is.Zero, "a preview is a dry run, never the ordinary invoke path");
            Assert.That(response, Is.InstanceOf<PreviewResultResponse>(), "got: " + response.Encode());
        }

        [Test]
        public void Route_PreviewClear_ReachesThePreviewHandler()
        {
            var kernel = new FakeHarnessKernel { ClearResult = true };
            var core = StartedCore(kernel);
            var body = new PipeRequest { Op = Ops.PreviewClear, Id = "c1" }.Encode();

            var response = core.HandleRequest(Ops.PreviewClear, body, null);

            Assert.That(kernel.LastOpLabel, Is.EqualTo(Ops.PreviewClear));
            Assert.That(kernel.ClearCalls, Is.EqualTo(1));
            Assert.That(kernel.PreviewCalls, Is.Zero);
            Assert.That(response, Is.InstanceOf<RunResultResponse>(), "got: " + response.Encode());
        }

        /// <summary>
        /// Companion to the transport-side regression in <c>HttpRoutingTests</c>: the body the CLI
        /// actually posts for <c>preview --clear</c> is RUN-shaped (empty assembly fields) with
        /// op "preview-clear". The core has to serve that byte-for-byte body, whether Parse hands it
        /// back bare or as a RunRequest - both are a <see cref="PipeRequest"/>, and a clear only ever
        /// needs its id.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Route_PreviewClear_ServesTheRunShapedBodyTheCliPosts(bool somethingWasPending)
        {
            var kernel = new FakeHarnessKernel { ClearResult = somethingWasPending };
            var core = StartedCore(kernel);
            var body = new RunRequest
            {
                Id = "abcd1234",
                Op = Ops.PreviewClear,
                AssemblyPath = string.Empty,
                FullClassName = string.Empty,
                TimeoutMs = 30000,
            }.Encode();

            var raw = core.HandleRequest(Ops.PreviewClear, body, null);
            var response = raw as RunResultResponse;

            Assert.That(response, Is.Not.Null, "got: " + raw.Encode());
            Assert.That(response!.Ok, Is.True);
            Assert.That(response.Op, Is.EqualTo(Ops.PreviewClear));
            Assert.That(kernel.ClearCalls, Is.EqualTo(1));
            Assert.That(
                response.Message,
                Is.EqualTo(somethingWasPending ? "pending change set cleared" : "nothing was pending"));
            Assert.That(kernel.InvokeCalls, Is.Zero, "a clear loads nothing");
            Assert.That(kernel.PreviewCalls, Is.Zero);
        }

        [Test]
        public void Route_PassesThroughTheRequestsPathClassAndTimeout()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            core.HandleRequest(Ops.Query, RunBody(Ops.Query, "req-42"), null);

            Assert.That(kernel.LastRequestId, Is.EqualTo("req-42"));
            Assert.That(kernel.LastTimeoutMs, Is.EqualTo(5000));
            Assert.That(kernel.LastAssemblyPath, Is.EqualTo(@"C:\impl\Sample.dll"));
            Assert.That(kernel.LastFullClassName, Is.EqualTo("Sample.Command"));

            // The impl's returned object graph belongs to the impl's load context: the core hands the
            // kernel no formatter of its own, so the kernel's ResultSerializer stays the one formatter.
            Assert.That(kernel.LastFormatReturnedWasNull, Is.True);

            // The UIApplication crosses opaquely; the core must pass it on untouched.
            Assert.That(kernel.LastUiApp, Is.SameAs(kernel.UiApp));
        }

        [Test]
        public void Route_ForwardsOnQueuedToTheKernelDispatch()
        {
            var kernel = new FakeHarnessKernel { InvokeOnQueued = true };
            var core = StartedCore(kernel);
            var acks = 0;

            core.HandleRequest(Ops.Run, RunBody(), () => acks++);

            Assert.That(kernel.OnQueuedCalls, Is.EqualTo(1));
            Assert.That(acks, Is.EqualTo(1), "the transport's ack callback must reach the dispatcher unchanged");
        }

        [Test]
        public void Route_UnknownOp_IsAnErrorWithTheExactMessage()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            var error = core.HandleRequest("frobnicate", RunBody(), null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("unknown op 'frobnicate'"));
            Assert.That(kernel.DispatchCalls, Is.Zero, "an unknown op must never reach the UI thread");
        }

        [TestCase(Ops.Ping)]
        [TestCase(Ops.CoreReload)]
        [TestCase("")]
        public void Route_KernelOwnedAndEmptyOps_AreTreatedAsUnknown(string op)
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            var error = core.HandleRequest(op, RunBody(), null) as ErrorResponse;

            Assert.That(error, Is.Not.Null, "ping/core-reload are the kernel's to answer, never the core's");
            Assert.That(error!.Message, Is.EqualTo("unknown op '" + op + "'"));
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void CoreStatus_ReturnsOkCoreResultWithDescribeKeys()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            var response = core.HandleRequest("core.status", "{}", null);

            var result = response as CoreResultResponse;
            Assert.That(result, Is.Not.Null, "got: " + response.Encode());
            Assert.That(result!.Op, Is.EqualTo("core.status"));
            Assert.That(result.Ok, Is.True);
            var data = (System.Collections.Generic.Dictionary<string, object?>)JsonCodec.Parse(result.Data)!;
            Assert.That(data.Keys, Is.EquivalentTo(new[]
            {
                "coreVersion", "startedUtc", "requestsHandled", "lastOp", "contractVersion",
            }));
            Assert.That(kernel.DispatchCalls, Is.Zero, "core.status is read-only and never reaches the UI thread");
        }

        [TestCase("core.nope")]
        [TestCase("core.")]
        [TestCase("core.Status")]
        [TestCase("Core.status")]
        [TestCase("CORE.STATUS")]
        [TestCase("core.reload")]
        [TestCase("core.status ")]
        [TestCase("core.status/x")]
        [TestCase("core..")]
        public void Route_UnknownCoreNames_AreUnknownOp(string op)
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            var error = core.HandleRequest(op, "{}", null) as ErrorResponse;

            Assert.That(error, Is.Not.Null, "'" + op + "' must not resolve to a handler");
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("unknown op '" + op + "'"));
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void CoreOpNames_AreExactlyStatusTheDocOpsAndTheGraphOps_AndSatisfyTheNameRule()
        {
            var kernel = new FakeHarnessKernel();
            var router = new CoreRouter(kernel, new CoreStatus(), IdleGraph(kernel));

            Assert.That(router.CoreOpNames, Is.EquivalentTo(new[]
            {
                "status", "doc.list", "doc.recent", "doc.open", "doc.switch", "doc.close",
                "graph.build", "graph.status", "graph.cancel",
            }));

            foreach (var name in router.CoreOpNames)
            {
                Assert.That(name.Length, Is.InRange(1, 64), name);
                Assert.That(name[0], Is.Not.EqualTo('.'), name);
                Assert.That(name, Does.Not.Contain(".."), name);
                Assert.That(name, Is.Not.EqualTo("reload"));
                foreach (var c in name)
                {
                    var ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
                    Assert.That(ok, Is.True, "char '" + c + "' in '" + name + "'");
                }
            }
        }

        [Test]
        public void CoreDocList_IsRoutedThroughDispatch_WithOnQueued()
        {
            var session = new DocFakeSession().Add("a", @"C:\m\a.rvt", active: true);
            var kernel = new FakeHarnessKernel { UiApp = session, InvokeOnQueued = true };
            var core = StartedCore(kernel);
            var queued = 0;

            var result = core.HandleRequest("core.doc.list", "{\"v\":2,\"op\":\"core.doc.list\",\"id\":\"d1\",\"timeoutMs\":60000}", () => queued++)
                as CoreResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.True);
            Assert.That(result.Op, Is.EqualTo("core.doc.list"));
            var data = (System.Collections.Generic.Dictionary<string, object?>)JsonCodec.Parse(result.Data)!;
            Assert.That(data["count"], Is.EqualTo(1L));
            Assert.That(kernel.DispatchCalls, Is.EqualTo(1));
            Assert.That(kernel.LastRequestId, Is.EqualTo("d1"));
            Assert.That(kernel.LastTimeoutMs, Is.EqualTo(60000L));
            Assert.That(queued, Is.EqualTo(1), "the router hands the transport's onQueued to the doc op");
        }

        [TestCase("core.doc.open", "{\"path\":\"C:\\\\m\\\\a.rvt\"}")]
        [TestCase("core.doc.switch", "{\"title\":\"a\"}")]
        [TestCase("core.doc.close", "{\"title\":\"a\"}")]
        public void CoreDocMutatingOps_AreGateClosed_WhenTheKernelGateIsClosed(string op, string body)
        {
            // FakeHarnessKernel's gate is always closed.
            var session = new DocFakeSession().Add("a", @"C:\m\a.rvt", active: true);
            var kernel = new FakeHarnessKernel { UiApp = session };
            var core = StartedCore(kernel);

            var error = core.HandleRequest(op, body, null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.GateClosed));
            Assert.That(session.Calls, Is.Empty);
        }

        [Test]
        public void CoreDocRecent_DoesNotDispatch()
        {
            // Audit M5: a fake reader, so this routing test never reads the real user's Revit.ini.
            var kernel = new FakeHarnessKernel();
            var readerCalls = 0;
            var router = new CoreRouter(kernel, new CoreStatus(), IdleGraph(kernel), version =>
            {
                readerCalls++;
                return new RvtDevHarness.Core.Docs.RecentFileSnapshot { RevitVersion = version };
            });

            var result = router.Route("core.doc.recent", "{}", null) as CoreResultResponse;

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.True);
            Assert.That(result.Op, Is.EqualTo("core.doc.recent"));
            Assert.That(readerCalls, Is.EqualTo(1), "the injected reader, not the real Revit.ini, answered");
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [TestCase("core.doc")]
        [TestCase("core.doc.")]
        [TestCase("core.Doc.list")]
        [TestCase("core.doc.LIST")]
        [TestCase("core.doc.save")]
        public void CoreDoc_UnregisteredShapes_AreUnknownOps(string op)
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            var error = core.HandleRequest(op, "{}", null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Message, Is.EqualTo("unknown op '" + op + "'"));
            Assert.That(kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void CoreStatus_CountsItself()
        {
            var core = StartedCore(new FakeHarnessKernel());

            long Count()
            {
                var result = (CoreResultResponse)core.HandleRequest("core.status", "{}", null);
                var data = (System.Collections.Generic.Dictionary<string, object?>)JsonCodec.Parse(result.Data)!;
                return Convert.ToInt64(data["requestsHandled"]);
            }

            var first = Count();
            var second = Count();

            Assert.That(second, Is.EqualTo(first + 1));
        }

        [Test]
        public void Route_WhenTheKernelThrows_ReturnsAnErrorResponseInsteadOfThrowing()
        {
            var kernel = new FakeHarnessKernel
            {
                DispatchThrows = new InvalidOperationException("kernel exploded"),
            };
            var core = StartedCore(kernel);

            var error = core.HandleRequest(Ops.Run, RunBody(), null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("kernel exploded"));
            Assert.That(error.Stack, Does.Contain("InvalidOperationException"));
        }

        [Test]
        public void Route_WhenInvokeHotLoadedThrowsOnTheUiThread_IsStillAnErrorResponse()
        {
            var kernel = new FakeHarnessKernel
            {
                InvokeThrows = new NotSupportedException("hot load exploded"),
            };
            var core = StartedCore(kernel);

            var error = core.HandleRequest(Ops.Eval, RunBody(Ops.Eval), null) as ErrorResponse;

            Assert.That(error, Is.Not.Null);
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(error.Message, Is.EqualTo("hot load exploded"));
        }

        [Test]
        public void Start_LogsThroughTheKernel_AndTouchesNothingElse()
        {
            var kernel = new FakeHarnessKernel();

            var core = StartedCore(kernel);

            Assert.That(core, Is.Not.Null);
            Assert.That(kernel.LogCalls, Has.Exactly(1).Contains("core started"));
            Assert.That(kernel.DispatchCalls, Is.Zero, "Start runs at add-in startup: no document, no dispatch");
            Assert.That(kernel.InvokeCalls, Is.Zero);
        }

        [Test]
        public void HandleRequest_AfterStop_IsAnErrorNotANullReference()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            core.Stop();
            var error = core.HandleRequest(Ops.Run, RunBody(), null) as ErrorResponse;

            Assert.That(error, Is.Not.Null, "a stopped core must answer, not throw");
            Assert.That(error!.Code, Is.EqualTo(ErrorCodes.NoCore));
            Assert.That(kernel.DispatchCalls, Is.Zero);
            Assert.That(kernel.LogCalls, Has.Exactly(1).Contains("core stopped"));
        }

        [Test]
        public void Stop_IsIdempotentAndSafeBeforeStart()
        {
            var core = new HarnessCore();

            Assert.DoesNotThrow(() => core.Stop());
            Assert.DoesNotThrow(() => core.Stop());
            Assert.That(core.HandleRequest(Ops.Run, RunBody(), null), Is.InstanceOf<ErrorResponse>());
        }

        [Test]
        public void DescribeStatus_ReturnsAFreshDictionaryEveryCall()
        {
            var core = StartedCore(new FakeHarnessKernel());

            var first = core.DescribeStatus();
            var second = core.DescribeStatus();

            Assert.That(second, Is.Not.SameAs(first),
                "the kernel keeps ping's copy alive; sharing the bag would pin the core's load context");

            // Mutating the caller's copy must not be visible to the next caller.
            first["injected"] = "x";
            Assert.That(core.DescribeStatus().ContainsKey("injected"), Is.False);
        }

        [Test]
        public void DescribeStatus_CarriesExactlyTheDeclaredKeys()
        {
            var core = StartedCore(new FakeHarnessKernel());

            var status = core.DescribeStatus();

            Assert.That(status.Keys, Is.EquivalentTo(new[]
            {
                "coreVersion", "startedUtc", "requestsHandled", "lastOp", "contractVersion",
            }));
            Assert.That(status["coreVersion"], Is.EqualTo("0.2.0"));
            Assert.That(status["contractVersion"], Is.EqualTo((long)ProtocolConstants.ContractVersion));
            Assert.That(status["startedUtc"], Is.Not.EqualTo(string.Empty));
            Assert.That(DateTime.Parse((string)status["startedUtc"]!).Kind, Is.Not.EqualTo(DateTimeKind.Unspecified));
        }

        [Test]
        public void DescribeStatus_CountsEveryRoutedRequestAndRecordsTheLastOp()
        {
            var kernel = new FakeHarnessKernel();
            var core = StartedCore(kernel);

            Assert.That(core.DescribeStatus()["requestsHandled"], Is.EqualTo(0L));

            core.HandleRequest(Ops.Run, RunBody(), null);
            core.HandleRequest("nonsense", RunBody(), null);   // failures count too
            core.HandleRequest(Ops.Query, RunBody(Ops.Query), null);

            var status = core.DescribeStatus();
            Assert.That(status["requestsHandled"], Is.EqualTo(3L));
            Assert.That(status["lastOp"], Is.EqualTo(Ops.Query));
        }
    }
}
