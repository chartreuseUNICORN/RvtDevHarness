// rvtharness query --file samples/snippets/element-parameters.cs
//
// Lists every parameter on one element. EDIT THE ID BELOW before running - it is a placeholder;
// `rvtharness query --file samples/snippets/selection.cs` is a convenient way to find a real one.
// `#if R23` branches exist because Revit 2023's ElementId is 32-bit only (IntegerValue); the harness defines R23..R27 for snippets.

#if R23
var id = new ElementId(123456);
#else
var id = new ElementId(123456L);
#endif
var element = doc == null ? null : doc.GetElement(id);

if (element == null)
{
#if R23
    result = "No element with id " + id.IntegerValue + " in this document.";
#else
    result = "No element with id " + id.Value + " in this document.";
#endif
}
else
{
    var parameters = new List<object>();
    foreach (Parameter p in element.Parameters)
    {
        parameters.Add(new Dictionary<string, object>
        {
            ["name"] = p.Definition == null ? null : p.Definition.Name,
            // AsValueString() carries units and is empty for non-numeric parameters; AsString() is the
            // text form. Show whichever one has content.
            ["value"] = string.IsNullOrEmpty(p.AsValueString()) ? p.AsString() : p.AsValueString(),
        });
    }

    result = new Dictionary<string, object>
    {
#if R23
        ["id"] = id.IntegerValue,
#else
        ["id"] = id.Value,
#endif
        ["name"] = element.Name,
        ["category"] = element.Category == null ? null : element.Category.Name,
        ["parameters"] = parameters,
    };
}
