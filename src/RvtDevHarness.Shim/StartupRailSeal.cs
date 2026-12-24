using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The one-shot latch that keeps the startup-only rail openers (<c>TransactionGate.OpenAtStartup</c> and
    /// <c>SaveSyncGuardState.TryLiftAtStartup</c>, reached through <c>SaveSyncGuard.AllowAtStartup</c>) from ever
    /// becoming runtime openers. <c>ShimApp.OnStartup</c> applies <c>startup.json</c> and then calls
    /// <see cref="Seal"/> in a <c>finally</c>, BEFORE the ExternalEvent, the core autoload and either transport
    /// exist, so no request and no hot-loaded code can run while the latch is still unsealed. Every later call to
    /// either startup opener is refused and changes nothing.
    ///
    /// Sealing is one-way in production: nothing in the shim unseals it. <see cref="ResetForTests"/> exists only
    /// for the link-compiled unit tests (same pattern as <c>HumanCommandContext.ResetForTests</c>); a source pin
    /// asserts that no shim file calls it. internal: hygiene, not a boundary against NonPublic reflection, which
    /// could equally write the gate's own fields (the residual described at RailSnapshot.cs 'RESIDUAL RISK').
    ///
    /// Revit-free (link-compiled into the unit tests). Never throws on its own account.
    /// </summary>
    internal static class StartupRailSeal
    {
        private static readonly object Sync = new object();

        private static bool _sealed;

        /// <summary>Whether the startup apply is over. Diagnostics/tests only.</summary>
        internal static bool IsSealed
        {
            get
            {
                lock (Sync)
                {
                    return _sealed;
                }
            }
        }

        /// <summary>
        /// Ends the startup apply. Idempotent. Returns true for the call that actually sealed the latch and false
        /// for every later one.
        /// </summary>
        internal static bool Seal()
        {
            lock (Sync)
            {
                var wasSealed = _sealed;
                _sealed = true;
                return !wasSealed;
            }
        }

        /// <summary>
        /// Runs <paramref name="apply"/> only while the latch is unsealed, under the same lock <see cref="Seal"/>
        /// takes, so an apply and a seal can never interleave. Returns false (and runs nothing) once sealed.
        /// The callers pass a tiny flag/epoch write; an exception from it propagates to the caller.
        /// </summary>
        internal static bool TryApplyBeforeSeal(Action apply)
        {
            if (apply == null)
            {
                return false;
            }

            lock (Sync)
            {
                if (_sealed)
                {
                    return false;
                }

                apply();
                return true;
            }
        }

        /// <summary>Tests only: back to unsealed. No shim file calls this (source-pinned).</summary>
        internal static void ResetForTests()
        {
            lock (Sync)
            {
                _sealed = false;
            }
        }
    }
}
