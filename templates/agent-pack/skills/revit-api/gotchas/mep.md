# MEP: connectors and systems

Evidence tags: see SKILL.md §4. Live observations were on one real 14-system hydronic model in
Revit 2025; behaviour on 2024 or 2026 is not recorded, and the generated reference you grep may be
another year's.

- Never make `MEPSystem.BaseEquipment` the only way to find a system's source; it was `null` on every
  system of that model. Fall back to connector `Direction` analysis. `[live 2025]`
- Walk `PipingSystem.PipingNetwork` / `MechanicalSystem.DuctNetwork` as well as `MEPSystem.Elements`.
  `Elements` holds terminal equipment only; inline pumps appear only in the network. `[live 2025]`
- Do not trust `PipingSystem.GetPumpSets()` (runtime type `HashSet`1` of `ElementId`) to find pumps;
  it was empty on every system, including one with two modelled pumps (it reflects flow-analysis pump
  sets). Use a heuristic: Mechanical Equipment whose piping connectors are all in one system with
  exactly one `In` and one `Out`, or a family name containing "pump". `[live 2025]`
- Pair supply and return systems through shared equipment `ElementId`s (chillers, coils), not names or
  numbers (`CHWS 1` pairs with `CHWR 4`). `[live 2025]`
- Read connector `Direction` and `PipeSystemType` as family-authored (chiller `Out/SupplyHydronic` +
  `In/ReturnHydronic`, coil the reverse, pump `In` + `Out` in one system). Treat `Bidirectional` as
  unknown, and wrap reads in try/catch: unsolved flow can throw. `[live 2025]`
- Connector walks: keep a visited set and add the loop-closing edge explicitly (a single-parent BFS
  drops it). Judge results by order-independent invariants (E - N + components), because the
  "closing" edge depends on traversal order and even on `ElementSet` enumeration order between runs.
  `[live 2025]`
- Walk connectors as: `FamilyInstance` via `element.MEPModel.ConnectorManager.Connectors`;
  `Pipe`/`Duct`/`Conduit` via `((MEPCurve)element).ConnectorManager.Connectors`. Check `Domain`
  (`DomainPiping`, `DomainHvac`, `DomainElectrical`) and `IsConnected`; follow `connector.AllRefs` to
  `ref.Owner`. Iterate ALL connector managers on multi-port elements. `[code]`
- Filter insulation and lining out of traversal by `element.Category` (`OST_PipeInsulations`,
  `OST_DuctInsulations`, `OST_DuctLinings`, `OST_PipeLinings`). Emit orphaned system members (in
  `MEPSystem.Elements` with no connected connectors) as logical edges. Classify fittings by
  connected-connector count, not `PartType`. `[code]`
- Conduit is not part of the `ElectricalSystem` object model (an `ElectricalSystem` is a circuit);
  trace conduit separately by connector walk. UNVERIFIED (recon never run).
- Probe, do not assume, each of these with a read-only query before relying on it (all UNVERIFIED):
  `Connector.Direction` on electrical/logical connectors, `Connector.CoordinateSystem` on logical
  ones, `BaseEquipmentConnector` types, whether every physical hydronic connector reports a non-null
  `MEPSystem`, and whether `FamilyInstance.Host` carries the level for face-hosted devices.
- Enumerating systems: [collectors.md](collectors.md).
