using System;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The single unit of work handed from the pipe thread to the UI thread. Exactly one lives in the
    /// handler's slot at a time (design §6). <see cref="Abandoned"/> is set by the pipe thread on a
    /// client-side timeout; the handler skips an abandoned item's work (only if not yet started) and
    /// releases the slot itself.
    /// </summary>
    public sealed class WorkItem
    {
        public WorkItem(RunRequest request)
        {
            Request = request;
            Completion = new TaskCompletionSource<PipeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public RunRequest Request { get; }
        public TaskCompletionSource<PipeResponse> Completion { get; }
        public volatile bool Abandoned;
    }

    /// <summary>
    /// The one long-lived <see cref="IExternalEventHandler"/> (design §6). It owns a single work-item
    /// slot claimed by the pipe thread via <see cref="TryClaim"/> before it raises the ExternalEvent;
    /// <see cref="Execute"/> runs on the UI thread in valid API context, hot-loads the impl, invokes the
    /// command, and completes the request's TCS. Never throws out of <see cref="Execute"/>.
    /// </summary>
    public sealed class HarnessEventHandler : IExternalEventHandler
    {
        private WorkItem? _slot;

        /// <summary>Atomically claims the single slot for <paramref name="request"/>; null if a run is already in flight.</summary>
        public WorkItem? TryClaim(RunRequest request)
        {
            var item = new WorkItem(request);
            return Interlocked.CompareExchange(ref _slot, item, null) == null ? item : null;
        }

        /// <summary>Releases the slot iff <paramref name="item"/> currently occupies it.</summary>
        public void Release(WorkItem item)
        {
            Interlocked.CompareExchange(ref _slot, null, item);
        }

        public void Execute(UIApplication app)
        {
            var item = Volatile.Read(ref _slot);
            if (item == null)
            {
                SafeLog("HarnessEventHandler.Execute fired with no work item; ignoring.", null);
                return;
            }

            try
            {
                if (item.Abandoned)
                {
                    SafeLog("HarnessEventHandler: work item was abandoned (client timed out); skipping.", null);
                    return;
                }

                PipeResponse response = Run(item, app);
                response.Id = item.Request.Id;
                item.Completion.TrySetResult(response);
            }
            catch (Exception ex)
            {
                // Execute must never throw. Surface as an error result if anyone is still awaiting.
                try
                {
                    item.Completion.TrySetResult(new ErrorResponse
                    {
                        Id = item.Request.Id,
                        Code = ErrorCodes.Exception,
                        Message = ex.Message,
                        Stack = ex.ToString(),
                    });
                }
                catch
                {
                    // ignore
                }
                SafeLog("HarnessEventHandler.Execute failed.", ex);
            }
            finally
            {
                Release(item);
            }
        }

        private static PipeResponse Run(WorkItem item, UIApplication app)
        {
            LoadedImpl impl;
            try
            {
                impl = ImplLoader.Load(item.Request.AssemblyPath, LogDelegate);
            }
            catch (Exception ex)
            {
                return new ErrorResponse
                {
                    Code = ErrorCodes.LoadFailed,
                    Message = "Failed to load '" + item.Request.AssemblyPath + "': " + ex.Message,
                    Stack = ex.ToString(),
                };
            }

            // The command must run while the impl is loaded; dispose BEFORE building the response so
            // AlcLeaksAfterDispose (measured after the ALC unload) is meaningful for the reply. ImplFolder
            // is captured before dispose but its string value is stable across it.
            InvokeOutcome outcome;
            try
            {
                outcome = CommandInvoker.Invoke(impl.LoadedAssembly, item.Request.FullClassName, app, suppliedCommandData: null);
            }
            finally
            {
                impl.Dispose();
            }

            if (outcome.Success)
            {
                return new RunResultResponse
                {
                    // Echo the op the request arrived under ("run" / "query" / "eval") so the CLI can tell
                    // which verb a result answers. It is a label only: the gate decision was made
                    // type-side in CommandInvoker and never from this string.
                    Op = string.IsNullOrEmpty(item.Request.Op) ? Ops.Run : item.Request.Op,
                    Ok = outcome.RawResult == Result.Succeeded,
                    RevitResult = outcome.RevitResultName,
                    Message = outcome.Message,
                    Stamp = outcome.Stamp ?? string.Empty,
                    DurationMs = outcome.DurationMs,
                    AlcLeaks = impl.AlcLeaksAfterDispose,
                    TempFolder = impl.ImplFolder,
                };
            }

            return new ErrorResponse
            {
                Code = outcome.ErrorCode ?? ErrorCodes.Exception,
                Message = outcome.Message,
                Stack = outcome.Stack,
            };
        }

        public string GetName() => "RvtDevHarness.HarnessEventHandler";

        private static readonly Action<string, Exception?> LogDelegate = SafeLog;

        private static void SafeLog(string message, Exception? ex)
        {
            try
            {
                if (ex != null)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch
            {
                // logging must never throw on the UI thread
            }
        }
    }
}
