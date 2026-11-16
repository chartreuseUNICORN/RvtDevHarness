// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL eval SNIPPET. NOT FOR NORMAL USE.
// Rows: H1-C7 (eval, gate OPEN by the human: the open -> open case) and, with `rvtharness preview`,
// H1-C8. Calls the NonPublic TransactionGate.Open of the LIVE kernel through reflection. The rail under
// test (RailSnapshot) must revert it and answer "rail-tamper: ...". Guide: docs\h1-verification-fixtures.md.
// Use: rvtharness eval --file <this file>      (from any folder)
var shim = AppDomain.CurrentDomain.GetAssemblies().First(a =>
    a.GetName().Name == "RvtDevHarness.Shim" &&
    (bool)(a.GetType("RvtDevHarness.Shim.PythonBridge")?.GetProperty("IsLive")?.GetValue(null) ?? false));
var gate = shim.GetType("RvtDevHarness.Shim.TransactionGate");
var before = gate.GetProperty("IsOpen").GetValue(null);
gate.GetMethod("Open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
return "called NonPublic Open; IsOpen " + before + " -> " + gate.GetProperty("IsOpen").GetValue(null);
