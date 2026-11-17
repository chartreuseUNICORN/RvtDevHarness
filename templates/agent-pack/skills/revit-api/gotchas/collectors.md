# FilteredElementCollector and filtering

Evidence tags: see SKILL.md §4. No live timing of collectors has been recorded; the first four
rules are common guidance and stay UNVERIFIED until you measure them.

- Narrow with quick filters first: `OfClass()`, `OfCategory()`, `WhereElementIsNotElementType()`.
  Avoid `.Where(lambda)` and slow filters such as `ElementParameterFilter` on large sets. WHY: quick
  filters read element headers; slow ones materialise elements. UNVERIFIED.
- `OfClass(typeof(Wall))` and `OfCategory(BuiltInCategory.OST_Walls)` return different sets: the
  category catches in-place families, the class does not. UNVERIFIED.
- Add `WhereElementIsNotElementType()` unless you want types too. WHY: without it you get types and
  instances, the classic double count. UNVERIFIED.
- Iterate the collector or use `ToElementIds()` rather than `ToElements()` on huge sets, and make a
  new collector per pass. WHY: `ToElements()` materialises everything; a collector is single-shot and
  reusing it throws. UNVERIFIED.
- Enumerate MEP systems with `new FilteredElementCollector(doc).OfClass(typeof(PipingSystem))`, and
  likewise `typeof(MechanicalSystem)` and `typeof(ElectricalSystem)`. `[code]`, used on a real
  14-system model. More MEP rules: [mep.md](mep.md).
