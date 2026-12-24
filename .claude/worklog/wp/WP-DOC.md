# WP-DOC: document navigation (`core.doc.*`, `rvtharness doc`, `revit_doc_*`)

Approved 2026-12-24 with the recommended decisions: refuse central files; do not suppress Revit's own
dialogs; allow closing an unmodified workshared doc with `Close(false)`; do not block on a pending preview.
Plan and research: side-session notes `doc-navigation-plan.md`. No shim change, no Protocol change,
`ContractVersion` stays 3.

## 1. Wire contract (shared by Core and CLI; do not deviate)

### Request
A bare `PipeRequest` envelope plus flat optional fields. Only the fields a verb uses are sent.
```json
{"v":2,"op":"core.doc.open","id":"ab12cd34","timeoutMs":300000,"path":"C:\\m\\a.rvt"}
{"v":2,"op":"core.doc.open","id":"…","timeoutMs":300000,"index":2}
{"v":2,"op":"core.doc.switch","id":"…","timeoutMs":60000,"title":"a"}
{"v":2,"op":"core.doc.close","id":"…","timeoutMs":60000,"path":"C:\\m\\b.rvt"}
{"v":2,"op":"core.doc.list","id":"…","timeoutMs":60000}
{"v":2,"op":"core.doc.recent","id":"…"}
```
| verb | allowed target fields | rule |
|---|---|---|
| list, recent | none | any target field present -> refusal `bad-arguments` |
| open | `path` (string) or `index` (integer >= 1) | exactly one |
| switch, close | `path` (string) or `title` (string) | exactly one |

`path` must be absolute (the CLI makes a relative path absolute before sending; the MCP `revit_doc_*` tools
refuse a non-rooted path with exit 7 "path must be absolute" without running the CLI, because the MCP server's
working directory is Revit's, not the agent's). `timeoutMs` absent or
<= 0 -> the dispatcher default; the Core passes it through to `IHarnessKernel.Dispatch` unchanged.

### Responses
Success: `CoreResultResponse { Op = "core.doc.<verb>", Ok = true, Data = <json> }`.

Document object ("doc" below), every key always present:
```json
{"title":"a","path":"C:\\m\\a.rvt","active":true,"workshared":false,"detached":false,
 "centralPath":null,"modified":false,"linked":false,"family":false,"readOnlyFile":false}
```
`path` is `""` for a never-saved doc. `centralPath` is a string only when `workshared` is true and Revit returns one.

| verb | `data` on success |
|---|---|
| list | `{"count":N,"documents":[doc, …]}` (Application.Documents order) |
| recent | `{"revitVersion":"2024","iniPath":"…","iniFound":true,"iniLastWriteUtc":"2026-12-23T23:25:46Z","files":[{"index":1,"path":"…","exists":true}, …],"note":null}`; `exists` is JSON `null` for a UNC path (`\\server\…`), which is never probed (transport thread, single-instance pipe) |
| open | `{"document":doc,"alreadyOpen":false,"resolvedFrom":"path"\|"recent","recentIndex":2\|null,"upgradedFrom":"2023"\|null}`, plus `"requestedPath":"<path the open was asked for>"` only when it differs (ordinal) from `document.path`, which is always Revit's `PathName` (e.g. an 8.3 short name or mapped drive vs UNC) |
| switch | `{"document":doc,"changed":true}` (`changed:false` when the target was already active; no Revit call then) |
| close | `{"closed":{"title":"b","path":"C:\\m\\b.rvt"},"remaining":N}` |

Policy refusal: `CoreResultResponse { Ok = false, Data = {"refused":"<code>","message":"<human sentence>"} }`.
The CLI detects a refusal by the presence of the `refused` key and exits 1.

| code | when |
|---|---|
| `bad-arguments` | target-field rule above violated, wrong JSON type, relative path, `\\?\` or `\\.\` prefixed path, index < 1 |
| `not-found` | no open, non-linked doc matches path/title |
| `ambiguous-title` | more than one open, non-linked doc has that exact title (message lists their paths) |
| `linked` | the match is a linked document |
| `active-document` | close of the active doc (Revit forbids it; message: switch to another doc first) |
| `modified` | close of a doc with unsaved changes (never closed, never saved) |
| `no-path` | switch to a never-saved doc (it has no path to activate by) |
| `not-absolute`, `file-missing`, `bad-extension` | open pre-checks (extensions: .rvt .rfa .rte .rft, case-insensitive); a recent entry that is relative or `\\?\`/`\\.\` prefixed is `not-absolute` |
| `central-model` | open of a workshared file that is not provably a local, so it fails safe: it is a local (opened) only when BasicFileInfo `CentralPath` is non-empty, not textually the same path, AND file identity (volume serial + file index, `FileIdentity`) says it is a different file; same file (incl. aliases: mapped drive vs UNC, subst, `\\localhost\C$`, hard link), empty `CentralPath`, or an undetermined identity (central missing/unreachable/unreadable) is refused. Non-workshared files are never central. `BasicFileInfo.IsCentral` is not used: live on Revit 2024 it is true for a workshared local copy too (message: open a local copy; for an undetermined identity it says the central could not be confirmed as a different file) |
| `later-version` | open of a file saved in a later Revit than the running one |
| `recent-unavailable` | open --index when the recent list cannot be read |
| `recent-index-out-of-range` | open --index N past the end of the list |
| `switch-mismatch` | post-check failed: after OpenAndActivateDocument the doc count changed or the active doc is not the target |
| `open-mismatch` | post-check failed after a fresh open, counted over NON-LINKED docs only (a host's Revit links also load): not exactly one new non-linked doc, or the active doc is not that new one (it is accepted when its path matches the request, or under another spelling when its path matched no non-linked doc open before). The file may already be open: the message names the expected path and what is active now, and says to run `doc list` before retrying |
| `close-cancelled` | `Document.Close(false)` returned false (a DocumentClosing handler cancelled) |
| `revit-refused` | Revit threw an `Autodesk.Revit.Exceptions.*` API exception; message carries `ex.Message` |

Gate closed (open/switch/close only): `ErrorResponse { Code = ErrorCodes.GateClosed, Message = "the transaction
gate is closed; a human must open it on the RvtDevHarness ribbon (click 'Gate CLOSED')" }` -> CLI exit 8.
Anything unexpected: `ErrorResponse { Code = ErrorCodes.Exception }` -> CLI exit 1.

## 2. Rails (every one is an audit item)
1. open/switch/close read `IHarnessKernel.GateOpen` INSIDE the dispatched UI-thread work item, before any Revit
   call or file probe, and refuse with `gate-closed` when false. list/recent are never gated and never mutate.
2. `Document.Close(true)` and the parameterless `Document.Close()` never appear. `Close(false)` is called only after
   `IsModified == false` was read in the same work item. No `Save`/`SaveAs`/`SynchronizeWithCentral` anywhere.
3. No `TaskDialog`, `MessageBox`, `DialogBoxShowing` subscription, or any other event subscription in the new code.
4. No `Document`/`UIApplication` reference is kept beyond one work item (no statics, no fields).
5. No change under `src\RvtDevHarness.Shim` or `src\RvtDevHarness.Protocol`.
6. `ElementId` unused; if it ever appears it gets an `#if R23` branch.
