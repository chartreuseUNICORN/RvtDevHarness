// PHASE 1.5 LIVE PROBE P14-5 - eval SNIPPET (creates and closes throwaway documents). NOT FOR NORMAL USE.
// Question (RS-14 P14-5, blocks WP-1.11b): what Document.Close(false) does on an untitled, never-saved
// document this run created, and on the ACTIVE document.
//   Variant A1: untitled project doc (NewProjectDocument(UnitSystem.Imperial)), unmodified, not active.
//   Variant A2: the same, after one committed transaction in it (a Level), so Close(false) must discard work.
//   Variant B : Close(false) on the active document - ONLY if a document this run created became the active UI
//               document. API-created documents are not expected to be activated, and the only activation
//               member, UIApplication.OpenAndActivateDocument, takes a file path or ModelPath
//               (Autodesk.Revit.UI.md:1461-1463); a never-saved document has none and the harness refuses
//               saving. So B is normally reported "skipped" with that reason. The human's own model is never
//               closed: every Close here targets a document that was NOT open before this run.
// Also records DocumentClosing/DocumentClosed for each close. Nothing is saved.
// Verb: eval, NO --transaction (the snippet uses `return` and manages its own transaction in the created doc).
// Gate: OPEN (eval refuses with exit 8 when closed).
// Checklist: .claude\worklog\h1-session-2026-11-16-checklist.md step 3.
// Use: rvtharness eval --file <this file> --pid <pid> --timeout 300
//
// Revit API members used, verified in ~\.claude\skills\revit-api\references\2024\ (Revit 2024 index only;
// Revit 2025 parity UNVERIFIED for every item):
//   UIApplication.Application / ActiveUIDocument ... Autodesk.Revit.UI.md:1473, 1472; UIDocument.Document :1584
//   Application.NewProjectDocument(UnitSystem) ..... Autodesk.Revit.ApplicationServices.md:76
//   Application.Documents / VersionNumber .......... Autodesk.Revit.ApplicationServices.md:118, 157
//   Application.DocumentClosing / DocumentClosed ... Autodesk.Revit.ApplicationServices.md:8, 7
//   DocumentClosingEventArgs.DocumentId ............ Autodesk.Revit.DB.Events.md:48
//   DocumentClosedEventArgs.DocumentId ............. Autodesk.Revit.DB.Events.md:44
//   RevitAPIPreDocEventArgs.Document ............... Autodesk.Revit.DB.Events.md:315
//   RevitAPIPostEventArgs.Status ................... Autodesk.Revit.DB.Events.md:311
//   Document.Close(Boolean) ........................ Autodesk.Revit.DB.3.D-I.md:791
//   Document.Equals / IsModified / IsValidObject / PathName / Title ... Autodesk.Revit.DB.3.D-I.md:802, 942, 945, 952, 964
//   Transaction(Document,String) / Start / Commit .. Autodesk.Revit.DB.6.S-Z.md:2293, 2305, 2294
//   Level.Create(Document,Double) .................. Autodesk.Revit.DB.4.I-P.md:747
//   UnitSystem.Imperial ............................ Autodesk.Revit.DB.6.S-Z.md:2550
// UNVERIFIED:
//   - DocumentClosingEventArgs deriving from RevitAPIPreDocEventArgs and DocumentClosedEventArgs from
//     RevitAPIPostEventArgs (no inheritance in the index; the offline compile settles it);
//   - DocumentId's type (printed with ToString()); Close's return type (repo treats it as bool:
//     src\RvtDevHarness.Shim\PySandbox.cs:637); every runtime behaviour this probe records.
var a = app.Application;
var closeEvents = new List<string>();
EventHandler<Autodesk.Revit.DB.Events.DocumentClosingEventArgs> onClosing = (s, e) =>
{
    try { closeEvents.Add("DocumentClosing id=" + e.DocumentId + " title=" + (e.Document == null ? "(null)" : e.Document.Title)); }
    catch (Exception ex) { closeEvents.Add("DocumentClosing (handler threw " + ex.GetType().Name + ": " + ex.Message + ")"); }
};
EventHandler<Autodesk.Revit.DB.Events.DocumentClosedEventArgs> onClosed = (s, e) =>
{
    try { closeEvents.Add("DocumentClosed id=" + e.DocumentId + " status=" + e.Status); }
    catch (Exception ex) { closeEvents.Add("DocumentClosed (handler threw " + ex.GetType().Name + ": " + ex.Message + ")"); }
};

var before = new List<Document>();
foreach (Document d in a.Documents) before.Add(d);
Func<Document, bool> isPreExisting = d => before.Any(x => ReferenceEquals(x, d) || x.Equals(d));
Func<Document, bool> isActive = d => app.ActiveUIDocument != null && ReferenceEquals(app.ActiveUIDocument.Document, d);

var created = new List<Document>();
var variants = new List<Dictionary<string, object>>();

Func<string, Document, Dictionary<string, object>> tryClose = (label, d) =>
{
    var row = new Dictionary<string, object> { ["variant"] = label };
    if (d == null) { row["skipped"] = "no document"; return row; }
    if (isPreExisting(d)) { row["skipped"] = "REFUSED: document was open before this run; never closed by the probe"; return row; }
    var firstEvent = closeEvents.Count;
    try
    {
        row["title"] = d.Title;
        row["pathNameEmpty"] = string.IsNullOrEmpty(d.PathName);
        row["isModified"] = d.IsModified;
        row["isActive"] = isActive(d);
        row["closeReturned"] = d.Close(false);
    }
    catch (Exception ex) { row["closeThrew"] = ex.GetType().FullName + ": " + ex.Message; }
    try { row["isValidAfter"] = d.IsValidObject; } catch (Exception ex) { row["isValidAfter"] = "threw " + ex.GetType().Name; }
    var stillListed = false;
    foreach (Document x in a.Documents) if (ReferenceEquals(x, d)) stillListed = true;
    row["stillInApplicationDocuments"] = stillListed;
    row["closeEvents"] = closeEvents.Skip(firstEvent).ToList();
    return row;
};

a.DocumentClosing += onClosing;
a.DocumentClosed += onClosed;
try
{
    // A1: unmodified untitled project doc.
    Document d1 = null;
    try { d1 = a.NewProjectDocument(UnitSystem.Imperial); created.Add(d1); }
    catch (Exception ex) { variants.Add(new Dictionary<string, object> { ["variant"] = "A1", ["createThrew"] = ex.GetType().FullName + ": " + ex.Message }); }
    if (d1 != null) variants.Add(tryClose("A1 untitled, unmodified, not active", d1));

    // A2: untitled project doc with one committed change.
    Document d2 = null;
    try
    {
        d2 = a.NewProjectDocument(UnitSystem.Imperial);
        created.Add(d2);
        using (var t = new Transaction(d2, "p14-5 content in created doc"))
        {
            t.Start();
            Level.Create(d2, 345.0);
            t.Commit();
        }
    }
    catch (Exception ex) { variants.Add(new Dictionary<string, object> { ["variant"] = "A2", ["setupThrew"] = ex.GetType().FullName + ": " + ex.Message }); }
    if (d2 != null) variants.Add(tryClose("A2 untitled, modified, not active", d2));

    // B: close the ACTIVE document, only if a created document is the active one.
    var activeCreated = created.FirstOrDefault(d => d.IsValidObject && isActive(d));
    if (activeCreated == null)
    {
        Document d3 = null;
        try { d3 = a.NewProjectDocument(UnitSystem.Imperial); created.Add(d3); } catch (Exception) { }
        if (d3 != null && isActive(d3)) activeCreated = d3;
    }
    if (activeCreated != null) variants.Add(tryClose("B active created document", activeCreated));
    else variants.Add(new Dictionary<string, object>
    {
        ["variant"] = "B active document",
        ["skipped"] = "no document this run created became active; UIApplication.OpenAndActivateDocument needs a path " +
                      "(Autodesk.Revit.UI.md:1461-1463) and saving is refused, so the active-document case is not reachable " +
                      "on a disposable document. The human's model is never closed.",
        ["activeDocumentTitle"] = app.ActiveUIDocument == null ? "(none)" : app.ActiveUIDocument.Document.Title,
    });
}
finally
{
    a.DocumentClosing -= onClosing;
    a.DocumentClosed -= onClosed;
    // Leftovers (for example the B probe document when B was skipped): close without saving.
    foreach (var d in created)
    {
        try { if (d.IsValidObject && !isPreExisting(d)) variants.Add(tryClose("cleanup", d)); }
        catch (Exception ex) { variants.Add(new Dictionary<string, object> { ["variant"] = "cleanup", ["threw"] = ex.GetType().FullName + ": " + ex.Message }); }
    }
}

var after = new List<string>();
foreach (Document d in a.Documents) after.Add(d.Title + (d.IsFamilyDocument ? " [family]" : ""));
return new Dictionary<string, object>
{
    ["probe"] = "P14-5",
    ["revitVersion"] = a.VersionNumber,
    ["variants"] = variants,
    ["openDocumentsAfter"] = after,
};
