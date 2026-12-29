// rvtharness query --file samples/snippets/warnings.cs
//
// The document's persistent (reviewable) warnings, with the elements each one blames.

var warnings = new List<object>();

if (doc != null)
{
    foreach (var warning in doc.GetWarnings())
    {
        var failingIds = new List<object>();
        foreach (var id in warning.GetFailingElements())
        {
#if R23
            failingIds.Add(id.IntegerValue);
#else
            failingIds.Add(id.Value);
#endif
        }

        warnings.Add(new Dictionary<string, object>
        {
            ["description"] = warning.GetDescriptionText(),
            ["elementIds"] = failingIds,
        });
    }
}

result = new Dictionary<string, object>
{
    ["count"] = warnings.Count,
    ["warnings"] = warnings,
};
