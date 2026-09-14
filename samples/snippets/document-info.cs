// rvtharness query --file samples/snippets/document-info.cs
//
// A snippet file holds a BARE BODY - no usings, no class, no method. The CLI wraps it, so
// `app` (UIApplication), `uidoc` (UIDocument, may be null), `doc` (Document, may be null) and
// `result` (object) are already in scope. Assign `result` (or `return` a value) and the shim
// serializes it to JSON.

var view = uidoc == null ? null : uidoc.ActiveView;

result = new Dictionary<string, object>
{
    ["title"] = doc == null ? null : doc.Title,
    ["pathName"] = doc == null ? null : doc.PathName,
    ["isWorkshared"] = doc == null ? (object)null : doc.IsWorkshared,
    ["activeView"] = view == null ? null : view.Name,
};
