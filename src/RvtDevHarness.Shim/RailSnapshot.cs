using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The safety rails' state at one instant: the transaction gate, the save/sync guard, and whether an
    /// unconsumed one-shot replay permit was armed, plus the gate's open-epoch.
    /// </summary>
    public readonly struct RailState
    {
        public RailState(bool gateOpen, bool saveGuardActive, bool replayPermitPending, long gateEpoch)
        {
            GateOpen = gateOpen;
            SaveGuardActive = saveGuardActive;
            ReplayPermitPending = replayPermitPending;
            GateEpoch = gateEpoch;
        }

        /// <summary>The value of <see cref="TransactionGate.Epoch"/> (count of gate-opener calls) when captured.</summary>
        public long GateEpoch { get; }

        /// <summary>Whether <see cref="TransactionGate"/> was open.</summary>
        public bool GateOpen { get; }

        /// <summary>Whether the save/sync guard was armed.</summary>
        public bool SaveGuardActive { get; }

        /// <summary>Whether an unconsumed one-shot replay permit was armed (design §7).</summary>
        public bool ReplayPermitPending { get; }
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
    /// The gate is additionally compared by its monotonic open-epoch (<see cref="TransactionGate.Epoch"/>,
    /// bumped by every call to the opener): an open-then-close, close-then-open or open-while-open inside
    /// one run leaves the open/closed flag equal but moves the epoch, so it is still a detected, logged
    /// tamper. The epoch is never rewound; after a detected tamper the next bracket compares clean.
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
    /// The same instant-comparison limit applies to the replay permit: code that both ISSUES and CONSUMES
    /// a permit inside one bracket leaves the flag exactly as it found it and is invisible here by design —
    /// which costs nothing, because reaching <see cref="TransactionGate"/> at all requires hot-loaded code
    /// to resolve the <c>RvtDevHarness.Shim</c> assembly, and both loaders refuse to answer for that name
    /// (net48: <see cref="LoaderNet48.ExclusionPrefixes"/> via the scoped resolve handler; net8: the
    /// collectible <c>LoaderAlc.ImplAlc.Load</c> override, which defers on the same
    /// <see cref="LoaderNet48.IsExcluded"/> list).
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
        /// <summary>Reads all three rails. Cheap; safe to call on the UI thread.</summary>
        public static RailState Capture()
        {
            return new RailState(TransactionGate.IsOpen, SaveSyncGuardState.IsActive, TransactionGate.ReplayPermitPending, TransactionGate.Epoch);
        }

        /// <summary>
        /// Compares the live rails against <paramref name="snapshot"/>, restoring and logging any that
        /// changed. Returns true when at least one rail had to be restored. Never throws — it runs in a
        /// <c>finally</c> on the Revit UI thread.
        ///
        /// When anything WAS restored the pending previewed change is additionally discarded (design §3:
        /// a proposal reviewed under tampered rails must not remain acceptable) and the overlay cleared.
        /// Both are no-ops when nothing is pending.
        /// </summary>
        public static bool RestoreIfChanged(RailState snapshot, string typeName)
        {
            var changed = false;
            var name = string.IsNullOrEmpty(typeName) ? "(unknown type)" : typeName;

            try
            {
                var openChanged = TransactionGate.IsOpen != snapshot.GateOpen;
                var currentEpoch = TransactionGate.Epoch;
                var epochChanged = currentEpoch != snapshot.GateEpoch;

                if (openChanged)
                {
                    changed = true;
                    // The only restore path. Never calls the opener, so the epoch is not bumped.
                    TransactionGate.RestoreGateState(snapshot.GateOpen);

                    SafeError("SECURITY: hot-loaded '" + name + "' changed gate during execution; reverted.");
                }

                if (epochChanged)
                {
                    changed = true;
                    SafeError("SECURITY: hot-loaded '" + name + "' called the gate opener during execution (open-epoch " +
                              snapshot.GateEpoch + " -> " + currentEpoch + "); " +
                              (openChanged ? "gate state reverted." : "gate state is as before but an open happened inside the run."));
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

            try
            {
                // The one-shot replay permit is human-only in exactly the way the gate is, so a permit that
                // APPEARED while hot-loaded code ran can only have been minted by that code reflecting into
                // the shim. It is destroyed, never honoured. A permit that DISAPPEARED was consumed by
                // something other than the replay this bracket wraps (the legitimate replay consumes its
                // permit BEFORE capturing rails) — that is equally a tamper signal, but "restoring" it would
                // mean ISSUING one, which is a permission grant and therefore never done here.
                if (TransactionGate.ReplayPermitPending != snapshot.ReplayPermitPending)
                {
                    changed = true;
                    if (TransactionGate.ReplayPermitPending)
                    {
                        TransactionGate.RevokeReplayPermit("tamper rail: it appeared during '" + name + "'");
                        SafeError("SECURITY: hot-loaded '" + name + "' armed a replay permit during execution; revoked.");
                    }
                    else
                    {
                        SafeError("SECURITY: the replay permit armed before '" + name + "' ran was consumed during its execution; not reissued.");
                    }
                }
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: could not evaluate the replay permit after '" + name + "' ran.", ex);
            }

            if (changed)
            {
                // A previewed change the human is being asked to accept was reviewed under the rails as
                // they were BEFORE the tamper. Discard it rather than leave an acceptable proposal behind.
                try
                {
                    PendingChangeState.Store.MarkTamper();
                    PreviewOverlayState.Store.Clear();
                }
                catch (Exception ex)
                {
                    SafeError("SECURITY: could not discard the pending previewed change after restoring a rail for '" + name + "'.", ex);
                }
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
