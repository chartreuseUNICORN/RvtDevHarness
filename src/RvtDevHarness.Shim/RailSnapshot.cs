using System;

namespace RvtDevHarness.Shim
{
    /// <summary>The two safety rails' state at one instant: the transaction gate and the save/sync guard.</summary>
    public readonly struct RailState
    {
        public RailState(bool gateOpen, bool saveGuardActive)
        {
            GateOpen = gateOpen;
            SaveGuardActive = saveGuardActive;
        }

        /// <summary>Whether <see cref="TransactionGate"/> was open.</summary>
        public bool GateOpen { get; }

        /// <summary>Whether the save/sync guard was armed.</summary>
        public bool SaveGuardActive { get; }
    }

    /// <summary>
    /// Tamper detection for the harness's two human-controlled rails (design §§2-3) around every
    /// hot-loaded execution. Hot-loaded code may reference only the Revit API and the BCL, but nothing
    /// stops it reflecting into the shim assembly and calling <c>TransactionGate.Open()</c> or
    /// <c>SaveSyncGuard.Allow()</c> to lift the very controls it is running under — and, once lifted,
    /// they would stay lifted for the rest of the Revit session.
    ///
    /// <see cref="CommandInvoker"/> therefore captures both rails with <see cref="Capture"/> before it
    /// constructs anything from the hot-loaded assembly and calls <see cref="RestoreIfChanged"/> in a
    /// <c>finally</c>: any difference is put back and logged at Error, so a single line in
    /// <c>rvtharness logs</c> names the type that tried it.
    ///
    /// Revit-free on purpose (it reads <see cref="TransactionGate"/> and <see cref="SaveSyncGuardState"/>,
    /// never <see cref="SaveSyncGuard"/> itself) so it is link-compiled into the unit tests and its
    /// behaviour is asserted there rather than only in a live Revit.
    ///
    /// Since the kernel/core split (design §19) the same bracket also wraps every core entry point the
    /// kernel controls on the UI thread: <c>HarnessEventHandler.Execute</c> brackets every work
    /// item (so a core's dispatched closure and <c>CoreHost.Reload</c> are covered), and <c>CoreHost</c>
    /// brackets <c>IHarnessCore.Start</c> and <c>Stop</c>.
    ///
    /// RESIDUAL RISK, deliberately not solved here: this is a check at one instant, not an
    /// invariant. Hot-loaded code that starts a background thread (or registers a Revit event handler,
    /// or an Idling callback) which flips a rail AFTER <see cref="RestoreIfChanged"/> has run will not
    /// be caught — the flip happens outside the window. Closing that would need the rails to be
    /// unwritable from outside a human-driven call stack, which the CLR does not give us for a static
    /// in the same assembly. The rails' primary defence remains that they are default-safe and that
    /// nothing on the wire can open them; this rail catches the straightforward in-band attempt.
    ///
    /// SECOND RESIDUAL RISK, new with the kernel/core split and accepted by design: harness CORE code
    /// also runs UNBRACKETED on transport threads (<c>IHarnessCore.HandleRequest</c> before it dispatches,
    /// and <c>DescribeStatus</c> behind <c>ping</c>). That is deliberate — the core is harness code inside
    /// the trust boundary, and bracketing a transport thread would race the human's ribbon clicks and
    /// produce false SECURITY lines, or worse, revert a human's deliberate flip. The invariant the core
    /// does NOT get to break is the one that matters: no protocol path opens the gate or lifts the guard,
    /// impls still go through <see cref="CommandInvoker"/>, and a core reaching around this rail to flip
    /// a boolean is a harness bug to be found in review, not an untrusted input to be contained.
    /// </summary>
    public static class RailSnapshot
    {
        /// <summary>Reads both rails. Cheap; safe to call on the UI thread.</summary>
        public static RailState Capture()
        {
            return new RailState(TransactionGate.IsOpen, SaveSyncGuardState.IsActive);
        }

        /// <summary>
        /// Compares the live rails against <paramref name="snapshot"/>, restoring and logging any that
        /// changed. Returns true when at least one rail had to be restored. Never throws — it runs in a
        /// <c>finally</c> on the Revit UI thread.
        /// </summary>
        public static bool RestoreIfChanged(RailState snapshot, string typeName)
        {
            var changed = false;
            var name = string.IsNullOrEmpty(typeName) ? "(unknown type)" : typeName;

            try
            {
                if (TransactionGate.IsOpen != snapshot.GateOpen)
                {
                    changed = true;
                    if (snapshot.GateOpen)
                    {
                        TransactionGate.Open();
                    }
                    else
                    {
                        TransactionGate.Close();
                    }

                    SafeError("SECURITY: hot-loaded '" + name + "' changed gate during execution; reverted.");
                }
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: could not restore the transaction gate after '" + name + "' changed it.", ex);
            }

            try
            {
                if (SaveSyncGuardState.IsActive != snapshot.SaveGuardActive)
                {
                    changed = true;
                    SaveSyncGuardState.Set(snapshot.SaveGuardActive);
                    SafeError("SECURITY: hot-loaded '" + name + "' changed save guard during execution; reverted.");
                }
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: could not restore the save/sync guard after '" + name + "' changed it.", ex);
            }

            return changed;
        }

        private static void SafeError(string message, Exception? ex = null)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch
            {
                // Restoring a rail must never fail because logging failed.
            }
        }
    }
}
