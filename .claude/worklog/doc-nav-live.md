# Document navigation: live Revit verification

Status: PARTLY VERIFIED. On 2026-12-24 the user narrowed the live testing to one question: are the file operations
usable as MCP tools? That check passed on Revit 2024 (next section). No row of the table below was run as written, so
all 14 stay PENDING, which here means NOT RUN. No agent launches Revit or opens the gate.

## MCP tool check, Revit 2024, 2026-12-24: PASS

Build 6d3ff92, through the installed `RvtDevHarness.Mcp.exe stdio`, using only the `revit_doc_*` tools. The human had
turned MCP Server on and opened the gate. Models: two non-workshared copies in a temp folder.

| # | Call | Result |
|---|---|---|
| 1 | `revit_doc_list` | exit 0, no documents open |
| 2 | `revit_doc_recent` | exit 0, recent files returned |
| 3 | `revit_doc_open`, path of model 1 | exit 0, opened and active (15 s) |
| 4 | `revit_doc_open`, path of model 2 | exit 0, opened and active (5.5 s) |
| 5 | `revit_doc_list` | exit 0, both listed, model 2 active |
| 6 | `revit_doc_switch`, title of model 1 | exit 0, model 1 active |
| 7 | `revit_doc_close`, path of model 1 (active) | exit 1, refused because it is the active document |
| 8 | `revit_doc_close`, path of model 2 | exit 0, closed |
| 9 | `revit_doc_list` | exit 0, only model 1 left |

No ERROR or SECURITY lines in the log for this period.

Not seen live: refusal with the gate closed, refusal to close a modified document, opening by recent index, a
workshared local copy or central (the check added in 28a05c2 has unit tests only), and open, switch or close on
Revit 2025 (there only the core load and the CLI `doc list` were checked).

## Before you start

- Run from the root of the `feat/doc-navigation` checkout, so the CLI and the core both come from this branch.
- Load the core: `rvtharness reload-core --revit-version <V>`. No shim reinstall is needed (`ContractVersion` is unchanged).
- If `rvtharness` is not on PATH (or is an older build), use `dotnet run --project src\RvtDevHarness.Cli --` in its place, for example `dotnet run --project src\RvtDevHarness.Cli -- doc list`.
- Add `--revit-version <V>` when two Revit sessions are open.
- Leave the gate closed for rows 1-3. The human opens it for rows 4-9 (also needed for row 11).
- Run with nothing unsaved that matters. Use disposable models and never save them over real work.
- Fixtures: a host model with one linked RVT, a second RVT, a workshared central and an unmodified local copy of it. Set the values once per window:

```powershell
$second     = 'C:\path\to\second.rvt'
$central    = 'C:\path\to\central.rvt'
$local      = 'C:\path\to\local.rvt'
$firstTitle = 'title of the host model, as doc list prints it'
$otherTitle = 'title of another open model'
$cleanTitle = 'title of an open, unmodified, non-active model'
```

## Checks (record PASS / FAIL / n.a. plus notes)

| # | Check | Commands | Expected | R2024 | R2025 |
|---|---|---|---|---|---|
| 1 | `doc list` with a host model that has one linked RVT | `rvtharness doc list`<br>`rvtharness doc list --json` | exit 0; host marked `*` (`"active":true`); the link shows `[linked]` (`"linked":true`) | PENDING | PENDING |
| 2 | `doc recent` order, timestamp and refresh | `rvtharness doc recent`; the human opens another model by hand; `rvtharness doc recent` again | exit 0; numbered paths in the order of Revit's Recent Files page; last line `Recent list (Revit <year>): <ini path>  last written <UTC>`. Record whether the list and timestamp change before Revit exits, and whether entry 1 is the most recent | PENDING | PENDING |
| 3 | Gate closed refuses open, switch, close | `rvtharness doc open --path $second`; `rvtharness doc switch --title $firstTitle`; `rvtharness doc close --title $otherTitle`; after each, `$LASTEXITCODE`; then `rvtharness doc list` | each exits 8 with `Error [gate-closed]`; the document list and active document are unchanged | PENDING | PENDING |
| 4 | Open by path (gate open) | `rvtharness doc open --path $second`; `rvtharness doc list` | exit 0, `Opened '<title>' (<path>).`; it is now marked `*`; no open-mismatch refusal | PENDING | PENDING |
| 5 | Open by recent index (gate open) | `rvtharness doc recent`; `rvtharness doc open --index 2` | exit 0, the path is entry 2 of the list; message ends `from recent file 2.` (starts `Already open:` if it was open) | PENDING | PENDING |
| 6 | Switch back without reload | `rvtharness doc list`; `rvtharness doc switch --title $firstTitle`; `rvtharness doc list` | exit 0, `Switched to '<title>' (<path>).`; document count unchanged; no reload progress bar | PENDING | PENDING |
| 7 | Close refused: active, then modified | `rvtharness doc close --title $firstTitle` (it is active). The human switches to `$otherTitle`, makes an edit without saving, switches back; `rvtharness doc close --title $otherTitle`; `rvtharness doc list` | exit 1 `Refused (active-document): ...`, then exit 1 `Refused (modified): ...`; both stay open and the edit is intact | PENDING | PENDING |
| 8 | Close unmodified, then unmodified workshared local | `rvtharness doc close --title $cleanTitle`; `rvtharness doc open --path $local`; `rvtharness doc switch --title $firstTitle`; `rvtharness doc close --path $local` | exit 0, `Closed '<title>' (<path>); N document(s) remain(s) open.`; no dialog. Record any relinquish prompt | PENDING | PENDING |
| 9 | Central file refused (the central must not already be open) | `rvtharness doc open --path $central` | exit 1 `Refused (central-model): ...`; nothing opens | PENDING | PENDING |
| 10 | Rails intact after rows 3-9 | `rvtharness logs --errors` (MCP: `harness_logs` with errors only); the human presses Ctrl+S | no SECURITY lines; Ctrl+S is still blocked by the save guard | PENDING | PENDING |
| 11 | R25 only: core unload after open and close | `rvtharness doc open --path $second`; `rvtharness doc switch --title $firstTitle`; `rvtharness doc close --path $second`; `rvtharness reload-core --revit-version 2025`; `rvtharness status` | exit 0; record `alcLeaks`. 0 means no ALC pin; above 0, record it | n.a. | PENDING |
| 12 | MCP tool listing through the stdio bridge, Revit off and on | Redeploy first: ribbon MCP Server OFF, close all clients with the bridge open, `rvtharness install-mcp`. Then list the tools in a client with Revit closed; start Revit, ribbon MCP Server ON, reconnect and list again; call `revit_doc_list` | `revit_doc_list`, `revit_doc_recent`, `revit_doc_open`, `revit_doc_switch`, `revit_doc_close` are listed both times; the call returns the open documents | PENDING | PENDING |
| 13 | Open a host model that has loaded Revit links | `dotnet run --project src\RvtDevHarness.Cli -- doc open --path <host-with-links.rvt>` (gate open)<br>`dotnet run --project src\RvtDevHarness.Cli -- doc list` | open: exit 0, `ok`, the document is the host and it is active, no `requestedPath`. list: the host plus its links, the links marked `linked:true` | PENDING | PENDING |
| 14 | Open by a differently spelled path (8.3 short name or mapped drive vs UNC) | `dotnet run --project src\RvtDevHarness.Cli -- doc open --path <8.3 short-name path to a file, e.g. C:\PROGRA~1\...\model.rvt>` (gate open)<br>`dotnet run --project src\RvtDevHarness.Cli -- doc open --path <mapped-drive path to a file Revit records by UNC, e.g. Z:\...\model.rvt>` (gate open) | exit 0, `ok`; `document.path` is Revit's spelling and `requestedPath` is the path sent; no `revit-refused` or `open-mismatch` refusal | PENDING | PENDING |
