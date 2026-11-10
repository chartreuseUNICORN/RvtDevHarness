using System;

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
                    _registry.Clear();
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
                    SafeInfo("Python host registered: '" + current.Identity.Engine + "|" + current.Identity.ExtensionPath + "'.");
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

        /// <summary>Marks this copy as the live kernel. Called once by the shim's startup (WP-1.5c).</summary>
        internal static void MarkLive()
        {
            _live = true;
        }

        /// <summary>Not live any more AND the registration dropped: a registration must not outlive its session.</summary>
        internal static void MarkStopped()
        {
            _live = false;
            _registry.Clear();
        }

        /// <summary>Tests only: the same effect as <see cref="MarkStopped"/>.</summary>
        internal static void ResetForTests() => MarkStopped();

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

        private static void SafeInfo(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch
            {
                // A logging failure never changes the answer.
            }
        }
    }
}
