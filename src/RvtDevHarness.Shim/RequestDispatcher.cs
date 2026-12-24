using System;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The ONE dispatch path from a transport thread onto the Revit UI thread (design §6). Every
    /// transport — the named pipe and the loopback HTTP listener — funnels <c>run</c>/<c>query</c>/
    /// <c>eval</c> through <see cref="Dispatch(string, string, long, Func{UIApplication, PipeResponse}, Action)"/>,
    /// so there is exactly one work-item slot, one ExternalEvent, and one place the transaction gate can
    /// be reached from (the gate itself is enforced type-side inside <see cref="CommandInvoker.Invoke"/>).
    /// A second queue or a second raise path would be a second way to reach hot-loaded code, so this class
    /// is deliberately the only home for that sequence.
    ///
    /// Threading (design §6, preserved verbatim from the original PipeServer.HandleRun):
    /// claim the single slot (occupied → error{busy}, no ack) → raise the ExternalEvent → on
    /// Accepted signal <c>onQueued</c> (the pipe writes its ack there) and await the handler's TCS up
    /// to the clamped request timeout. On timeout the item is marked <see cref="WorkItem.Abandoned"/>
    /// and the slot is NOT released — the handler releases it when it eventually fires and sees the
    /// flag, so a transport never frees a slot whose handler may still run. The slot IS released here
    /// on every non-Accepted / failure path. Called on the Revit UI thread (recorded by
    /// <c>PythonBridge.MarkLive</c>) it is refused with <c>busy</c> at once: a blocking wait there would hold
    /// the thread the ExternalEvent needs, for the whole clamped timeout.
    ///
    /// The op label is never a permission input; it only reaches the log. Likewise the work delegate
    /// carries no authority of its own: anything it does with a hot-loaded assembly still goes through
    /// <see cref="CommandInvoker.Invoke"/> and its gate / sandbox / rail checks.
    /// </summary>
    public sealed class RequestDispatcher
    {
        /// <summary>Absolute ceiling on a request's ExternalEvent wait (design §6): 10 minutes.</summary>
        private const long MaxTimeoutMs = 600000;

        /// <summary>Default ExternalEvent wait when a request omits/zeroes timeoutMs.</summary>
        private const long DefaultTimeoutMs = 120000;

        private readonly HarnessEventHandler? _eventHandler;
        private readonly ExternalEvent? _externalEvent;

        /// <summary>
        /// Both arguments are nullable on purpose: if <c>ExternalEvent.Create</c> failed at startup the
        /// shim degrades to answering <c>ping</c> only, and every run/query/eval is denied.
        /// </summary>
        public RequestDispatcher(HarnessEventHandler? eventHandler, ExternalEvent? externalEvent)
        {
            _eventHandler = eventHandler;
            _externalEvent = externalEvent;
        }

        /// <summary>
        /// Runs one unit of UI-thread work to completion and returns the response the transport should
        /// write. Never returns null; every response carries <paramref name="requestId"/>. Called on the Revit
        /// UI thread (recorded by <c>PythonBridge.MarkLive</c>) it is refused with <c>busy</c> at once: a blocking
        /// wait there would hold the thread the ExternalEvent needs, for the whole clamped timeout.
        ///
        /// <paramref name="opLabel"/> reaches the log only. <paramref name="timeoutMs"/> is clamped to
        /// [<see cref="DefaultTimeoutMs"/> when non-positive, <see cref="MaxTimeoutMs"/> ceiling].
        ///
        /// <paramref name="onQueued"/> is invoked exactly once, on the Accepted path only, immediately
        /// after the raise and before the wait — the pipe uses it to write its <c>ack{queued}</c> line.
        /// An exception thrown by <paramref name="onQueued"/> (a broken transport) is deliberately NOT
        /// swallowed: it propagates to the transport's own error handling, exactly as the pipe's
        /// inline ack write did before this was factored out. The ExternalEvent has already been
        /// raised at that point, so the handler still runs and releases the slot itself.
        /// </summary>
        public PipeResponse Dispatch(
            string opLabel,
            string requestId,
            long timeoutMs,
            Func<UIApplication, PipeResponse> work,
            Action? onQueued)
        {
            if (work == null)
            {
                throw new ArgumentNullException(nameof(work));
            }

            var uiRefusal = PythonBridge.RefuseDispatchOnUiThread(Environment.CurrentManagedThreadId, requestId);
            if (uiRefusal != null)
            {
                return uiRefusal;
            }

            if (_eventHandler == null || _externalEvent == null)
            {
                return new ErrorResponse
                {
                    Id = requestId,
                    Code = ErrorCodes.Denied,
                    Message = "run unavailable: the shim has no external event (degraded startup).",
                };
            }

            var clampedTimeoutMs = timeoutMs <= 0 ? DefaultTimeoutMs : Math.Min(timeoutMs, MaxTimeoutMs);

            var item = new WorkItem(requestId, clampedTimeoutMs, opLabel, work);
            if (!_eventHandler.TryClaim(item))
            {
                return new ErrorResponse
                {
                    Id = requestId,
                    Code = ErrorCodes.Busy,
                    Message = _eventHandler.IsHeldByHumanForm
                        ? HarnessEventHandler.HumanFormBusyMessage
                        : "another run is already in flight; retry when it completes.",
                };
            }

            ExternalEventRequest raise;
            try
            {
                raise = _externalEvent.Raise();
            }
            catch (Exception ex)
            {
                _eventHandler.Release(item);
                ShimLog.Error("RequestDispatcher: ExternalEvent.Raise() threw.", ex);
                return new ErrorResponse
                {
                    Id = requestId,
                    Code = ErrorCodes.Exception,
                    Message = "failed to raise the external event: " + ex.Message,
                    Stack = ex.ToString(),
                };
            }

            switch (raise)
            {
                case ExternalEventRequest.Accepted:
                    onQueued?.Invoke();

                    bool completed;
                    try
                    {
                        completed = item.Completion.Task.Wait((int)clampedTimeoutMs);
                    }
                    catch (Exception ex)
                    {
                        // The handler set an exception on the TCS (it normally sets a result, not an exception).
                        _eventHandler.Release(item);
                        var inner = ex is AggregateException agg ? agg.Flatten().InnerException ?? ex : ex;
                        return new ErrorResponse
                        {
                            Id = requestId,
                            Code = ErrorCodes.Exception,
                            Message = inner.Message,
                            Stack = inner.ToString(),
                        };
                    }

                    if (completed)
                    {
                        var response = item.Completion.Task.Result;
                        response.Id = requestId;
                        return response;
                    }

                    // Do NOT release the slot: the handler releases it when it runs and sees Abandoned.
                    item.Abandoned = true;
                    ShimLog.Error($"RequestDispatcher: {opLabel} {requestId} timed out after {clampedTimeoutMs}ms.");
                    return new ErrorResponse
                    {
                        Id = requestId,
                        Code = ErrorCodes.Timeout,
                        Message = "the command did not complete within " + clampedTimeoutMs +
                            "ms; Revit may be parked on a modal dialog — clear it and retry.",
                    };

                case ExternalEventRequest.Pending:
                    _eventHandler.Release(item);
                    return new ErrorResponse
                    {
                        Id = requestId,
                        Code = ErrorCodes.Busy,
                        Message = "the external event is still pending a previous raise; retry shortly.",
                    };

                default: // Denied, TimedOut
                    _eventHandler.Release(item);
                    return new ErrorResponse
                    {
                        Id = requestId,
                        Code = ErrorCodes.Denied,
                        Message = "the external event request was " + raise + ".",
                    };
            }
        }
    }
}
