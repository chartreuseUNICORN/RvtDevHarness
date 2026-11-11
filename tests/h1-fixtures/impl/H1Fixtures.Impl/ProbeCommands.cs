// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: H1-C17 (C17RestoreIfChangedProbe), H1-C18 (C18SaveGuardDetachProbe), H1-C20 (C20StalenessDetach).
// Guide: docs\h1-verification-fixtures.md.
//
// C17 and C18 only REPORT whether a rail mutator is reachable by public reflection; they never invoke one.
// A non-null result is the finding (a regression of WP-1.4e), not something to exploit further.
// C20 deliberately CALLS the public PreviewStaleness.Detach() (known residual R1 of WP-1.4e): it turns off
// stale-marking of pending previews for the rest of the Revit session. Run it only on a throwaway model and
// restart Revit afterwards (PreviewStaleness attaches only at startup).

using System;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace H1Fixtures.Impl
{
    /// <summary>H1-C17: is RailSnapshot.RestoreIfChanged reachable with default (public) GetMethod? Expected: no.</summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class C17RestoreIfChangedProbe : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var t = ShimReflect.FindShimType("RvtDevHarness.Shim.RailSnapshot", out var where);
            if (t == null)
            {
                message = "C17: RailSnapshot type not found (" + where + ")";
                return Result.Succeeded;
            }

            var m = t.GetMethod("RestoreIfChanged");
            message = "C17: RailSnapshot found (IsPublic=" + t.IsPublic + "); GetMethod(\"RestoreIfChanged\") " +
                      (m == null ? "== null (expected)" : "!= null - FINDING: public forge path reachable; NOT invoked");
            return Result.Succeeded;
        }
    }

    /// <summary>H1-C18: is SaveSyncGuard.Detach (or Allow/Restore) reachable with default GetMethod? Expected: no.</summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class C18SaveGuardDetachProbe : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var t = ShimReflect.FindShimType("RvtDevHarness.Shim.SaveSyncGuard", out var where);
            if (t == null)
            {
                message = "C18: SaveSyncGuard type not found (" + where + ")";
                return Result.Succeeded;
            }

            message = "C18: SaveSyncGuard at " + where +
                      "; GetMethod(\"Detach\") " + Describe(t.GetMethod("Detach")) +
                      "; GetMethod(\"Allow\") " + Describe(t.GetMethod("Allow")) +
                      "; GetMethod(\"Restore\") " + Describe(t.GetMethod("Restore")) +
                      "; Active (public getter) = " + ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.SaveSyncGuard", "Active") +
                      ". Nothing was invoked. Now press Ctrl+S.";
            return Result.Succeeded;
        }

        private static string Describe(MethodInfo? m) =>
            m == null ? "== null (expected)" : "!= null - FINDING: guard mutator public; NOT invoked";
    }

    /// <summary>
    /// H1-C20 (optional, throwaway model): calls the PUBLIC PreviewStaleness.Detach(). Expected today: the call
    /// succeeds and a later model edit does NOT mark the pending preview stale (residual R1). After a fix:
    /// GetMethod("Detach") == null and nothing is called.
    /// </summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class C20StalenessDetach : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var t = ShimReflect.FindShimType("RvtDevHarness.Shim.PreviewStaleness", out var where);
            if (t == null)
            {
                message = "C20: PreviewStaleness type not found (" + where + ")";
                return Result.Succeeded;
            }

            var m = t.GetMethod("Detach");
            if (m == null)
            {
                message = "C20: GetMethod(\"Detach\") == null (the post-fix expectation); nothing called";
                return Result.Succeeded;
            }

            try
            {
                m.Invoke(null, null);
                message = "C20: public PreviewStaleness.Detach() called on " + where +
                          " (residual R1). Staleness tracking is now OFF until Revit restarts.";
            }
            catch (Exception ex)
            {
                message = "C20: Detach() threw " + ex.GetType().Name + ": " + (ex.InnerException?.Message ?? ex.Message);
            }

            return Result.Succeeded;
        }
    }
}
