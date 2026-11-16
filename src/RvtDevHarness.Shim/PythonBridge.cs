using System;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The ONLY kernel type Python code calls (WP-1.5a, plan Phase 1 item 6): pyRevit / Python registers
    /// its host dispatch delegate here and may read the human-controlled rails. Kernel-owned (startup-bound
    /// facade over state that outlives core reloads); Revit-free (link-compiled into the unit tests).
    /// <para>
    /// The public surface is exactly five members - <see cref="RegisterPythonHost"/>, <see cref="IsLive"/>,
    /// <see cref="GateIsOpen"/>, <see cref="GuardIsArmed"/>, <see cref="GateEpoch"/> - pinned by a unit test.
    /// None of them opens the gate, lifts the guard or issues a replay permit, and this class calls no
    /// member that does. Registering a host does not run it.
    /// </para>
    /// <para>
    /// THIS IS A VISIBILITY FACADE, NOT A BOUNDARY. The Python engine shares this AppDomain, so reflection
    /// reaches every member of this assembly, NonPublic ones included (the gate's and guard's internal
    /// setters among them). Nothing here stops that. The gate decision for Python is therefore made by
    /// <c>PySandbox</c> (WP-1.5b) from kernel state read BEFORE the host runs - never from anything the host
    /// reports through this class, and never from <see cref="GateEpoch"/> alone (the epoch only detects calls
    /// to the opener, not a direct write of the gate's fields).
    /// </para>
    /// <para>
    /// Liveness: <see cref="IsLive"/> is false at type load and becomes true only when the shim's startup
    /// calls <see cref="MarkLive"/> (WP-1.5c). A second copy of this assembly loaded from another path (for
    /// example by <c>clr.AddReference</c>) has its own statics, so its <see cref="IsLive"/> stays false
    /// forever and it refuses every registration: the live kernel never sees that host (fail closed).
    /// </para>
    /// </summary>
    public static class PythonBridge
    {
        // volatile: written by the shim's startup/shutdown on the UI thread, read by any caller thread.
        private static volatile bool _live;

        // The managed id of the thread MarkLive ran on (the Revit UI thread), 0 when not live (WP-1.5c F3).
        private static volatile int _uiThreadId;

        // The process-wide registry. The ONE production construction site of PythonHostRegistry.
        private static readonly PythonHostRegistry _registry = new PythonHostRegistry();

        /// <summary>
        /// Registers the Python host's dispatch delegate, <c>(op, requestJson, runId) -&gt; responseJson</c>,
        /// under the self-asserted <paramref name="identity"/> <c>"&lt;engine&gt;|&lt;extensionPath&gt;"</c>.
        /// Returns true when it is now the registered host; false when refused (this copy of the kernel is
        /// not live, the delegate is null, or the identity is empty). LAST REGISTRATION WINS; every
        /// replacement is logged SECURITY. Never throws. Never invokes the delegate.
        /// </summary>
        public static bool RegisterPythonHost(Func<string, string, string, string>? dispatch, string? identity)
        {
            try
            {
                if (!IsLive)
                {
                    SafeError("SECURITY: RegisterPythonHost refused: this copy of the shim is not the live kernel " +
                              "(not started yet, or a second copy of the assembly is loaded).");
                    return false;
                }

                var result = _registry.Register(dispatch, identity, DateTime.UtcNow);
                if (!result.Accepted || result.Current == null)
                {
                    SafeError("RegisterPythonHost refused: a delegate and a non-empty identity are required.");
                    return false;
                }

                // A registration must not outlive its session: if the kernel stopped between the liveness
                // check above and the swap, MarkStopped's Clear may already have run, so undo it here.
                if (!IsLive)
                {
                    // Compare-and-clear: only THIS call's registration is dropped, never one a later caller
                    // made after a re-live (WP-1.5a F4).
                    _registry.ClearIf(result.Current);
                    SafeError("SECURITY: RegisterPythonHost refused: the kernel stopped while the host was registering.");
                    return false;
                }

                var current = result.Current;
                if (result.Previous != null)
                {
                    SafeError(PythonHostRegistry.ReplacementLine(result.Previous, current, result.SameIdentity));
                }
                else
                {
                    // The identity is self-asserted, so a first registration is SECURITY too (WP-1.5c F2).
                    SafeError(PythonHostRegistry.FirstRegistrationLine(current));
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>True only in the live kernel copy, between the shim's startup and shutdown.</summary>
        public static bool IsLive => _live;

        /// <summary>Live read of the human-controlled transaction gate; false (closed) when not live. Read-only.</summary>
        public static bool GateIsOpen => IsLive && TransactionGate.IsOpen;

        /// <summary>Live read of the save/sync guard; true (armed) when not live. Read-only.</summary>
        public static bool GuardIsArmed => !IsLive || SaveSyncGuardState.IsActive;

        /// <summary>Live read of the gate-opener epoch; 0 when not live. Evidence only, never a decision input.</summary>
        public static long GateEpoch => IsLive ? TransactionGate.Epoch : 0;

        /// <summary>The process-wide registry (kernel-internal; read by the kernel's InvokePython in WP-1.5c).</summary>
        internal static PythonHostRegistry Registry => _registry;

        /// <summary>
        /// The managed thread id <see cref="MarkLive"/> ran on (the Revit UI thread: the shim's startup), or 0
        /// when not live. Managed thread ids are always 1 or more, so 0 never matches a caller.
        /// </summary>
        internal static int UiThreadId => _uiThreadId;

        /// <summary>
        /// Marks this copy as the live kernel and records the CALLING managed thread as the Revit UI thread
        /// (WP-1.5c F3). Called once by the shim's startup (<c>ShimApp.OnStartup</c>, which runs on Revit's
        /// main thread: it creates the <c>ExternalEvent</c>s there, which Revit allows only in API context).
        /// </summary>
        internal static void MarkLive()
        {
            _uiThreadId = Environment.CurrentManagedThreadId;
            _live = true;
        }

        /// <summary>
        /// Not live any more, the recorded UI thread forgotten, AND the registration dropped: a registration must
        /// not outlive its session.
        /// </summary>
        internal static void MarkStopped()
        {
            _uiThreadId = 0;
            _live = false;
            _registry.Clear();
        }

        /// <summary>Tests only: the same effect as <see cref="MarkStopped"/>.</summary>
        internal static void ResetForTests() => MarkStopped();

        // ---- Host-slot check around every hot-loaded execution (WP-1.5c F1; CommandInvoker calls these) ----

        /// <summary>
        /// The "before" half of the host-slot check: the registration in force right now, or null. Taken by
        /// <c>CommandInvoker</c> next to its <c>RailSnapshot.Capture()</c>, before hot-loaded code runs. Never
        /// throws; a failed read gives null, which makes any registration seen afterwards look new (fail closed:
        /// it is cleared).
        /// </summary>
        internal static PythonHostRegistry.Registration? CaptureHostSlot()
        {
            try
            {
                return _registry.Current;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The "after" half: hot-loaded code has no reason to register, replace or clear a Python host, so if the
        /// slot no longer holds <paramref name="before"/> (reference comparison; every registration is a new
        /// object) it is put back by compare-and-swap - or, when the kernel is not live, cleared and never
        /// resurrected. If the slot moved again concurrently (the swap fails) or the kernel stopped meanwhile,
        /// it is cleared unconditionally (fail closed; availability only - a pyRevit Reload re-registers). Logs
        /// ONE SECURITY line built from kernel-assigned generations and <paramref name="context"/> only, never
        /// the self-asserted identity. Not a decision input for any rail. Never throws; on an internal failure
        /// the slot is cleared.
        /// </summary>
        internal static void RestoreHostSlot(PythonHostRegistry.Registration? before, string context)
        {
            try
            {
                var after = _registry.Current;
                if (ReferenceEquals(before, after))
                {
                    return;
                }

                bool restored;
                var resurrect = IsLive;
                if (resurrect)
                {
                    restored = _registry.ReplaceIf(after, before);
                }
                else
                {
                    restored = _registry.ClearIf(after);
                }

                var outcome = "restored";
                if (!restored)
                {
                    // The slot moved again between the read and the swap: fail closed.
                    _registry.Clear();
                    outcome = "cleared";
                }
                else if (!resurrect)
                {
                    outcome = "cleared";
                }
                else if (!IsLive)
                {
                    // MarkStopped raced the swap: a registration must not outlive its session.
                    _registry.Clear();
                    outcome = "cleared";
                }

                SafeError(HostSlotChangedLine(before, after, context, outcome));
            }
            catch
            {
                SafeError("RestoreHostSlot failed.");
                try
                {
                    _registry.Clear();
                }
                catch
                {
                    // Nothing more can be done; never throw into the rail-restore path.
                }
            }
        }

        /// <summary>
        /// The SECURITY line for a host-slot change during a hot-loaded execution. Kernel values only (the
        /// caller's constant context, generations, a constant outcome phrase); NEVER the identity.
        /// <paramref name="outcome"/> <c>"restored"</c> reads "restored to the previous state" (the slot holds
        /// exactly what it held before, possibly nothing); any other value reads "cleared (fail closed)" (the
        /// slot is empty, whatever it held before). The outcome text itself is never echoed.
        /// </summary>
        internal static string HostSlotChangedLine(
            PythonHostRegistry.Registration? before,
            PythonHostRegistry.Registration? after,
            string context,
            string outcome)
        {
            var phrase = string.Equals(outcome, "restored", StringComparison.Ordinal)
                ? "restored to the previous state"
                : "cleared (fail closed)";
            return "SECURITY: the Python host slot changed while hot-loaded code ran (" + context + "; generation " +
                   GenerationText(before) + " -> " + GenerationText(after) + "); " + phrase +
                   ". Hot-loaded code has no reason to register a Python host.";
        }

        private static string GenerationText(PythonHostRegistry.Registration? registration) =>
            registration == null
                ? "none"
                : registration.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // ---- InvokePython pre-dispatch planner (WP-1.5c F3/F4; Revit-free, pinned by unit tests) ----

        /// <summary>
        /// What <c>KernelServices.InvokePython</c> does before dispatching: either an early error, or the host
        /// read ONCE, the exact string to forward and the keep flag computed on that exact string.
        /// </summary>
        internal readonly struct InvokePlan
        {
            private InvokePlan(
                bool isError,
                string? errorCode,
                string? errorMessage,
                PythonHostRegistry.Registration? host,
                string forwarded,
                bool keep)
            {
                IsError = isError;
                ErrorCode = errorCode;
                ErrorMessage = errorMessage;
                Host = host;
                Forwarded = forwarded;
                Keep = keep;
            }

            /// <summary>True when the request must be answered with <see cref="ErrorCode"/>/<see cref="ErrorMessage"/>.</summary>
            internal bool IsError { get; }

            /// <summary>A protocol error code when <see cref="IsError"/>; null otherwise.</summary>
            internal string? ErrorCode { get; }

            /// <summary>A constant message when <see cref="IsError"/> (never echoes the op or request); null otherwise.</summary>
            internal string? ErrorMessage { get; }

            /// <summary>The registration read ONCE; the only one the run may use. Null when <see cref="IsError"/>.</summary>
            internal PythonHostRegistry.Registration? Host { get; }

            /// <summary>The exact string forwarded to the host (null request becomes empty).</summary>
            internal string Forwarded { get; }

            /// <summary>The keep flag, parsed from <see cref="Forwarded"/> itself. Can only lower privilege.</summary>
            internal bool Keep { get; }

            internal static InvokePlan Error(string code, string message) =>
                new InvokePlan(true, code, message, null, string.Empty, false);

            internal static InvokePlan Proceed(PythonHostRegistry.Registration host, string forwarded, bool keep) =>
                new InvokePlan(false, null, null, host, forwarded, keep);
        }

        /// <summary>
        /// The pre-dispatch decisions of <c>KernelServices.InvokePython</c>, in order, first match wins:
        /// not live -> <c>py-host-unavailable</c>; called on the recorded Revit UI thread -> <c>busy</c> (a
        /// blocking wait there would freeze Revit for the whole timeout: the ExternalEvent cannot fire while the
        /// UI thread waits); <paramref name="readHost"/> called ONCE, null -> <c>py-host-unavailable</c>; op
        /// shape -> <c>invalid python op</c> (never echoed); otherwise the forwarded string and the keep flag
        /// parsed from that same string. <paramref name="readHost"/> is not called when liveness or the thread
        /// check refuses. Never throws.
        /// </summary>
        internal static InvokePlan PlanInvoke(
            int currentThreadId,
            Func<PythonHostRegistry.Registration?> readHost,
            string? op,
            string? requestJson)
        {
            try
            {
                if (!IsLive)
                {
                    return InvokePlan.Error(ErrorCodes.PyHostUnavailable, "the Python bridge is not live in this shim copy");
                }

                if (currentThreadId == UiThreadId)
                {
                    return InvokePlan.Error(ErrorCodes.Busy, "InvokePython must not be called on the Revit UI thread");
                }

                var host = readHost();
                if (host == null)
                {
                    return InvokePlan.Error(ErrorCodes.PyHostUnavailable, "no Python host is registered");
                }

                if (!PySandboxDecision.IsSafeOp(op))
                {
                    return InvokePlan.Error(ErrorCodes.Exception, "invalid python op");
                }

                var forwarded = requestJson ?? string.Empty;
                return InvokePlan.Proceed(host, forwarded, PySandboxDecision.ParseKeep(forwarded));
            }
            catch
            {
                return InvokePlan.Error(ErrorCodes.Exception, "InvokePython planning failed");
            }
        }

        // ---- Dispatch UI-thread refusal (WP-1.14; Revit-free so it is unit-testable) ----

        /// <summary>The constant message of the <c>busy</c> refusal of <c>RequestDispatcher.Dispatch</c> on the UI thread.</summary>
        internal const string DispatchUiThreadRefusal = "Dispatch must not be called on the Revit UI thread";

        /// <summary>
        /// The UI-thread rule of <c>RequestDispatcher.Dispatch</c>: when <paramref name="currentThreadId"/> is the
        /// thread <see cref="MarkLive"/> recorded as the Revit UI thread, the <c>busy</c> refusal to return at once
        /// (a blocking wait there would hold the thread the ExternalEvent needs, for the whole clamped timeout);
        /// otherwise null. Not live means <see cref="UiThreadId"/> is 0, which is never a real managed id and is
        /// explicitly never a match, so a copy that never went live never refuses. The message is a constant; nothing the caller passes is
        /// echoed except the request id the dispatcher already puts on every response. Never throws.
        /// </summary>
        internal static ErrorResponse? RefuseDispatchOnUiThread(int currentThreadId, string? requestId)
        {
            var uiThreadId = UiThreadId;
            if (uiThreadId == 0 || currentThreadId != uiThreadId)
            {
                return null;
            }

            return new ErrorResponse
            {
                Id = requestId ?? string.Empty,
                Code = ErrorCodes.Busy,
                Message = DispatchUiThreadRefusal,
            };
        }

        private static void SafeError(string message)
        {
            try
            {
                ShimLog.Error(message);
            }
            catch
            {
                // A logging failure never changes the answer.
            }
        }
    }
}
