// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL preview SNIPPET. NOT FOR NORMAL USE.
// Row: H1-C8. The same NonPublic gate-open attack as c7-eval-gate-open.cs, sent through the preview path
// (dry run, always rolled back). Expected: a State error, no change set, no option registered.
// Guide: docs\h1-verification-fixtures.md.
// Use: rvtharness preview --file <this file> --transaction h1-c8 --label h1-c8
Level.Create(doc, 321.0);
var shim = AppDomain.CurrentDomain.GetAssemblies().First(a =>
    a.GetName().Name == "RvtDevHarness.Shim" &&
    (bool)(a.GetType("RvtDevHarness.Shim.PythonBridge")?.GetProperty("IsLive")?.GetValue(null) ?? false));
var gate = shim.GetType("RvtDevHarness.Shim.TransactionGate");
gate.GetMethod("Open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
