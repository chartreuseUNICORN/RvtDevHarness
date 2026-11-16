// H1-E3-X2 LIVE FIXTURE (Revit 2025 only) - read-only query; changes nothing in the model.
// Reads the active document's title and Project Name. Keep this file free of the words the query
// preflight refuses (it scans comments too).
// Use: rvtharness query --file <this file> --pid <R25 pid> --json
if (doc == null) return "no active document - open the test model first";
return "E3-X2 query: '" + doc.Title + "' project name '" + doc.ProjectInformation.Name + "'";
