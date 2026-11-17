# Families and family documents

Evidence tags: see SKILL.md §4. Family parameter rules (`FamilyManager.Set`, formulas, shared
parameters, ordering) are in [parameters-units.md](parameters-units.md).

- A grep that finds no `#ctor` in the reference does not prove a constructor is absent. WHY: the XML
  doc files the reference is generated from omit many constructors. `CurveArray`, `CurveArrArray`,
  `ReferenceArray` and `ReferenceArrayArray` have no `#ctor` entry in the 2024 XML, yet each has a
  public parameterless constructor (`new CurveArray()` and so on) in the 2024 and 2025
  `RevitAPI.dll` (reflection). `CurveLoopsProfile` is the one whose constructors are all internal: get
  it from the factory `Creation.Application.NewCurveLoopsProfile(CurveArrArray)`, whose result
  satisfies the `SweepProfile` parameter (proven by a compiling call). When the index shows no
  constructor, confirm with a reflection probe (`revit-api` SKILL.md §3) before concluding anything.
- Whether every massing form can be rebuilt through the API is UNVERIFIED; an earlier note said it
  cannot, but rested on a missing-constructor claim that reflection disproved.
- Create form elements (`NewExtrusion`, `NewBlend`, `NewRevolution`, `NewSweep`, `NewSweptBlend`) from
  real profile curve arrays plus a sketch plane. `NewSweep`'s `Int32` index and
  `ProfilePlaneLocation` have no reader on `Sweep`, so default them on rebuild and say so. `[code]`
- Combine forms last when rebuilding: `Document.CombineElements(CombinableElementArray)` creates a
  combination and `GeomCombination.AllMembers` reads it. Failure
  `BuiltInFailures.FormFailures.FormCreationInvalidGeomCombination` says "Cannot remake form that is
  currently cut or joined to other geometry. Please uncut or unjoin first." `[doc]`; runtime
  behaviour of `CombineElements` UNVERIFIED.
- Capture size lookup tables as values, not file references. WHY: a rebuild without the table
  "loads, flexes, passes every parameter comparison, and is silently the wrong size"; 7.1% of one
  library's families use them. `[code]`
- Create materials before anything that references them. Appearance, structural, thermal and pattern
  links are `ElementId`s of other elements and must be re-resolved by name. Whether an
  `AppearanceAssetElement` can be created from scratch is UNVERIFIED.
- Create reference planes with `doc.FamilyCreate.NewReferencePlane(XYZ, XYZ, XYZ, View)`. Every
  `Create*Connector` overload needs a planar-face `Reference`, so a connector cannot be created
  free-floating. `[code]`
- Place a level-less test instance with `NewFamilyInstance(XYZ.Zero, symbol, StructuralType.NonStructural)`
  (a Generic Model places). Load an unsaved family document through the doc-to-doc `LoadFamily`
  overload, without your own transaction (see [transactions.md](transactions.md)). `[live 2024]`
- In tests, open family documents in the background with `Application.OpenDocumentFile` (never
  activated). `Close()` on the active document throws; use `Close(false)`. `[live 2024]`
- Which of `NewProjectDocument`, `NewFamilyDocument`, `NewProjectTemplateDocument` and
  `Document.EditFamily` raise `DocumentCreated` versus `DocumentOpened` is UNVERIFIED; probe it before
  relying on either event.
- Before generalising from one family, run a census over many real families (a query loop or an
  in-Revit test). WHY: one family cannot show what is typical; a sample family had zero
  Blend/Revolution/Sweep/SweptBlend/Form elements, and inferring rather than checking was wrong
  before. `[code]`
