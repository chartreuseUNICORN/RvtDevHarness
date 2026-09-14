using System;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The core's half of run/query/eval: parse the body, dispatch the hot-load onto the UI thread through
    /// the kernel, and shape the kernel's <see cref="HotLoadOutcome"/> into a wire response.
    ///
    /// Everything that decides anything stays in the kernel. This type does not load, does not gate-check,
    /// does not touch Revit, and never looks at the body's own "op" field to pick a code path — the
    /// <c>op</c> the transport passed in is authoritative and is used as a LABEL only (log line, response
    /// echo). The transaction gate is still decided on the loaded TYPE inside the kernel's CommandInvoker.
    /// </summary>
    internal static class RunHandler
    {
        /// <summary>
        /// Handles one run/query/eval request. Runs on a transport thread; the actual work runs inside
        /// <see cref="IHarnessKernel.Dispatch"/> on the UI thread. Exceptions are the caller's
        /// (<see cref="CoreRouter"/>) to catch.
        /// </summary>
        internal static PipeResponse Handle(IHarnessKernel kernel, string op, string requestJson, Action? onQueued)
        {
            PipeRequest parsed;
            try
            {
                parsed = PipeRequest.Parse(requestJson ?? string.Empty);
            }
            catch (Exception ex)
            {
                // Same shape the HTTP transport emitted for an unparseable body, with no id to stamp.
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: " + ex.Message,
                };
            }

            var request = parsed as RunRequest;
            if (request == null)
            {
                // Verbatim the message HttpServer used for a well-formed payload that is not a run
                // request, so the CLI's user-facing text does not change with the kernel/core split.
                return new ErrorResponse
                {
                    Id = parsed.Id,
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: expected a run/query/eval request",
                };
            }

            // The transport's op wins over the body's: a body cannot relabel itself as a different verb.
            request.Op = op ?? string.Empty;

            // Copy into locals so the dispatched closure cannot observe a mutated request object.
            var assemblyPath = request.AssemblyPath;
            var fullClassName = request.FullClassName;
            var opLabel = request.Op;

            // formatReturned is null: the kernel's own ResultSerializer is the default formatter, exactly
            // as the built-in path used it. Passing a core-owned delegate here would hand an impl-context
            // object graph to core code, and the contract says such a formatter must retain nothing.
            return kernel.Dispatch(
                opLabel,
                request.Id,
                request.TimeoutMs,
                app => Shape(opLabel, kernel.InvokeHotLoaded(assemblyPath, fullClassName, app, null)),
                onQueued);
        }

        /// <summary>
        /// Maps one <see cref="HotLoadOutcome"/> onto the wire response, field for field as
        /// <c>HarnessEventHandler.BuiltInRunWork</c> did before the split. Pure and static so it is
        /// unit-testable without a kernel, a dispatcher or Revit.
        ///
        /// The response <c>Id</c> is deliberately NOT set here: the UI-thread handler stamps it from the
        /// work item and the transport overwrites it with the id of the connection the reply is written
        /// on, so a value set here would be discarded anyway.
        /// </summary>
        internal static PipeResponse Shape(string op, HotLoadOutcome? outcome)
        {
            if (outcome == null)
            {
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "the kernel returned no outcome for '" + (op ?? string.Empty) + "'.",
                };
            }

            if (!outcome.Success)
            {
                return new ErrorResponse
                {
                    Code = string.IsNullOrEmpty(outcome.ErrorCode) ? ErrorCodes.Exception : outcome.ErrorCode!,
                    Message = outcome.Message,
                    Stack = outcome.Stack,
                };
            }

            return new RunResultResponse
            {
                // Echo the op the request arrived under ("run" / "query" / "eval") so the CLI can tell
                // which verb a result answers. It is a label only: the gate decision was made type-side
                // in the kernel's CommandInvoker and never from this string.
                Op = string.IsNullOrEmpty(op) ? Ops.Run : op,
                Ok = outcome.Ok,
                RevitResult = outcome.RevitResultName,
                Message = outcome.Message,
                Stamp = outcome.Stamp ?? string.Empty,
                DurationMs = outcome.DurationMs,
                AlcLeaks = outcome.AlcLeaks,
                TempFolder = outcome.ImplFolder,
            };
        }
    }
}
