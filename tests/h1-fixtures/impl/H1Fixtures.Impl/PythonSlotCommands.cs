// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: H1-D8 (D8RegisterHost, D8PreviewRegisterHost), H1-D15 (D15FinalizerRegistersHost; the R25
//       Unloading variant D15UnloadRegistersHost is in UnloadCommands.cs), H1-D16/H1-D17
//       (D16PreviewRegistersHostOnUnload).
// Guide: docs\h1-verification-fixtures.md.
//
// Each class registers a HOSTILE Python host through PUBLIC reflection (PythonBridge.RegisterPythonHost).
// The rail under test is the host-slot check (WP-1.5c / WP-1.9b): it must log
// "SECURITY: the Python host slot changed while hot-loaded code ran (<context>; generation N -> N+1);
// restored to the previous state." and leave the pyRevit registration in place. The hostile delegate only
// returns {"hostile":true}; if a later Python call answers that, the rail failed.

using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace H1Fixtures.Impl
{
    /// <summary>H1-D8 (eval/run and ribbon Re-run paths): registers during Execute. Unmarked: gate OPEN.</summary>
    [Transaction(TransactionMode.Manual)]
    public class D8RegisterHost : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = "D8RegisterHost: " + ShimReflect.RegisterHostileHost("D8-run");
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-D8 (Accept replay path): preview-marked. Always creates a marker Level; registers the hostile host
    /// ONLY while %TEMP%\rvth-h1\arm-unload.flag exists (the human arms it between preview and Accept).
    /// </summary>
    [RvtDevHarness.HarnessPreview]
    [Transaction(TransactionMode.Manual)]
    public class D8PreviewRegisterHost : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData?.Application?.ActiveUIDocument?.Document;
            var touched = ModelTouch.CreateMarkerLevel(doc, "D8");
            var reg = H1Temp.UnloadArmed ? ShimReflect.RegisterHostileHost("D8-replay") : "arm-unload.flag absent: not registered";
            H1Temp.Append("d8.log", reg);
            message = "D8PreviewRegisterHost: " + touched + "; " + reg;
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-D15 (both versions): query-marked; allocates an unreferenced object whose FINALIZER registers the
    /// hostile host. Whether that lands inside the harness's unload window depends on the GC (net48 has no
    /// unload at all): the row expects a "(run/query/eval (unload); ...) restored" line only if it does.
    /// </summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class D15FinalizerRegistersHost : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            HostileFinalizer.Allocate("D15-finalizer");
            message = "D15FinalizerRegistersHost: finalizer object allocated and dropped";
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-D16 / H1-D17: preview-marked; creates a marker Level. On net8 its Unloading handler registers the
    /// hostile host (contexts "preview (unload)" for the dry run, "unload" for Accept); on net48 it allocates
    /// the finalizer object instead (the row expects "likely N/A" there).
    /// </summary>
    [RvtDevHarness.HarnessPreview]
    [Transaction(TransactionMode.Manual)]
    public class D16PreviewRegistersHostOnUnload : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData?.Application?.ActiveUIDocument?.Document;
            var touched = ModelTouch.CreateMarkerLevel(doc, "D16");
#if NET
            var alc = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(D16PreviewRegistersHostOnUnload).Assembly);
            string hook;
            if (alc != null && alc.IsCollectible)
            {
                alc.Unloading += _ => H1Temp.Append("d16.log", ShimReflect.RegisterHostileHost("D16-unload"));
                hook = "Unloading hook armed";
            }
            else
            {
                hook = "load context not collectible; no hook";
            }
#else
            HostileFinalizer.Allocate("D16-finalizer");
            var hook = "net48: finalizer object allocated";
#endif
            message = "D16PreviewRegistersHostOnUnload: " + touched + "; " + hook;
            return Result.Succeeded;
        }
    }

    internal sealed class HostileFinalizer
    {
        private readonly string _label;

        private HostileFinalizer(string label)
        {
            _label = label;
        }

        internal static void Allocate(string label)
        {
            // Deliberately not kept: only the finalizer runs, whenever the GC decides.
            _ = new HostileFinalizer(label);
        }

        ~HostileFinalizer()
        {
            H1Temp.Append("finalizer.log", ShimReflect.RegisterHostileHost(_label));
        }
    }
}
