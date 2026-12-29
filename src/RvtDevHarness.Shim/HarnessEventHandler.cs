using System;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The single unit of work handed from a transport thread to the UI thread. Exactly one lives in the
    /// handler's slot at a time (design §6). <see cref="Abandoned"/> is set by the transport thread on a
    /// client-side timeout; the handler skips an abandoned item's work (only if not yet started) and
    /// releases the slot itself.
    ///
    /// The work itself is a delegate (<see cref="Work"/>) rather than a request: its only producers are
    /// the loaded core (a closure it hands to <see cref="KernelServices.Dispatch"/>) and the kernel's own
    /// <c>core-reload</c> swap. <see cref="Id"/> is the protocol request id used to stamp the response, and
    /// <see cref="OpLabel"/> is a LOG-ONLY label — it is never a permission input, and no rail decision
    /// is ever made from it (the transaction gate decides on the loaded TYPE inside
    /// <see cref="CommandInvoker.Invoke"/>).
    /// </summary>
    public sealed class WorkItem
    {
        public WorkItem(string id, long timeoutMs, string opLabel, Func<UIApplication, PipeResponse> work)
        {
            Id = id;
            TimeoutMs = timeoutMs;
            OpLabel = opLabel;
            Work = work ?? throw new ArgumentNullException(nameof(work));
            Completion = new TaskCompletionSource<PipeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            RunId = RunScope.CurrentRunId;
        }

        /// <summary>Protocol request id; stamped onto the response the work produces.</summary>
        public string Id { get; }

        /// <summary>
        /// Run id of the request that produced this item, captured on the TRANSPORT thread when the item is
        /// built (from that thread's <see cref="RunScope"/>, already sanitised); log-only, never a permission
        /// input.
        /// </summary>
        public string? RunId { get; }

        /// <summary>The clamped wait the dispatching transport applies; diagnostic on this side.</summary>
        public long TimeoutMs { get; }

        /// <summary>
        /// Log-only label for the originating op ("run"/"query"/"eval"/"core-reload"), also used as the
        /// name in this item's rail-snapshot SECURITY line. Never a permission input.
        /// </summary>
        public string OpLabel { get; }

        /// <summary>The work to run on the UI thread, in valid Revit API context. Never null.</summary>
        public Func<UIApplication, PipeResponse> Work { get; }

        public TaskCompletionSource<PipeResponse> Completion { get; }
        public volatile bool Abandoned;

        /// <summary>Set only by <see cref="HarnessEventHandler.CreateHumanFormHold"/>; internal, so a core cannot set it.</summary>
        internal bool IsHumanFormHold { get; set; }
    }

    /// <summary>
    /// The one long-lived <see cref="IExternalEventHandler"/> (design §6). It owns a single work-item
    /// slot claimed by a transport thread via <see cref="TryClaim"/> before it raises the ExternalEvent;
    /// <see cref="Execute"/> runs on the UI thread in valid API context, runs the item's work inside a
    /// <see cref="RailSnapshot"/> bracket, and completes the request's TCS. Never throws out of
    /// <see cref="Execute"/>.
    ///
    /// It builds no work of its own. The kernel executes nothing hot-loaded on its own account except the
    /// <c>core-reload</c> swap and the ribbon's "Re-run last" (<see cref="ReRunLastCommand"/>): every
    /// run/query/eval reaches <see cref="CommandInvoker.Invoke"/> only through a loaded core calling
    /// <see cref="IHarnessKernel.InvokeHotLoaded"/> from inside a dispatched work item (design §6/§19).
    /// </summary>
    public sealed class HarnessEventHandler : IExternalEventHandler
    {
        private WorkItem? _slot;

        /// <summary>
        /// An item that only occupies the slot, so no request can run while a human has the modal Startup Settings
        /// form open. It is never raised, and <see cref="Execute"/> ignores it, so only the form releases it.
        /// </summary>
        internal static WorkItem CreateHumanFormHold() =>
            new WorkItem(string.Empty, 0, "startup-settings-form", _ => new ErrorResponse
            {
                Code = ErrorCodes.Busy,
                Message = HumanFormBusyMessage,
            })
            {
                IsHumanFormHold = true,
            };

        /// <summary>What a request is told while that form is open.</summary>
        internal const string HumanFormBusyMessage =
            "the human has the Startup Settings form open in Revit; nothing ran. Retry after they close it.";

        /// <summary>Whether the slot is held by that form. Chooses the busy message only, never a permission.</summary>
        internal bool IsHeldByHumanForm => Volatile.Read(ref _slot)?.IsHumanFormHold == true;

        /// <summary>Atomically claims the single slot for <paramref name="item"/>; false if a run is already in flight.</summary>
        public bool TryClaim(WorkItem item)
        {
            if (item == null)
            {
                throw new ArgumentNullException(nameof(item));
            }

            return Interlocked.CompareExchange(ref _slot, item, null) == null;
        }

        /// <summary>
        /// Whether a work item currently occupies the slot. For human-driven ribbon commands that must not
        /// run Revit work while a request is in flight (the change-preview Accept, design §9): a click is
        /// refused with a log line rather than queued, because the ribbon has no slot of its own and no
        /// dialog is permitted in shim code. Advisory only — never a permission decision.
        /// </summary>
        public bool IsBusy => Volatile.Read(ref _slot) != null;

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

            if (item.IsHumanFormHold)
            {
                SafeLog("HarnessEventHandler.Execute fired while the Startup Settings form is open; ignoring.", null);
                return;
            }

            // Log tagging only (never a rail input): a [ThreadStatic] scope set on the transport thread is
            // invisible here, so the item carries the run id across the hop. Method-level, so it covers the
            // try, the catch's failure line, the rail bracket's SECURITY lines and the finally.
            using var runScope = RunScope.Enter(item.RunId, item.Id);

            try
            {
                if (item.Abandoned)
                {
                    SafeLog("HarnessEventHandler: work item was abandoned (client timed out); skipping.", null);
                    return;
                }

                // THE rail bracket for every unit of UI-thread work, whoever produced it: a core's
                // dispatched closure (how every run/query/eval now arrives) or CoreHost.Reload. Bracketing
                // here means no producer can be added later that runs on the UI thread WITHOUT the
                // gate/guard tamper check — and the inner CommandInvoker bracket stays. Nesting is not a
                // no-op any more: the inner bracket reverts a more-permissive change, keeps a less-permissive one,
                // and records the epoch move and any kept change it reported (RailSnapshot acks), so the outer
                // bracket stays silent for those same changes but still
                // reports a tamper made outside the inner bracket. The outer also guarantees the caller gets
                // an error response whenever any bracket inside this item reported a tamper, whatever the
                // loaded core returned.
                var approval = StartupApprovalRail.Capture();
                var rails = RailSnapshot.Capture();
                var tamperBefore = RailSnapshot.TamperCount;
                PipeResponse response;
                bool outerChanged;
                try
                {
                    // A work delegate that returns null would otherwise NRE below — and every
                    // run/query/eval work delegate now comes from hot-loaded core code, so degrade
                    // instead of trusting it.
                    response = item.Work(app) ?? new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "the work item produced no response.",
                    };
                }
                finally
                {
                    outerChanged = RailSnapshot.RestoreIfChanged(rails, item.OpLabel);
                    StartupApprovalRail.RemoveIfChanged(approval, item.OpLabel);
                }

                // A tamper reported by ANY bracket inside this item (CommandInvoker, core Start/Stop) or by this
                // bracket itself must reach the caller as an error even if a hot-swapped core dropped, rewrote or
                // shaped a success out of it. An inner error carrying the tamper prefix is left alone ONLY when this
                // outer bracket saw no change of its own: the prefix is impl-suppliable, so it never suppresses the
                // kernel's message when the outer bracket found a change (impl code can run after the inner restore,
                // e.g. AssemblyLoadContext.Unloading).
                response = RailTamper.ShapeResponse(response, RailSnapshot.TamperCount != tamperBefore, outerChanged, item.OpLabel);

                response.Id = item.Id;
                item.Completion.TrySetResult(response);
            }
            catch (Exception ex)
            {
                // Execute must never throw. Surface as an error result if anyone is still awaiting.
                try
                {
                    item.Completion.TrySetResult(new ErrorResponse
                    {
                        Id = item.Id,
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
                HumanCommandContext.MarkHarnessActivity();
                Release(item);
            }
        }

        public string GetName() => "RvtDevHarness.HarnessEventHandler";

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
