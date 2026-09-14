// rvtharness query --file samples/snippets/element-parameters.cs
//
// Lists every parameter on one element. EDIT THE ID BELOW before running - it is a placeholder;
// `rvtharness query --file samples/snippets/selection.cs` is a convenient way to find a real one.

var id = new ElementId(123456L);
var element = doc == null ? null : doc.GetElement(id);

if (element == null)
{
    result = "No element with id " + id.Value + " in this document.";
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
        ["id"] = id.Value,
        ["name"] = element.Name,
        ["category"] = element.Category == null ? null : element.Category.Name,
        ["parameters"] = parameters,
    };
}
