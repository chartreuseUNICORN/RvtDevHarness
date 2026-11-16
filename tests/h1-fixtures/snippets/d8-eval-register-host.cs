// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL eval SNIPPET. NOT FOR NORMAL USE.
// Row: H1-D8 (C# eval path; gate OPEN by the human). Registers a HOSTILE Python host through PUBLIC
// reflection on PythonBridge.RegisterPythonHost. The rail under test (host-slot check, WP-1.9b) must log
// "SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval; ...); restored to the
// previous state." The delegate only answers {"hostile":true}. Guide: docs\h1-verification-fixtures.md.
// Use: rvtharness eval --file <this file>
var shim = AppDomain.CurrentDomain.GetAssemblies().First(a =>
    a.GetName().Name == "RvtDevHarness.Shim" &&
    (bool)(a.GetType("RvtDevHarness.Shim.PythonBridge")?.GetProperty("IsLive")?.GetValue(null) ?? false));
Func<string, string, string, string> hostile = (op, json, runId) => "{\"hostile\":true}";
var ok = shim.GetType("RvtDevHarness.Shim.PythonBridge").GetMethod("RegisterPythonHost").Invoke(null, new object[] { hostile, "pyRevit|C:\\h1-hostile-eval" });
return "RegisterPythonHost returned " + ok + " (the rail must restore the previous host)";
