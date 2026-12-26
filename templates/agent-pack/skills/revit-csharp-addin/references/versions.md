# Revit version differences (2023-2027: net48 on 2023/2024, net8 on 2025/2026, net10 on 2027)

Evidence tags: see the `revit-api` skill, SKILL.md §4. Live behaviour was recorded on 2024 and 2025
only; 2023, 2026 and 2027 have been build targets, never a live run.

- Build and verify on one Revit year first (2024 is where most behaviour was measured), then widen.
  A clean compile for R23-R27 is not evidence that it works there; never report it as such.
- Runtime: 2023 and 2024 are .NET Framework 4.8; 2025 and 2026 are .NET 8; 2027 is .NET 10 (the
  Nice3point package targets `net10.0-windows7.0`; Autodesk's own TFM statement for 2027 was not
  found). Updates 2025.5 and 2026.5 move those two years to the .NET 10 runtime with no API changes.
  Autodesk says existing add-ins should keep working unless a .NET 10 breaking change affects them,
  so keep building net8 for both years: a net10 build cannot load on an older 2025 or 2026 update.
  (https://blog.autodesk.io/autodesk-desktop-products-2025-2026-net-10-updates/) API types are largely unchanged, but assembly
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

## Revit 2023 (net48)

- `ElementId` is 32-bit only: the 2023 API has `IntegerValue` and `ctor(int)`, and has no `Value`
  and no `ctor(long)`. Guard each use with `#if R23` (`IntegerValue` / `int` ctor) and leave the
  other years' lines unchanged. For contrast, the 2026 API has `Value` and `ctor(long)` and no
  `IntegerValue`. `[code]` (member names grepped from the installed `RevitAPI.xml` doc files, RS-16 Q3)
- `Nice3point.Revit.Api.*` `2023.0.*` resolves to `2023.0.1` (net48). The 2023 install has no
  manifest-settings type (no `ManifestSettings` in its `RevitAddInUtility.xml`).
- DirectContext3D, `ForgeTypeId`, `Definition.GetDataType`, the `Application` document events and
  `UIApplication.Idling` all exist in the 2023 API. `[code]`

## Revit 2027 (net10.0-windows)

- Target `net10.0-windows`; `Nice3point.Revit.Api.*` `2027.0.*` currently resolves to `2027.0.20`
  (target group `net10.0-windows7.0`).
- On .NET 9 and later `BinaryFormatter` always throws. Revit 2026's (.NET 8) runtimeconfig sets
  `EnableUnsafeBinaryFormatterSerialization`; whether Revit 2027's runtime keeps any such switch is
  UNVERIFIED (no 2027 install was available), as is any other .NET 10 behaviour inside Revit 2027.
- Add-in folders: the all-users location moved from `ProgramData` to
  `C:\Program Files\Autodesk\Revit\Addins\2027`. Autodesk says per-user locations still work, and
  the harness uses the per-user `%APPDATA%\Autodesk\Revit\Addins\2027\` folder; that exact path
  string is live-unverified on 2027.
- The 2027 manifest sample uses `ClientId` and omits `VendorId`; whether `AddInId` is still accepted
  is UNVERIFIED.

## Per-version reference

The `revit-api` skill's generated reference is per year. Generate one for every year you build for
and grep both before using a member in shared code.

## Load-context lifetime differs

- net48: hot-loaded temp copies stay locked until Revit closes; 0 pinned contexts reported.
- net8: no file locks; contexts can stay pinned after document events on 2025 (see
  [loading-and-dependencies.md](loading-and-dependencies.md) and the `rvtharness` skill).
