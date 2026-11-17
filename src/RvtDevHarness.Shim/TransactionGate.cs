using System;
using System.Threading;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The harness's human-controlled permission gate (design §2). Closed at every session start and
    /// openable ONLY by a human clicking the ribbon (<see cref="OpenTransactionGateCommand"/>) — there is
    /// deliberately no protocol op, request field, or environment switch that can open it, so an LLM
    /// driving the CLI cannot open it for itself.
    ///
    /// Enforcement lives at the single dispatch point, <see cref="CommandInvoker.Invoke"/>, so the pipe
    /// and the (later) HTTP transport share one decision and no second path can bypass it.
    ///
    /// State is process-wide and deliberately not persisted: it is a gate, not a setting, and must
    /// re-close on every Revit restart. Revit-free (link-compiled into the unit tests).
    ///
    /// It also holds the change-preview feature's ONE-SHOT REPLAY PERMIT (design §7) — a separate,
    /// single-use permission with the same human-only property. See the permit region below for why it is
    /// not simply "open the gate for a moment".
    /// </summary>
    public static class TransactionGate
    {
        // volatile: written on the Revit UI thread (ribbon) and read on pipe/HTTP worker threads.
        private static volatile bool _isOpen;

        /// <summary>Whether model-modifying hot-loaded code is currently allowed to run. Starts false.</summary>
        public static bool IsOpen => _isOpen;

        // Counts calls to the human-only opener. Monotonic: never decremented, reset or rewritten.
        private static long _epoch;

        /// <summary>
        /// Monotonic count of <see cref="Open"/> calls this process has seen (including calls while already
        /// open). Read-only; <see cref="RailSnapshot"/> captures it so an open-then-close or close-then-open
        /// inside one hot-loaded run is detected even though the open/closed flag ends up equal.
        /// Interlocked.Read because a 64-bit read is not atomic on net48 x86.
        /// </summary>
        public static long Epoch => Interlocked.Read(ref _epoch);

        /// <summary>
        /// Opens the gate. internal: reachable only from the human ribbon command and tests; this is hygiene,
        /// not a boundary against reflection. RailSnapshot detects CALLS to this opener (the epoch) and any
        /// open left behind (the flag). A reflecting impl that writes `_isOpen`/`_epoch` directly is the
        /// residual described at RailSnapshot.cs ('RESIDUAL RISK').
        /// </summary>
        internal static void Open()
        {
            Interlocked.Increment(ref _epoch);
            _isOpen = true;
            SafeLog("TransactionGate opened by the ribbon: model-modifying commands are now allowed.");
        }

        /// <summary>
        /// Closes the gate. Called only from the human-driven ribbon command. Also REVOKES any replay
        /// permit that has not been consumed: closing the gate is the human's "stop" button, and a permit
        /// left armed across it would be a second, invisible way in.
        /// internal: hygiene, not a boundary against NonPublic reflection.
        /// </summary>
        internal static void Close()
        {
            _isOpen = false;
            RevokeReplayPermit("the gate was closed");
            SafeLog("TransactionGate closed: only [RvtDevHarness.HarnessQuery] types may run.");
        }

        /// <summary>
        /// The tamper rail's ONLY way to put the gate back, and it can only CLOSE it. The rail reverts a change
        /// toward more permissive (closed to open) and keeps a change toward less permissive (open to closed,
        /// for example the human's toggle click delivered by a message pump during a run), so it never has a
        /// reason to open the gate. It replaced <c>RestoreGateState(bool)</c>, whose open branch set the flag
        /// without the epoch; no epoch-free opener is left in the shim. Goes through <see cref="Close"/>, which also revokes any replay permit. Never changes the epoch
        /// (the epoch is evidence of what happened and is never rewound). internal: not reachable from a
        /// protocol path.
        /// </summary>
        internal static void RestoreGateClosed()
        {
            SafeLog("TransactionGate: gate RESTORED to closed by the tamper rail.");
            Close();
        }

        // ---------------------------------------------------------------------------------------------
        // One-shot replay permit (change preview, design §7)
        //
        // A permit is a SEPARATE, single-use permission that lets exactly one shim-initiated replay of an
        // already-previewed change run its own committed transaction. It is deliberately NOT the gate:
        //   * the global open/closed state is neither read nor changed by a replay, so accepting one
        //     change never leaves the session more permissive than it was;
        //   * it is issued ONLY by the human-driven ribbon Accept command, immediately before the replay
        //     it authorises, and consumed by CommandInvoker.Replay. There is no protocol op, request
        //     field, environment switch or kernel-service method that issues one — exactly like the gate;
        //   * it is never persisted, so it cannot survive a Revit restart;
        //   * it is revoked by Close() and by the tamper rail (RailSnapshot), so a permit that appears
        //     while hot-loaded code is running is destroyed rather than honoured.
        // Interlocked, because it is armed on the UI thread and read/consumed there too, while
        // ReplayPermitPending is read from transport threads for status and logging.
        // ---------------------------------------------------------------------------------------------

        private const int PermitAbsent = 0;
        private const int PermitPending = 1;

        private static int _replayPermit = PermitAbsent;

        /// <summary>Whether an unconsumed replay permit is currently armed. Diagnostics/tests only — never a decision input.</summary>
        public static bool ReplayPermitPending => Interlocked.CompareExchange(ref _replayPermit, PermitAbsent, PermitAbsent) == PermitPending;

        /// <summary>
        /// Arms the one-shot replay permit. Called ONLY from the human-driven ribbon Accept command,
        /// immediately before the replay it authorises. Issuing twice without a consume leaves exactly one
        /// permit (it is a flag, not a counter), so a double click can never buy two replays.
        /// </summary>
        internal static void IssueReplayPermit()
        {
            Interlocked.Exchange(ref _replayPermit, PermitPending);
            SafeLog("TransactionGate: one-shot replay permit ISSUED by the ribbon (Accept); it authorises exactly one replay and is not the gate.");
        }

        /// <summary>
        /// Atomically consumes the permit. Returns true for exactly ONE caller per
        /// <see cref="IssueReplayPermit"/>; every later call returns false until a human issues another.
        /// </summary>
        internal static bool TryConsumeReplayPermit()
        {
            var consumed = Interlocked.Exchange(ref _replayPermit, PermitAbsent) == PermitPending;
            SafeLog(consumed
                ? "TransactionGate: replay permit CONSUMED by a replay."
                : "TransactionGate: replay refused — no replay permit was armed.");
            return consumed;
        }

        /// <summary>
        /// Destroys an unconsumed permit. Used by <see cref="Close"/> and by the tamper rail; a no-op
        /// (and silent) when no permit was armed. Never grants anything.
        /// </summary>
        internal static void RevokeReplayPermit(string reason)
        {
            if (Interlocked.Exchange(ref _replayPermit, PermitAbsent) == PermitPending)
            {
                SafeLog("TransactionGate: unconsumed replay permit REVOKED (" +
                        (string.IsNullOrEmpty(reason) ? "no reason given" : reason) + ").");
            }
        }

        private static void SafeLog(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch
            {
                // A gate transition must never fail because logging failed.
            }
        }
    }
}
