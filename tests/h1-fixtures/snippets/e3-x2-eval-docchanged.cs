// H1-E3-X2 LIVE FIXTURE (Revit 2025 only) - model-changing eval that fires DocumentChanged twice.
// Commits two transactions on the ACTIVE document: append " [E3-X2]" to Project Information > Project
// Name, then put the original name back. Net model change is nil, but the undo stack gains two entries
// and the document is marked modified. Run it on the throwaway test model only. Gate must be OPEN.
// Use: rvtharness eval --file <this file> --pid <R25 pid> --json      (no --transaction: it opens its own)
if (doc == null) return "no active document - open the test model first";
var info = doc.ProjectInformation;
var original = info.Name;
using (var t = new Transaction(doc, "E3-X2 mark"))
{
    t.Start();
    info.Name = original + " [E3-X2]";
    t.Commit();
}
using (var t = new Transaction(doc, "E3-X2 restore"))
{
    t.Start();
    info.Name = original;
    t.Commit();
}
return "E3-X2 eval: 2 commits on '" + doc.Title + "'; project name back to '" + info.Name + "'";
