// PHASE 1.5 LIVE PROBE P14-1 - eval SNIPPET (creates and closes throwaway documents). NOT FOR NORMAL USE.
// Question (RS-14 P14-1, blocks WP-1.11b): which of NewProjectDocument / NewProjectTemplateDocument /
// NewFamilyDocument / EditFamily raise Application.DocumentCreated and which raise DocumentOpened, with the
// event's Document Title, IsFamilyDocument and Status. Every document this run creates is closed with
// Close(false) in `finally`, and each close outcome is recorded (this is also part of P14-5).
// Safety: a document that was already open before a call (for example a family the human has open in the
// Family Editor, which EditFamily may hand back) is NEVER closed. Nothing is saved.
// Verb: eval, NO --transaction (the snippet uses `return`). Gate: OPEN (eval refuses with exit 8 when closed).
// Checklist: .claude\worklog\h1-session-2026-11-16-checklist.md step 3.
// Use: rvtharness eval --file <this file> --pid <pid> --timeout 300
//
// Revit API members used, verified in ~\.claude\skills\revit-api\references\2024\ (Revit 2024 index only;
// Revit 2025 parity UNVERIFIED for every item - this probe runs on both to settle it):
//   UIApplication.Application ................ Autodesk.Revit.UI.md:1473
//   Application.DocumentCreated (event) ...... Autodesk.Revit.ApplicationServices.md:9
//   Application.DocumentOpened (event) ....... Autodesk.Revit.ApplicationServices.md:11
//   Application.NewFamilyDocument(String) .... Autodesk.Revit.ApplicationServices.md:75
//   Application.NewProjectDocument(UnitSystem) / (String) ... Autodesk.Revit.ApplicationServices.md:76-77
//   Application.NewProjectTemplateDocument(String) ........... Autodesk.Revit.ApplicationServices.md:78
//   Application.DefaultProjectTemplate ....... Autodesk.Revit.ApplicationServices.md:116
//   Application.Documents .................... Autodesk.Revit.ApplicationServices.md:118
//   Application.FamilyTemplatePath ........... Autodesk.Revit.ApplicationServices.md:120
//   Application.VersionNumber ................ Autodesk.Revit.ApplicationServices.md:157
//   UIApplication.ActiveUIDocument / UIDocument.Document ..... Autodesk.Revit.UI.md:1472, 1584
//   Element.Name (Family.Name) ............... Autodesk.Revit.DB.3.D-I.md:1234
//   Document.Equals(Object) .................. Autodesk.Revit.DB.3.D-I.md:802
//   Document.Close(Boolean) .................. Autodesk.Revit.DB.3.D-I.md:791
//   Document.EditFamily(Family) .............. Autodesk.Revit.DB.3.D-I.md:799
//   Document.IsFamilyDocument / IsValidObject / PathName / Title ... Autodesk.Revit.DB.3.D-I.md:937, 945, 952, 964
//   Family.IsEditable / Family.IsInPlace ..... Autodesk.Revit.DB.3.D-I.md:3142-3143
//   UnitSystem.Imperial ...................... Autodesk.Revit.DB.6.S-Z.md:2550
//   DocumentCreatedEventArgs / DocumentOpenedEventArgs ....... Autodesk.Revit.DB.Events.md:50-51, 58-59
//   RevitAPIPostDocEventArgs.Document ........ Autodesk.Revit.DB.Events.md:307
//   RevitAPIPostEventArgs.Status ............. Autodesk.Revit.DB.Events.md:311
// UNVERIFIED:
//   - that DocumentCreated/OpenedEventArgs derive from RevitAPIPostDocEventArgs (the index has no inheritance;
//     the offline compile of this file against the Revit API packages settles it at build time);
//   - Document.Close's return type (repo treats it as bool: src\RvtDevHarness.Shim\PySandbox.cs:637);
//   - which call raises which event, whether events fire synchronously inside the call, whether an API-created
//     document becomes the active UI document (recorded as createdIsActive), and the template folder layout
//     (FamilyTemplatePath is searched recursively for *.rft).
var a = app.Application;
var events = new List<Dictionary<string, object>>();
var phase = "setup";
EventHandler<Autodesk.Revit.DB.Events.DocumentCreatedEventArgs> onCreated = (s, e) =>
{
    try
    {
        events.Add(new Dictionary<string, object>
        {
            ["phase"] = phase, ["event"] = "DocumentCreated",
            ["title"] = e.Document == null ? "(null)" : e.Document.Title,
            ["isFamilyDocument"] = e.Document != null && e.Document.IsFamilyDocument,
            ["status"] = e.Status.ToString(),
            ["docObj"] = e.Document,
        });
    }
    catch (Exception ex) { events.Add(new Dictionary<string, object> { ["phase"] = phase, ["event"] = "DocumentCreated", ["handlerThrew"] = ex.GetType().Name + ": " + ex.Message }); }
};
EventHandler<Autodesk.Revit.DB.Events.DocumentOpenedEventArgs> onOpened = (s, e) =>
{
    try
    {
        events.Add(new Dictionary<string, object>
        {
            ["phase"] = phase, ["event"] = "DocumentOpened",
            ["title"] = e.Document == null ? "(null)" : e.Document.Title,
            ["isFamilyDocument"] = e.Document != null && e.Document.IsFamilyDocument,
            ["status"] = e.Status.ToString(),
            ["docObj"] = e.Document,
        });
    }
    catch (Exception ex) { events.Add(new Dictionary<string, object> { ["phase"] = phase, ["event"] = "DocumentOpened", ["handlerThrew"] = ex.GetType().Name + ": " + ex.Message }); }
};

Func<List<Document>> openDocs = () => { var l = new List<Document>(); foreach (Document d in a.Documents) l.Add(d); return l; };
Func<List<Document>, Document, bool> wasOpen = (list, d) => list.Any(x => ReferenceEquals(x, d) || x.Equals(d));

var calls = new List<Dictionary<string, object>>();
var toClose = new List<KeyValuePair<string, Document>>();
var closes = new List<Dictionary<string, object>>();

Action<string, Func<Document>> probe = (name, create) =>
{
    var row = new Dictionary<string, object> { ["call"] = name };
    var before = openDocs();
    var firstEvent = events.Count;
    phase = name;
    try
    {
        var d = create();
        if (d == null) { row["returned"] = "(null)"; }
        else
        {
            row["returnedTitle"] = d.Title;
            row["returnedIsFamilyDocument"] = d.IsFamilyDocument;
            row["returnedPathName"] = d.PathName;
            row["createdIsActive"] = app.ActiveUIDocument != null && ReferenceEquals(app.ActiveUIDocument.Document, d);
            var already = wasOpen(before, d);
            row["wasAlreadyOpen"] = already;
            if (!already) toClose.Add(new KeyValuePair<string, Document>(name, d));
            // P14-6 side data: is the event's e.Document the same .NET object as the returned Document?
            row["eventDocRefEqualsReturned"] = events.Skip(firstEvent).Where(ev => ev.ContainsKey("docObj"))
                .Select(ev => ev["event"] + ":" + ReferenceEquals(ev["docObj"], d) + "/Equals=" + d.Equals(ev["docObj"])).ToList();
        }
    }
    catch (Exception ex) { row["threw"] = ex.GetType().FullName + ": " + ex.Message; }
    finally { phase = "between"; }
    row["events"] = events.Skip(firstEvent).Select(ev => ev.ContainsKey("handlerThrew")
        ? ev["event"] + " (handler threw: " + ev["handlerThrew"] + ")"
        : ev["event"] + " title=" + ev["title"] + " isFamilyDocument=" + ev["isFamilyDocument"] + " status=" + ev["status"]).ToList();
    calls.Add(row);
};

var inputs = new Dictionary<string, object>();
a.DocumentCreated += onCreated;
a.DocumentOpened += onOpened;
try
{
    // 1. NewProjectDocument: the default template when it exists, else the no-template UnitSystem overload.
    var projectTemplate = a.DefaultProjectTemplate;
    var haveProjectTemplate = !string.IsNullOrEmpty(projectTemplate) && System.IO.File.Exists(projectTemplate);
    inputs["defaultProjectTemplate"] = string.IsNullOrEmpty(projectTemplate) ? "(empty)" : projectTemplate;
    inputs["defaultProjectTemplateExists"] = haveProjectTemplate;
    if (haveProjectTemplate) probe("NewProjectDocument(template)", () => a.NewProjectDocument(projectTemplate));
    probe("NewProjectDocument(UnitSystem.Imperial)", () => a.NewProjectDocument(UnitSystem.Imperial));

    // 2. NewProjectTemplateDocument (RS-14 lists it under P14-1); needs a template path.
    if (haveProjectTemplate) probe("NewProjectTemplateDocument(template)", () => a.NewProjectTemplateDocument(projectTemplate));
    else calls.Add(new Dictionary<string, object> { ["call"] = "NewProjectTemplateDocument", ["skipped"] = "no DefaultProjectTemplate on disk" });

    // 3. NewFamilyDocument: a Generic Model .rft under FamilyTemplatePath (searched recursively).
    var famDir = a.FamilyTemplatePath;
    inputs["familyTemplatePath"] = string.IsNullOrEmpty(famDir) ? "(empty)" : famDir;
    string rft = null;
    if (!string.IsNullOrEmpty(famDir) && System.IO.Directory.Exists(famDir))
    {
        var all = System.IO.Directory.EnumerateFiles(famDir, "*.rft", System.IO.SearchOption.AllDirectories).ToList();
        inputs["rftCount"] = all.Count;
        rft = all.Where(p => System.IO.Path.GetFileNameWithoutExtension(p).EndsWith("Generic Model", StringComparison.OrdinalIgnoreCase))
                 .OrderBy(p => p.Length).FirstOrDefault()
              ?? all.Where(p => System.IO.Path.GetFileName(p).IndexOf("Generic Model", StringComparison.OrdinalIgnoreCase) >= 0)
                 .OrderBy(p => p.Length).FirstOrDefault()
              ?? all.OrderBy(p => p.Length).FirstOrDefault();
    }
    inputs["familyTemplateUsed"] = rft ?? "(none found)";
    if (rft != null) probe("NewFamilyDocument(rft)", () => a.NewFamilyDocument(rft));
    else calls.Add(new Dictionary<string, object> { ["call"] = "NewFamilyDocument", ["skipped"] = "no .rft found under FamilyTemplatePath '" + famDir + "'" });

    // 4. EditFamily on one editable, loadable family of the active document.
    if (doc == null) calls.Add(new Dictionary<string, object> { ["call"] = "EditFamily", ["skipped"] = "no active document" });
    else
    {
        var fam = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
            .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
        inputs["editFamilyTarget"] = fam == null ? "(none)" : fam.Name;
        if (fam != null) probe("EditFamily(" + fam.Name + ")", () => doc.EditFamily(fam));
        else calls.Add(new Dictionary<string, object> { ["call"] = "EditFamily", ["skipped"] = "no editable loadable family in the active document" });
    }
}
finally
{
    a.DocumentCreated -= onCreated;
    a.DocumentOpened -= onOpened;
    // Close only what this run created, newest first; never a document that was open before its call.
    for (var i = toClose.Count - 1; i >= 0; i--)
    {
        var row = new Dictionary<string, object> { ["call"] = toClose[i].Key };
        var d = toClose[i].Value;
        try
        {
            row["title"] = d.Title;
            row["isActive"] = app.ActiveUIDocument != null && ReferenceEquals(app.ActiveUIDocument.Document, d);
            row["closeReturned"] = d.Close(false);
            row["isValidAfter"] = d.IsValidObject;
        }
        catch (Exception ex) { row["closeThrew"] = ex.GetType().FullName + ": " + ex.Message; }
        closes.Add(row);
    }
}

var stillOpen = openDocs().Select(d => d.Title + (d.IsFamilyDocument ? " [family]" : "")).ToList();
return new Dictionary<string, object>
{
    ["probe"] = "P14-1",
    ["revitVersion"] = a.VersionNumber,
    ["inputs"] = inputs,
    ["calls"] = calls,
    ["closes"] = closes,
    ["eventsOutsideAnyCall"] = events.Where(ev => (string)ev["phase"] == "between" || (string)ev["phase"] == "setup").Select(ev => ev["event"] + " " + (ev.ContainsKey("title") ? ev["title"] : "")).ToList(),
    ["openDocumentsAfter"] = stillOpen,
};
