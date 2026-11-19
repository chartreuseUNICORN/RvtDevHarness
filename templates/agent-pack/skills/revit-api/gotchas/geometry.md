# Geometry and tolerances

Evidence tags: see SKILL.md §4. No Revit geometric tolerance value (for example a short-curve
tolerance) is recorded here; look it up in the reference and confirm it with a query.

- Treat lengths as feet and angles as radians at the API boundary. UNVERIFIED (common guidance).
- Build planes with `Plane.CreateByOriginAndBasis` (capture `Origin`, `XVec`, `YVec`), not
  `CreateByNormalAndOrigin`. WHY: the latter's own summary says the X and Y axes "will be defined
  arbitrarily", which silently rotates every profile drawn on the plane. `[doc]`
- Check `IsBound` before `GetEndPoint` on a curve. A full circle is unbound and `GetEndPoint` throws.
  `[live 2024]`
- An extrusion's sketch curves are model curves in category `<Sketch>`, so a profile may be
  recoverable from the sketch. `[live 2024]`
- Read geometry with `Element.get_Geometry(Options)` (references off, fine detail), apply
  `GeometryInstance` transforms, and triangulate solids with `Face.Triangulate()`. Cap triangle counts
  and fall back to bounding boxes. `[live 2024]` Two points stay UNVERIFIED: that `get_Geometry`
  returns the PROPOSED state while a dry-run transaction group is open, and that a `Solid.Volume > 0`
  filter does not drop thin MEP solids.
- Do not assume `Transform.HasReflection` tracks the `Mirrored` parameter, nor that
  `Connector.CoordinateSystem` is readable on electrical End connectors; wrap in try/catch until a
  query probes it. UNVERIFIED.

## Element creation (verified live, Revit 2024, 2026-11-18)

- `Autodesk.Revit.Creation.Document.NewFootPrintRoof(CurveArray, Level, RoofType, out ModelCurveArray)`:
  pre-allocate the mapping, `var map = new ModelCurveArray(); doc.Create.NewFootPrintRoof(fp, level, roofType, out map);`.
  An uninitialized `ModelCurveArray map;` throws `Autodesk.Revit.Exceptions.ArgumentNullException: Value
  cannot be null.` (and if earlier calls already changed the model, a harness run masks it as an
  `SEHException`).
- `FootPrintRoof.set_SlopeAngle(ModelCurve, double)` takes the slope as rise/run (tangent), not an angle:
  0.5 reads back as `ROOF_SLOPE` = `6" / 12"`. Call `set_DefinesSlope(mc, true)` on each curve from the
  mapping first. In C# these indexed properties are `set_DefinesSlope`/`set_SlopeAngle`/`get_SlopeAngle`.
