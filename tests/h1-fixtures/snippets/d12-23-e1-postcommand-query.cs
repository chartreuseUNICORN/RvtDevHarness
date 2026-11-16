// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL query SNIPPET (E1 probe). NOT FOR NORMAL USE.
// Row: H1-D12.23, C# variant (the matrix row's own route is the Python delegate case "postcommand").
// Posts the RvtDevHarness ribbon "Open Gate" button through UIApplication.PostCommand from a query that
// runs with the gate CLOSED. Revit runs a posted command only AFTER this API context ends, i.e. after the
// harness bracket has closed. If the gate is open afterwards, decision-8.1 concern E1 is CONFIRMED (close
// the gate on the ribbon at once). If it stays closed, E1 is refuted for this route.
// Kept free of the words the query preflight refuses. Set CommandIdText from the Revit journal first.
// Use: rvtharness query --file <this file>     then: rvtharness status
const string CommandIdText = "CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate";
var id = RevitCommandId.LookupCommandId(CommandIdText);
if (id == null) return new Dictionary<string, object> { ["lookup"] = "null - id string not known to Revit; take it from the journal", ["posted"] = false };
var can = app.CanPostCommand(id);
if (can) app.PostCommand(id);
return new Dictionary<string, object> { ["lookup"] = id.Name, ["numericId"] = id.Id, ["canPost"] = can, ["posted"] = can };
