# Revit version differences (2024 net48 versus 2025+ net8)

Evidence tags: see the `revit-api` skill, SKILL.md §4. Live behaviour was recorded on 2024 and 2025
only; 2026 has been a build target, never a live run.

- Build and verify on one Revit year first (2024 is where most behaviour was measured), then widen.
  A clean compile for R22-R26 is not evidence that it works there; never report it as such.
- Runtime: 2024 is .NET Framework 4.8; 2025+ is .NET 8. API types are largely unchanged, but assembly
  loading and runtime behaviour differ ([loading-and-dependencies.md](loading-and-dependencies.md)).
  `System.Windows.Forms.TaskDialog` exists on net8.0-windows but not net48 (and dialogs are banned
  on agent-run paths anyway).
- Reflected signatures of `TransactionGroup`, `Document`, `Application`, `ControlledApplication`,
  `DocumentSet`, the document event args, `UndoOperation`, `FailureProcessingResult` and `ElementId`
  are identical in 2024 (24.3.30.0) and 2025 (25.4.20.0). `[code]` Remark text was read from 2025 only.
- Revit 2025's `RevitAPIUI` adds `EventHandler<MacroUpdatedEventArgs> MacroUpdated` (UIApplication),
  `EventHandler<ExternalDataManagerChangedEventArgs> ExternalDataManagerChanged` (UIApplication and
  UIControlledApplication) and `void RegisterContextMenu(string fullClassName, IContextMenuCreator creator)`.
  `IdlingEventArgs`, `DialogBoxShowingEventArgs` and `ExternalEvent` are identical. `[code]`
- Older drift: 2022 removed `DisplayUnitType` for `ForgeTypeId` (UNVERIFIED, common guidance).
  `Definition.GetSpecTypeId()` and `Definition.ParameterType` are removed by 2024; use
  `GetDataType()`. `[code]` Details: `revit-api` `gotchas\parameters-units.md`.
- `ForgeTypeId.TypeId` strings carry a version suffix that differs by year (`length-2.0.0` on 2024,
  `length-2.0.1` on 2025); see `revit-api` `gotchas\parameters-units.md`.

## ElementId: 64-bit since 2024

The facts (`Value` versus `IntegerValue`, which DLLs mark it obsolete, when it throws) live in the
`revit-api` skill, `gotchas\elementid.md`. The build-side rule:

- If the repo still targets years before 2024, guard the accessor with a conditional constant (the
  project's own `R24`-style constant or a Nice3point `REVIT2024_OR_GREATER`, whichever the csproj
  actually defines; check it before writing the `#if`).
- CS0618 warnings for `IntegerValue` in old code are a migration to-do, not noise.

## Per-version reference

The `revit-api` skill's generated reference is per year. Generate one for every year you build for
and grep both before using a member in shared code.

## Load-context lifetime differs

- net48: hot-loaded temp copies stay locked until Revit closes; 0 pinned contexts reported.
- net8: no file locks; contexts can stay pinned after document events on 2025 (see
  [loading-and-dependencies.md](loading-and-dependencies.md) and the `rvtharness` skill).
