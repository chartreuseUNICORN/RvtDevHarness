// H1-E3-X2 LIVE FIXTURE (Revit 2025 only) - control: an eval (unmarked type, gate OPEN) that changes
// nothing and opens no transaction, so no DocumentChanged fires. Separates "eval vs query" from
// "a document event fired while the snippet context was loaded".
// Use: rvtharness eval --file <this file> --pid <R25 pid> --json
if (doc == null) return "no active document - open the test model first";
return "E3-X2 eval control: '" + doc.Title + "' untouched";
