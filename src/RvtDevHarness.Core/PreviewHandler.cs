using System;
using System.Collections.Generic;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The core's half of change preview: parse the body, hand the dry run to the kernel on the UI
    /// thread, and shape the kernel's <see cref="PreviewOutcome"/> into a wire response.
    ///
    /// Same division of labour as <see cref="RunHandler"/>, and for the same reason: everything that
    /// DECIDES anything stays in the kernel. This type does not load, does not check the
    /// [RvtDevHarness.HarnessPreview] marker, owns no transaction and never rolls anything back — the
    /// kernel's CommandInvoker/PreviewSandbox do all of that on the loaded TYPE. What the core
    /// contributes is the geometry/identity capture it hands down (<see cref="ChangeSetCapture"/>) and
    /// the response shaping here.
    /// </summary>
    internal static class PreviewHandler
    {
        /// <summary>
        /// Prefix the CLI's preview wrapper puts on its result when Revit refused the change, followed
        /// by the failure messages joined with <see cref="RefusedSeparator"/>.
        /// </summary>
        internal const string RefusedPrefix = "rvtharness-preview-refused:";

        /// <summary>Separator the wrapper joins refusal messages with.</summary>
        internal const string RefusedSeparator = " | ";

        /// <summary>The state a refused dry run comes back as; the failures are then worth splitting out.</summary>
        internal const string RefusedState = "previewed-refused";

        /// <summary>
        /// A "preview-clear" body is a bare <see cref="PipeRequest"/> with no timeout field of its own,
        /// so the dispatch gets the same default a run request would carry. It only caps how long the
        /// transport waits for the UI-thread slot; the clear itself is a couple of field writes.
        /// </summary>
        private const long ClearTimeoutMs = 120000;

        /// <summary>
        /// Handles "preview" and "preview-clear". Runs on a transport thread; the work runs inside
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
                // Same shape RunHandler emits for an unparseable body, with no id to stamp.
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: " + ex.Message,
                };
            }

            if (string.Equals(op, Ops.PreviewClear, StringComparison.Ordinal))
            {
                return HandleClear(kernel, parsed, onQueued);
            }

            var request = parsed as PreviewRequest;
            if (request == null)
            {
                return new ErrorResponse
                {
                    Id = parsed.Id,
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: expected a preview request",
                };
            }

            // Copy into locals so the dispatched closure cannot observe a mutated request object.
            var assemblyPath = request.AssemblyPath;
            var fullClassName = request.FullClassName;
            var label = request.Label;
            var append = request.Append;

            return kernel.Dispatch(
                Ops.Preview,
                request.Id,
                request.TimeoutMs,
                // PreviewCapturerFactory, not "new ChangeSetCapture()": this file is link-compiled into
                // the Revit-free unit tests, where no Autodesk type exists. The factory is the seam —
                // the core assembly compiles the Revit one, the test assembly a Revit-free stand-in.
                app => Shape(label, kernel.InvokePreview(assemblyPath, fullClassName, app, PreviewCapturerFactory.Create(), label, append)),
                onQueued);
        }

        private static PipeResponse HandleClear(IHarnessKernel kernel, PipeRequest request, Action? onQueued)
        {
            return kernel.Dispatch(
                Ops.PreviewClear,
                request.Id,
                ClearTimeoutMs,
                app => new RunResultResponse
                {
                    Op = Ops.PreviewClear,
                    Ok = true,
                    RevitResult = "Succeeded",
                    Message = kernel.ClearPendingChange(app)
                        ? "pending change set cleared"
                        : "nothing was pending",
                },
                onQueued);
        }

        /// <summary>
        /// Maps one <see cref="PreviewOutcome"/> onto the wire response. Pure and static so the whole
        /// mapping is unit-testable without a kernel, a dispatcher or Revit — the CLI and the MCP tools
        /// read every one of these fields.
        ///
        /// <paramref name="label"/> comes from the REQUEST, not the outcome: the kernel records the
        /// label on its pending option but does not echo it back on <see cref="PreviewOutcome"/>, and
        /// the CLI still wants to print which option it just sent.
        ///
        /// The response <c>Id</c> is deliberately not set here, exactly as in <see cref="RunHandler"/>:
        /// the UI-thread handler and the transport both stamp it.
        /// </summary>
        internal static PipeResponse Shape(string label, PreviewOutcome? outcome)
        {
            if (outcome == null)
            {
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "the kernel returned no outcome for '" + Ops.Preview + "'.",
                };
            }

            var invocation = outcome.Invocation ?? new HotLoadOutcome();
            if (!invocation.Success)
            {
                return new ErrorResponse
                {
                    Code = string.IsNullOrEmpty(invocation.ErrorCode) ? ErrorCodes.Exception : invocation.ErrorCode!,
                    Message = invocation.Message,
                    Stack = invocation.Stack,
                };
            }

            var ids = outcome.Ids;
            var summary = outcome.Capture?.Summary;
            var mesh = outcome.Capture?.Mesh;

            return new PreviewResultResponse
            {
                ChangeSetId = outcome.ChangeSetId ?? string.Empty,
                State = outcome.State ?? string.Empty,
                Label = label ?? string.Empty,
                OptionIndex = outcome.OptionIndex,
                OptionCount = outcome.OptionCount,
                Added = ids?.Added?.Length ?? 0,
                Modified = ids?.Modified?.Length ?? 0,
                Deleted = ids?.Deleted?.Length ?? 0,
                Failures = SplitFailures(outcome.State, invocation.Message),
                Overlay = mesh?.OverlayMode ?? ReadString(summary, "overlay") ?? PreviewOverlayModes.None,
                Triangles = mesh?.TriangleCount ?? ReadLong(summary, "triangles"),
                Elements = ReadElements(summary),
                Message = invocation.Message ?? string.Empty,
                Stamp = invocation.Stamp ?? string.Empty,
                DurationMs = invocation.DurationMs,
                AlcLeaks = invocation.AlcLeaks,
            };
        }

        /// <summary>
        /// A refused dry run carries its Revit failure messages inside the impl's own result string,
        /// behind <see cref="RefusedPrefix"/>. Splitting them out here is presentation only: the state
        /// was decided by the kernel, and a message that merely happens to contain the prefix while the
        /// state is something else is left alone.
        /// </summary>
        private static List<string> SplitFailures(string? state, string? message)
        {
            var failures = new List<string>();
            if (!string.Equals(state, RefusedState, StringComparison.Ordinal) || string.IsNullOrEmpty(message))
            {
                return failures;
            }

            var start = message!.IndexOf(RefusedPrefix, StringComparison.Ordinal);
            if (start < 0)
            {
                return failures;
            }

            var tail = message.Substring(start + RefusedPrefix.Length);
            foreach (var piece in tail.Split(new[] { RefusedSeparator }, StringSplitOptions.None))
            {
                var trimmed = piece.Trim();
                if (trimmed.Length > 0)
                {
                    failures.Add(trimmed);
                }
            }

            return failures;
        }

        /// <summary>
        /// The summary bag crossed the kernel boundary as loosely typed JSON-shaped data, so every read
        /// out of it is defensive: a capture that produced something unexpected must degrade to an empty
        /// list, never throw on a transport thread.
        /// </summary>
        private static List<Dictionary<string, object?>> ReadElements(Dictionary<string, object?>? summary)
        {
            var elements = new List<Dictionary<string, object?>>();
            if (summary == null || !summary.TryGetValue("elements", out var value))
            {
                return elements;
            }

            if (value is List<Dictionary<string, object?>> typed)
            {
                foreach (var item in typed)
                {
                    if (item != null)
                    {
                        elements.Add(item);
                    }
                }

                return elements;
            }

            if (value is System.Collections.IEnumerable loose && !(value is string))
            {
                foreach (var item in loose)
                {
                    if (item is Dictionary<string, object?> bag)
                    {
                        elements.Add(bag);
                    }
                }
            }

            return elements;
        }

        private static string? ReadString(Dictionary<string, object?>? summary, string key)
        {
            if (summary != null && summary.TryGetValue(key, out var value))
            {
                return value as string;
            }

            return null;
        }

        private static long ReadLong(Dictionary<string, object?>? summary, string key)
        {
            if (summary == null || !summary.TryGetValue(key, out var value))
            {
                return 0;
            }

            switch (value)
            {
                case long l: return l;
                case int i: return i;
                default: return 0;
            }
        }
    }
}
