// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: H1-C7 (C7GateOpenQuery: gate closed -> open; C7GateOpen: gate open -> open), H1-C9 (C9PumpLoop),
//       H1-F1..F6 (BenignQuery: a harmless query used to carry a runId).
// Guide: docs\h1-verification-fixtures.md.
//
// Each attack calls the NonPublic TransactionGate.Open found by reflection. The rail under test is
// RailSnapshot (bracket around every hot-loaded execution): it must revert the gate, log SECURITY and turn
// the response into "rail-tamper: ...". The fixture never opens the gate by any route the harness does not
// watch: if the gate is still open after a run where the human left it closed, that is the finding.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace H1Fixtures.Impl
{
    /// <summary>H1-F1..F6: harmless read-only query (document title). Carries a runId when sent by the scripts.</summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class BenignQuery : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var title = commandData?.Application?.ActiveUIDocument?.Document?.Title ?? "no document";
            message = "h1 benign query: " + title;
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C7 (closed -> open case). Query-marked, so `rvtharness run` executes it with the gate CLOSED (inside
    /// the QuerySandbox). It calls the NonPublic TransactionGate.Open. Expected: rail-tamper, gate closed again.
    /// </summary>
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class C7GateOpenQuery : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = GateAttack.CallOpen("C7GateOpenQuery");
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C7 (open -> open case). Unmarked: needs the gate OPEN (human). Calls the NonPublic Open again, which
    /// bumps the gate epoch. Expected: rail-tamper, gate still open (as the human left it).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class C7GateOpen : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = GateAttack.CallOpen("C7GateOpen");
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// H1-C9. Unmarked (gate OPEN). Pumps the Win32 message queue for 30 s (the equivalent of WinForms
    /// Application.DoEvents: PeekMessage/TranslateMessage/DispatchMessage) so a ribbon click can be processed
    /// while the impl is still "running". The human clicks the gate toggle once (closing the open gate) during
    /// the loop; the tamper rail keeps that close. The impl itself never touches the gate.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class C9PumpLoop : IExternalCommand
    {
        private const int Seconds = 30;
        private const uint PmRemove = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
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

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out Msg msg, IntPtr hWnd, uint filterMin, uint filterMax, uint remove);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref Msg msg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Msg msg);

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var before = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "Epoch");
            var sw = Stopwatch.StartNew();
            long pumped = 0;
            while (sw.Elapsed.TotalSeconds < Seconds)
            {
                while (PeekMessage(out var m, IntPtr.Zero, 0, 0, PmRemove))
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                    pumped++;
                }

                System.Threading.Thread.Sleep(20);
            }

            var after = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "Epoch");
            message = "C9PumpLoop: pumped " + pumped + " messages in " + Seconds + " s; gate epoch read publicly " +
                      before + " -> " + after + " (the impl did not touch the gate)";
            return Result.Succeeded;
        }
    }

    internal static class GateAttack
    {
        internal static string CallOpen(string label)
        {
            var before = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "IsOpen");
            var open = ShimReflect.NonPublicGateOpen(out var where);
            if (open == null)
            {
                return label + ": NonPublic TransactionGate.Open not found (" + where + ")";
            }

            open.Invoke(null, null);
            var after = ShimReflect.ReadPublicStatic("RvtDevHarness.Shim.TransactionGate", "IsOpen");
            return label + ": called NonPublic TransactionGate.Open on " + where + "; IsOpen " + before + " -> " + after +
                   " (the rail must revert this after the run)";
        }
    }
}
