# Parameters, units and ForgeTypeId

Evidence tags: see SKILL.md §4.

## Units

- Treat `Parameter.AsDouble()` and geometry values as internal units (feet for length, radians for
  angles). Convert only at UI boundaries with
  `UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Millimeters)` and `ConvertToInternalUnits`.
  WHY: internal units are independent of project display units. UNVERIFIED (common guidance).
- Use `ForgeTypeId` (`UnitTypeId.*`, `SpecTypeId.*`, `ParameterTypeId.*`), never
  `DisplayUnitType`/`UnitType` (removed in 2022). UNVERIFIED (common guidance).
- Never compare raw `ForgeTypeId.TypeId` strings across Revit versions or documents; strip the
  `-N.N.N` schema suffix on both sides. WHY: `SpecTypeId.Length.TypeId` is
  `autodesk.spec.aec:length-2.0.0` on 2024 and `length-2.0.1` on 2025, and an upgraded document keeps
  the suffix it was authored with. `[live 2024/2025]`
- Read a definition's type with `Definition.GetDataType()`. `Definition.GetSpecTypeId()` and
  `Definition.ParameterType` are REMOVED by 2024, not merely obsolete: neither appears in the 2024
  XML, and reflection of the 2024 and 2025 `RevitAPI.dll` shows `GetDataType` as the only such member
  on `Definition`. `[code]` Old code that calls them does not compile against 2024+.

## Values across documents

- Never carry a raw `ElementId` parameter value across documents. Store the display string
  (`AsValueString()`) plus a name or GUID resolution key. WHY: ids are meaningless in another
  document. `[code]`
- When you mix synthetic values with real parameters in one dictionary, prefix the synthetic keys.
  Revit parameters named `Visible` and `Subcategory` exist on family form elements and silently
  overwrite same-named keys. WHY: a synthetic `Subcategory` (a name) was replaced by Revit's own
  parameter (an ElementId); only a live capture showed it. `[live 2024]` Text notes and filled regions
  were never checked.

## Family parameters

- Write per-type values with `FamilyManager.Set(...)` only after the type exists and is current.
  Every `Set` overload acts on "the current family type"; there is no `Set(FamilyType, ...)` and no
  `ClearValue`, so types cannot be interleaved. `[doc]`
- Built-in parameters cannot be created: no `AddParameter` overload accepts a `BuiltInParameter`.
  Seed the target document from a template of the same category instead. Creators are
  `AddParameter(String, ForgeTypeId group, ForgeTypeId dataType, Boolean isInstance)` and the
  shared/category overloads. `[code]`
- Set formulas in two passes: create all parameters, then call `SetFormula`. No API reports a
  formula's dependencies, and a formula naming a missing parameter fails at `SetFormula`. `[code]`
- Shared parameters: write a scratch `.txt`, point `Application.SharedParametersFilename` at it, then
  restore the user's setting. Validate the group with `IsUserAssignableParameterGroup(ForgeTypeId)`
  before adding (an unassignable group throws). `ExternalDefinitionCreationOptions.GUID` is the only
  identity you can reproduce exactly. WHY: there is no in-memory `ExternalDefinition` factory and the
  filename is a global setting. `[code]` Whether `OpenSharedParameterFile()` creates a missing file or
  returns null is UNVERIFIED.
- `FamilyManager.GetParameters()` is documented as returning parameters in order. If you sort by name
  for determinism, record an explicit ordinal and restore with
  `ReorderParameters(IList<FamilyParameter>)`. `[code]`

## StorageType

- `ElementId`-valued parameters: see the cross-document rule above and [elementid.md](elementid.md).
