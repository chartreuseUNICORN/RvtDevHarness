# Revit API gotchas, best practices and lessons: harvest of everything recorded on this machine

Date: 2026-11-17. Purpose: raw material for a portable `revit-api` skill. Read-only harvest; nothing in the
sources was changed. Baseline = the current `revit-api` skill (`GOT` below).

## Legend

Item layout: `ID. RULE (imperative)` then `WHY | SOURCE | CONFIDENCE | SCOPE`.
CONFIDENCE values: `verified-live` (observed in a live Revit session, version noted), `verified-in-code` (read from
code, reflection of the installed DLLs, or the offline API reference), `documented-by-Autodesk` (Autodesk XML doc
remark or reference text quoted in a source), `unverified` (asserted by a source with no evidence, or explicitly open).
SCOPE: `general-Revit` or `harness-specific` (RvtDevHarness internals).
Line numbers are as read on 2026-11-17; files under active edit (HARN docs) may drift. "approx" = approximate.

Path aliases (all `~` = the user profile; repo root = `~\source\repos\vibe-coding\` unless noted):
- `GOT` = `~\.claude\skills\revit-api\gotchas.md` (baseline). `SKL` = `~\.claude\skills\revit-api\SKILL.md`.
- `RT` = `~\.claude\skills\revit-test\SKILL.md`. `RH` = `~\.claude\skills\rvtharness\SKILL.md`.
- `DES` = `~\.claude\docs\revit-hot-reload-design.md`. `DBG` = `~\.claude\docs\debugging-playbook.md`.
- `HARN` = `RvtDevHarness`. `HARN-PY` = `RvtDevHarness-pyrevit` (branch copy). `SBP` = `SystemBrowserPlus`.
  `SRFA` = `sRfa`. `FD` = `FamilyDiff`. `RFA` = `RfaTest`. `PYS` = `RvtHarnessPySample`. `STUBS` = `python-Revit-stubs`.
- `AL-D` = `HARN\docs\agent-loop-design.md`. `CP` = `HARN\docs\change-preview-design.md`.
  `RS-nn` = `HARN\.claude\worklog\research\RS-nn-*.md` (RS-05, RS-05b, RS-06, RS-06b, RS-07, RS-10, RS-14, RS-15).
- `MEM[X]` = the auto-memory folder of project X under `~\.claude\projects\<slug of X>\memory\`
  (X in: RvtDevHarness, FamilyDiff, RevitFamily, sRfa, RfaTest, SystemBrowserPlus, python-Revit-stubs).

Revit-version coverage of the sources: live work was on Revit 2024 (net48) and 2025 (net8); 2022 appears only as a
deploy accident; 2026 appears only as a build target. No source records a live Revit 2026 run.

Item counts per section: 1 Transactions 14; 2 Collectors 5; 3 Parameters/units 11; 4 ElementId 6; 5 Geometry 6; 6 Families 10; 7 Events/threading 20; 8 UI/ribbon 9; 9 Add-in loading/ALC 28; 10 Worksharing 6; 11 DirectContext3D 9; 12 MEP 11; 13 Versions 9; 14 Testing 17; 15 Python 14; 16 Performance 5; 17 Debugging 10; 18 Windows/.NET (non-Revit) 11 listed as WN1-WN11. Total 201.

---

## 1. Transactions and sub/groups

- **TX1.** Open a `Transaction` for every model change, including parameter sets, deletes and pinning; read-only access needs none.
  WHY: Autodesk doc: "Regardless of the mode a document is opened with, the model can only be modified inside an open transaction."
  | SOURCE: `GOT:8-9`; `RS-05:50` (quotes RevitAPI.xml#L270958) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **TX2.** Never nest `Transaction` in `Transaction`; a `SubTransaction` lives inside an open `Transaction`; a `TransactionGroup` can only be started when no transaction is started, and inner groups must finish before the outer one ends.
  WHY: remark on `TransactionGroup.Start()`: "A transaction group can be started only when there is no transaction started currently. It can be started inside another transaction group."
  | SOURCE: `GOT:10-12`; `RS-05:44` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **TX3.** End every `TransactionGroup` explicitly with `Commit`, `RollBack` or `Assimilate`; `RollBack` is legal only after all inner groups and transactions finished, and a rolled-back group cannot be redone.
  WHY: class remark says to "always call either Commit, RollBack, or Assimilate explicitly before the group object gets destroyed" (a bare `using` is not enough).
  | SOURCE: `RS-05:43,45` (RevitAPI.xml#L27140, #L27028-L27035) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **TX4.** Use `Assimilate()` to merge a group's committed transactions into one undo item; the name given to `Start(string)` is used only for an assimilated group.
  WHY: documented merge semantics; HARN verified live that a kept Python run produced one undo item per touched document with `Assimilate()` returning `Committed` (row H1-D12.3).
  | SOURCE: `RS-05:46-47`; `AL-D:590` (approx) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **TX5.** Do not look for `SetClearAfterRollback` or `SetFailureHandlingOptions` on `TransactionGroup`; they exist only on `Transaction`. Configure silent rollback on the inner `Transaction` (`FailureHandlingOptions` with `SetClearAfterRollback(true)` plus an `IFailuresPreprocessor`).
  WHY: an earlier plan assumed group-level members; the offline reference showed neither exists on the group.
  | SOURCE: `CP:566` (assumption A9, corrected); `CP:148-163` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **TX6.** For a dry run that must never raise a dialog, attach an `IFailuresPreprocessor` that records failures, deletes warnings and returns `ProceedWithRollBack` on errors.
  WHY: a modal failure dialog times out every external request; live, a snippet posting a Revit error returned "previewed-refused" with the message and no modal (Revit 2024).
  | SOURCE: `CP:148-163`; `CP:596` (live row) | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TX7.** When recording changes from `DocumentChanged` around a group-rollback dry run, count only `UndoOperation.TransactionCommitted`; the group's own rollback separately raises `TransactionGroupRolledBack` for the same ids and would double-report.
  WHY: `UndoOperation` values are `TransactionCommitted=0`, `TransactionRolledBack=1`, `TransactionGroupRolledBack=2`, `TransactionUndone=3`, `TransactionRedone=4`. The API docs are silent on whether a group rollback raises `DocumentChanged`; the HARN preview relies on it and matched counts live.
  | SOURCE: `CP:564` (A3 addendum); `RS-05:108,138`; `CP:593` | CONFIDENCE: verified-live (2024; docs silent) | SCOPE: general-Revit
- **TX8.** Do not `return` from a `--transaction` snippet wrapper; assign `result` instead.
  WHY: the wrapper commits after the body, so an early `return` rolls the change back while the call reports success. Misdiagnosed once as a Revit 2025 preview bug.
  | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:19-20` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **TX9.** Call `Document.Regenerate()` only inside an open transaction.
  WHY: it threw in a live spike; found when a first run broke on Revit 2024.
  | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:36` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TX10.** Do not wrap `LoadFamily` in your own transaction when loading into a project; it manages its own, and an unsaved family document loads through the doc-to-doc overload.
  WHY: measured in the RfaTest Phase 10 spike.
  | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:36` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TX11.** Expect Revit to refuse `Save`/`SaveAs` while an API transaction phase is open: `Operation is not permitted when there is any open transaction phase started by API client.` It fires before `DocumentSaving`, so event-based guards never see it.
  WHY: observed for a save of an existing active document inside a Python run on both Revits.
  | SOURCE: `AL-D:801` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- **TX12.** Treat `Document.IsModifiable` as dynamic: it changes many times in a document's life, and a document can be non-modifiable even with a transaction open. What it reads between `TransactionGroup.Start()` and the first `Transaction.Start()` is not documented.
  WHY: remark text; the group-open case is an inference only.
  | SOURCE: `RS-05:58` and its Unverified list item 5 | CONFIDENCE: documented-by-Autodesk (group-open case unverified) | SCOPE: general-Revit
- **TX13.** Do not open another transaction inside an `IUpdater.Execute`; updaters run inside the committing transaction.
  WHY: baseline claim, no source quoted in this harvest.
  | SOURCE: `GOT:28-29` | CONFIDENCE: unverified | SCOPE: general-Revit
- **TX14.** Check the status returned by `Transaction.Start()` (`TransactionStatus.Started`) and `RollBack()` otherwise; start/commit only in a valid API context.
  WHY: outside command `Execute`, event handlers, `IExternalEventHandler.Execute` or an in-Revit test body, `Start()` throws (baseline claim).
  | SOURCE: `GOT:13-17`; repo pattern `QuerySandbox.cs#L92-L128` cited at `RS-05:49` | CONFIDENCE: verified-in-code | SCOPE: general-Revit

## 2. FilteredElementCollector and filtering performance

(No live measurements of collector speed were found; this section is the baseline plus one enumeration recipe.)

- **FC1.** Narrow with quick filters first: `OfClass()`, `OfCategory()`, `WhereElementIsNotElementType()`; avoid `.Where(lambda)` and slow filters such as `ElementParameterFilter` on large sets.
  WHY: quick filters read headers; slow ones materialise elements.
  | SOURCE: `GOT:52-54` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **FC2.** Do not treat `OfClass(typeof(Wall))` and `OfCategory(BuiltInCategory.OST_Walls)` as interchangeable; category catches in-place families, class does not.
  | WHY: different match sets | SOURCE: `GOT:55-56` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **FC3.** Add `WhereElementIsNotElementType()` unless you want types too.
  | WHY: without it you get types and instances, a classic double count | SOURCE: `GOT:57-58` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **FC4.** Prefer iterating the collector or `ToElementIds()` over `ToElements()` on huge sets, and make a new collector per pass.
  | WHY: `ToElements()` materialises everything; a collector is single-shot and reuse throws | SOURCE: `GOT:59-61` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **FC5.** Enumerate MEP systems with `new FilteredElementCollector(doc).OfClass(typeof(PipingSystem))`, `typeof(MechanicalSystem)`, `typeof(ElectricalSystem)`.
  | WHY: recipe used by the extractors that ran on a real 14-system model | SOURCE: `SBP\.claude\skills\revit-mep-domain.md:7-18` | CONFIDENCE: verified-in-code | SCOPE: general-Revit

## 3. Parameters, units (ForgeTypeId / UnitUtils), StorageType

- **PR1.** Treat `Parameter.AsDouble()` and geometry values as internal units (feet for length) and convert only at UI boundaries with `UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Millimeters)` / `ConvertToInternalUnits`.
  | WHY: internal units are independent of project display units | SOURCE: `GOT:67-70` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **PR2.** Use `ForgeTypeId` (`UnitTypeId.*`, `SpecTypeId.*`, `ParameterTypeId.*`), never `DisplayUnitType`/`UnitType` (removed in 2022).
  | WHY: removed API | SOURCE: `GOT:65-66,83` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **PR3.** Never compare raw `ForgeTypeId.TypeId` strings across Revit versions or documents; strip the `-N.N.N` schema suffix on both sides.
  WHY: `SpecTypeId.Length.TypeId` is `autodesk.spec.aec:length-2.0.0` on 2024 and `length-2.0.1` on 2025, and an upgraded document keeps the suffix it was authored with. A 2025 requirement failed until fixed.
  | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:30`; `RFA\docs\STATUS.md:57` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- **PR4.** Never carry a raw `ElementId` parameter value across documents; store the display string (`AsValueString()`) plus a name/GUID resolution key.
  WHY: element ids are meaningless in another document; the `Set` side has no resolution key beyond `Display`. FamilyDiff split composite `Type "Name" (id)` strings into a numeric `AsElementId` plus Revit's `AsValueString()` for this reason.
  | SOURCE: `SRFA\docs\PARITY.md:213-217` (approx); `FD\docs\MVP.md:66-70` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PR5.** When mixing synthetic ("pseudo") values with real parameters in one dictionary, prefix synthetic keys; Revit parameters named `Visible` and `Subcategory` exist on form elements and silently overwrite same-named keys.
  WHY: a pseudo `Subcategory` (a name) was replaced by Revit's own parameter (an ElementId). Reading code does not reveal it; only a live capture does. Form subcategories occur in 14.5% of model families. Text notes and filled regions were never checked.
  | SOURCE: `MEM[sRfa]\pseudo-values-collide-with-real-parameters.md:11-28`; `SRFA\docs\CAPTURE-PLAN.md:334-341` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **PR6.** In a family, write per-type values with `FamilyManager.Set(...)` only after the type exists and is current; every `Set` overload is "of the current family type" (there is no `Set(FamilyType, ...)`, no `ClearValue`), so types cannot be interleaved.
  | WHY: documented overload semantics | SOURCE: `SRFA\docs\PARITY.md:196-206` (approx) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **PR7.** Do not try to create built-in parameters: no `AddParameter` overload accepts a `BuiltInParameter`. Seed the target document from a template of the same category.
  WHY: `AddParameter(String, ForgeTypeId group, ForgeTypeId dataType, Boolean isInstance)` and the shared/category overloads are the only creators.
  | SOURCE: `SRFA\docs\PARITY.md:184-187` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PR8.** Set family formulas in two passes (create all parameters, then `SetFormula`); no API reports a formula's dependencies, and a formula naming a missing parameter fails at `SetFormula`.
  | WHY: formulas name parameters as text | SOURCE: `SRFA\docs\PARITY.md:189-192` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PR9.** For shared parameters write a scratch `.txt`, point `Application.SharedParametersFilename` at it, then restore the user's setting; validate the group with `IsUserAssignableParameterGroup(ForgeTypeId)` before adding (an unassignable group throws). `ExternalDefinitionCreationOptions.GUID` is the only identity you can reproduce exactly. Whether `OpenSharedParameterFile()` creates a missing file or returns null is unverified.
  | WHY: no in-memory `ExternalDefinition` factory; the filename is a global setting | SOURCE: `SRFA\docs\PARITY.md:52-70` | CONFIDENCE: verified-in-code (file-creation case unverified) | SCOPE: general-Revit
- **PR10.** `FamilyManager.GetParameters()` is documented as returning parameters in order; if you sort by name for determinism, record an explicit ordinal and restore with `ReorderParameters(IList<FamilyParameter>)`.
  | WHY: sorting destroys authoring order at capture time | SOURCE: `SRFA\docs\PARITY.md:168-176` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PR11.** Keep `Definition.GetSpecTypeId()` out of new code: it is already `[Obsolete]` on 2022; 2023 deprecated `Definition.ParameterType` in favour of `GetDataType()`.
  | WHY: compile-only drift found by multi-version builds | SOURCE: `MEM[RevitFamily]\revit-version-development-order.md:20-24`; `GOT:84` | CONFIDENCE: verified-in-code (2022); baseline for 2023 | SCOPE: general-Revit
- StorageType: none found beyond PR4 (ElementId-valued parameters).

## 4. ElementId identity and the 2024 64-bit ids

- **ID1.** Use `ElementId.Value` (`long`) in new code; `IntegerValue` (`int`) carries an `ObsoleteAttribute` in the 2024 AND the 2025 `RevitAPI.dll`, and throws `InvalidOperationException` when the id does not fit 32 bits. Constructors `ElementId(long)` and `ElementId(int)` both exist.
  WHY: `Value` is "the value of the element id as a 64-bit integer", `<since>2024</since>`. A repo comment claiming obsolescence only "on 2025" is wrong.
  | SOURCE: `RS-05:160-171` (reflection of both DLLs + RevitAPI.xml#L283068-L283075); `GOT:74-75` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **ID2.** Never narrow an `ElementId` to `int` when serialising.
  | WHY: `Value` is `long`; narrowing breaks large ids | SOURCE: `RS-05:171` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **ID3.** Cache `ElementId`, not `Element`, across transactions or document changes, and re-fetch with `doc.GetElement(id)`.
  | WHY: deletion and regeneration invalidate element references (baseline claim) | SOURCE: `GOT:76-77` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **ID4.** Compare against `ElementId.InvalidElementId` (-1), not `null`, for "no element".
  | WHY: many APIs return the sentinel | SOURCE: `GOT:78-79`; live example: the `Subcategory` parameter read `{asElementId:'-1', display:'<None>'}` at `MEM[sRfa]\pseudo-values-collide-with-real-parameters.md:17-19` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **ID5.** Never assume an element id or a geometric `Reference` survives into another document; re-resolve by name or `UniqueId`.
  | WHY: massing forms stay capture-only because references do not survive cross-document | SOURCE: `SRFA\docs\PARITY.md:147-160` (approx); `SRFA\docs\CAPTURE-PLAN.md:378` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **ID6.** Cast .NET `long` values to `int` before `json.dumps` in IronPython (it cannot serialise `3L`).
  | WHY: `int(PythonBridge.GateEpoch)` fixture fix; failure looked like a host error | SOURCE: `AL-D:803`; `HARN\docs\h1-verification-fixtures.md:199-203` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit

## 5. Geometry and tolerances

- Tolerances: none found. No source records a Revit geometric tolerance value or `Application.ShortCurveTolerance` style fact.

- **GE1.** Treat geometry and lengths as feet and angles as radians at the API boundary.
  | WHY: internal units | SOURCE: `RevitMCPGraphQL\CLAUDE.md:85`; `GOT:67` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **GE2.** Build planes with `Plane.CreateByOriginAndBasis` (capture `Origin`, `XVec`, `YVec`), not `CreateByNormalAndOrigin`.
  WHY: the latter's own summary says X and Y axes "will be defined arbitrarily", which silently rotates every profile drawn on the plane.
  | SOURCE: `SRFA\docs\PHASE-4-GEOMETRY.md:156-163` (approx) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **GE3.** Check `IsBound` before `GetEndPoint` on a curve; a full circle is unbound and `GetEndPoint` throws.
  | WHY: an in-Revit test assuming all curves were bound failed on the golden family | SOURCE: `SRFA\docs\CAPTURE-PLAN.md:267-271` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **GE4.** Expect an extrusion's sketch curves to be model curves in category `<Sketch>`, so profiles may be recoverable from the sketch.
  | WHY: observed on the golden family's 13 model curves | SOURCE: `SRFA\docs\CAPTURE-PLAN.md:264-266` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **GE5.** Read geometry with `Element.get_Geometry(Options)` (references off, fine detail), apply `GeometryInstance` transforms, triangulate solids with `Face.Triangulate()`; cap triangles and fall back to bounding boxes.
  WHY: this is the capture recipe behind the live preview; two things stay unverified: that `get_Geometry` returns the PROPOSED state while the dry-run group is open (A13), and that `Solid.Volume > 0` does not drop thin MEP solids (A14).
  | SOURCE: `CP:117-146`; `CP:567-575` (approx) | CONFIDENCE: verified-live (2024 overlay) / A13, A14 unverified | SCOPE: general-Revit
- **GE6.** Do not assume `Transform.HasReflection` tracks the `Mirrored` parameter, nor that `Connector.CoordinateSystem` is readable on electrical End connectors; wrap in try/catch until probed.
  | WHY: asked in a recon probe that was never run | SOURCE: `SBP\docs\PROJECT-STATUS.md:449-456` (approx); `SBP\docs\recon\connector-endpoints-2026-09-08.md:30` | CONFIDENCE: unverified | SCOPE: general-Revit

## 6. Families and family documents

- **FA1.** Do not conclude a type cannot be constructed because grep finds no `#ctor`; `CurveArray`, `CurveArrArray`, `ReferenceArray` and `CurveLoopsProfile` come from `Creation.Application` factories (`NewCurveLoopsProfile(CurveArrArray)` returns a `CurveLoopsProfile` that satisfies the `SweepProfile` parameter, proven by a compiling call).
  WHY: an earlier claim that sweeps were uncreatable was wrong and was retracted. `ReferenceArrayArray` genuinely has no construction path, so massing forms stay capture-only.
  | SOURCE: `SRFA\docs\PARITY.md:139-160` (approx); `SRFA\docs\CAPTURE-PLAN.md:95-104` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **FA2.** Create form elements (`NewExtrusion`, `NewBlend`, `NewRevolution`, `NewSweep`, `NewSweptBlend`) from real profile curve arrays plus a sketch plane; `NewSweep`'s `Int32` index and `ProfilePlaneLocation` have no reader on `Sweep`, so default them on rebuild and say so.
  | WHY: schema limit, not an API limit | SOURCE: `SRFA\docs\PARITY.md:118-137` (approx); `SRFA\docs\PHASE-4-GEOMETRY.md:108-112` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **FA3.** Combine forms last when rebuilding: `Document.CombineElements(CombinableElementArray)` creates a combination, `GeomCombination.AllMembers` reads it, and the failure `BuiltInFailures.FormFailures.FormCreationInvalidGeomCombination` says "Cannot remake form that is currently cut or joined to other geometry. Please uncut or unjoin first."
  WHY: ordering constraint; `CombineElements` is reference-verified only (zero hits in repo source at the time).
  | SOURCE: `SRFA\docs\PHASE-4-GEOMETRY.md:36-46` (approx); `SRFA\docs\CAPTURE-PLAN.md:380-385` | CONFIDENCE: documented-by-Autodesk (runtime unverified) | SCOPE: general-Revit
- **FA4.** Capture size lookup tables as values, not file references.
  WHY: a rebuild without the table "loads, flexes, passes every parameter comparison, and is silently the wrong size"; 7.1% of library families (228) use `size_lookup`.
  | SOURCE: `SRFA\docs\CAPTURE-PLAN.md:358-362` | CONFIDENCE: verified-in-code (library census) | SCOPE: general-Revit
- **FA5.** Create materials before anything that references them; appearance, structural, thermal and pattern links are `ElementId`s of other elements and must be re-resolved by name. Whether an `AppearanceAssetElement` can be created from scratch is unverified.
  | WHY: ids do not cross documents | SOURCE: `SRFA\docs\PARITY.md:73-92` | CONFIDENCE: verified-in-code (asset creation unverified) | SCOPE: general-Revit
- **FA6.** Create reference planes with `doc.FamilyCreate.NewReferencePlane(XYZ, XYZ, XYZ, View)`; every `Create*Connector` overload needs a planar-face `Reference`, so a connector cannot be created free-floating.
  | WHY: probe-confirmed reachability; reference requirements | SOURCE: `SRFA\docs\PARITY.md:106-116,279` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **FA7.** Place a level-less test instance with `NewFamilyInstance(XYZ.Zero, symbol, StructuralType.NonStructural)` (a Generic Model places), and load an unsaved family document through the doc-to-doc `LoadFamily` overload.
  | WHY: spike answers measured live | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:36` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **FA8.** Open family documents in tests in the background with `Application.OpenDocumentFile` (never activated); `Close()` on the active document throws; use `Close(false)`.
  | WHY: proven fixture pattern | SOURCE: `RT:121-125,130-131` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **FA9.** Which of `NewProjectDocument`, `NewFamilyDocument`, `NewProjectTemplateDocument`, `Document.EditFamily` raise `DocumentCreated` versus `DocumentOpened` is not settled by the index; HARN added tracking for created documents and its live rows (create/close) passed on both Revits.
  | WHY: probe P14-1 | SOURCE: `RS-14:6,14-19`; `AL-D:786` (row 1.11b) | CONFIDENCE: unverified (event-routing); behaviour of tracking verified-live | SCOPE: general-Revit
- **FA10.** In family recon, run a census over many real families before trusting one: a single family cannot show which properties are typical (e.g. golden family had zero Blend/Revolution/Sweep/SweptBlend/Form).
  | WHY: the repo "has been wrong before by inferring rather than checking" | SOURCE: `SRFA\docs\PARITY.md:24-27,158-159`; `SRFA\docs\CAPTURE-PLAN.md:10-16` | CONFIDENCE: verified-in-code | SCOPE: general-Revit

## 7. Events, ExternalEvent, IdlingEvent, threading and UI-thread rules

- **EV1.** Call the Revit API only from Revit's main thread inside a valid API context; from a background thread, Task or modeless WPF/WinForms handler it throws `InvalidOperationException`.
  | WHY: single-threaded API | SOURCE: `GOT:22-25`; `SBP\.claude\skills\revit-addin-conventions.md:92-94,135-137` | CONFIDENCE: unverified (baseline; repo invariant) | SCOPE: general-Revit
- **EV2.** Marshal through `ExternalEvent.Create(IExternalEventHandler)` + `Raise()`. Exact shapes: `static ExternalEvent Create(IExternalEventHandler handler)` (the only overload), `ExternalEventRequest Raise()`, `static ExternalEvent CreateJournalable(IExternalEventHandler handler)`, `bool IsPending`, `void Dispose()`; handler is `void Execute(UIApplication app)` + `string GetName()`.
  | WHY: reflection of both DLLs | SOURCE: `RS-05b:149-173` | CONFIDENCE: verified-in-code (identical 2024, 2025) | SCOPE: general-Revit
- **EV3.** `ExternalEvent.Raise()` from a non-UI (pipe) thread works; no Idling fallback was needed.
  WHY: live on 2024. NOTE the design doc body still says "unverified" at one point (see Contradictions C5).
  | SOURCE: `DES:695` (register item b); `DES:282-286` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **EV4.** A blocked `ExternalEvent` (client timeout, "busy") has two causes: a modal dialog, or Revit sitting in an active command awaiting input (pick tool armed, sketch mode). Revit services `ExternalEvent` only at idle. Tell them apart by enumerating the process's visible top-level windows (`EnumWindows` filtered by pid): extra windows = dialog; only the main frame = ask the human to click the drawing area and press Esc.
  WHY: confirmed 2026-07-29 with Revit `Responding` true and only the main frame visible; the skill documents only the modal cause.
  | SOURCE: `MEM[sRfa]\rvtharness-exit-5-without-a-dialog.md:11-30` (approx); `RH:286` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **EV5.** An in-flight `Execute` cannot be aborted after a client timeout; guard with a single work-item slot, answer "busy" if occupied, and skip abandoned items that have not started. When the modal clears the queued item fires, is skipped, and the next request runs clean.
  | WHY: observed with the Options dialog open | SOURCE: `DES:276-281,696-697` (register f), `DES:640-645` (approx) | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **EV6.** Keep `Idling` handlers short and flag-checked; `UIApplication.Idling` is "raised only when the Revit UI is in a state where the user could successfully click on an API command button", handlers may modify any non-read-only document but must open their own transaction, and a slow handler makes Revit feel slow. `IdlingEventArgs.SetRaiseWithoutDelay()` asks for a prompt next invocation.
  | WHY: Autodesk remark | SOURCE: `RS-05b:259-269` (RevitAPIUI.xml#L16699-L16714, #L18618-L18623); `RS-05:121-123`; `SBP\.claude\skills\revit-addin-conventions.md:120-133` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **EV7.** Treat `DocumentChanged` as read-only ("designed to allow you to keep external data in synch"); use `IUpdater` to change the database in response.
  | WHY: remark | SOURCE: `RS-05:107,133` (RevitAPI.xml#L255760-L255767) | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **EV8.** In `DocumentClosing` do not modify the document and avoid the API calls the remark forbids; the event is cancellable except when the application is closing (check `Cancellable`).
  | WHY: remark; exception thrown on forbidden calls | SOURCE: `RS-05:117-118,135` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **EV9.** `DocumentOpened` fires even when opening failed or was cancelled; check `Status` and start no transactions on failure.
  | WHY: remark | SOURCE: `RS-05:113,134` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **EV10.** Subscribe on the right object: `Application` and `ControlledApplication` expose `DocumentChanged`, `DocumentOpened`, `DocumentClosing`, `DocumentClosed`, `FailuresProcessing`, `ApplicationInitialized`; `Document` exposes `DocumentClosing`, `DocumentSaving`, `DocumentSavingAs`, saved events; `Idling` and `DialogBoxShowing` live only on `UIApplication` and `UIControlledApplication`.
  | WHY: reflection | SOURCE: `RS-05:93-96,125` | CONFIDENCE: verified-in-code (2025 dump; 2024 identical) | SCOPE: general-Revit
- **EV11.** Use `Application.OpenDocumentFile`; `ControlledApplication.OpenDocumentFile` does not exist in 2024 or 2025 even though the local skill index lists it.
  WHY: reflection of both `RevitAPI.dll` files (see Contradictions C1).
  | SOURCE: `RS-05b:11-13`; `RS-05:79`; `SKL` index claim in `~\.claude\skills\revit-api\references\2024\Autodesk.Revit.ApplicationServices.md:284-286` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **EV12.** Handle `FailuresProcessing` with `FailuresProcessingEventArgs.SetProcessingResult(FailureProcessingResult)` where `Continue=0`, `ProceedWithCommit=1`, `ProceedWithRollBack=2`, `WaitForUserInput=3`; unset means `Continue`.
  | WHY: reflection + remark | SOURCE: `RS-05:150-156` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **EV13.** `DialogBoxShowing` is not cancellable; dismiss with `DialogBoxShowingEventArgs.OverrideResult(System.Int32)`, valid values depend on dialog type (DialogBox: any non-zero; MessageBox: standard IDs such as IDOK, IDCANCEL; TaskDialog: standard plus Revit custom ids).
  | WHY: remark | SOURCE: `RS-05b:268-270`; `RS-05:146-148` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **EV14.** Assume `UIApplication.PostCommand(Autodesk.Revit.UI.RevitCommandId)` runs the target add-in command as if the user clicked its ribbon button, after the current API context returns. From a closed-gate query it opened the harness gate with no human click (id form `CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate`, identical on 2024 and 2025). A posted hidden/replaced fallback button was silently dropped.
  WHY: this broke a security rail; the fix was a human-activity window (a human click within 3 s of a run's end is refused). Journal shows `"IdleTimeTaskSymbol" , "2.PostCommandTask"` then `Jrn.RibbonEvent "Execute external command:..."`.
  | SOURCE: `AL-D:380-392,420-424,800`; `RS-14:21-27` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit (consequence harness-specific)
- **EV15.** Do not rely on `commandData` being non-null in a ribbon command or on any member distinguishing a posted command from a click; none was found.
  | WHY: P14-3/P14-4 probes not observable | SOURCE: `RS-14:29-33`; checklist `HARN\.claude\worklog\h1-session-2026-11-16-checklist.md:127` | CONFIDENCE: unverified | SCOPE: general-Revit
- **EV16.** Do not rely on a stable identity for `e.Document` across events (reference vs `Equals`) until probed; key per-document logic on something verified, such as `DocumentClosing.DocumentId` (an `int`).
  | WHY: probe P14-6 | SOURCE: `RS-14:11,43`; `RS-05:116` | CONFIDENCE: unverified | SCOPE: general-Revit
- **EV17.** Do not assume subscribe/unsubscribe rules outside an API context; no remark was found for `DocumentChanged`, `DocumentOpened`, `DocumentClosing` or `Idling`. The repo subscribes in startup and unsubscribes at shutdown.
  | WHY: absence of documentation | SOURCE: `RS-05:140` | CONFIDENCE: unverified | SCOPE: general-Revit
- **EV18.** The managed thread that runs `OnStartup` is the thread that runs `Idling` and `ExternalEvent.Execute` (thread id 1 on both Revits).
  | WHY: needed for a UI-thread refusal of blocking calls; live row b2 | SOURCE: `AL-D:786` (row 1.14 b1/b2/b4), `AL-D:1008` (N6) | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- **EV19.** Never issue a blocking pipe/HTTP `run` from an in-Revit test (it holds the UI thread, so the `ExternalEvent` can never fire: guaranteed timeout); `GET /ping` is safe.
  | WHY: UI-thread deadlock | SOURCE: `RH:366-368`; `HARN\CLAUDE.md:94` (approx) | CONFIDENCE: verified-in-code | SCOPE: harness-specific
- **EV20.** `ExternalEvent`s, `IUpdater`s, `DockablePane`s and long-lived event subscriptions must be created at `IExternalApplication.OnStartup`; hot-loaded code may not own them.
  | WHY: they outlive any reloadable load context; see AL section | SOURCE: `RH:325-328,334`; `DES:438-446` | CONFIDENCE: verified-in-code | SCOPE: general-Revit

## 8. UI, ribbon, WPF / modeless windows, dialogs

- **UI1.** Grey out or hide an add-in `PushButton` at runtime with `RibbonItem.Enabled` / `RibbonItem.Visible`; no ribbon rebuild needed.
  | WHY: live: four ribbon buttons hid when the options bar attached | SOURCE: `GOT:33-34`; `CP:572` (A20); `CP:602-604` (live rows, "2024/2025") | CONFIDENCE: verified-live (2024; see C6 on 2025) | SCOPE: general-Revit
- **UI2.** To inject into the ribbon chrome use `Autodesk.Windows.ComponentManager.Ribbon` (AdWindows.dll, via the ref-only `Nice3point.Revit.Api.AdWindows` package with `ExcludeAssets=runtime`). The options-bar slot is the unnamed `UIFramework.DialogBarControl` under the `Grid` named `rootGrid`: insert an Auto row at index 2, shift children with row > 1 down, add a `ContentPresenter`; on hide restore the control's ORIGINAL `Height` (normally NaN). Match `DialogBarControl` by type name so a missing type degrades.
  | WHY: live PASS on 2024; AdWindows/UIFramework members are not in the offline index | SOURCE: `GOT:35-45`; `CP:561` (A18) | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **UI3.** Attach to the ribbon visual tree lazily, with bounded retries; it may not exist during `OnStartup`.
  | WHY: first preview must find the tree | SOURCE: `GOT:46-47`; `CP:391-394` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **UI4.** Register a `DockablePane` in `OnStartup`; registration fails after startup completes.
  | WHY: Revit restriction | SOURCE: `SBP\.claude\skills\revit-addin-conventions.md:40,55-62` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **UI5.** Route modeless WPF click handlers and pane code through an `ExternalEvent`; check `Dispatcher.CheckAccess()` before touching WPF from other threads; a `DispatcherTimer` poll is how one add-in syncs model-to-pane selection.
  | WHY: WPF runs on its own dispatcher | SOURCE: `GOT:46-48`; `CP:474-476` (approx); `SBP\.claude\CLAUDE.md:24` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **UI6.** Give ribbon commands that must work with no open document an `AvailabilityClassName` (`IExternalCommandAvailability` returning true); otherwise Revit disables them. Hot-loaded commands then own their null-document safety.
  | WHY: observed live on 2024 | SOURCE: `DES:635-638` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **UI7.** Return an EMPTY `message` from a ribbon command that returns `Cancelled` or `Failed`; Revit shows any non-empty `message` in a modal dialog. Log the reason instead. Whether `Result.Failed` with an empty message still raises Revit's own error dialog is open.
  WHY: "Open Gate refused: within 3000 ms of harness activity" appeared as a modal on both Revits, and a modal blocks every external request.
  | SOURCE: `AL-D:799,1002-1003`; `AL-D:421` | CONFIDENCE: verified-live (2024, 2025; fix re-check pending) | SCOPE: general-Revit
- **UI8.** Show no `TaskDialog`/`MessageBox` from automation-facing code.
  | WHY: modal blocks the UI thread and times out every request | SOURCE: `HARN\CLAUDE.md:49-50` (approx); `DES:315` | CONFIDENCE: verified-in-code | SCOPE: harness-specific
- **UI9.** Do not call `EffectInstance`/WPF work on request threads; refresh the view with `UIDocument.RefreshActiveView()` from the UI thread after changing overlay data.
  | WHY: frame is not redrawn otherwise | SOURCE: `CP:229-233` | CONFIDENCE: verified-in-code | SCOPE: general-Revit

## 9. Add-in loading, manifests, assembly / dependency conflicts, net48 vs net8 / AssemblyLoadContext

- **AL1.** Use a manifest with `Assembly`, `FullClassName`, `ClientId` (unique GUID), `Name`, `VendorId` in `%AppData%\Autodesk\Revit\Addins\<year>\`; Revit scans only the top level, so moving a `.addin` into a subfolder (`_inactive\`) deactivates it.
  | WHY: manifest anatomy | SOURCE: `SBP\.claude\skills\revit-addin-conventions.md:7-31`; `RH:81-83` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **AL2.** Expect the unsigned-add-in security dialog on first load and after every add-in rebuild ("Always Load" trusts per-DLL hash); dynamically hot-loaded DLLs did not re-prompt (observed product behaviour, not an Autodesk guarantee).
  | WHY: dialog parked Revit makes every test report ms-duration timeouts | SOURCE: `RT:29-31,170`; `DES:534-537,696` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL3.** On net48 all add-ins share ONE AppDomain and an unsigned assembly is identified by simple name only: if two add-ins ship the same DLL name, the first loaded serves all for the session. Symptom is `MissingMethodException`, not a load error. Strong-naming or renaming dissolves it; freezing the session only hides it.
  WHY: nine add-ins co-resident; two builds of `RevitFamily.Model` (0.2.0.0 and 0.3.0.0) deployed at once.
  | SOURCE: `RH:67-72`; `MEM[RevitFamily]\revit-appdomain-binding-hazard.md:11-33,47-48` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL4.** Add-ins receive no binding redirects (Revit.exe.config only; `MyAddin.dll.config` is never read). netstandard2.0 closure packages (System.Text.Json, System.Buffers, System.Memory, System.Numerics.Vectors, System.Runtime.CompilerServices.Unsafe) ship mismatched reference versions and fail as `FileNotFoundException` / `TypeInitializationException` at first use. Resolve the closure by simple name (Nice3point `ResolveHelper` or a whitelisted scope). A test harness can hide this, so verify binds only in a deployed session.
  WHY: STJ 8.0.5 shows AssemblyVersion 8.0.0.0 in `lib/netstandard2.0` and 8.0.0.5 in `lib/net462`; ricaun's listener installs a simple-name `AssemblyResolve`, `dotnet test` generates redirects. Add-ins deriving from Nice3point `ExternalCommand` get the fix for free, direct `IExternalCommand` does not.
  | SOURCE: `MEM[FamilyDiff]\revit-addin-assembly-binds-need-deployed-verification.md:11-39` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL5.** Avoid Serilog satellite packages (CompactJsonFormatter) in add-ins; another add-in (Autodesk's PnIDModeler on 2024) preloads `Serilog, Version=2.0.0.0` and the CLR silently reuses it, giving `MissingMethodException` at startup. Hand-roll CLEF via `ITextFormatter` or use zero-dependency logging, and wrap logger init in try/catch so logging cannot abort `OnStartup`.
  WHY: no `AssemblyResolve` event fires on that reuse path; binding redirects are not viable. The journal showed `API_ERROR: Assembly version conflict - Serilog 4.2.0.0 vs preloaded 2.0.0.0`.
  | SOURCE: `MEM[FamilyDiff]\revit-serilog-appdomain-poisoning.md:11-14`; `DES:623-630`; `MEM[RfaTest]\rfatest-project-state.md:26` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL6.** Compile against the OLDEST point release of the target year (pin `Nice3point.Revit.Api.*` to `20XX.0.*`), not a floating newest.
  WHY: live journal `RevitAPI 24.3.40.0 vs preloaded 24.3.30.0` conflict from a newer resolved point release. See Contradictions C2 (SBP's skill shows `Version="$(RevitVersion).*"`).
  | SOURCE: `DES:631-634`; `RH:489`; `SBP\.claude\skills\build-deploy-debug.md:75-84` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL7.** Use the JSON library Revit preloaded (Newtonsoft on 2024) in add-in and in-Revit test code; a newer System.Text.Json kills the fixture mid-run with `API_ERROR: Assembly version conflict` and the runner still exits 0.
  | WHY: silent test loss | SOURCE: `RT:132-135,176`; `FD\docs\MVP.md:38-40`; `DES:429-431` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL8.** Never expect net48 to unload an assembly. A rebuilt add-in DLL does not replace the one loaded at startup; hot-loaded temp copies pin to the run that first supplied them (test the harness temp ROOT, not the current run dir).
  | WHY: measured `run-d8628003` serving dependencies from `run-584f87ea` | SOURCE: `RT:23-25`; `MEM[RevitFamily]\revit-hot-reload-loop.md:32-34` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL9.** Treat `MissingMethodException` naming a type from a shared library you just edited as "restart Revit", not a code bug.
  WHY: the fresh add-in hot-loads but binds the OLD resident library.
  | SOURCE: `MEM[sRfa]\srfa-model-change-needs-a-revit-restart.md:11-30` (approx); `SRFA\docs\PHASE-4-GEOMETRY.md:123-127` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL10.** Hot-reload cannot validate a command whose new code touches a new member of a sibling library the deployed add-in already loaded; diagnose by string-searching deployed vs built DLL for a DISTINCTIVE type name.
  | WHY: `PayloadResponse.get_ProjectContext()` MissingMethodException | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:28` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL11.** Version-agnostic `AssemblyResolve` hijackers exist: PnIDModeler answers any `System.Collections.Immutable` request with 1.2.5.0, and Fusion caches bind results per display name per AppDomain. A scoped resolver must wrap the FIRST-ever touch and give each hot-reload build a unique `AssemblyVersion`.
  | WHY: Roslyn scripting in-process on net48 | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:20-21` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL12.** Build with the Revit configuration named explicitly (`-c Debug.R24`); a plain `dotnet build sRfa.sln` mapped every solution configuration to `Debug.R22` and deployed to the Revit 2022 folder, so the 2024 session ran a stale add-in and emitted a well-formed but old-schema capture with no exception.
  WHY: check the output's `schemaVersion` and producing-assembly name to prove the session loaded the current build.
  | SOURCE: `MEM[sRfa]\plain-dotnet-build-deploys-to-revit-2022.md:11-36` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL13.** Skip the post-build add-in copy while Revit is open (`-p:SkipAddinDeploy=true`); `MSB3027`/`MSB3021` with no `CSnnnn` errors means compilation succeeded and only the locked-file copy failed. Every deploy mechanism in the csproj must honour the flag.
  | WHY: Revit holds the DLLs open | SOURCE: `SBP\.claude\skills\build-deploy-debug.md:101-110`; `RT:77-79`; `GOT:94-96` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **AL14.** On Revit 2025+ (.NET 8) manifest add-ins live in the Default ALC, where a framework assembly can never be replaced by a higher version: Roslyn 4.14's `System.Collections.Immutable` 9.0.0.0 demand threw `FileLoadException`. Pin Roslyn 4.11.0 (S.C.I/S.R.M 8.0.0 at or below inbox); never float to 4.12+ while Revit runs .NET 8. Also set `CopyLocalLockFileAssemblies=true` or the Roslyn closure is missing from bin.
  | WHY: measured live on 2025 | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:23-24` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **AL15.** On net8, non-collectible Roslyn submissions cannot reference collectible (hot-loaded) assemblies, so script EXECUTION cannot be validated under net8 hot-reload; validate through the manifest-loaded add-in.
  | WHY: ALC rule | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:22` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **AL16.** For net8 hot-loading use a collectible `AssemblyLoadContext` per invocation with `LoadFromStream`, return `null` from `Load` for `RevitAPI`, `AdWindows`, `UIFramework`, `Serilog` (and the shim/protocol) so types unify with the default context, set `EnableDynamicLoading=true` so the `.deps.json` exists, and read the folder from an env var because stream-loaded assemblies have an empty `Assembly.Location`.
  | WHY: observed on 2025; no file locks, rebuilds always work | SOURCE: `DES:355-370,646-668`; `RH:340,342-348` | CONFIDENCE: verified-live (2025) | SCOPE: harness-specific
- **AL17.** On Revit 2025, a collectible context current when a Revit DOCUMENT event fires (open, Ctrl+N; save/change also present) stays alive after a swap. Not the harness relay (a variant that never subscribed was still pinned), not a third-party user add-in (pinned with only the harness add-in), not seen on Revit 2024. Holder unknown; do not dump a live Revit to find it.
  | WHY: finding H1-E3, open | SOURCE: `MEM[RvtDevHarness]\r25-startup-core-alc-pin.md:11-16,32-40`; `AL-D:804,999` | CONFIDENCE: verified-live (2025; cause unverified) | SCOPE: harness-specific
- **AL18.** Read `alcLeaks` by growth and by context NAME, not absolute value: steady 1 on a Debug net8 build is healthy (the just-disposed context is pinned by the handler frame), the count is a cumulative process list that includes delayed-collection snippet/impl contexts, and a pane-open session read 2, 3, 3. See Contradictions C3.
  | WHY: avoid false stale-code alarms | SOURCE: `RH:346-348`; `MEM[RvtDevHarness]\r25-startup-core-alc-pin.md:18-21`; `SBP\docs\PROJECT-STATUS.md:122-125` | CONFIDENCE: verified-live (2025) | SCOPE: harness-specific
- **AL19.** Hot-loaded code must not outlive `Execute`: no statics or singletons holding instances/types, no `this` handed to ribbon/timers/events/registries, no long-lived `ExternalEvent`/`IUpdater`/`DockablePane`; on net48 a violation leaks forever, on net8 it pins the context.
  | WHY: leak/pin | SOURCE: `RH:332-337`; `DES:410-427` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **AL20.** Plan for startup-bound features (ribbon, `DockablePane` registration, `IUpdater`, long-lived events, `.addin` manifests) needing a Revit restart; command bodies do not.
  | WHY: established at startup | SOURCE: `RH:325-328`; `DES:438-446`; `SRFA\docs\DEVLOOP.md` ("What cannot hot-reload") | CONFIDENCE: verified-live | SCOPE: general-Revit
- **AL21.** Write reports from inside Revit to a fixed `%LOCALAPPDATA%\<app>\` path, never `Path.GetTempPath()`: Revit redirects its process TEMP to a per-session GUID folder.
  | WHY: unfindable from outside | SOURCE: `MEM[RevitFamily]\revit-hot-reload-loop.md:22-24`; `SRFA\docs\DEVLOOP.md:97-100` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL22.** Send reports longer than ~1000 characters to a file; `ExternalCommand.ErrorMessage` is capped at 1023 characters and only surfaced on `Failed`.
  | WHY: repo-asserted limit | SOURCE: `MEM[RevitFamily]\revit-hot-reload-loop.md:38-40`; `SRFA\docs\DEVLOOP.md` (Run report section) | CONFIDENCE: unverified (repo-asserted) | SCOPE: general-Revit
- **AL23.** A harness run is only sometimes evidence about the deployment: the resolve handler answers only assemblies not already loaded. To verify a release, start Revit, run the ribbon command once, THEN iterate; order cannot be corrected mid-session on net48.
  | WHY: fresh session gets harness temp copies | SOURCE: `MEM[RevitFamily]\revit-hot-reload-loop.md:25-31` | CONFIDENCE: verified-live (2024) | SCOPE: harness-specific
- **AL24.** Stash unrelated add-in manifests for a deterministic dev session; move FILES only (`Get-ChildItem "$A\*.addin" -File`), never a bare `*.addin` glob, because binary folders are conventionally named after add-ins and were moved by mistake (9 matches for 7 manifests). Move, never delete; log what this session stashed.
  | WHY: manifests are read at startup only | SOURCE: `RH:62-103` (esp. 86-91) | CONFIDENCE: verified-live | SCOPE: general-Revit
- **AL25.** Reflection-construct `ExternalCommandData` (internal parameterless ctor plus public `Application`, `JournalData`, `View` setters) to run a hot-loaded `IExternalCommand`; it worked on 2024 and on 2025, with a duck-typed `Execute(UIApplication)` fallback if it fails.
  | WHY: the class has no public constructor; this is unsupported API use | SOURCE: `DES:383-406`; `DES:694` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: harness-specific
- **AL26.** Use `Lazy<T>` with `PublicationOnly` for session-long initialisation; the default mode caches factory exceptions and kills scripting for the session.
  | WHY: found in the Roslyn runner | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:25` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **AL27.** Keep an add-in's kernel zero-dependency (Revit API plus own protocol assembly only); reference ref-only packages (`ExcludeAssets=runtime`) but never a PackageReference that copies into bin.
  | WHY: Serilog conflict once killed it | SOURCE: `HARN\CLAUDE.md:44-49` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **AL28.** Some Autodesk add-ins are machine-wide (`C:\Program Files\Autodesk\Revit 2024\AddIns\PnIDModeler`, `OrkestraRVT`, `OrOkPyAddin` on 2024) and load before user add-ins; user-level stashing does not remove them.
  | WHY: affects binds and ALC analysis | SOURCE: `MEM[FamilyDiff]\revit-serilog-appdomain-poisoning.md:11`; `AL-D:804` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit

## 10. Worksharing, save / sync

- **WS1.** Block Save, SaveAs and Synchronize-with-central by cancelling the pre-events `DocumentSaving`, `DocumentSavingAs`, `DocumentSynchronizingWithCentral` (cancel only when `Cancellable`; a pre-event is not cancellable during application close). `DocumentSavingAsEventArgs` carries `IsSavingAsCentralFile` and `PathName`; `DocumentSavingEventArgs` has no members of its own.
  | WHY: live guard logs `SaveSyncGuard blocked ...` | SOURCE: `RS-14:39-43`; `HARN\CLAUDE.md:111` | CONFIDENCE: verified-live (2024, 2025; app-close case unverified in references) | SCOPE: general-Revit
- **WS2.** See TX11: Revit refuses saves inside an open API transaction before `DocumentSaving` fires, so a guard log line exists only for documents the run opened or created.
  | WHY: live S2 row | SOURCE: `AL-D:801` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **WS3.** Open workshared test models detached (`DetachAndPreserveWorksets`, detected via `BasicFileInfo.Extract`) so a test can never sync to a central; never save from a test.
  | WHY: safety | SOURCE: `RT:123-128` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **WS4.** `Document.Close(bool saveModified)` returns false if closing fails, if a requested save fails, or if an external event cancels it; behaviour on a never-saved created document, the active document, or during an open group is undocumented.
  | WHY: remark; probe P14-5 not run | SOURCE: `RS-05:63`, `RS-05` Unverified item 4; `RS-14:35-37` | CONFIDENCE: documented-by-Autodesk (edge cases unverified) | SCOPE: general-Revit
- **WS5.** A created (unsaved) document's title reported by the API (`ProjectN`) can differ from the UI title bar and guard log (`Project(N+1)`).
  | WHY: observed R25 8 vs 9, R24 6 vs 7 | SOURCE: `AL-D:802` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- **WS6.** On an unsaved model, a human Ctrl+S is logged as a blocked SaveAs of 'Project1'; that still proves the guard held.
  | WHY: log wording | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:38-39` | CONFIDENCE: verified-live | SCOPE: harness-specific
- Worksharing side effects of API runs, linked-model traversal (`RevitLinkInstance`): unverified; no extractor walks links (`SBP\.claude\CLAUDE.md:73`) and the side-effects question is open (`AL-D:264`).

## 11. DirectContext3D

- **DC1.** To draw a coloured translucent surface use `VertexFormatBits.Position` (`GetVertexStreamPosition`, `VertexPosition(XYZ)`), an `EffectInstance(VertexFormatBits.Position)` with `SetColor(Color)` then `SetTransparency(double)`, flushed with `PrimitiveType.TriangleList` in the transparent pass (`DrawContext.IsTransparentPass()`) when transparency > 0 and the opaque pass when 0 (the RevitLookup recipe).
  | WHY: live, 2024 | SOURCE: `GOT:124-129`; `CP:604` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **DC2.** Do not use vertex colours on `VertexFormatBits.PositionNormalColored` (`ColorWithTransparency` per vertex renders flat GREY, opaque), and never call `EffectInstance.SetColor`/`SetTransparency` on an effect built for a `*Colored` format (renders BLACK, near opaque).
  | WHY: both recipes looked right | SOURCE: `GOT:130-133`; `CP:599,604` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **DC3.** `EffectInstance.SetTransparency` is 0..1 with 0 = opaque; `ColorWithTransparency`'s fourth argument is TRANSPARENCY 0..255 (0 = opaque), not alpha.
  | WHY: ranges confirmed by observation | SOURCE: `GOT:134-135` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **DC4.** Revit still calls `RenderScene` for the opaque pass when `UseInTransparentPass` is true, so draw a translucent surface in the transparent pass and crisp edges (`IndexLine`/`GetIndexStreamLine`, `PrimitiveType.LineList`, own effect with `SetColor` only) in the opaque pass. Edge indices are 16-bit: chunk below 65 536 vertices.
  | WHY: observed | SOURCE: `GOT:136-139` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **DC5.** Register with `ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService)` as `MultiServerService`, `AddServer`, then `SetActiveServers(IList<Guid>)`; there is no `AddActiveServer`. Register once at startup, wrapped so failure degrades to "no overlay".
  | WHY: sequence verified live | SOURCE: `GOT:140-143`; `CP:214-218` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **DC6.** Return false from `UsesHandles` (handles persist external geometry as document elements); create vertex/index buffers inside `RenderScene`, never on a request thread; return a `GetBoundingBox` union so culling and zoom-to-fit work. `GetBoundingBox` returning `null` meaning "no bounds" is unverified (A17); whether `Document.ExportImage` includes DC3D geometry is unverified (A5).
  | WHY: design constraints | SOURCE: `CP:222-233,560` (A17), `CP:559` (A5, approx) | CONFIDENCE: verified-in-code (A5, A17 unverified) | SCOPE: general-Revit
- **DC7.** Whether `CanExecute` gating on `view is View3D` stops drawing in plan views was NOT observed in the skill's wording, while the design log says the plan view was reported "good" with no further detail. Re-verify before relying on either. (Contradictions C4.)
  | WHY: ambiguous evidence | SOURCE: `GOT:141-143`; `CP:599` | CONFIDENCE: unverified | SCOPE: general-Revit
- **DC8.** Anything judged only on screen should be driven from a file the server re-reads (re-stat every 500 ms) so hypotheses cost seconds, not a restart.
  | WHY: tuning loop | SOURCE: `GOT:144-146`; `CP:604` | CONFIDENCE: verified-live (2024) | SCOPE: harness-specific
- **DC9.** Keep the DC3D server and its buffers kernel-owned for a hot-reload harness; a server registered from hot-loaded code would pin its load context.
  | WHY: lifetime | SOURCE: `CP:196` | CONFIDENCE: verified-in-code | SCOPE: harness-specific

## 12. MEP (connectors, systems)

- **MP1.** Never make `MEPSystem.BaseEquipment` the only way to find a system's source; it was `null` on every system of a real 14-system hydronic model (2025). Fall back to connector `Direction` analysis.
  | WHY: measured | SOURCE: `GOT:100-101`; `SBP\.claude\skills\revit-mep-domain.md:97-100,141`; `SBP\docs\recon\hydronic-sample-model-2026-09-03.md:24-25` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP2.** Walk `PipingSystem.PipingNetwork` / `MechanicalSystem.DuctNetwork` as well as `MEPSystem.Elements`; `Elements` holds terminal equipment only, so inline pumps appear only in the network.
  | WHY: measured | SOURCE: `GOT:102-104`; `SBP\.claude\skills\revit-mep-domain.md:102-104` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP3.** Do not trust `PipingSystem.GetPumpSets()` (runtime `HashSet`1` of `ElementId`) to find pumps; it was empty on every system including one with two modelled pumps. Use a heuristic: Mechanical Equipment whose piping connectors are all in one system with exactly one `In` and one `Out`, or family name containing "pump".
  | WHY: reflects flow-analysis pump sets | SOURCE: `GOT:105-108`; `SBP\.claude\skills\revit-mep-domain.md:105-107` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP4.** Pair supply and return systems through shared equipment `ElementId`s (chillers, coils), not names or numbers (`CHWS 1` pairs with `CHWR 4`).
  | WHY: measured | SOURCE: `GOT:109-110`; `SBP\.claude\skills\revit-mep-domain.md:112-114` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP5.** Read connector `Direction` and `PipeSystemType` as family-authored (chiller `Out/SupplyHydronic` + `In/ReturnHydronic`, coil the reverse, pump `In`+`Out` in one system), treat `Bidirectional` as unknown, and wrap reads in try/catch: unsolved flow can throw.
  | WHY: measured | SOURCE: `GOT:111-114`; `SBP\.claude\skills\revit-mep-domain.md:108-111` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP6.** Use a visited set in connector walks and add the loop-closing edge explicitly; a single-parent BFS drops it. Judge by order-independent invariants (E - N + components), because the "closing" edge depends on traversal order and even on `ElementSet` enumeration order between runs.
  | WHY: loops are real inside one system | SOURCE: `GOT:115-118`; `SBP\.claude\skills\revit-mep-domain.md:36,115-120` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **MP7.** Walk connectors as: `FamilyInstance` via `element.MEPModel.ConnectorManager.Connectors`, `Pipe`/`Duct`/`Conduit` via `((MEPCurve)element).ConnectorManager.Connectors`; check `Domain` (`DomainPiping`, `DomainHvac`, `DomainElectrical`) and `IsConnected`; follow `connector.AllRefs` to `ref.Owner`. Iterate ALL connector managers on multi-port elements.
  | WHY: recipe | SOURCE: `SBP\.claude\skills\revit-mep-domain.md:28-44,137` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **MP8.** Filter insulation and lining from connector traversal by `element.Category` (`OST_PipeInsulations`, `OST_DuctInsulations`, `OST_DuctLinings`, `OST_PipeLinings`); emit orphaned system members (in `MEPSystem.Elements` with no connected connectors) as logical edges; classify fittings by connected-connector count, not `PartType`.
  | WHY: they appear as connected elements | SOURCE: `SBP\.claude\skills\revit-mep-domain.md:89-90,133-135` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **MP9.** Conduit is NOT part of the `ElectricalSystem` object model; trace it separately by connector walk. `ElectricalSystem` represents a circuit.
  | WHY: object model | SOURCE: `SBP\.claude\skills\revit-mep-domain.md:71-72` | CONFIDENCE: unverified (recon not run) | SCOPE: general-Revit
- **MP10.** Probe, do not assume: `Connector.Direction` on electrical/logical connectors, `Connector.CoordinateSystem` on logical ones, `BaseEquipmentConnector` types, whether every physical hydronic connector reports a non-null `MEPSystem`, and whether `FamilyInstance.Host` carries the level for face-hosted devices. All were left unverified.
  | WHY: recon questions never run | SOURCE: `SBP\docs\recon\connector-endpoints-2026-09-08.md:30-36`; `SBP\docs\recon\levels-2026-09-09.md:38`; `SKL:26-33` | CONFIDENCE: unverified | SCOPE: general-Revit
- **MP11.** Resolve a missing return type in one round trip with a read-only query returning `x.GetType().Name` (that is how `HashSet`1` was found).
  | WHY: offline index has no return types | SOURCE: `GOT:119-120`; `RH:172-173` | CONFIDENCE: verified-live | SCOPE: harness-specific

## 13. Revit versions: 2024 vs 2025+ differences

- **VR1.** Build and verify on Revit 2024 first, then widen; compiling clean on R22-R26 is not the same as working there and must not be reported as such.
  | WHY: 2024 is where behaviour was measured | SOURCE: `MEM[RevitFamily]\revit-version-development-order.md:11-25` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **VR2.** `RevitAPI.dll` members for TransactionGroup, Document, Application, ControlledApplication, DocumentSet, event args, `UndoOperation`, `FailureProcessingResult`, `ElementId` have identical reflected signatures in 2024 (24.3.30.0) and 2025 (25.4.20.0). Remark text was read from 2025 only.
  | WHY: diff of dumps | SOURCE: `RS-05:178-183` (summary) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **VR3.** Revit 2025's UI assembly adds `EventHandler<MacroUpdatedEventArgs> MacroUpdated` (UIApplication), `EventHandler<ExternalDataManagerChangedEventArgs> ExternalDataManagerChanged` (UIApplication and UIControlledApplication) and `void RegisterContextMenu(string fullClassName, IContextMenuCreator creator)`; `IdlingEventArgs`, `DialogBoxShowingEventArgs`, `ExternalEvent` are identical.
  | WHY: reflection with MetadataLoadContext | SOURCE: `RS-05b:69,92,112,145,173` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **VR4.** 2024 is .NET Framework 4.8 and 2025+ is .NET 8: API types are unchanged but assembly loading and runtime behaviour differ. `System.Windows.Forms.TaskDialog` exists on net8.0-windows but not net48.
  | WHY: multi-version compile drift | SOURCE: `SBP\.claude\skills\revit-mep-domain.md:139`; `MEM[RevitFamily]\revit-version-development-order.md:20-24`; `GOT:85-87` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **VR5.** `ElementId.IntegerValue` is obsolete in BOTH 2024 and 2025 DLLs; `Value` is the long accessor on both. (See ID1.)
  | WHY: reflection | SOURCE: `RS-05:164-168` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **VR6.** Version drift noted in the baseline: 2022 removed `DisplayUnitType` for `ForgeTypeId`; 2023 deprecated `Definition.ParameterType` for `GetDataType()`; Nice3point packages auto-define `REVIT20xx_OR_GREATER` constants.
  | WHY: baseline | SOURCE: `GOT:83-87` | CONFIDENCE: unverified (baseline) | SCOPE: general-Revit
- **VR7.** Core load-context lifetime differs: 2024 reports 0 pinned contexts, 2025 pinned after document events (AL17); on net48 hot-loaded temp copies accumulate until Revit closes, on net8 there are no locks.
  | WHY: runtime difference | SOURCE: `RH:344-348`; `MEM[RvtDevHarness]\r25-startup-core-alc-pin.md:14-15` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **VR8.** The local reference index exists for Revit 2024 only; 2025 parity is asserted by nobody. Regenerate with `generate-api-reference.py --revit-version 20XX`.
  | WHY: provenance | SOURCE: `SKL:32-33,41-47`; `RS-05:25` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **VR9.** Build configurations differ per project: some use `Debug R24`/`Debug R25` (with `net48`/`net8.0-windows` TFM folders), others `Debug.R24` with no TFM segment in `bin\`; tokens in `hotreload.json` must match. R21 was never verified live; R22-R26 are the supported range in the Nice3point-based repos; RevitMCPGraphQL targets R21-R26.
  | WHY: config mismatch breaks the hot-reload path | SOURCE: `SRFA\docs\DEVLOOP.md` (Notes on the shape); `FD\docs\MVP.md:277` (approx); `RevitMCPGraphQL\CLAUDE.md:18-21,64` | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- Revit 2026: no live behaviour recorded; only build targets (`Debug R26`).

## 14. Testing (ricaun.RevitTest, NUnit)

- **TS1.** Expect the test assembly to reload warm but the add-in DLL not to (net48 cannot unload); add-in changes need a Revit restart cycle.
  | WHY: asymmetry shapes the loop | SOURCE: `RT:22-25` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS2.** The human owns Revit: starts it, approves the security dialog, keeps it open. A run where every test fails "RevitTest: Timeout" in milliseconds means Revit is parked on the dialog.
  | WHY: agent never starts/kills Revit | SOURCE: `RT:27-36,170` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **TS3.** The RevitTest console installs its listener as an ApplicationPlugins bundle at run start and deletes it at run end, so a human-started Revit has NO listener. Use the permanent-manifest pattern: vendored signed listener DLL (version = TestAdapter version), an ensure-script writing a permanent `.addin`, bundle cleanup while Revit is closed, self-heal pre- and post-run. Post-startup loading of the listener is impossible.
  | WHY: otherwise every run times out | SOURCE: `RT:38-64` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS4.** Wrap `dotnet test` in a runner: preflight exit 2 (no Revit) and 3 (no listener pipe) in seconds, run-start timestamp marker, skip-deploy build flag, fixed TRX path, newest-journal pointer on nonzero exit, post-run self-heal.
  | WHY: fail fast instead of a 10-minute timeout | SOURCE: `RT:66-89,164-167` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS5.** Make dev logs readable by the agent: Serilog sinks behind `#if DEBUG`, `.log` + CLEF with fixed names, `shared:true`, per-session RunId + Session (PID). Never truncate or delete them from scripts; a 0-byte directory listing is NTFS metadata lag, so read the file. Never call `Log.CloseAndFlush()` in a test.
  WHY: Revit holds the files open; CloseAndFlush kills the logger for the session. CLEF omits `@l` at Information level.
  | SOURCE: `RT:91-107,173`; `GOT:93-94` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS6.** Receive Revit context by `[OneTimeSetUp]` parameter injection (`UIApplication`, `Application`, `UIControlledApplication`, `ControlledApplication`), also from an inherited setup; select the Revit with `[assembly: AssemblyMetadata("NUnit.Version", "<year>")]` in ONE file (AllowMultiple lets a duplicate build silently).
  | WHY: adapter conventions | SOURCE: `RT:111-118`; `FD\.claude\skills\revit-test\SKILL.md:100-101` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS7.** No adapter key opens a model; use an abstract base fixture per .rvt that opens it once (background open, never activated, workshared opened detached), `Assert.Ignore` when the file is missing, reuses an already-open document without closing it, and group tests per model.
  | WHY: proven pattern | SOURCE: `RT:119-127` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS8.** Wrap mutations in a `Transaction` and roll back; never save; `Close(false)` is correct and NUnit1032 on a `Document` field needs a justified suppression.
  | WHY: leave the fixture unchanged | SOURCE: `RT:128-131`; `GOT:18` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **TS9.** Compare the TRX total with the expected test count; "N passed" with a vanished fixture is a failure. A crashed fixture skips teardown and leaks an open document, so restart Revit.
  | WHY: runner exits 0 | SOURCE: `RT:136-137,176`; `RH:361-363` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS10.** Expect add-in statics to survive across test runs in one Revit session; InvalidCast / MissingMethod / behaviour contradicting disk means restart Revit and rerun once clean before debugging.
  | WHY: net48 stale assemblies | SOURCE: `RT:138-141,169`; `GOT:91-92` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS11.** Configuration keys: `NUnit.Version` (which Revit), `NUnit.Close` (default false: stays open), `NUnit.Open` (true forces a fresh process; avoid), `NUnit.Timeout` (minutes, default 10), `NUnit.Language` (`"ENU /viewer"` auto-dismisses dialogs, last resort); env overrides `RICAUN_REVITTEST_TESTADAPTER_*` and `.runsettings` supported.
  | WHY: adapter configuration | SOURCE: `RT:143-154` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **TS12.** Resolve repo paths in in-Revit tests from `[CallerFilePath]`, not the assembly directory: the console shadow-copies the test assembly outside the repo.
  | WHY: walk-up from assembly dir fails | SOURCE: `DES:677-679`; `RH:364-366` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS13.** Link-compile engine sources into the in-Revit test project instead of a `ProjectReference` to the add-in, which would silently rebind tests to the stale session-loaded add-in DLL.
  | WHY: frozen add-in vs current source | SOURCE: `FD\.claude\skills\revit-test\SKILL.md:23-27` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS14.** The ricaun adapter does not surface `TestContext` output into the TRX; re-emit measurements to a fixed file.
  | WHY: perf output | SOURCE: `FD\docs\PERF.md:13-14` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **TS15.** Say plainly that UI-layer code (ribbon handlers, modeless dialogs, `IExternalEventHandler` plumbing) is not covered by the harness and needs manual verification; never imply coverage.
  | WHY: harness limit | SOURCE: `RT:156-160`; `FD\.claude\skills\revit-test\SKILL.md:134-135` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **TS16.** Keep a second, Revit-free unit-test project (no adapter, no Revit refs) for pure logic, and link-compile Revit-free sources into it; run it anytime.
  | WHY: seconds-fast loop | SOURCE: `RT:87-89`; `HARN\CLAUDE.md:78-82` (approx) | CONFIDENCE: verified-live | SCOPE: general-Revit
- **TS17.** A TDD loop against a live model: arrange with a gated `eval --transaction`, act, assert with read-only `query`, tear down with a second `eval` or ask the human to Undo.
  | WHY: nothing is saved | SOURCE: `RH:267-275` | CONFIDENCE: verified-live | SCOPE: harness-specific

## 15. Python in Revit (pyRevit, IronPython vs CPython, stubs)

- **PY1.** Write Python that runs on IronPython 2.7, IronPython 3.4 and CPython 3: no f-strings, `StringIO`, `unicode`, `basestring`, `iteritems`, no py2 `except X, e`; `from __future__ import print_function`; decode bytes before `json.loads`.
  WHY: CPython 3.4's `json.loads` rejects bytes (`the JSON object must be str, not ...`); CPython 3.6+ accepts bytes; 2.7 takes str or unicode.
  | SOURCE: `PYS\CLAUDE.md:22-27`; `RS-07:93-106` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY2.** `exec(code, ns)` is a statement in IronPython 2.7 (the tuple form is parsed), so `x = exec(...)` and passing `exec` as a value fail there; it is a real builtin on IronPython 3.4 and CPython.
  | WHY: parser source | SOURCE: `RS-07:34-56` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY3.** `sys._getframe` works by default on both IronPython versions (`Frames` on); `Tracing` is off by default but `sys.settrace` enables it on demand; pyRevit enables FullFrames/Tracing only on its `full_frame` path, and a cached engine keeps the flags it was created with.
  | WHY: option defaults | SOURCE: `RS-07:58-77` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY4.** .NET exceptions reach Python as `BaseException` subclasses (mapped types differ), so `except BaseException:` should match; that conclusion is inferred from the conversion code, not from matching code.
  | WHY: IronPython sources | SOURCE: `RS-07:79-91` | CONFIDENCE: unverified (inferred) | SCOPE: general-Revit
- **PY5.** Reloading modules: IronPython 2.7 has the builtin `reload` and a backport `importlib` with only `import_module`; IronPython 3.4 has no builtin `reload`, use `importlib.reload`/`invalidate_caches` (3.4 baseline not read from IronPython's own stdlib).
  | WHY: source reading | SOURCE: `RS-07:108-119` | CONFIDENCE: unverified (3.4 stdlib baseline) | SCOPE: general-Revit
- **PY6.** Pass a live `Assembly` object to `clr.AddReference` (it skips name resolution) instead of a name when the target may sit in another load context; on .NET 8 a by-name load from the Default context will not find an assembly in a different context, and pythonnet's `LoadFrom` can load a second copy.
  | WHY: resolution semantics (the .NET 8 consequence is inference) | SOURCE: `RS-07:121-140` | CONFIDENCE: unverified (partly inferred) | SCOPE: general-Revit
- **PY7.** pyRevit deletes a button script's module globals after the click returns: a delegate registered from a button must snapshot globals (default-argument `_saved=dict(globals())`) or every call fails with `name 'json' is not defined`.
  | WHY: found live | SOURCE: `AL-D:803`; `HARN\docs\h1-verification-fixtures.md:199-203`; `MEM[RvtDevHarness]\rvtharness-harness.md:91` (approx) | CONFIDENCE: verified-live (2024, 2025) | SCOPE: general-Revit
- **PY8.** pyRevit buttons need an open document (live note), and the extension path is registered with `pyrevit extensions paths add <path>` (removal verb recorded as `forget`) followed by a pyRevit Reload; a Reload re-reads search paths by code path (`ClearParserCaches`).
  | WHY: fixtures extension appeared after Reload | SOURCE: `MEM[RvtDevHarness]\rvtharness-harness.md:91` (approx); `HARN\docs\h1-verification-fixtures.md:196`; `RS-06b:83-88` | CONFIDENCE: verified-live (add); forget unverified | SCOPE: general-Revit
- **PY9.** pyRevit ships IronPython 2.7.12 (`pyRevitLoader.2712PR`) and 3.4.2 (`pyRevitLoader.342`); CPython is chosen by a `python3`/`cpython` marker on the script's first line; the startup-script engine JSON is fixed (`clean`, `full_frame`, `persistent` true) and ignores `bundle.yaml`.
  | WHY: source reading, develop branch | SOURCE: `RS-06:34-45`; `RS-06b:61-70,165-170` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY10.** `pyrevit.script.exit()` is `sys.exit()` (raises `SystemExit`); `pyrevit.forms` is a dispatcher to `forms/_ipy.py`, so a stub must replace `sys.modules["pyrevit.forms"]` and be checked on both engines; `EXEC_PARAMS` reads builtins such as `__execid__`, `__commandpath__`, `__commandname__`, `__uibutton__`. Headless execution goes through `sessionmgr.execute_command_cls(...)` with a temp `ExternalCommandData`.
  | WHY: source reading (line numbers approx) | SOURCE: `RS-06:49-61,71-88` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY11.** A pyRevit Reload leaves a stale delegate: requests fail `py-host-unavailable`; a pyRevit `forms.alert` pumps a modal and makes the ribbon inert.
  | WHY: fixture rows D12.22, D12.25 | SOURCE: `AL-D:609,612` | CONFIDENCE: unverified (expectation rows; results in `AL-D` §9.8 not re-read) | SCOPE: general-Revit
- **PY12.** pyRevit Routes' router evaluates cast segments with `eval("%s(%s)" % (cast, val))`; do not expose it as an agent path.
  | WHY: injection risk | SOURCE: `RS-06:65-66` | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY13.** Type stubs from `revit-stubgen`: `out`/`ref` parameters are appended to the return as a tuple (IronPython/pythonnet behaviour); IronPython-only conveniences (list to `IList<T>`, kwargs on .NET calls) and generic-method type arguments are not modelled; `from pyrevit import DB` is not covered, `import Autodesk.Revit.DB as DB` is; one Revit year per workspace folder (`python.analysis.stubPath` is single-valued); a .NET 8 runtime is needed for `System.*` stubs on Revit 2025+.
  | WHY: generator design | SOURCE: `STUBS\README.md:105-109,146-156`; `STUBS\docs\SETUP.md:20`; `MEM[python-Revit-stubs]\revit-stubs-extension-layout.md:23-26` (approx) | CONFIDENCE: verified-in-code | SCOPE: general-Revit
- **PY14.** Verify the IronPython 2.7 behaviour of `String.Equals` overload resolution and `str(DirectorySeparatorChar)` live before trusting a fixture.
  | WHY: not yet seen live | SOURCE: `HARN\.claude\worklog\h1.5-session.md:177` | CONFIDENCE: unverified | SCOPE: general-Revit
- Python/CPython hosting in Revit via pythonnet: not found beyond the source reading in PY6; no live run.

## 16. Performance

- **PF1.** Budget API reads, not serialization: capturing 112 parameters x 20 types took ~44 ms (plus ~6 ms serialize) warm on Revit 2024, linear in parameters x types; do one untimed warm-up then take the minimum of several timed runs, and keep a perf gate in the in-Revit suite as a regression guard.
  | WHY: measured | SOURCE: `FD\docs\PERF.md:3-26,48-57` | CONFIDENCE: verified-live (2024) | SCOPE: general-Revit
- **PF2.** Keep `Idling` handlers cheap and split long work across invocations.
  | WHY: users perceive slowdown | SOURCE: `RS-05b:264-265` | CONFIDENCE: documented-by-Autodesk | SCOPE: general-Revit
- **PF3.** Cap geometry capture with per-element triangle, total triangle and element-count budgets, falling back to bounding boxes then skipping the overlay.
  | WHY: design budgets, not measured | SOURCE: `CP:130-146` | CONFIDENCE: unverified | SCOPE: harness-specific
- **PF4.** See FC1-FC4 for collector cost; no measured collector timings were found.
  | WHY: pointer | SOURCE: `GOT:52-61` | CONFIDENCE: unverified | SCOPE: general-Revit
- **PF5.** The first harness `query` pays a NuGet restore for the scratch project (once per Revit version); later runs are incremental builds.
  | WHY: first-run delay | SOURCE: `RH:129-132,485` | CONFIDENCE: verified-live | SCOPE: harness-specific

## 17. Debugging a live Revit

- **DB1.** Never attach a dump, profiler or debugger tool to a live Revit (including `dotnet-dump collect`). On 2026-11-11 it suspended Revit 2025, failed with `Access is denied (0x80070005)`, and Windows closed Revit as hung; the partial dump was unusable. If a dump is ever the only way, say it can take Revit down and require a session with nothing unsaved.
  WHY: the user had approved the dump; the outcome was a killed session.
  | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:14-18`; `HARN\CLAUDE.md:150-157`; `PYS\CLAUDE.md:91` | CONFIDENCE: verified-live (2025) | SCOPE: general-Revit
- **DB2.** To find what pins a load context without a dump, change one condition between `reload-core` swaps and grep the `LoaderAlc` "is still alive" lines; a single human action (Ctrl+N) settled a hypothesis.
  | WHY: diagnostic technique | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:45-48` | CONFIDENCE: verified-live (2025) | SCOPE: harness-specific
- **DB3.** Read the newest Revit journal (`%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <version>\Journals\`) after a crash or silent add-in failure; look for `' API_SUCCESS` / `' API_ERROR`, `Jrn.Directive "LoadAddin"`, exception stacks and event timing. After a crash the journal flushed when Serilog did not. `API_ERROR: Assembly version conflict` and `RevitAPI ... conflicts with ... preloaded` are the two usual startup killers.
  | WHY: ribbon buttons that "do nothing" with no log lines are startup crashes | SOURCE: `SBP\.claude\skills\build-deploy-debug.md:60-71`; `RT:82-84,171`; `RH:488-489`; `DES:623-634` | CONFIDENCE: verified-live | SCOPE: general-Revit
- **DB4.** Run a read-only query DURING planning when a design hinges on one fact about the live model: it runs in a sandbox transaction that is always rolled back. One query showed a planned cycle-basis algorithm would misclassify real primary pumps and changed the design before any code was written.
  | WHY: avoid designing from stale recon | SOURCE: `MEM[SystemBrowserPlus]\feedback_live_query_during_planning.md:11-25`; `RH:164-175` | CONFIDENCE: verified-live (2025) | SCOPE: harness-specific
- **DB5.** On exit 5 / timeout do not spin-retry or assume a dialog; see EV4 for the two causes and the `EnumWindows` check.
  | WHY: avoid wasted retries | SOURCE: `MEM[sRfa]\rvtharness-exit-5-without-a-dialog.md:11-35` (approx) | CONFIDENCE: verified-live | SCOPE: general-Revit
- **DB6.** Trust a canary, not behaviour: a build-stamp read from the loaded assembly's metadata proves a run executed the fresh build; exit 6 means the result is void. Without the canary targets file `reload-run` exits 6 even when nothing is broken.
  | WHY: stale-code detection | SOURCE: `RH:22,287`; `MEM[RevitFamily]\revit-hot-reload-loop.md:35-36` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **DB7.** A pending preview goes stale on any outside model change, including Revit creating the default 3D view; do not switch views before Accept/Reject, and never clear or re-preview during a live human check. A throwaway model needs at least one wall before a preview row.
  | WHY: observed | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:23-24,36-37`; `RH:493` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **DB8.** The ribbon "Re-run last" goes through the gate: with the gate closed it is refused and Revit shows its own "command failed" dialog.
  | WHY: observed | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:21-22` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **DB9.** CLI commands that find `hotreload.json` by walking up from the current directory must run from the fixture folder; `rvtharness run` from the repo root on Revit 2025 loaded the `Debug R24` build because the config named that configuration.
  | WHY: configuration selection | SOURCE: `MEM[RvtDevHarness]\revit-live-session-gotchas.md:27-28,40-42` | CONFIDENCE: verified-live | SCOPE: harness-specific
- **DB10.** Read logs filtered from the run's start timestamp; old entries are the classic false lead. Do not trust a 0-byte listing.
  | WHY: generic playbook plus NTFS lag | SOURCE: `DBG:27-28,58-60`; `RT:100-104` | CONFIDENCE: verified-live | SCOPE: general-Revit

## 18. Windows / .NET general traps (NON-REVIT; kept separate)

- **WN1.** Anchor .NET regex validators with `\z`, not `$`; `$` matches before a trailing `\n` (`^[...]{1,200}$` accepts `"Foo\n"`).
  | WHY: verified | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:14` | CONFIDENCE: verified-in-code | SCOPE: general-Revit (non-Revit .NET)
- **WN2.** `Process.Start` on a `.cmd`/`.bat` hands the whole line to cmd.exe: quote EVERY argument and refuse `"`, `%`, `^`, CR, LF outright (BatBadBut, CVE-2024-24576 family); `x&whoami` unquoted executes `whoami`.
  | WHY: verified round-trip | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:15-19` | CONFIDENCE: verified-in-code | SCOPE: non-Revit
- **WN3.** CommandLineToArgvW quoting: wrap in `"`; N backslashes before the closing quote become 2N, N before an embedded quote become 2N+1 then `\"`; test by P/Invoking `shell32!CommandLineToArgvW`.
  | WHY: child parsing rules | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:20-22` | CONFIDENCE: verified-in-code | SCOPE: non-Revit
- **WN4.** PowerShell `-File`: a value starting with `-` is taken as the next parameter name; reject leading `-` in values. Variable names are case-insensitive (`$RevitPid` vs `$revitPid`; a `[switch]$Clef` shadowed a `$clef` path). StrictMode throws on reading a missing PSCustomObject property: use `$o.PSObject.Properties['name']`.
  | WHY: found in scripts | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:23-24,34-39` | CONFIDENCE: verified-live | SCOPE: non-Revit
- **WN5.** NUnit `[Timeout(ms)]` throws on net8 (`TargetFramework doesn't support timeout on tests`); wrap a possibly-hanging call in `Task.Run(...).Wait(TimeSpan)` and assert the result.
  | WHY: NUnit 4 dropped Thread.Abort | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:27-29` | CONFIDENCE: verified-live | SCOPE: non-Revit
- **WN6.** `System.Text.Json`'s default encoder writes `<`, `>`, `&`, `+`, `'` and non-ASCII as `\uXXXX`; use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` for log/NDJSON files.
  | WHY: greps missed text | SOURCE: `MEM[RvtDevHarness]\windows-dotnet-arg-gotchas.md:30-33` | CONFIDENCE: verified-in-code | SCOPE: non-Revit
- **WN7.** Check for stale build artifacts first (impossible casts, missing methods), pass `CultureInfo.InvariantCulture` to `Parse`/`ToString`, expect CRLF and case-insensitive-filesystem surprises, file locks and NTFS size lag, and timing bugs behind "works in debugger".
  | WHY: Windows trap classes | SOURCE: `DBG:49-62` | CONFIDENCE: unverified (checklist) | SCOPE: non-Revit
- **WN8.** A SQLite database in WAL mode cannot be copied as the `.db` alone (copy `.db`, `-wal`, `-shm`, then `VACUUM INTO`); EF stores `Guid` as UPPERCASE text and SQLite compares text case-sensitively, so hand-written lookups must `upper()` both sides.
  | WHY: found in RfaTest | SOURCE: `MEM[RfaTest]\rfatest-project-state.md:29` | CONFIDENCE: verified-live | SCOPE: non-Revit
- **WN9.** A second same-user process cannot hijack an `HttpListener` loopback prefix already registered (ErrorCode 5 or 183 on every candidate), but a MORE SPECIFIC prefix registered first by that user wins over a later broader one.
  | WHY: probe S10 | SOURCE: `HARN-PY\.claude\worklog\research\S10-prefix-interception-result.md:50-73` | CONFIDENCE: verified-live | SCOPE: non-Revit
- **WN10.** `AssemblyName.GetAssemblyName(string)` opens and closes the file on net48; on net8 it goes through MetadataReader; use it to read a simple name without loading.
  | WHY: lock behaviour | SOURCE: `RS-10:24-31` | CONFIDENCE: verified-in-code (dotnet/runtime source as quoted in RS-10) | SCOPE: non-Revit
- **WN11.** `GetLastInputInfo(ref LASTINPUTINFO)` needs `cbSize` set to `sizeof(LASTINPUTINFO)`; it returns nonzero on success; `GetLastError` after failure is undocumented.
  | WHY: P/Invoke detail | SOURCE: `RS-15:5-12` | CONFIDENCE: unverified (docs, not run) | SCOPE: non-Revit

---

## Contradictions and supersessions (never resolved silently)

- **C1.** The local skill index lists `ControlledApplication.OpenDocumentFile` (`Autodesk.Revit.ApplicationServices.md:284-286`), but reflection of the 2024 and 2025 `RevitAPI.dll` shows no such member (`RS-05b:11-13`, `RS-05:79`). Reflection wins for now; the index entry looks wrong. Not yet corrected in the skill.
- **C2.** `DES:631-634` and `RH:489` say pin Nice3point packages to the LOWEST point release (`20XX.0.*`); `SBP\.claude\skills\build-deploy-debug.md:75-84` shows `Version="$(RevitVersion).*"` (floating to the newest). The live journal conflict supports the pin.
- **C3.** `RH:346-348` says `alcLeaks` steady 1 is healthy on net8; `MEM[RvtDevHarness]\r25-startup-core-alc-pin.md:11-21` says that 2026-11-11 reading is superseded (the count climbs after document events and includes delayed-collection contexts); `SBP\docs\PROJECT-STATUS.md:122-125` measured 2, 3, 3 with the pane open. The skill text has not been updated.
- **C4.** DirectContext3D in plan views: `GOT:141-143` says gating by `view is View3D` still drawing in plan views was NOT observed and needs re-verification; `CP:599` records the plan view as PASS ("reported good", no detail). Treat as unsettled.
- **C5.** `DES:282-286` says raising the `ExternalEvent` from a background thread is "unverified in this codebase"; the same document's register (`DES:695`) records it VERIFIED live on 2024. The later entry is current; the early text is stale.
- **C6.** `CP:602-604` live rows are labelled "2024/2025" for options-bar behaviour, while the project memory index says the change-preview feature is live-verified on Revit 2024 with Revit 2025 pending. Which Revit actually ran those rows is unclear.
- **C7.** `RH:286` and `DES:276-279` attribute exit 5 / timeouts to a modal dialog; `MEM[sRfa]\rvtharness-exit-5-without-a-dialog.md:11-30` shows an active command awaiting input is a second cause with no dialog. Complementary, not exclusive; the skill is incomplete.
- **C8.** `GOT:26-27` says `Idling` fires only "while Revit is idle and the UI has focus"; the Autodesk remark (`RS-05b:259-262`) says it fires when the UI is in a state where the user could click an API command button. "UI has focus" is not in the remark.
- **C9.** A repo comment says `ElementId.IntegerValue` is obsolete "on 2025"; reflection shows the attribute on the 2024 DLL too (`RS-05:168`). The skill (`GOT:74-75`) already says 2024.
- **C10.** `GOT:100-101` etc. were measured on Revit 2025 (14 systems); the skill heading says "Revit 2025" but the index is 2024-only (`SKL:32-33`); behaviour on 2024/2026 is not recorded.
- **C11.** Two copies of the skill exist: `~\source\repos\revit-dev-toolkit\skills\revit-api\gotchas.md` (77 lines) is older than `GOT` (146 lines): it lacks the ribbon/options-bar, MEP and DirectContext3D sections. `GOT` is the one used.

## Repos and locations actually scanned

Scanned for CLAUDE.md / AGENTS.md / skills / worklog / docs / memory / lessons-style files and read where relevant:
`.claude\skills` (revit-api, revit-test, rvtharness), `.claude\docs` (3 files), `.claude\CLAUDE.md`, all 11 memory folders under `.claude\projects`
(DarkWorld-py, FamilyDiff, RevitFamily, RevitForge, RfaTest, RvtDevHarness, SystemBrowserPlus, python-Revit-stubs, sRfa, repos root, user root);
repos: RvtDevHarness (CLAUDE.md, docs\, .claude\worklog incl. research RS-05/05b/06/06b/07/10/14/15, audits skimmed by name only),
RvtDevHarness-pyrevit (CLAUDE.md, research S10/RS-10/RS-13; otherwise a branch copy of RvtDevHarness), RvtHarnessPySample (CLAUDE.md, pysample-bug-key seen via HARN),
SystemBrowserPlus (CLAUDE.md, 6 skills, PROJECT-STATUS, recon docs), FamilyDiff (docs MVP/PERF/TODO, revit-test skill), sRfa (DEVLOOP, PARITY, CAPTURE-PLAN, PHASE-4-GEOMETRY),
RfaTest (STATUS, memory), python-Revit-stubs (README, docs\SETUP.md), RevitMCPGraphQL (CLAUDE.md), revit-claude / DarkWorld / DarkWorld-py (CLAUDE.md: no Revit gotchas),
revit-dev-toolkit (gotchas.md diff, skills, templates listed).
Looked at but nothing gotcha-like found / third-party clones with no project notes: revit-mcp, revit-mcp-plugin (empty dir), test-revit-agent, ricaun.RevitTest, RevitAddInManager, RevitForge, RfaTest-phase10 (duplicate of RfaTest docs, skipped).
Not read in full: HARN `.claude\worklog\audits\*` (49 audit files), `docs\h1-verification-guide.md` and `h1-verification-fixtures.md` (grepped only), `execution-strategy.md`, `we-need-to-harden-adaptive-mist.md`, RS-01..04, RS-11, RS-12; no graphify queries were run.

## Not in the current revit-api gotchas.md

Items below have no counterpart in `GOT` (baseline = `~\.claude\skills\revit-api\gotchas.md`, 146 lines).

- Transactions: TX3 (explicit group end), TX4 (Assimilate), TX5 (no group-level failure options), TX6 (failure preprocessor dry run), TX7 (group-rollback DocumentChanged double report), TX8 (`return` in wrapper), TX9 (Regenerate needs txn), TX10 (LoadFamily no txn), TX11 (save refused in API txn), TX12 (IsModifiable).
- Collectors: FC5 (system enumeration recipe).
- Parameters: PR3 (ForgeTypeId suffix drift), PR4 (ElementId params across docs), PR5 (pseudo-value collisions), PR6-PR10 (family Set/AddParameter/formula/shared-parameter/order rules), PR11 (Obsolete 2022/2023).
- ElementId: ID1 detail (ObsoleteAttribute on both DLLs, ctors), ID2, ID5, ID6 (IronPython long).
- Geometry: GE2 (Plane basis), GE3 (unbound curves), GE4 (<Sketch> curves), GE5 (capture recipe), GE6 (open probes).
- Families: FA1-FA10 (all).
- Events/threading: EV2 (exact ExternalEvent shapes), EV4 (second cause of blocked event), EV5, EV6 detail, EV7-EV13 (event semantics and signatures), EV10, EV11 (`ControlledApplication.OpenDocumentFile` absent), EV14 (PostCommand), EV15-EV18, EV19, EV20.
- UI: UI3 retries is in GOT; new = UI4 (dockable pane in OnStartup), UI5 (Dispatcher.CheckAccess), UI6 (AvailabilityClassName), UI7 (empty message on Cancelled/Failed), UI8, UI9.
- Add-in loading: AL1-AL28 except the pieces GOT covers (GOT:91-96 on statics, logger, skip-deploy): new = AL1-AL12, AL14-AL28 (AL13 overlaps GOT:95-96).
- Worksharing: WS1-WS6 (GOT has none).
- DirectContext3D: DC6 (UsesHandles, buffers in RenderScene, unverified A5/A17), DC9 (kernel-owned); DC1-DC5, DC7-DC8 are in GOT already.
- MEP: MP7 (connector walk recipe), MP8 (insulation, orphaned, fittings), MP9, MP10 (open probes); MP1-MP6, MP11 are in GOT.
- Versions: VR1-VR9 except VR6 (baseline).
- Testing: TS1-TS17 (GOT has only the three lines at 91-96 and the transaction rollback line).
- Python: PY1-PY14 (GOT has no Python section).
- Performance: PF1, PF2, PF3, PF5.
- Debugging: DB1-DB10 (GOT has none).
- Windows/.NET: WN1-WN11.
- Contradictions to fix in the skill: C1 (OpenDocumentFile index entry), C2 (point-release pin), C3 (alcLeaks), C4 (plan views), C8 (Idling focus).

## Corrections (2026-11-17)

Appended after the agent-pack fact-check; the items above are left as written. The pack's `revit-api` skill carries the corrected statements.

- **FA1 (corrected): the four array types have public constructors.** `CurveArray`, `CurveArrArray`, `ReferenceArray` and `ReferenceArrayArray` each have a PUBLIC parameterless constructor; only `CurveLoopsProfile` has internal constructors only (`CurveLoopsProfile(Object)`, `CurveLoopsProfile(CurveArrArray)`), so it still comes from `Creation.Application.NewCurveLoopsProfile(CurveArrArray)`. The claim that `ReferenceArrayArray` "genuinely has no construction path, so massing forms stay capture-only" is withdrawn; whether massing forms can be rebuilt is UNVERIFIED and no longer rests on a constructor argument. Why FA1 went wrong: the 2024 `RevitAPI.xml` has no `#ctor` entry for any of these types (it has 907 constructor (`M:...#ctor`) entries overall), so a grep of the generated index cannot prove a constructor absent.
  | EVIDENCE: reflection, 2026-11-17, `GetConstructors(Public|NonPublic|Instance)` on `Autodesk.Revit.DB.<type>`: Revit 2024 `RevitAPI.dll` 24.3.30.0 (Windows PowerShell 5.1, `ReflectionOnlyLoadFrom`) and Revit 2025 `RevitAPI.dll` 25.4.20.0 (PowerShell 7, `LoadFrom`), identical results: `CurveArray: internal CurveArray(Object); public CurveArray()`; `CurveArrArray: internal CurveArrArray(Object); public CurveArrArray()`; `ReferenceArray: public ReferenceArray(); internal ReferenceArray(Arr<...>*,Boolean,Boolean)`; `ReferenceArrayArray: public ReferenceArrayArray(); internal ReferenceArrayArray(Arr<...>*,Boolean,Boolean)`; `CurveLoopsProfile: internal CurveLoopsProfile(Object); internal CurveLoopsProfile(CurveArrArray)`. | CONFIDENCE: verified-in-code
- **PR11 / VR6 (corrected): removed, not obsolete.** `Definition.GetSpecTypeId()` and `Definition.ParameterType` are REMOVED by Revit 2024, not merely `[Obsolete]`/deprecated. Use `Definition.GetDataType()`.
  | EVIDENCE: 2024 `RevitAPI.xml` has 0 matches for `Definition.GetSpecTypeId` and `Definition.ParameterType` and 3 for `Definition.GetDataType`; reflection of `Autodesk.Revit.DB.Definition` members matching `SpecTypeId|ParameterType|DataType` returns only `GetDataType` on both the 2024 (24.3.30.0) and 2025 (25.4.20.0) `RevitAPI.dll`, 2026-11-17. | CONFIDENCE: verified-in-code
