# HV session: Revit 2023 / 2026 / 2027 live verification

Status: PENDING - human-run. No agent runs these rows: the agent never launches Revit, never opens the gate
(only the human clicks the gate toggle), and never runs `install-shim` while any Revit is open.

## Before you start

- Close Revit before every `install-shim`. Use a disposable model you never save, with at least one
  Level and a 3D view active for the preview rows.
- Add-in manifest stash first (skill `rvtharness`, section "Add-in manifest stash"): move other add-ins'
  `.addin` FILES (not a bare `*.addin` glob over other folders) into `$env:APPDATA\Autodesk\Revit\Addins\<V>\_inactive\`,
  keep `RvtDevHarness.Shim.addin`, and restore them at the end.
- Build: `pwsh -File scripts\build-matrix.ps1`, then `rvtharness install-shim --revit-version <V>`
  (the plain `Debug` shim is Revit 2024 only; other years install from `Debug R<nn>`).
- Run commands from the harness repo root in pwsh. If `rvtharness` is not on PATH, use
  `dotnet run --project src\RvtDevHarness.Cli --` in its place. Add `--revit-version <V>` when two Revits are open.
  Paste once per window (the wall snippets come from `docs\h1-verification-guide.md`):

```powershell
$lvl  = 'var lvl = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().First();'
$w1   = 'Wall.Create(doc, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(20, 0, 0)), lvl.Id, false);'
$w2   = 'Wall.Create(doc, Line.CreateBound(new XYZ(5, 0, 0), new XYZ(15, 0, 0)), lvl.Id, false);'
@('#if R23', 'result = "r23";', '#else', 'result = "other";', '#endif') | Set-Content "$env:TEMP\hv-r23.cs"
```

## Table A: Revit 2023 and 2026 (record PASS / FAIL / n.a. plus notes)

| # | Check | Expected | R2023 | R2026 |
|---|---|---|---|---|
| 1 | `install-shim --revit-version <V>` (Revit closed), start Revit, approve the security dialog | RvtDevHarness ribbon appears | PENDING | PENDING |
| 2 | `rvtharness status` | Revit `<V>`, shim version, core line | PENDING | PENDING |
| 3 | `rvtharness query "doc.Title"` with the gate closed | exit 0 | PENDING | PENDING |
| 4 | `rvtharness eval "result = doc.Title;" --transaction "hv gate"` with the gate closed, then again after the human opens the gate | exit 8 with no code run, then exit 0 and the title | PENDING | PENDING |
| 5 | `rvtharness reload-core` | exit 0; record `alcLeaks` (2026 net8: record value; 2023: 0) | PENDING | PENDING |
| 6 | `rvtharness preview "$lvl $w1" --transaction "hv wall" --label "hv wall"`; the human clicks Reject; then `rvtharness preview --clear`, preview again and the human clicks Accept | exit 0, `state` `awaiting-human`, Added 1, DC3D overlay, options bar attaches; Reject leaves 0 new walls, Accept leaves 1 | PENDING | PENDING |
| 7 | Ctrl+S | "file not saved" until the human uses the Save/Sync toggle | PENDING | PENDING |
| 8 | R23 only: the row 6 preview with `--json` (capture reads each changed id through the `#if R23` `int` ctor and `IntegerValue` branches) | element ids are numeric; no "GetElement failed" or "outside the 32-bit range" in the result or `shim.log` | PENDING | n.a. |
| 8a | R23 only: `rvtharness preview "$lvl $w1 $w2" --transaction "hv overlap" --json` (two overlapping walls; the SnippetWrapper R23 branch runs only when the commit posts a warning or error) | exit 0, `message` reads `ok (warnings: Warning: ... overlap ... [<id>,<id>])` with decimal ids; a plain `ok` means the branch did not run, so record NOT EXERCISED, not PASS | PENDING | n.a. |
| 9 | R23 only: `rvtharness query --file $env:TEMP\hv-r23.cs --revit-version 2023` | prints "r23" | PENDING | n.a. |
| 10 | 2023: options bar attach (AdWindows 2023) | shim log line "Preview options bar attached", else note the ribbon fallback | PENDING | n.a. |
| 11 | 2026 only (also run it on 2025): `rvtharness query "System.Environment.Version.ToString()"`, and note the Revit update from Help > About | `8.x` before 2026.5 / 2025.5, `10.x` from those updates on. If it reads `10.x`, B6 applies to this session too | n.a. | PENDING |

## Table B: Revit 2027 (deferred until Revit 2027 is installed)

Run rows 1-7 of Table A for 2027 (record in the results table as `2027 / A1`..`A7`), plus these six
items (from WP-MV.4 "Deferred to live 2027"; RS-17 = `.claude\worklog\research\RS-17-install-manifest-23-26-27.md`):

| # | Check | Expected | R2027 |
|---|---|---|---|
| B1 | Per-user path `%APPDATA%\Autodesk\Revit\Addins\2027\` actually loads the manifest (RS-17 Q1, unverified string) | manifest loads | PENDING |
| B2 | Revit 2027 accepts `<AddInId>` (the 2027 blog sample uses `ClientId`) | accepted | PENDING |
| B3 | Revit 2027 accepts the manifest without `<VendorId>` / with it (blog sample omits it; 2023/2026 warn when missing) | accepted either way | PENDING |
| B4 | Default load context when `userevitcontext` is absent in 2027; `IHarnessCore` still unifies and `RevitAPI` resolves from the default context (ImplAlc) | core loads, types unify | PENDING |
| B5 | A real `Debug R23` shim loading in Revit 2023 (install now refuses the 2024-built shim; RS-17 Q4) | loads | PENDING |
| B6 | `WindowsIdentity` (PipeServer.cs L95, SessionSecret.cs L151) and `WebRequest` (obsolete warning, McpServerLauncher.cs L755) behaviour on net10 inside Revit 2027 | no exception, pipe + token work | PENDING |

(B5 is a Revit 2023 check; run it with Table A.)

## Results

| Date | Revit | Row | Result | Notes (pid, log excerpt) |
|---|---|---|---|---|
