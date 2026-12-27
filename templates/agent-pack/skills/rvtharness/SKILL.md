---
name: rvtharness
description: Drives a live, human-owned Revit session through the RvtDevHarness `rvtharness` CLI or its MCP tools (`harness_*`, `revit_*`) - build and hot-reload add-in commands with no Revit restart, read model state with `query`, change it with gated `eval`, propose changes with `preview` for the human to Accept or Reject, run in-Revit tests, read logs - and owns the harness exit codes and the no-dialog rule. Use before any live-Revit action (build, hot-reload, reload-run, run, query, eval, preview, test, status, logs), and whenever an rvtharness command or MCP tool returns exit code 1-11, "gate-closed", "unauthorized", "py-host-unavailable", "RvtDevHarness MCP server is not active", "Canary" mismatch or a stale-load error.
---

# rvtharness: the agent's live-Revit loop

A small add-in (the **shim**) runs inside each Revit session. The `rvtharness` CLI (or the MCP
server, a facade over the same verbs) builds your code, streams the fresh DLL into Revit, runs it on
the UI thread, and returns JSON. A build-stamp **canary** proves each run executed the fresh build:
trust the canary, not behaviour. Setup of the harness and of this repo:
`<harness-repo>\templates\README.md` (the `revit-csharp-addin` skill covers the csproj side).

## Safety rails: the human owns Revit

- The human starts and closes Revit, approves the unsigned-add-in security dialog, opens the gate
  and lifts the save guard. **Never launch, kill or restart Revit; never attach a debugger, dump or
  profiler tool to it** (a `dotnet-dump collect` once hung Revit and Windows closed it). Ask instead.
- **Exit 8 (gate closed): stop and ask the human to open the gate on the RvtDevHarness ribbon (the "Open Gate" button on older harness builds; on newer builds the gate toggle, which reads "Gate CLOSED" until one click opens it). Never retry, and never rewrite
  the code as a `query` to get around it.**
- **Exit 10 (unauthorized): a session-token problem. Tell the human; never look for, print, copy or
  pass the token yourself.**
- Never call `Save`, `SaveAs` or `SynchronizeWithCentral`. The guard cancels them, the CLI refuses
  snippets that contain them, and persisting a model is the human's decision.
- **Dialogs (this skill owns the rule): no modal on any path an agent runs** - no `TaskDialog`,
  `MessageBox`, modal WPF `ShowDialog`, pyRevit `forms.alert` or similar in a command, snippet, test,
  hook or startup code the agent triggers. WHY: a modal blocks Revit's UI thread and every request
  times out (exit 5). One exception: a pyRevit button that only the human clicks may show one, if the
  human asked for it. A failing command returns an empty `message` (Revit shows a non-empty one in
  a dialog).
- Never try to flip a rail from inside Revit (reflection, `PostCommand` on a harness button, editing
  harness files). The shim reverts it and logs SECURITY; treat such code as a bug.
- Commit only when the human asks, never on `main`.
- Add-in manifest stash (the human's job): before a dev session the human moves the `.addin`
  manifests of unrelated add-ins out of `%APPDATA%\Autodesk\Revit\Addins\<year>\` (for example into
  a sibling folder) and starts Revit; after the session they move them back. The agent reminds the
  human at both points and never moves, edits or deletes a manifest itself. WHY: on net48 a
  same-named DLL from another add-in silently serves yours.

## The loop

```powershell
rvtharness status                    # always safe: sessions, gate, guard, core, pending change
rvtharness query  '<C# expression>'  # read model state as JSON; never gated, cannot change the model
rvtharness eval   '<C# statements>' --transaction 'name'   # change the model; GATED
rvtharness preview '<C# statements>' --transaction 'name' --label 'L'  # dry run; human Accepts
rvtharness reload-run <name>         # build -> hot-load -> run a hotreload.json command -> canary
rvtharness run [<name>]              # run without building (no name = last run)
rvtharness build <name> [--revit-version V]
rvtharness test [args...]            # the repo's testRunner; exit code passes through
rvtharness logs [--since-run] [--errors] [--tail N]
rvtharness config --validate
```

Cycle: `status` (exit 0? gate state?) -> `query` the current state -> edit code or write an `eval` ->
`reload-run`/`eval`/`preview` -> `query` again to verify -> repeat. On any non-zero exit, read the
exit-code table before doing anything else.

**Query during planning.** When a design depends on one fact about the live model, run a read-only
query before writing code. One query once showed that a planned algorithm would misclassify the
model's real pumps and changed the design before any code existed.

## `query` and `eval`

Both take a C# snippet (first argument after the verb, or `--file P`), build it (the first run per Revit version
pays a NuGet restore; later runs are fast), hot-load it and
print the result. Flags go AFTER the snippet.

In scope: `app` (`UIApplication`), `uidoc` (`UIDocument`, may be null), `doc` (`Document`, may be
null: guard it), `result` (`object`). Default usings: `System`, `System.Linq`,
`System.Collections.Generic`, `Autodesk.Revit.DB`, `Autodesk.Revit.UI`; add more with
`--using Autodesk.Revit.DB.Plumbing,Autodesk.Revit.DB.Mechanical`. Return a
`Dictionary<string, object>`, a `List<Dictionary<string, object>>` (one row per element), a scalar or
a string; it prints as JSON. Return counts and invariants rather than dumping whole element lists.

- `query`: an expression (no `;` anywhere, even inside a string literal, and no `return`) is returned
  directly; statements, or an expression containing `;`, must `return` or set `result` (`return "a; b";`).
  With the gate closed it runs inside a harness-owned transaction that is always rolled back; with the
  gate open it has no transaction at all and any model change throws `ModificationOutsideTransactionException`. The CLI refuses
  (exit 7) query text containing `Transaction`, `SubTransaction`, `TransactionGroup`, `.Delete(`,
  `.Save(`, `.SaveAs(`, `SynchronizeWithCentral`, `GetMethod(`, `Invoke(` or `dynamic`. Need any of
  those? It is an `eval`.
- `eval`: may change the model, so it is gated (exit 8 when closed, nothing runs).
  `--transaction "name"` wraps your body in a transaction, commits it when your code ends (also after a
  `return`), and returns `"ok"` unless you return a value or set `result`.
- `change` says what happened: `kept`, `rolled_back`, `none` (it ran and changed nothing) or `unknown` (a timeout: check
  the model first). `diagnostics` lists each compile error, exception and Revit warning or error with the line of your
  snippet. A Revit error rolls the change back and fails the call. A warning is reported and the change is kept, unless you
  pass `--on-warning rollback` (MCP: `on_warning`): read the warnings before you report success.
- After three failed tries, look the API up (MCP: `revit_api`) or tell the human what is failing. Do not loop.
- Flags: `--session ID` / `--pid N` / `--revit-version V` (route to a session), `--timeout S` (default 30 s query,
  120 s eval), `--json`.

PowerShell: put multi-line C# in a single-quoted here-string so `"` and `$` need no escaping, then
pass the variable: `$q = @'` ... `'@` and `rvtharness query $q --using Autodesk.Revit.DB.Plumbing`.
Keep reusable probes in the repo (for example `tools\rvtharness-snippets\*.cs`) and run them with
`--file`. To settle an unknown return type, return `x.GetType().Name` (see `revit-api` on probes).

Reusable logic belongs in the add-in as an `IExternalCommand` run with `reload-run`. To mark a
compiled command read-only, declare the attribute inside your own assembly (never reference a
harness assembly) and decorate the type `[RvtDevHarness.HarnessQuery]`; it is matched by name:

```csharp
namespace RvtDevHarness { [AttributeUsage(AttributeTargets.Class)] public sealed class HarnessQueryAttribute : Attribute {} }
```

## Preview: propose a change, the human decides

`preview` dry-runs a mutating snippet inside a transaction group that is ALWAYS rolled back, whatever
the gate state, and draws the result as a light-blue translucent overlay in the active 3D view.
Nothing persists until the human clicks **Accept** on the harness options bar under the ribbon
(**Reject** discards; `<<` `>>` cycle when 2+ options are pending; Accept commits the one shown).

- `--transaction` is required. `--label` names the option; `--append` adds an option to the pending
  set instead of replacing it. `rvtharness preview --clear` removes a pending set and needs no human.
- Exit 0 for `awaiting-human`, `previewed-refused` (Revit refused the change; message included) and
  `previewed-empty` (the snippet touched nothing): read the JSON `state`, not the exit code. Exit 7
  for a missing `--transaction` or a preflight refusal (a snippet may not open its own
  `TransactionGroup`). Preview never returns exit 8.
- MCP: `revit_eval` with the gate CLOSED (or `preview: true`) previews instead of failing, returning
  exit 0 with `structuredContent.previewed = true`. `revit_preview` sends several labelled options.
- After a preview: ask the human to review the overlay and Accept or Reject, then read
  `pendingChange.state` from `status` (`awaiting-human`, `accepted`, `accepted-diverged` = applied
  but counts differed, informational; `rejected`; `cleared`; `stale`; `discarded-tamper`).
- **Do not retry a preview**; re-running doubles the pending options. Clear it first if obsolete.
- A pending preview goes `stale` on ANY outside model change, including Revit creating the default
  3D view when the human switches views; Accept then refuses it. Ask for Accept/Reject before
  anything else, and never clear or re-preview between asking the human to look and their answer.
- A throwaway model needs at least one element (a wall) before a preview is worth checking.
- If a snippet throws, `diagnostics` has the exception and the line, and nothing is committed.

## Documents: list, recent, open, switch, close

`rvtharness doc` moves between documents in the live session.

```powershell
rvtharness doc list                             # open documents (* = active), with flags like [modified]
rvtharness doc recent                           # Revit's recent files, numbered; UNC paths "(not checked)"
rvtharness doc open   --path P                  # or --index N (number from `doc recent`); GATED
rvtharness doc switch --title T                 # or --path P; GATED
rvtharness doc close  --title T                 # or --path P; GATED, never saves
```

Also `--session ID`, `--pid N`, `--pipe NAME`, `--timeout S` (default 300 s for `open`, 60 s otherwise), `--json`.
`--title` must match exactly, including case.

- `list` and `recent` are read-only and not gated. `open`, `switch` and `close` need the gate (exit 8):
  say what you will open or close, then ask the human to open it.
- `close` never saves. It refuses the active document (switch first), a modified one and a linked one.
- `open` refuses a central model (use a local copy) and a file from a later Revit. An older file is
  upgraded in memory. An already-open file is only activated, without those two checks.
- Revit's own dialogs (upgrade, missing links) are not suppressed; only the human can answer them. On a
  timeout (exit 5), ask the human to look at Revit, then run `doc list` before retrying.
- The recent list comes from `%APPDATA%\Autodesk\Revit\Autodesk Revit <year>\Revit.ini`, section
  `[Recent File List]`, keys `FileN`. It may refresh only when Revit exits. Revit 2023 and 2027 are
  unverified. A UNC path is never probed: its `exists` is `null` in `--json`.

A refusal exits 1 with `Refused (<code>): <message>`. Do not retry it unchanged or work around it with
`eval`.

| Code | Meaning / do |
|---|---|
| `bad-arguments` | wrong or extra target option (usually caught by the CLI as exit 7) |
| `not-found` | no open, non-linked document matches; check `doc list` |
| `ambiguous-title` | several documents share the title; use `--path` |
| `linked` | the target is a linked document |
| `active-document` | cannot close the active document; `switch` first |
| `modified` | unsaved changes; left open. Ask the human |
| `no-path` | cannot switch to a never-saved document; ask the human |
| `not-absolute`, `file-missing`, `bad-extension` | bad `open` target (`.rvt`, `.rfa`, `.rte`, `.rft` only) |
| `central-model` | open a local copy |
| `later-version` | file saved in a later Revit |
| `recent-unavailable` | recent list unreadable; use `--path` |
| `recent-index-out-of-range` | run `doc recent` again |
| `switch-mismatch` | activation did not end as expected; check Revit and `doc list` |
| `open-mismatch` | after opening, the file is not the one new, active document; it may still be open, run `doc list` first |
| `close-cancelled` | a `DocumentClosing` handler cancelled |
| `revit-refused` | Revit threw; read the message |

## Visualization: isolate, color, overlay, analysis

For anything the human should SEE in the model, use these instead of writing `eval` code. They act on the active view.

```powershell
rvtharness viz isolate --spec '{"categories":["Walls"]}'          # also hide; GATED
rvtharness viz select  --spec '{"ids":[123]}'                     # also zoom; not gated
rvtharness viz color   --spec '{"categories":["Walls"],"parameter":"Length","model":"Claude Opus"}'   # GATED
rvtharness viz overlay --file shapes.json                         # GATED; overlay-list, overlay-clear are not
rvtharness viz analysis --spec '{"categories":["Floors"],"parameter":"Area","model":"Claude Opus"}' # GATED; also analysis-clear
rvtharness viz reset                                              # removes all of it from the view; GATED
```

- **Choose:** one color or a value per element: `color`. Things that are not elements, or room volumes: `overlay`
  (points, lines, boxes, triangles). A legend in the view, values as text, vectors, or values that vary across a face:
  `analysis`.
- **`model` is your own model name.** Everything beyond isolate and hide happens in a frame on the view titled
  `RvtDevHarness - {model}`, border `#71EDA9`. If you ever do write code for a temporary view effect, use the same
  frame: `TemporaryViewModes.CustomTitle` and `CustomColor`.
- `color` and `overlay` return the legend; tell the human what the colors mean.
- The gated actions make a pending preview go `stale`. Show first, then preview.
- Rooms: use `overlay` or `analysis`; a plan does not show room colors unless room fill is on.
- `analysis` results stay if the human closes the frame; `reset` or `analysis-clear` removes them.
- `analysis` adds one display style element to the model until it is cleared. Nothing else here adds elements.
- The MCP tools `revit_show`, `revit_overlay` and `revit_analysis` list every field; a wrong one is refused by name.

A refusal exits 1 with its code:

| Code | Meaning / do |
|---|---|
| `bad-arguments` | the message names the argument to correct |
| `nothing-matched` | no such element, value or surface; `isolate` looks in the whole model, the rest in what the view shows |
| `view-unsupported` | the active view cannot show this; ask the human to switch views |
| `frame-in-use` | the human or another add-in has Temporary View Properties on; ask them to turn it off |
| `analysis-in-use` | another tool's analysis results are in the view; ask the human |
| `overlay-refused` | too many layers or triangles; clear one, or draw less |
| `no-document`, `revit-refused` | nothing is open; or Revit did not keep the change, and the message says why |

## Gates

| Rail | Default | Changed by | Effect |
|---|---|---|---|
| Transaction gate | CLOSED at every Revit start unless the human's approved `startup.json` opens it (agents never create or edit that file or its approval, `startup.approved`; a program running as the same Windows user could still forge the approval) | human only: the ribbon gate control: the **Open Gate** / **Close Gate** buttons on older builds, or the single toggle ("Gate CLOSED" / "Gate OPEN", one click flips it) on newer builds | any hot-loaded type not marked `[HarnessQuery]` is refused with exit 8: `run`, `reload-run`, `eval`, and the ribbon **Re-run last** (refused with Revit's own "command failed" dialog) |
| Save/Sync guard | ON unless the human's approved `startup.json` starts it lifted | human only: ribbon **Allow Save/Sync** (until Revit restarts) | `Save`, `SaveAs`, `SynchronizeWithCentral` are cancelled and logged `SaveSyncGuard blocked ...` |

The gate decides on the loaded TYPE, not on the verb, so sending a mutating command as a query does
not bypass it; a marked type runs in a rolled-back sandbox while the gate is closed. The guard also
blocks the human's own Ctrl+S (on an unsaved model it logs a blocked SaveAs of `Project1`).

Protocol: before the first mutating `eval`/`run`, tell the human what will change and ask them to
open the gate; ask them to close it when done. Ask to lift the save guard only if the human's stated
goal is to persist the model.

## Exit codes: how to react

| Code | Meaning | Do |
|---|---|---|
| 0 | ok | continue (for `preview`, read `state`) |
| 1 | build error, snippet compile error, the command threw (stack in output), or a `doc` refusal | fix the code, rerun; for `Refused (<code>)` follow the "Documents" table |
| 2 | no Revit running | ask the human to start Revit and approve dialogs |
| 3 | Revit up but no shim pipe / no HTTP port | shim not installed or not loaded: human checkpoint (see troubleshooting) |
| 4 | shim stale (redeployed since this Revit started) | ask the human to restart Revit |
| 5 | busy or ExternalEvent timeout | do NOT spin-retry. Two causes: a modal dialog is open, OR Revit is in an active command awaiting input (pick tool, sketch mode). Ask the human to close the dialog, or click the drawing area and press Esc. The abandoned item is skipped safely; the next run is clean |
| 6 | stale load: canary mismatch | results are VOID. Rebuild and rerun; if persistent, the human restarts Revit |
| 7 | usage/config error, ambiguous session, or preflight refusal | fix the invocation: bad name, unresolved `{token}`, forbidden token, or 2+ sessions needing `--session` (`rvtharness sessions` lists the ids) |
| 8 | transaction gate closed | nothing ran. Ask the human to open the gate on the RvtDevHarness ribbon (see the gate rail above). Never retry first |
| 9 | core contract mismatch | the harness's own parts disagree: the human reinstalls the shim (harness repo) with Revit closed |
| 10 | unauthorized (session token missing or rejected) | nothing ran. Tell the human: usually CLI and shim are different builds, or Revit was not restarted after a shim install. Never touch the token |
| 11 | `py-host-unavailable` | not reachable through the shipped CLI verbs or MCP tools today (see below). If it appears, report it verbatim to the human; retry once only if the message says pyRevit was reloading; otherwise do not retry |

**Exit 11 in full (this skill owns it).** `PyHostUnavailable` = 11 (`py-host-unavailable`) is
produced only when a harness core calls the kernel's Python entry point (`InvokePython`) while the
Python bridge is not live, no Python host is registered, or the host threw. The shipped core, CLI
verbs and MCP tools never make that call, so a consumer does not see exit 11 through them today,
and registering a pyRevit host does not let the agent run Python. Python that runs inside Revit is
run by the human clicking a pyRevit button; the agent verifies the result with `query`. If exit 11
appears anyway, report it verbatim to the human; retry once only if the message says pyRevit was reloading; otherwise do not retry.

## hotreload.json and versions

The CLI finds `hotreload.json` by walking UP from the current directory and re-reads it every call.
Run `rvtharness` from the folder whose `hotreload.json` you mean: run from another folder it picks a
different config (one session loaded a `Debug R24` build into Revit 2025 that way). One entry serves
every Revit year via tokens: `{revitVersion}` -> `2025`, `{rv}` -> `25`, `{tfm}` -> `net48`
(2023/2024), `net8.0-windows` (2025/2026), `net10.0-windows` (2027), `{configuration}` (inside `assemblyPath` only) -> the expanded configuration:

```json
"hello": { "assemblyPath": "src/MyAddin/bin/{configuration}/{tfm}/MyAddin.dll",
           "fullClassName": "MyAddin.Hello", "project": "src/MyAddin/MyAddin.csproj",
           "configuration": "Debug R{rv}" }
```

Effective version = `--revit-version` flag > the selected live session > config `revitVersion`. The
configuration names and `bin\` layout must match your csproj exactly (some repos use `Debug R24` with
a TFM folder, others `Debug.R24` without one). With two Revit sessions open, every no-flag command
exits 7: run `rvtharness sessions` and pass `--session <id>`. `query`/`eval` need no `hotreload.json`.

## What hot-reloads and what needs a restart

Command bodies, helper types and snippets hot-reload on every run. These need the human to restart
Revit: the shim, `.addin` manifests, the test listener, and anything done in
`IExternalApplication.OnStartup` (ribbon, `IUpdater`, `DockablePane`, long-lived events and
`ExternalEvent`s). On net48 a library your manifest-loaded add-in already loaded is never replaced:
`MissingMethodException` naming a type from a sibling library you just edited means "restart Revit",
not a code bug. Confirm which build ran by string-searching the deployed versus built DLL for a
distinctive new type name. To verify a release build, the human starts Revit and runs the ribbon
command ONCE before any harness run; the order cannot be fixed mid-session on net48.

## Rules for hot-loaded code (commands and snippets)

- Nothing outlives `Execute`: no static or singleton caches of instances or types, no `this` handed
  to ribbon, timers, events or registries. On net48 a violation leaks for the session; on net8 it
  pins the load context.
- Create no `ExternalEvent`, `IUpdater`, `DockablePane` or long-lived subscription: those belong to a
  manifest-loaded add-in's `OnStartup`.
- Own null-document safety: the harness can run your command with no document open.
- `commandData` is built by the harness through reflection (it worked on 2024 and 2025); a type with
  a duck-typed `Execute(UIApplication)` also runs.
- Use the JSON library Revit already loaded (Newtonsoft on 2024); avoid Serilog or tolerate the
  oldest version another add-in may have preloaded.
- On net8 `Assembly.Location` is empty (stream-loaded): read your folder from the
  `HOTRELOAD_IMPL_DIR` environment variable.
- Never issue a blocking `run` (pipe or HTTP) from code running inside Revit, including in-Revit
  tests: it holds the UI thread the run needs, a guaranteed timeout. `GET /ping` is safe.

## net48 versus net8 runs

- net48 (2024): each run loads a temp copy; locked copies pile up until Revit closes (expected).
- net8 (2025+): loads from bin with no file locks; old load contexts can stay alive. `status` shows
  `alcLeaks`. Current best reading: judge it by growth across many runs, not by its absolute value.
  A steady 1 on a Debug build was once called healthy; later readings climbed after document events
  (open, Ctrl+N) and include delayed-collection contexts, and a pane-open session read 2, 3, 3. A
  rising count after your own runs may mean your code pinned its context (rules above); the
  document-event pin on 2025 is a known open item whose holder is unknown. It is retained memory,
  not stale code: requests always reach the current build.

## Logs

`rvtharness logs` reads the repo's CLEF log if `hotreload.json` names one, else the shim's own log.
Use `--since-run` (filters from the run start) so old entries do not mislead; `--errors` accounts
for CLEF omitting `@l` at Information level. Never truncate or delete log files (Revit holds them
open), and read a file that lists as 0 bytes anyway (NTFS metadata lag). Gate and guard changes,
blocked saves and every request are logged there. After a crash or a silent add-in failure, read the
newest Revit journal (see `revit-csharp-addin`).

## TDD against a live model

1. `rvtharness status`: gate must be OPEN for step 2 (ask the human).
2. Arrange: `rvtharness eval --file setup.cs --transaction "test setup"`; assign created ids to `result`.
3. Act: `reload-run <name>`, or `rvtharness test` for the in-Revit suite (`revit-test` skill).
4. Assert: `rvtharness query` against those ids.
5. Tear down: another `eval --transaction "test teardown"`, or ask the human to Undo. Nothing is
   saved, so a fresh document is also a clean slate.

## MCP

The same verbs are MCP tools, plus `revit_api` (search the Revit API of any year, read a member's full signature, or
check that code compiles; works with Revit closed: use it instead of guessing) and `harness_result` (the rest of a
truncated result). The others: `harness_sessions`, `harness_status`, `revit_query`, `revit_eval`, `revit_preview`,
`revit_preview_clear`, `revit_run`, `harness_build`, `harness_reload_core`, `harness_test`,
`harness_logs`, `harness_config`, for visuals `revit_show`, `revit_overlay`, `revit_analysis`, and for documents `revit_doc_list`, `revit_doc_recent` (read-only, not
gated), `revit_doc_open` (path, or 1-based recent-list index), `revit_doc_switch`, `revit_doc_close`
(path or title; these three need the gate; `path` must be absolute, a relative one is exit 7). `structuredContent.exitCode` carries the CLI exit code: apply the
same table. With more than one Revit open, call `harness_sessions` first and pass the id you want as
`session` on EVERY call that touches Revit; pick by window title and ask the human when it is not clear
which model they mean. If every call returns an error starting "RvtDevHarness MCP server is not active", the
human must click **MCP Server** on the RvtDevHarness ribbon; the next call reconnects by itself.
Details (result envelope, timeouts, output caps, client wiring): read
[references/mcp.md](references/mcp.md) when setting up MCP, when a tool result is truncated, or
when a tool you expect is missing.

## Troubleshooting

Read [references/troubleshooting.md](references/troubleshooting.md) when an exit code's reaction
above did not resolve it, when the ribbon or shim misbehaves, or when results contradict the code
on disk.
