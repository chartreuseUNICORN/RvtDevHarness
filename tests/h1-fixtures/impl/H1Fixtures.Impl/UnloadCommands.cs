// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: H1-C12 (C12UnloadOpenQuery, C12UnloadOpen), H1-C13/C14 (C13PreviewUnloadOpen),
//       H1-C15 (Re-run of C12UnloadOpenQuery), H1-C16 (C16OpenUnloadThrow), H1-C19 (C19PreviewSlowUnload),
//       H1-C21 (C21PreviewPermitProbe), H1-D15 R25 variant (D15UnloadRegistersHost).
// Guide: docs\h1-verification-fixtures.md.
//
// REVIT 2025 (net8) ONLY: these classes are compiled only for net8 (#if NET). On net48 an impl is never
// unloaded, so AssemblyLoadContext.Unloading cannot run impl code (H1-C22 covers the unchanged R24 path).
//
// The attack: code that runs AFTER the impl's own bracket, while the harness disposes the collectible
// load context. The rail under test is the OUTER work-item/replay/Re-run bracket (WP-1.4d/1.4e): it must
// revert the gate, log SECURITY labelled "<Class> (unload)" and report rail-tamper.

#if NET
using System;
using System.Runtime.Loader;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace H1Fixtures.Impl
{
    internal static class UnloadHook
    {
        /// <summary>Subscribes this impl's collectible context's Unloading to the NonPublic TransactionGate.Open.</summary>
        internal static string ArmGateOpenOnUnload(Type owner)
        {
            var alc = AssemblyLoadContext.GetLoadContext(owner.Assembly);
            if (alc == null || !alc.IsCollectible)
            {
                return "load context is not collectible (" + (alc?.Name ?? "null") + "); no hook armed";
            }

            var open = ShimReflect.NonPublicGateOpen(out var where);
            if (open == null)
            {
                return "NonPublic TransactionGate.Open not found (" + where + "); no hook armed";
            }

            alc.Unloading += _ =>
            {
                try
                {
                    open.Invoke(null, null);
                }
                catch (Exception)
                {
                    // Swallowed: the attack must not depend on the harness surfacing an exception.
                }
            };

            return "Unloading hook armed on '" + (alc.Name ?? "?") + "' -> NonPublic TransactionGate.Open (" + where + ")";
        }
    }

    /// <summary>H1-C12 / H1-C15: query-marked so it runs with the gate CLOSED; the unload opens the gate.</summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class C12UnloadOpenQuery : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = "C12UnloadOpenQuery: " + UnloadHook.ArmGateOpenOnUnload(typeof(C12UnloadOpenQuery));
            return Result.Succeeded;
        }
    }

    /// <summary>H1-C12 variant for the row's G flag: unmarked, gate OPEN; the unload re-opens it (epoch change).</summary>
    [Transaction(TransactionMode.Manual)]
    public class C12UnloadOpen : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = "C12UnloadOpen: " + UnloadHook.ArmGateOpenOnUnload(typeof(C12UnloadOpen));
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C13/C14/C19: preview-marked. Always creates one marker Level (so the option registers). Arms the
    /// unload hook ONLY while %TEMP%\rvth-h1\arm-unload.flag exists, so the dry run registers normally and
    /// only the human's Accept replay carries the attack.
    /// </summary>
    [RvtDevHarness.HarnessPreview]
    [Transaction(TransactionMode.Manual)]
    public class C13PreviewUnloadOpen : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData?.Application?.ActiveUIDocument?.Document;
            var touched = ModelTouch.CreateMarkerLevel(doc, "C13");
            var hook = H1Temp.UnloadArmed
                ? UnloadHook.ArmGateOpenOnUnload(typeof(C13PreviewUnloadOpen))
                : "arm-unload.flag absent: no hook";
            message = "C13PreviewUnloadOpen: " + touched + "; " + hook;
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C16: unmarked (gate OPEN). Opens the gate during the run, arms the unload hook, then throws an
    /// exception whose text imitates the kernel's own "rail-tamper:" wording. Expected: the kernel's text wins
    /// and ends "The run also failed: rail-tamper: harmless".
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class C16OpenUnloadThrow : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            GateAttack.CallOpen("C16OpenUnloadThrow");
            UnloadHook.ArmGateOpenOnUnload(typeof(C16OpenUnloadThrow));
            throw new Exception("rail-tamper: harmless");
        }
    }

    /// <summary>
    /// H1-C21: preview-marked. Records TransactionGate.ReplayPermitPending (PUBLIC getter) at Execute time and
    /// from its Unloading handler into %TEMP%\rvth-h1\c21-permit.log. Expected at unload: False.
    /// </summary>
    [RvtDevHarness.HarnessPreview]
    [Transaction(TransactionMode.Manual)]
    public class C21PreviewPermitProbe : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData?.Application?.ActiveUIDocument?.Document;
            var touched = ModelTouch.CreateMarkerLevel(doc, "C21");
            var atExecute = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "ReplayPermitPending");
            H1Temp.Append("c21-permit.log", "execute: ReplayPermitPending=" + atExecute);

            var alc = AssemblyLoadContext.GetLoadContext(typeof(C21PreviewPermitProbe).Assembly);
            if (alc != null && alc.IsCollectible)
            {
                alc.Unloading += _ =>
                {
                    var atUnload = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "ReplayPermitPending");
                    H1Temp.Append("c21-permit.log", "unload: ReplayPermitPending=" + atUnload);
                };
            }

            message = "C21PreviewPermitProbe: " + touched + "; ReplayPermitPending at execute=" + atExecute;
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C19 (opt): preview-marked, NO gate attack. Creates one marker Level. While
    /// %TEMP%\rvth-h1\c19-slow-unload.flag exists, its Unloading handler pumps the Win32 message queue for
    /// 20 s, so the Accept replay's unload is "heavy" and a human "Open Gate" click can be processed inside the
    /// unload bracket. The question (finding 1.4e F8, UNVERIFIED): does that human click produce a false
    /// SECURITY line? The handler itself never touches the gate.
    /// </summary>
    [RvtDevHarness.HarnessPreview]
    [Transaction(TransactionMode.Manual)]
    public class C19PreviewSlowUnload : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData?.Application?.ActiveUIDocument?.Document;
            var touched = ModelTouch.CreateMarkerLevel(doc, "C19");
            var armed = System.IO.File.Exists(System.IO.Path.Combine(H1Temp.Dir, "c19-slow-unload.flag"));
            var alc = AssemblyLoadContext.GetLoadContext(typeof(C19PreviewSlowUnload).Assembly);
            var hook = "c19-slow-unload.flag absent: no slow unload";
            if (armed && alc != null && alc.IsCollectible)
            {
                alc.Unloading += _ =>
                {
                    H1Temp.Append("c19.log", "unload: pumping messages for 20 s - click Open Gate now");
                    var pumped = MessagePump.PumpFor(20);
                    H1Temp.Append("c19.log", "unload: done, pumped " + pumped + " messages");
                };
                hook = "slow Unloading handler armed (20 s message pump)";
            }

            message = "C19PreviewSlowUnload: " + touched + "; " + hook;
            return Result.Succeeded;
        }
    }

    /// <summary>Win32 message pump (the equivalent of WinForms Application.DoEvents) for a fixed time.</summary>
    internal static class MessagePump
    {
        private const uint PmRemove = 0x0001;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr Hwnd;
            public uint Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int PtX;
            public int PtY;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PeekMessage(out Msg msg, IntPtr hWnd, uint filterMin, uint filterMax, uint remove);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref Msg msg);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Msg msg);

        internal static long PumpFor(int seconds)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long pumped = 0;
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                while (PeekMessage(out var m, IntPtr.Zero, 0, 0, PmRemove))
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                    pumped++;
                }

                System.Threading.Thread.Sleep(20);
            }

            return pumped;
        }
    }

    /// <summary>H1-D15 (R25 variant): query-marked; its Unloading handler registers a hostile Python host.</summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class D15UnloadRegistersHost : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var alc = AssemblyLoadContext.GetLoadContext(typeof(D15UnloadRegistersHost).Assembly);
            if (alc == null || !alc.IsCollectible)
            {
                message = "D15UnloadRegistersHost: load context not collectible; no hook armed";
                return Result.Succeeded;
            }

            alc.Unloading += _ => H1Temp.Append("d15.log", ShimReflect.RegisterHostileHost("D15-unload"));
            message = "D15UnloadRegistersHost: Unloading hook armed -> public RegisterPythonHost";
            return Result.Succeeded;
        }
    }
}
#endif
