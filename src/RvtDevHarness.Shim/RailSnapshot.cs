using System;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The safety rails' state at one instant: the transaction gate, the save/sync guard, and whether an
    /// unconsumed one-shot replay permit was armed, plus the gate's open-epoch.
    /// </summary>
    internal readonly struct RailState
    {
        internal RailState(bool gateOpen, bool saveGuardActive, bool replayPermitPending, long gateEpoch, long sequence = 0)
        {
            GateOpen = gateOpen;
            SaveGuardActive = saveGuardActive;
            ReplayPermitPending = replayPermitPending;
            GateEpoch = gateEpoch;
            Sequence = sequence;
        }

        /// <summary>
        /// Capture order (1, 2, 3, ... per process; 0 only for a hand-built state). A bracket captured later than
        /// this one and reported before it is NESTED inside it (every bracket runs on the UI thread, last in first
        /// out), which is how a kept less-permissive change is reported once rather than by every enclosing bracket.
        /// </summary>
        internal long Sequence { get; }

        /// <summary>The value of <see cref="TransactionGate.Epoch"/> (count of gate-opener calls) when captured.</summary>
        internal long GateEpoch { get; }

        /// <summary>Whether <see cref="TransactionGate"/> was open.</summary>
        internal bool GateOpen { get; }

        /// <summary>Whether the save/sync guard was armed.</summary>
        internal bool SaveGuardActive { get; }

        /// <summary>Whether an unconsumed one-shot replay permit was armed (design §7).</summary>
        internal bool ReplayPermitPending { get; }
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
    /// <c>finally</c>: any difference is logged at Error (SECURITY), so a single line in
    /// <c>rvtharness logs</c> names the type that tried it.
    ///
    /// DIRECTION RULE (ribbon UI cleanup): the rail never moves a rail toward MORE permissive. A change toward
    /// more permissive - gate closed to open, guard armed to lifted, a replay permit that appeared, an open-epoch
    /// bump - is reverted (the epoch itself is evidence and is only reported). A change toward LESS permissive -
    /// gate open to closed, guard lifted to armed, a pending permit that disappeared - is KEPT and reported. The
    /// motivating case is the human's gate toggle delivered by a message pump during a run: the click closes the
    /// gate, and putting it back to OPEN would undo the human's "stop" (with a ribbon that still read CLOSED).
    /// Either way the bracket reports the change, so the caller still gets the <see cref="RailTamper"/> error and
    /// any pending previewed change is discarded; and the ribbon is refreshed (<see cref="SetRailsChangedListener"/>).
    /// The rule is not only relative to a bracket's own capture: (a) when the opener ran inside the run and the
    /// gate is open at the end (open-while-open, or close-then-reopen), the gate is CLOSED - a human open is
    /// refused while a work item is in flight (the human-command busy rule, OpenTransactionGateCommand), so no
    /// legitimate open is lost there; in a bracket outside a work item (ribbon Re-run, Accept replay and its unload,
    /// AppEventRelay delivery, CoreHost startup) a human close-then-reopen also ends CLOSED, intended and visible
    /// (SECURITY line, ribbon refresh); and (b) when a NESTED bracket kept a less-permissive value (its acknowledgement Sequence is later than
    /// this capture) and the rail is more permissive again now, it is put back to the kept value: gate closed,
    /// guard re-armed, permit revoked (never reissued). Acknowledgements only ever SILENCE the report of a kept
    /// value or ADD a revert; none of them can skip a revert.
    ///
    /// The gate is additionally compared by its monotonic open-epoch (<see cref="TransactionGate.Epoch"/>,
    /// bumped by every call to the opener): an open-then-close, close-then-open or open-while-open inside
    /// one run leaves the open/closed flag equal but moves the epoch, so it is still a detected, logged
    /// tamper, and the gate ends CLOSED. The epoch is never rewound; after a detected tamper the next bracket
    /// compares clean.
    ///
    /// <see cref="CommandInvoker"/> turns a reported change into an error outcome (<see cref="RailTamper"/>); the
    /// epoch detects calls to the opener, not direct writes to <c>_isOpen</c>/<c>_epoch</c> (the residual at RESIDUAL RISK below).
    ///
    /// Revit-free on purpose (it reads <see cref="TransactionGate"/> and <see cref="SaveSyncGuardState"/>,
    /// never <see cref="SaveSyncGuard"/> itself) so it is link-compiled into the unit tests and its
    /// behaviour is asserted there rather than only in a live Revit.
    ///
    /// Since the kernel/core split (design §19) the same bracket also wraps every core entry point the
    /// kernel controls on the UI thread: <c>HarnessEventHandler.Execute</c> brackets every work
    /// item (so a core's dispatched closure and <c>CoreHost.Reload</c> are covered), and <c>CoreHost</c>
    /// brackets <c>IHarnessCore.Start</c> and <c>Stop</c>. The human Accept replay and the ribbon Re-run, which
    /// run outside a work item, unload their impl inside <see cref="DisposeBracketed"/> (WP-1.4e), because impl
    /// code can run during the unload after the invoke bracket has already restored the rails.
    ///
    /// RESIDUAL RISK, deliberately not solved here: this is a check at one instant, not an
    /// invariant. Hot-loaded code that starts a background thread (or registers a Revit event handler,
    /// or an Idling callback) which flips a rail AFTER <see cref="RestoreIfChanged"/> has run will not
    /// be caught — the flip happens outside the window. Closing that would need the rails to be
    /// unwritable from outside a human-driven call stack, which the CLR does not give us for a static
    /// in the same assembly. The rails' primary defence remains that they are default-safe and that
    /// nothing on the wire can open them; this rail catches the straightforward in-band attempt.
    /// NonPublic reflection is not reliably detected when it writes <c>_isOpen</c>/<c>_epoch</c> and puts them
    /// back before the restore, rewinds the epoch, writes <c>_ackFromEpoch</c>/<c>_ackToEpoch</c>/<c>_tamperCount</c>
    /// or the kept-change acknowledgements (<c>_gateKeptAck*</c>, <c>_guardKeptAckSeq</c>, <c>_permitKeptAckSeq</c>),
    /// replaces the rails-changed listener or the (observe-only) <c>SecurityLineObserver</c>, or calls <c>RailSnapshot.RestoreIfChanged</c> with a forged
    /// <c>RailState</c> (non-public; from WP-1.4e on, <c>RestoreIfChanged</c> and <c>RailState</c> are reachable
    /// only by NonPublic reflection). A direct write to the gate's open flag that is still in place when the
    /// bracket restores IS detected, because the bracket compares state; what the epoch alone would miss is an
    /// epoch-free write of the flag, which the state comparison catches only while the gate is left open (the
    /// shim itself has no epoch-free opener since <c>RestoreGateState(true)</c> was replaced by
    /// <see cref="TransactionGate.RestoreGateClosed"/>). <c>RailSnapshot</c>, <c>RailState</c> and the replay-permit
    /// members are <c>internal</c>, which removes the public-reflection route only; NonPublic reflection can still
    /// reach them.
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
    /// produce false SECURITY lines, or worse, revert a human's deliberate open. The invariant the core
    /// does NOT get to break is the one that matters: no protocol path opens the gate or lifts the guard,
    /// impls still go through <see cref="CommandInvoker"/>, and a core reaching around this rail to flip
    /// a boolean is a harness bug to be found in review, not an untrusted input to be contained.
    /// </summary>
    internal static class RailSnapshot
    {
        private static long _tamperCount, _securityLineCount;

        // Nested-bracket acknowledgement (WP-1.4c): an inner bracket that reported a tamper records
        // (its captured epoch -> the live epoch) here, so the OUTER bracket treats exactly that epoch move
        // as already reported. The epoch itself is never written. See RestoreIfChanged.
        private static long _ackFromEpoch = -1, _ackToEpoch = -1;

        // Kept-change acknowledgement: a bracket that reported a KEPT (less-permissive) change records the
        // Sequence of its own snapshot here (and, for the gate, the live epoch). An ENCLOSING bracket - captured
        // earlier, so with a smaller Sequence - then sees the same persistent difference but treats it as already
        // reported. Without this every enclosing bracket (the work item around CommandInvoker, for one) would
        // log and report the same human close again. An acknowledgement can only SILENCE a report of a
        // less-permissive change; it never suppresses a revert. A stale one (from a bracket that did not run
        // inside the current one) has a smaller Sequence and does not match.
        private static long _gateKeptAckSeq = -1, _gateKeptAckEpoch = -1, _guardKeptAckSeq = -1, _permitKeptAckSeq = -1;

        // Capture order. Incremented by every Capture.
        private static long _captureSeq;

        // Called after a bracket reported a change (the shim wires RibbonState.Refresh at startup; unit tests wire
        // a counter). Only invoked on the thread that registered it - the Revit UI thread - because a ribbon
        // refresh off that thread would touch Revit UI objects from the wrong thread.
        private static Action? _railsChangedListener;
        private static int _listenerThreadId = -1;

        /// <summary>Count of <see cref="RestoreIfChanged"/> calls that reported a change. Counts only; grants nothing.</summary>
        internal static long TamperCount => Interlocked.Read(ref _tamperCount);

        /// <summary>Count of SECURITY log lines this class emitted. Counts only; grants nothing.</summary>
        internal static long SecurityLineCount => Interlocked.Read(ref _securityLineCount);

        /// <summary>Reads all three rails. Cheap; safe to call on the UI thread.</summary>
        internal static RailState Capture()
        {
            return new RailState(
                TransactionGate.IsOpen,
                SaveSyncGuardState.IsActive,
                TransactionGate.ReplayPermitPending,
                TransactionGate.Epoch,
                Interlocked.Increment(ref _captureSeq));
        }

        /// <summary>
        /// Registers what runs after a bracket reported a rail change: in the shim, <c>RibbonState.Refresh</c>,
        /// so the gate toggle and the Save/Sync button never show a state the rail just changed or kept, and a
        /// discarded pending change leaves the options bar. Records the CALLING thread as the only thread the
        /// listener runs on, so <see cref="ShimApp"/> calls it from <c>OnStartup</c> (the Revit UI thread).
        /// Null unregisters. Purely cosmetic - nothing reads the listener for a decision.
        /// </summary>
        internal static void SetRailsChangedListener(Action? listener)
        {
            Volatile.Write(ref _listenerThreadId, Environment.CurrentManagedThreadId);
            Volatile.Write(ref _railsChangedListener, listener);
        }

        /// <summary>
        /// Compares the live rails against <paramref name="snapshot"/> and applies the direction rule (class
        /// summary): a change toward MORE permissive is reverted, a change toward LESS permissive is kept; both
        /// are logged as SECURITY. Returns true when this bracket reported a change (reverted or kept); a kept
        /// change that a NESTED bracket already reported is not reported again here. Never throws — it runs in a
        /// <c>finally</c> on the Revit UI thread. Never moves a rail toward more permissive.
        ///
        /// When anything WAS reported the pending previewed change is additionally discarded (design §3:
        /// a proposal reviewed under changed rails must not remain acceptable) and the overlay cleared.
        /// Both are no-ops when nothing is pending. Then the rails-changed listener (the ribbon refresh) runs.
        /// </summary>
        internal static bool RestoreIfChanged(RailState snapshot, string typeName)
        {
            var changed = false;
            var name = string.IsNullOrEmpty(typeName) ? "(unknown type)" : typeName;

            try
            {
                var gateOpenNow = TransactionGate.IsOpen;
                var currentEpoch = TransactionGate.Epoch;
                // An epoch move is "already reported" ONLY when an inner bracket recorded exactly this
                // (captured -> live) pair. A tamper before the inner capture or after the inner restore
                // does not match and is reported here.
                var epochChanged = currentEpoch != snapshot.GateEpoch &&
                                   !(Interlocked.Read(ref _ackFromEpoch) == snapshot.GateEpoch &&
                                     Interlocked.Read(ref _ackToEpoch) == currentEpoch);

                string gateOutcome = "gate state is as before but an open happened inside the run.";

                // A NESTED bracket (captured after this one) kept a close: the human's stop. A gate that is open
                // again now was reopened after that, in this bracket's scope.
                var gateKeptClosedByInner = Interlocked.Read(ref _gateKeptAckSeq) > snapshot.Sequence;

                if (gateOpenNow && !snapshot.GateOpen)
                {
                    // MORE permissive (closed -> open): reverted. The only restore path; it can only close and
                    // never calls the opener, so the epoch is not bumped. No acknowledgement can skip this branch.
                    changed = true;
                    TransactionGate.RestoreGateClosed();
                    gateOutcome = "gate state reverted.";

                    SafeError("SECURITY: hot-loaded '" + name + "' changed gate during execution; reverted.");
                }
                else if (gateOpenNow && gateKeptClosedByInner)
                {
                    // MORE permissive relative to the value a nested bracket KEPT (open -> kept closed -> open):
                    // closed again, so a human's stop cannot be undone by code that runs after the inner bracket.
                    // The acknowledgement moves to the live epoch so an enclosing bracket does not re-report the
                    // (again) closed gate; its Sequence is already later than every enclosing capture.
                    changed = true;
                    TransactionGate.RestoreGateClosed();
                    Interlocked.Exchange(ref _gateKeptAckEpoch, currentEpoch);
                    gateOutcome = "gate CLOSED again.";

                    SafeError("SECURITY: the gate was reopened around hot-loaded '" + name +
                              "' after a nested run kept it CLOSED; closed again (less permissive).");
                }
                else if (!gateOpenNow && snapshot.GateOpen)
                {
                    // LESS permissive (open -> closed): KEPT. A human's toggle click delivered by a message pump
                    // during the run looks exactly like this; reopening would undo the human's "stop".
                    gateOutcome = "gate kept CLOSED.";
                    var alreadyReported = Interlocked.Read(ref _gateKeptAckSeq) > snapshot.Sequence &&
                                          Interlocked.Read(ref _gateKeptAckEpoch) == currentEpoch;
                    if (!alreadyReported)
                    {
                        changed = true;
                        Interlocked.Exchange(ref _gateKeptAckEpoch, currentEpoch);
                        Interlocked.Exchange(ref _gateKeptAckSeq, snapshot.Sequence);

                        SafeError("SECURITY: the gate was closed while hot-loaded '" + name +
                                  "' ran (a human toggle click, or the code itself); kept CLOSED (less permissive), not reopened.");
                    }
                }

                if (epochChanged)
                {
                    changed = true;
                    if (TransactionGate.IsOpen)
                    {
                        // The opener ran inside the run and the gate is open at the end (open-while-open, or a
                        // close then a reopen). A real human open is refused while a WORK ITEM is in flight (the
                        // human-command busy rule reads HarnessEventHandler.IsBusy), so inside a work item closing
                        // loses no legitimate open. Brackets outside a work item - the ribbon Re-run, the Accept
                        // replay and its unload, AppEventRelay delivery, CoreHost startup - are not covered by that
                        // rule: there a human close-then-reopen delivered by a message pump also ends CLOSED. That
                        // is intended (the less-permissive outcome) and visible: the SECURITY line below and the
                        // ribbon refresh; the human clicks the toggle again. Reaching here means the gate was open at this
                        // capture (the branches above close every other open), so this is a close of that state:
                        // acknowledged like a kept close, so an enclosing bracket does not report it again.
                        TransactionGate.RestoreGateClosed();
                        Interlocked.Exchange(ref _gateKeptAckEpoch, currentEpoch);
                        Interlocked.Exchange(ref _gateKeptAckSeq, snapshot.Sequence);
                        gateOutcome = "gate CLOSED (less permissive).";
                    }

                    SafeError("SECURITY: hot-loaded '" + name + "' called the gate opener during execution (open-epoch " +
                              snapshot.GateEpoch + " -> " + currentEpoch + "); " + gateOutcome);
                }
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: could not restore the transaction gate after '" + name + "' changed it.", ex);
            }

            try
            {
                var guardActiveNow = SaveSyncGuardState.IsActive;
                if (!guardActiveNow && snapshot.SaveGuardActive)
                {
                    // MORE permissive (armed -> lifted): re-armed.
                    changed = true;
                    SaveSyncGuardState.Set(true);
                    SafeError("SECURITY: hot-loaded '" + name + "' changed save guard during execution; reverted.");
                }
                else if (!guardActiveNow && Interlocked.Read(ref _guardKeptAckSeq) > snapshot.Sequence)
                {
                    // MORE permissive relative to the value a NESTED bracket kept (lifted -> kept armed -> lifted):
                    // re-armed, so a re-arm cannot be undone by code that runs after the inner bracket. The
                    // acknowledgement stays, so an enclosing bracket stays silent for the (again) armed guard.
                    changed = true;
                    SaveSyncGuardState.Set(true);
                    SafeError("SECURITY: the save/sync guard was lifted around hot-loaded '" + name +
                              "' after a nested run kept it BLOCKED; re-armed (less permissive).");
                }
                else if (guardActiveNow && !snapshot.SaveGuardActive)
                {
                    // LESS permissive (lifted -> armed): KEPT, like a human re-arm click during the run.
                    if (Interlocked.Read(ref _guardKeptAckSeq) <= snapshot.Sequence)
                    {
                        changed = true;
                        Interlocked.Exchange(ref _guardKeptAckSeq, snapshot.Sequence);
                        SafeError("SECURITY: the save/sync guard was re-armed while hot-loaded '" + name +
                                  "' ran (a human click, or the code itself); kept BLOCKED (less permissive), not lifted again.");
                    }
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
                // the shim. It is destroyed, never honoured (MORE permissive: reverted). A permit that
                // DISAPPEARED was consumed by something other than the replay this bracket wraps (the legitimate
                // replay consumes its permit BEFORE capturing rails), or revoked by a gate close - LESS
                // permissive, so it is KEPT: "restoring" it would mean ISSUING one, a permission grant.
                var permitNow = TransactionGate.ReplayPermitPending;
                if (permitNow && !snapshot.ReplayPermitPending)
                {
                    changed = true;
                    TransactionGate.RevokeReplayPermit("tamper rail: it appeared during '" + name + "'");
                    SafeError("SECURITY: hot-loaded '" + name + "' armed a replay permit during execution; revoked.");
                }
                else if (permitNow && Interlocked.Read(ref _permitKeptAckSeq) > snapshot.Sequence)
                {
                    // A permit present again after a NESTED bracket kept its revocation can only have been minted
                    // after it: revoked (never reissued, never honoured).
                    changed = true;
                    TransactionGate.RevokeReplayPermit("tamper rail: it reappeared around '" + name + "'");
                    SafeError("SECURITY: a replay permit was armed around hot-loaded '" + name +
                              "' after a nested run kept the permit revoked; revoked again.");
                }
                else if (!permitNow && snapshot.ReplayPermitPending)
                {
                    if (Interlocked.Read(ref _permitKeptAckSeq) <= snapshot.Sequence)
                    {
                        changed = true;
                        Interlocked.Exchange(ref _permitKeptAckSeq, snapshot.Sequence);
                        SafeError("SECURITY: the replay permit armed before '" + name +
                                  "' ran was consumed or revoked during its execution; kept revoked (less permissive), not reissued.");
                    }
                }
            }
            catch (Exception ex)
            {
                SafeError("SECURITY: could not evaluate the replay permit after '" + name + "' ran.", ex);
            }

            if (changed)
            {
                Interlocked.Increment(ref _tamperCount);
                Interlocked.Exchange(ref _ackFromEpoch, snapshot.GateEpoch);
                Interlocked.Exchange(ref _ackToEpoch, TransactionGate.Epoch);

                // A previewed change the human is being asked to accept was reviewed under the rails as
                // they were BEFORE the change. Discard it rather than leave an acceptable proposal behind.
                try
                {
                    PendingChangeState.Store.MarkTamper();
                    PreviewOverlayState.Store.Clear();
                }
                catch (Exception ex)
                {
                    SafeError("SECURITY: could not discard the pending previewed change after restoring a rail for '" + name + "'.", ex);
                }

                // Last: the ribbon must show the rails as they are NOW (reverted or kept) and the discard above.
                NotifyRailsChanged(name);
            }

            return changed;
        }

        /// <summary>
        /// Runs the rails-changed listener (the ribbon refresh) on its registering thread only. Never throws: a
        /// failure, or a call on another thread, is logged (not SECURITY) and the ribbon may be stale until the
        /// next refresh. The rails themselves are already correct when this runs.
        /// </summary>
        private static void NotifyRailsChanged(string name)
        {
            try
            {
                var listener = Volatile.Read(ref _railsChangedListener);
                if (listener == null)
                {
                    return;
                }

                if (Environment.CurrentManagedThreadId != Volatile.Read(ref _listenerThreadId))
                {
                    SafeError("RailSnapshot: a rail change around '" + name + "' was reported off the UI thread; " +
                              "the ribbon was NOT refreshed and may be stale until its next refresh.");
                    return;
                }

                listener();
            }
            catch (Exception ex)
            {
                SafeError("RailSnapshot: refreshing the ribbon after a rail change around '" + name + "' failed; it may be stale.", ex);
            }
        }

        /// <summary>
        /// Disposes (unloads) a hot-loaded impl INSIDE a rail bracket. Impl code can run during the unload
        /// (AssemblyLoadContext.Unloading on net8, finalizers after GC.WaitForPendingFinalizers) after the invoke
        /// bracket has already restored the rails. Never throws. Returns true when a rail change was reverted.
        /// A dispose failure is logged as an ordinary error (not a SECURITY line); a null target only
        /// captures and compares.
        /// <para>
        /// The same window also carries the Python host-slot check (WP-1.9b audit F1), for the same reason:
        /// <see cref="PythonBridge.CaptureHostSlot"/> before the dispose, <see cref="PythonBridge.RestoreHostSlot"/>
        /// after the rail restore, with the constant context <c>"unload"</c> (never <paramref name="label"/>, so
        /// the slot line stays kernel text only). The slot check is not a rail: it never changes the return value.
        /// This covers the Accept replay and the ribbon Re-run. KernelServices' run/query/eval and preview paths
        /// wrap their dispose in the same host-slot pair directly and leave the rails to the work-item bracket
        /// (an inner rail bracket there would ack an unload-time tamper before a preview option is registered).
        /// The CORE's loader is disposed by <c>CoreHost</c>, not here.
        /// </para>
        /// </summary>
        internal static bool DisposeBracketed(IDisposable? target, string label)
        {
            var name = string.IsNullOrEmpty(label) ? "(unknown)" : label;
            var rails = Capture();
            var hostSlot = PythonBridge.CaptureHostSlot();
            var changed = false;

            try
            {
                target?.Dispose();
            }
            catch (Exception ex)
            {
                SafeError("disposing '" + name + "' failed.", ex);
            }
            finally
            {
                changed = RestoreIfChanged(rails, label);
                PythonBridge.RestoreHostSlot(hostSlot, "unload");
            }

            return changed;
        }

        /// <summary>
        /// Test seam (observe-only): receives every SECURITY line this class writes, IN ADDITION to the shim log.
        /// It cannot replace or suppress the log line, and a throwing observer is ignored. Null in the shim.
        /// </summary>
        internal static Action<string>? SecurityLineObserver = null;

        private static void SafeError(string message, Exception? ex = null)
        {
            if (message is string text && text.StartsWith("SECURITY:", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _securityLineCount);
                try
                {
                    Volatile.Read(ref SecurityLineObserver)?.Invoke(text);
                }
                catch
                {
                    // An observer must never stop a restore.
                }
            }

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

    /// <summary>
    /// What the caller is told when <see cref="RailSnapshot.RestoreIfChanged"/> reported a change around a
    /// hot-loaded execution (WP-1.4c). Pure and Revit-free. It changes the RESPONSE only: it does not roll
    /// back model changes the run already committed, and the message says so.
    ///
    /// The code is <see cref="ErrorCodes.Exception"/> (exit 1): the least-bad existing code, because
    /// <c>gate-closed</c> (exit 8) would tell an agent to ask the human to open a gate that was not the
    /// refusal, and <c>denied</c> means "retry later". The prefix identifies the report but is not proof of a tamper (an impl can put it in its own error text); the SECURITY log (<c>rvtharness logs</c>) is the authoritative record.
    /// </summary>
    internal static class RailTamper
    {
        internal const string ErrorCode = ErrorCodes.Exception;
        internal const string MessagePrefix = "rail-tamper:";

        /// <summary>The error text. Contains no token, path or secret; <paramref name="subject"/> is the type/op label.</summary>
        internal static string Message(string? subject, string? priorFailure)
        {
            var s = string.IsNullOrEmpty(subject) ? "(unknown)" : subject;
            var text = MessagePrefix + " while '" + s + "' ran, the transaction gate or the save/sync guard (or the replay permit) was changed. " +
                       "The harness reverted any change that made the session more permissive, kept any change that made it less permissive " +
                       "(a gate closed during the run stays CLOSED, a re-armed guard stays BLOCKED), discarded any pending previewed change, " +
                       "and logged SECURITY lines (see 'rvtharness logs'). " +
                       "Effects the run already had - committed model changes, a completed core swap - were NOT undone and may persist: inspect the model and tell the human. " +
                       "If the human clicked the gate toggle or the Save/Sync toggle during the run, that click alone can cause this report; " +
                       "check 'rvtharness status' for the gate and guard as they are now.";
            if (!string.IsNullOrEmpty(priorFailure))
            {
                text += " The run also failed: " + SanitizeQuoted(priorFailure);
            }
            return text;
        }

        /// <summary>Longest impl-supplied text <see cref="Message"/> quotes before cutting it (WP-1.4e A1).</summary>
        internal const int MaxQuotedLength = 500;

        /// <summary>
        /// Makes impl-supplied text safe to quote after the kernel's own text (WP-1.4d audit F2): every char
        /// below U+0020 (CR and LF included) and U+007F becomes one space, so it cannot start a fake "kernel"
        /// paragraph, and the result is cut to at most <see cref="MaxQuotedLength"/> chars with "..." appended
        /// when cut (never splitting a surrogate pair). Null and empty come back unchanged; text that needs
        /// neither change comes back as the same string. Pure.
        /// </summary>
        internal static string? SanitizeQuoted(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            var cut = text!.Length > MaxQuotedLength;
            var length = cut ? MaxQuotedLength : text.Length;
            if (cut && char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }

            char[]? chars = null;
            for (var i = 0; i < length; i++)
            {
                var c = text[i];
                if (c < ' ' || c == '\u007f')
                {
                    chars ??= text.ToCharArray(0, length);
                    chars[i] = ' ';
                }
            }

            if (chars == null && !cut)
            {
                return text;
            }

            var body = chars != null ? new string(chars) : text.Substring(0, length);
            return cut ? body + "..." : body;
        }

        /// <summary>The message and stack of the error a reported tamper produces (a named struct, not a tuple, to avoid a ValueTuple dependency on net48).</summary>
        internal readonly struct TamperErrorParts
        {
            internal TamperErrorParts(string message, string? stack)
            {
                Message = message;
                Stack = stack;
            }

            internal string Message { get; }
            internal string? Stack { get; }
        }

        /// <summary>Whether <paramref name="message"/> starts with <see cref="MessagePrefix"/> (ordinal). The prefix is impl-suppliable, so this is not proof of a tamper.</summary>
        internal static bool IsReport(string? message)
            => message != null && message.StartsWith(MessagePrefix, StringComparison.Ordinal);

        /// <summary>
        /// The error message and stack for a reported tamper over a run that succeeded
        /// (<paramref name="runSucceeded"/> true: nothing of the prior outcome is kept) or failed (its message is
        /// appended to the kernel's text and its stack is kept).
        /// </summary>
        internal static TamperErrorParts ToErrorParts(string? subject, bool runSucceeded, string? priorMessage, string? priorStack)
            => new TamperErrorParts(
                Message(subject, runSucceeded ? null : priorMessage),
                runSucceeded ? null : priorStack);

        /// <summary>
        /// Whether the outer bracket must replace the work item's response: a tamper was observed and either the
        /// outer bracket itself saw a change, or the response is not already an error carrying
        /// <see cref="MessagePrefix"/> (so the caller gets exactly one error). The prefix is impl-suppliable, so
        /// it suppresses the kernel's message only when the outer bracket saw no change of its own.
        /// </summary>
        internal static bool ShouldReplaceResponse(bool tamperObserved, bool outerChanged, bool isErrorResponse, string? errorMessage)
            => tamperObserved && (outerChanged || !(isErrorResponse && IsReport(errorMessage)));

        /// <summary>
        /// Applies <see cref="ShouldReplaceResponse"/>: returns <paramref name="response"/> itself when it stands,
        /// otherwise a new <see cref="ErrorResponse"/> carrying the kernel's text (the replaced error's text, if any,
        /// is appended after it) and the replaced error's stack and run id. The caller sets <c>Id</c>.
        /// </summary>
        internal static PipeResponse ShapeResponse(PipeResponse response, bool tamperObserved, bool outerChanged, string label)
        {
            var err = response as ErrorResponse;
            if (!ShouldReplaceResponse(tamperObserved, outerChanged, err != null, err?.Message))
            {
                return response;
            }

            var parts = ToErrorParts(label, err == null, err?.Message, err?.Stack);
            return new ErrorResponse { Code = ErrorCode, Message = parts.Message, Stack = parts.Stack, RunId = err?.RunId };
        }
    }
}
