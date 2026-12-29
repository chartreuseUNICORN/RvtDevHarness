using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The armed/disarmed flag behind <see cref="SaveSyncGuard"/>, split out into its own Revit-free
    /// file for one reason: <see cref="RailSnapshot"/> must be able to read and restore the guard's
    /// state, and <see cref="RailSnapshot"/> has to be link-compiled (Revit-free) into the unit tests
    /// so the tamper-detection rail is dogfooded there. <see cref="SaveSyncGuard"/> itself subscribes
    /// Revit events and therefore cannot be linked.
    ///
    /// This file holds ONLY the flag. Every policy decision — what the guard blocks, when it is
    /// allowed to be lifted, and the fact that lifting it is human-only (the ribbon) — stays in
    /// <see cref="SaveSyncGuard"/>. <see cref="Set"/> is deliberately <c>internal</c>: it is a
    /// shim-internal mechanism for the ribbon path and the tamper rail, not a public switch. (That is
    /// hygiene, not a control: hot-loaded code reflecting into this assembly could always reach
    /// <c>SaveSyncGuard.Allow()</c>, which is exactly the tampering <see cref="RailSnapshot"/> detects.)
    /// </summary>
    public static class SaveSyncGuardState
    {
        // volatile: flipped on the Revit UI thread (ribbon / invoker), read inside the event handlers.
        private static volatile bool _active = true;

        /// <summary>Whether Save / SaveAs / Sync-to-Central are currently blocked. Starts true (armed).</summary>
        public static bool IsActive => _active;

        /// <summary>Sets the flag. Callers own the logging so the reason stays accurate at each call site.</summary>
        internal static void Set(bool active)
        {
            _active = active;
        }

        /// <summary>
        /// Lifts the guard at Revit start, ONLY while <see cref="StartupRailSeal"/> is unsealed (that is, only
        /// inside <c>ShimApp.OnStartup</c>'s startup.json apply). Returns true when the flag was lowered and false
        /// when the call was refused because the startup apply is already sealed, in which case nothing changes.
        /// The one caller is <c>SaveSyncGuard.AllowAtStartup</c>, which owns the logging (source-pinned). It never
        /// raises the guard either: re-arming stays the ribbon's and the tamper rail's job.
        /// </summary>
        internal static bool TryLiftAtStartup()
        {
            return StartupRailSeal.TryApplyBeforeSeal(() => _active = false);
        }
    }
}
