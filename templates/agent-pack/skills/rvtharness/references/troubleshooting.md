# rvtharness troubleshooting

Read when an exit code's reaction in SKILL.md did not resolve the problem. Agent actions only; every
Revit restart, shim install or ribbon click is a request to the human.

| Symptom | Cause and action |
|---|---|
| `SEHException` ("External component has thrown an exception") with `IDirectContext3DServerBridge.getBoundingBox_` in the stack | Not a preview-overlay fault: a mutating snippet threw after already changing the model and the real exception was masked (root cause not established; nothing is committed). The same exception thrown before any model change comes back as the managed exception. Bisect with the recipe below the table. |
| `CS1002: ; expected` on a one-line `query` | A `;` anywhere in the text, even inside a string literal, makes the CLI wrap it as statements. Write `return <expr>;`. |
| `ModificationOutsideTransactionException` inside a `query` | The gate is open, so the query has no sandbox transaction (closed gate: it runs in a transaction that is always rolled back). A query cannot modify either way; use the probe recipe below or `eval --transaction`. |
| `revit_eval` `previewed:true` but empty `changeSetId`/`state` | Known MCP issue: the preview succeeded but the envelope fields can be empty. Read `state`/`changeSetId` from the JSON line in `stdout`, or `status` / `harness_status` and read `pendingChange`. |
| exit 8 on `eval`/`run`/`reload-run` | Gate closed (the default after every Revit start). Ask the human to open the gate on the RvtDevHarness ribbon (see the `rvtharness` skill); then rerun once. |
| `query` exit 7 "forbidden token" | Preflight refused `Transaction`, `.Delete(`, `Save`, reflection and so on. If you need to modify, it is an `eval`. |
| `Unknown argument '<snippet>'` | The snippet (or `--file`) must come first after the verb; flags after it. |
| exit 3 and `status` shows `http=none` | The installed shim predates HTTP or could not bind a loopback port (`rvtharness logs`: "HTTP listener could not bind"). Restarting Revit does not help; the human closes ALL Revit, reinstalls the shim from the harness repo, reopens and approves the dialog. |
| exit 5 with no dialog visible | Revit is in an active command (pick tool armed, sketch mode). Ask the human to click the drawing area and press Esc. If they report a dialog, they close it. Either way, do not spin-retry. |
| exit 6, or behaviour contradicts the code on disk | The canary caught a stale load; results are void. Check `assemblyPath` resolves to the DLL you build and that the csproj imports `HotReload.targets` (without it every run exits 6). Rebuild and rerun; persistent means the human restarts Revit. |
| `MissingMethodException` / `InvalidCastException` after editing a shared library | net48 keeps the first-loaded copy for the session. Ask the human to restart Revit, rerun once clean, only then debug. |
| First `query` takes long | NuGet restore of the scratch project, once per Revit version. |
| Two sessions, everything exits 7 | Expected. `rvtharness sessions` (MCP: `harness_sessions`), then route with `--session <id>` (MCP: `session`). |
| `rvtharness run` loaded the wrong year's build | You ran it from a folder whose `hotreload.json` names another configuration. Run from the intended folder or pass `--revit-version`. |
| `SaveSyncGuard blocked ...` in logs | By design, for API saves and the human's own Ctrl+S alike. Only the human's **Allow Save/Sync** lifts it. |
| `SECURITY: hot-loaded '...' changed gate/save guard` in logs | Your code tried to flip a rail; the shim reverted it. Remove that code. |
| Ribbon **Re-run last** shows Revit's "command failed" dialog | It goes through the gate; with the gate closed it is refused. Ask the human to open the gate first. |
| Preview overlay vanished during a human check | Look in the log for a `preview --clear`, Reject, Accept or `stale` line between your question and the answer before blaming the renderer. One pending set per question. |
| Ribbon buttons do nothing, no log lines | Startup crash. Read the newest Revit journal (path and markers in `revit-csharp-addin`); `API_ERROR: Assembly version conflict` is the usual cause. |
| Log file shows 0 bytes | NTFS metadata lag while Revit holds it open; read it anyway. |
| `alcLeaks` climbing on net8 | See "net48 versus net8 runs" in SKILL.md: judge growth; audit your code for statics, `this` handed out, or long-lived subscriptions. Never dump the Revit process to find the holder. |
| MCP calls all fail "server is not active" | Human clicks **MCP Server** on the ribbon. If the button stays off, the repo is not in `allowedRepos` (human edits the harness `mcp.json`). |
| exit 11 (`py-host-unavailable`) | Produced only when a harness core calls `InvokePython` while the Python bridge is not live, no host is registered, or the host threw. The shipped core, CLI verbs and MCP tools never make that call, so this should not appear; report it verbatim to the human; retry once only if the message says pyRevit was reloading; otherwise do not retry. Registering a pyRevit host does not enable agent-run Python. See "Exit 11 in full" in SKILL.md. |

## Finding the real error behind an SEHException (bisect)

Run the body one step at a time, each step in its own try/catch, logging
`name + ": " + e.GetType().Name + " " + e.Message` to a `List<object>`:

```csharp
var log = new List<object>();
Action<string, Action> step = (name, a) => { try { a(); log.Add(name + ": ok"); } catch (Exception e) { log.Add(name + ": " + e.GetType().Name + " " + e.Message); } };
step("first change", () => { /* ... */ });
return log;   // eval variant: result = log;
```

- Gate CLOSED: send it as a `query` (`revit_query`); the sandbox rolls everything back. The query
  preflight forbids `Transaction`, `SubTransaction`, `TransactionGroup`, `.Delete(` and reflection, so
  the probe must not contain them.
- Gate OPEN: send it as an `eval` WITHOUT `--transaction`, wrapped in your own
  `using (var t = new Transaction(doc, "probe")) { t.Start(); ...steps...; t.RollBack(); }` and end with
  `result = log;`. Nothing persists.

Once the failing step is fixed, run the real change once with `--transaction` (or as a preview).
