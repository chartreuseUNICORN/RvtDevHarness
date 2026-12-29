// rvtharness query --file samples/snippets/selection.cs
//
// What the human currently has selected in Revit - the usual way to get a real ElementId to feed
// into element-parameters.cs.

var items = new List<object>();

if (uidoc != null)
{
    foreach (var id in uidoc.Selection.GetElementIds())
    {
        var element = doc == null ? null : doc.GetElement(id);
        items.Add(new Dictionary<string, object>
        {
#if R23
            ["id"] = id.IntegerValue,
#else
            ["id"] = id.Value,
#endif
            ["name"] = element == null ? null : element.Name,
            ["category"] = element == null || element.Category == null ? null : element.Category.Name,
        });
    }
}

result = new Dictionary<string, object>
{
    ["count"] = items.Count,
    ["elements"] = items,
};
