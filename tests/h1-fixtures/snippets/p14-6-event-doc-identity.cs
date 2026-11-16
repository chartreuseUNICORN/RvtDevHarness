// PHASE 1.5 LIVE PROBE P14-6 - eval SNIPPET (one ALWAYS-rolled-back change on the active model, plus a
// throwaway document it creates and closes). NOT FOR NORMAL USE.
// Question (RS-14 P14-6, blocks WP-1.12): is e.Document from one event the same Document as e.Document from
// another event, and as the Document the code already holds? Records ReferenceEquals, Equals, GetHashCode,
// RuntimeHelpers.GetHashCode (the .NET object identity), Title, PathName and CreationGUID for each pair.
//   Part 1 (active model): DocumentChanged fires twice inside one TransactionGroup that is ALWAYS rolled back
//          (a committed inner Transaction that creates one Level, then the group's RollBack). Each event's
//          e.GetDocument() is compared with the snippet's `doc`, with app.ActiveUIDocument.Document read
//          afresh, and with the other event's document. Nothing is kept: the group is rolled back, and a
//          `using` disposes (rolls back) it on any exception.
//   Part 2 (throwaway doc): DocumentCreated e.Document, DocumentChanged e.GetDocument() (from a committed
//          transaction in that doc), and DocumentClosing e.Document (compared inside the handler, while the
//          doc is still valid) are compared with the Document NewProjectDocument returned. The doc is closed
//          with Close(false) in `finally`. Nothing is saved.
// Verb: eval, NO --transaction (the snippet uses `return` and manages its own group). Gate: OPEN.
// Precondition: no pending preview (a DocumentChanged on the active model marks it stale); a project document
// active (not the Family Editor).
// Checklist: .claude\worklog\h1-session-2026-11-16-checklist.md step 2.
// Use: rvtharness eval --file <this file> --pid <pid> --timeout 300
//
// Revit API members used, verified in ~\.claude\skills\revit-api\references\2024\ (Revit 2024 index only;
// Revit 2025 parity UNVERIFIED for every item):
//   UIApplication.Application / ActiveUIDocument ... Autodesk.Revit.UI.md:1473, 1472; UIDocument.Document :1584
//   Application.DocumentChanged / DocumentClosing / DocumentCreated ... Autodesk.Revit.ApplicationServices.md:6, 8, 9
//   Application.NewProjectDocument(UnitSystem) / VersionNumber ....... Autodesk.Revit.ApplicationServices.md:76, 157
//   DocumentChangedEventArgs.GetDocument / Operation / GetTransactionNames ... Autodesk.Revit.DB.Events.md:36, 40, 39
//   DocumentClosingEventArgs.DocumentId ............ Autodesk.Revit.DB.Events.md:48
//   RevitAPIPostDocEventArgs.Document / RevitAPIPreDocEventArgs.Document ... Autodesk.Revit.DB.Events.md:307, 315
//   Document.Equals / GetHashCode .................. Autodesk.Revit.DB.3.D-I.md:802, 835
//   Document.CreationGUID / IsValidObject / PathName / Title ... Autodesk.Revit.DB.3.D-I.md:931, 945, 952, 964
//   Document.Close(Boolean) ........................ Autodesk.Revit.DB.3.D-I.md:791
//   TransactionGroup(Document,String) / Start / RollBack ... Autodesk.Revit.DB.6.S-Z.md:2312, 2321, 2319
//   Transaction(Document,String) / Start / Commit .. Autodesk.Revit.DB.6.S-Z.md:2293, 2305, 2294
//   Level.Create(Document,Double) .................. Autodesk.Revit.DB.4.I-P.md:747
//   UnitSystem.Imperial ............................ Autodesk.Revit.DB.6.S-Z.md:2550
//   (BCL) System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Object): .NET object identity hash.
// UNVERIFIED:
//   - event-args inheritance (DocumentCreated -> RevitAPIPostDocEventArgs, DocumentClosing ->
//     RevitAPIPreDocEventArgs; the offline compile settles it);
//   - whether DocumentChanged fires synchronously inside Commit and on TransactionGroup.RollBack (D12.8 expects
//     the TransactionGroupRolledBack one); a part with fewer than two events reports what it got;
//   - the CreationGUID return type (printed with ToString()).
var a = app.Application;
Func<Document, Dictionary<string, object>> ident = d => d == null ? new Dictionary<string, object> { ["null"] = true } : new Dictionary<string, object>
{
    ["title"] = d.Title,
    ["pathName"] = d.PathName,
    ["getHashCode"] = d.GetHashCode(),
    ["objectIdentityHash"] = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(d),
    ["creationGuid"] = d.CreationGUID.ToString(),
};
Func<Document, Document, Dictionary<string, object>> cmp = (x, y) => (x == null || y == null) ? new Dictionary<string, object> { ["skipped"] = "a side is null" } : new Dictionary<string, object>
{
    ["referenceEquals"] = ReferenceEquals(x, y),
    ["equals"] = x.Equals(y),
    ["equalsReverse"] = y.Equals(x),
    ["hashCodesEqual"] = x.GetHashCode() == y.GetHashCode(),
    ["titleEqual"] = x.Title == y.Title,
    ["pathNameEqual"] = x.PathName == y.PathName,
    ["creationGuidEqual"] = x.CreationGUID.ToString() == y.CreationGUID.ToString(),
};

var result1 = new Dictionary<string, object>();
var result2 = new Dictionary<string, object>();

// ---------- Part 1: active model, always rolled back ----------
var changed1 = new List<KeyValuePair<string, Document>>();
EventHandler<Autodesk.Revit.DB.Events.DocumentChangedEventArgs> onChanged1 = (s, e) =>
{
    try { changed1.Add(new KeyValuePair<string, Document>("DocumentChanged " + e.Operation + " [" + string.Join(",", e.GetTransactionNames()) + "]", e.GetDocument())); }
    catch (Exception ex) { changed1.Add(new KeyValuePair<string, Document>("DocumentChanged (handler threw " + ex.GetType().Name + ")", null)); }
};
if (doc == null || doc.IsFamilyDocument)
{
    result1["skipped"] = "needs an active project document";
}
else
{
    a.DocumentChanged += onChanged1;
    try
    {
        using (var g = new TransactionGroup(doc, "p14-6 probe (always rolled back)"))
        {
            g.Start();
            using (var t = new Transaction(doc, "p14-6 level"))
            {
                t.Start();
                Level.Create(doc, 9876.0);
                result1["innerCommit"] = t.Commit().ToString();
            }
            result1["groupRollBack"] = g.RollBack().ToString();
        }
    }
    catch (Exception ex) { result1["threw"] = ex.GetType().FullName + ": " + ex.Message; }
    finally { a.DocumentChanged -= onChanged1; }

    var activeNow = app.ActiveUIDocument == null ? null : app.ActiveUIDocument.Document;
    result1["heldDoc"] = ident(doc);
    result1["activeUIDocumentDocument"] = ident(activeNow);
    result1["held_vs_activeUIDocument"] = cmp(doc, activeNow);
    result1["eventCount"] = changed1.Count;
    var rows = new List<Dictionary<string, object>>();
    for (var i = 0; i < changed1.Count; i++)
    {
        rows.Add(new Dictionary<string, object>
        {
            ["event"] = changed1[i].Key,
            ["eventDoc"] = ident(changed1[i].Value),
            ["vsHeldDoc"] = cmp(changed1[i].Value, doc),
            ["vsActiveUIDocument"] = cmp(changed1[i].Value, activeNow),
            ["vsFirstEvent"] = i == 0 ? (object)"(self)" : cmp(changed1[i].Value, changed1[0].Value),
        });
    }
    result1["events"] = rows;
}

// ---------- Part 2: throwaway document, three different events ----------
Document created = null;
Document createdEventDoc = null;
var changed2 = new List<Document>();
Dictionary<string, object> closingCmp = null;
string closingInfo = null;
var watchingClose = false;
EventHandler<Autodesk.Revit.DB.Events.DocumentCreatedEventArgs> onCreated = (s, e) => { try { createdEventDoc = e.Document; } catch (Exception) { } };
EventHandler<Autodesk.Revit.DB.Events.DocumentChangedEventArgs> onChanged2 = (s, e) => { try { changed2.Add(e.GetDocument()); } catch (Exception) { } };
EventHandler<Autodesk.Revit.DB.Events.DocumentClosingEventArgs> onClosing = (s, e) =>
{
    if (!watchingClose) return;
    try
    {
        closingInfo = "DocumentClosing id=" + e.DocumentId;
        closingCmp = new Dictionary<string, object>
        {
            ["closingEventDoc"] = ident(e.Document),
            ["vsReturnedDoc"] = cmp(e.Document, created),
            ["vsCreatedEventDoc"] = cmp(e.Document, createdEventDoc),
        };
    }
    catch (Exception ex) { closingInfo = "DocumentClosing handler threw " + ex.GetType().Name + ": " + ex.Message; }
};
a.DocumentCreated += onCreated;
a.DocumentChanged += onChanged2;
a.DocumentClosing += onClosing;
try
{
    created = a.NewProjectDocument(UnitSystem.Imperial);
    using (var t = new Transaction(created, "p14-6 change in created doc"))
    {
        t.Start();
        Level.Create(created, 345.0);
        result2["commit"] = t.Commit().ToString();
    }
    result2["returnedDoc"] = ident(created);
    result2["createdEventDoc"] = ident(createdEventDoc);
    result2["createdEvent_vs_returned"] = cmp(createdEventDoc, created);
    result2["changedEventCount"] = changed2.Count;
    result2["changedEvent_vs_returned"] = changed2.Count == 0 ? (object)"(no DocumentChanged captured)" : cmp(changed2[0], created);
    result2["changedEvent_vs_createdEvent"] = changed2.Count == 0 ? (object)"(no DocumentChanged captured)" : cmp(changed2[0], createdEventDoc);
}
catch (Exception ex) { result2["threw"] = ex.GetType().FullName + ": " + ex.Message; }
finally
{
    a.DocumentCreated -= onCreated;
    a.DocumentChanged -= onChanged2;
    if (created != null)
    {
        watchingClose = true;
        try { result2["closeReturned"] = created.Close(false); }
        catch (Exception ex) { result2["closeThrew"] = ex.GetType().FullName + ": " + ex.Message; }
        watchingClose = false;
    }
    a.DocumentClosing -= onClosing;
}
result2["closingEvent"] = closingInfo ?? "(no DocumentClosing captured)";
result2["closingEventComparison"] = closingCmp ?? new Dictionary<string, object> { ["skipped"] = "no DocumentClosing captured" };

return new Dictionary<string, object>
{
    ["probe"] = "P14-6",
    ["revitVersion"] = a.VersionNumber,
    ["part1_activeModel_rolledBack"] = result1,
    ["part2_throwawayDoc"] = result2,
};
