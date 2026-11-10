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
        internal RailState(bool gateOpen, bool saveGuardActive, bool replayPermitPending, long gateEpoch)
        {
            GateOpen = gateOpen;
            SaveGuardActive = saveGuardActive;
            ReplayPermitPending = replayPermitPending;
            GateEpoch = gateEpoch;
        }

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
    /// <c>finally</c>: any difference is put back and logged at Error, so a single line in
    /// <c>rvtharness logs</c> names the type that tried it.
    ///
    /// The gate is additionally compared by its monotonic open-epoch (<see cref="TransactionGate.Epoch"/>,
    /// bumped by every call to the opener): an open-then-close, close-then-open or open-while-open inside
    /// one run leaves the open/closed flag equal but moves the epoch, so it is still a detected, logged
    /// tamper. The epoch is never rewound; after a detected tamper the next bracket compares clean.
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
    /// back before the restore, rewinds the epoch, writes <c>_ackFromEpoch</c>/<c>_ackToEpoch</c>/<c>_tamperCount</c>,
    /// or calls <c>TransactionGate.RestoreGateState(true)</c> or <c>RailSnapshot.RestoreIfChanged</c> with a forged
    /// <c>RailState</c> (both non-public; from WP-1.4e on, <c>RestoreIfChanged</c> and <c>RailState</c> are reachable
    /// only by NonPublic reflection). A direct write to the gate's open flag that is still in place when the
    /// bracket restores IS detected, because the bracket compares state; what the epoch alone would miss is an
    /// epoch-free opener (such as <c>RestoreGateState(true)</c>), which the state comparison catches only while
    /// the gate is left open. <c>RailSnapshot</c>, <c>RailState</c> and the replay-permit members are <c>internal</c>,
    /// which removes the public-reflection route only; NonPublic reflection can still reach them.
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
    internal static class RailSnapshot
    {
        private static long _tamperCount, _securityLineCount;

        // Nested-bracket acknowledgement (WP-1.4c): an inner bracket that reported a tamper records
        // (its captured epoch -> the live epoch) here, so the OUTER bracket treats exactly that epoch move
        // as already reported. The epoch itself is never written. See RestoreIfChanged.
        private static long _ackFromEpoch = -1, _ackToEpoch = -1;

        /// <summary>Count of <see cref="RestoreIfChanged"/> calls that reported a change. Counts only; grants nothing.</summary>
        internal static long TamperCount => Interlocked.Read(ref _tamperCount);

        /// <summary>Count of SECURITY log lines this class emitted. Counts only; grants nothing.</summary>
        internal static long SecurityLineCount => Interlocked.Read(ref _securityLineCount);

        /// <summary>Reads all three rails. Cheap; safe to call on the UI thread.</summary>
        internal static RailState Capture()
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
        internal static bool RestoreIfChanged(RailState snapshot, string typeName)
        {
            var changed = false;
            var name = string.IsNullOrEmpty(typeName) ? "(unknown type)" : typeName;

            try
            {
                var openChanged = TransactionGate.IsOpen != snapshot.GateOpen;
                var currentEpoch = TransactionGate.Epoch;
                // An epoch move is "already reported" ONLY when an inner bracket recorded exactly this
                // (captured -> live) pair. A tamper before the inner capture or after the inner restore
                // does not match and is reported here.
                var epochChanged = currentEpoch != snapshot.GateEpoch &&
                                   !(Interlocked.Read(ref _ackFromEpoch) == snapshot.GateEpoch &&
                                     Interlocked.Read(ref _ackToEpoch) == currentEpoch);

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
                Interlocked.Increment(ref _tamperCount);
                Interlocked.Exchange(ref _ackFromEpoch, snapshot.GateEpoch);
                Interlocked.Exchange(ref _ackToEpoch, TransactionGate.Epoch);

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

        private static void SafeError(string message, Exception? ex = null)
        {
            if (message is string text && text.StartsWith("SECURITY:", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _securityLineCount);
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
                       "The harness restored what it could, discarded any pending previewed change, and logged SECURITY lines (see 'rvtharness logs'). " +
                       "Effects the run already had - committed model changes, a completed core swap - were NOT undone and may persist: inspect the model and tell the human. " +
                       "If the human clicked 'Open Gate' or 'Allow Save/Sync' during the run, that click alone can cause this report.";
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
