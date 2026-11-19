# ElementId identity and 64-bit ids

Evidence tags: see SKILL.md §4.

- Use `ElementId.Value` (`long`) in new code. `IntegerValue` (`int`) carries an `ObsoleteAttribute` in
  BOTH the 2024 and the 2025 `RevitAPI.dll`, and throws `InvalidOperationException` when the id does
  not fit 32 bits. Constructors `ElementId(long)` and `ElementId(int)` both exist. `Value` is marked
  `<since>2024</since>`. `[doc]` + `[code]` (reflection of both DLLs). Some code comments claim
  `IntegerValue` became obsolete only "on 2025"; reflection shows the attribute on 2024 too.
- Never narrow an `ElementId` to `int` when serialising. `[code]`
- Cache `ElementId`, not `Element`, across transactions or document changes; re-fetch with
  `doc.GetElement(id)`. WHY: deletion and regeneration invalidate element references. UNVERIFIED
  (common guidance).
- Compare against `ElementId.InvalidElementId` (-1), not `null`, for "no element". `[live 2024]`: an
  unset `Subcategory` parameter read `-1` with display `<None>`.
- Never assume an element id or a geometric `Reference` survives into another document; re-resolve by
  name or `UniqueId`. `[code]`
- IronPython cannot `json.dumps` a .NET `long` (`3L`); cast to `int` first. `[live 2024/2025]` Python
  hosting rules belong to the `pyrevit` skill.
- Multi-version code: `#if` guards for the int-to-long change are covered in the `revit-csharp-addin`
  skill (versions reference).
