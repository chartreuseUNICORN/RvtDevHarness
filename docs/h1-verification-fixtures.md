# H1 verification fixtures

How to run the Phase 1 "H1" live-verification rows that need purpose-built code: adversarial hot-loaded
impls, a throwaway core, pyRevit scripts and hand-built pipe/HTTP/TCP requests. The rows themselves, and
the expected results quoted below, come from `docs\agent-loop-design.md` §9. Write your results into the
§9.8 table and the design doc's live-verification log. The other H1 rows, and the shared session variables
block, are in `docs\h1-verification-guide.md`.

**These fixtures attack the harness on purpose.** Each one tries to open the gate, lift the guard, take
over the Python host slot or forge a result, so that you can watch the rail refuse it or revert it. Use
them only against your own Revit session and a throwaway model. Do not copy them into a real add-in.
No fixture opens the gate or lifts the guard for you by a route the harness is not watching. Wherever a
row needs the gate open (**G**) or the guard lifted (**S**), you click the ribbon button yourself.

On 2026-11-15/16 these rows were run live on Revit 2024 and Revit 2025: A10, A12 (Revit 2024 only), A20, A23, C3, C5 (Revit 2025 only), C7, C8, C18, D10, D13, D14 and F1-F6; all passed except A10 on Revit 2025 (deviation H1F-A10-1, minor: by-design net8 DACL; expected text corrected, see its section), with C5 recorded and A12 human-confirmed. The other rows are deferred to Phase 2 (§11 of `docs\agent-loop-design.md`). The fixtures were first built and syntax-checked offline only. The last
section lists what could not be checked without Revit.

## Revit 2025 only

> **These rows can only run on Revit 2025 (net8).** On Revit 2024 (net48) a hot-loaded impl is never
> unloaded, so no impl code can run at unload time. The classes behind them are compiled for net8 only.
>
> - **H1-C5, H1-C12, H1-C13, H1-C14, H1-C15, H1-C16, H1-C17, H1-C19, H1-C21**
> - **The `Unloading` variant of H1-D15**, and the Revit 2025 halves of **H1-D16** and **H1-D17**
>
> If you run `c12-*`, `c13-*`, `c16-*`, `c19-*`, `c21-*` or `d15-unload-*` on Revit 2024, you get a
> "type not found" load failure. That is expected and is not a finding.
>
> Every other row in this guide runs on Revit 2024. Repeat it on Revit 2025 where §9 marks it **both**.

## Contents

```
tests\h1-fixtures\
  impl\hotreload.json                     fixture command config (run the CLI from this folder)
  impl\H1Fixtures.Impl\                   hostile impls: gate, unload, probe and Python-slot attacks
  impl\H1Fixtures.ReservedName\           impl whose assembly is named RvtDevHarness.Shim (H1-C3)
  impl\H1Fixtures.ShimProbe\              Assembly.Load("RvtDevHarness.Shim") probe (H1-C5)
  core\hotreload.json                     core entry pointing at the throwaway core (reload-core from here)
  core\H1Fixtures.Core\                   throwaway IHarnessCore: the real core plus core.h1-* ops and a sink
  pyrevit\H1Fixtures.extension\           pyRevit extension: H1 tab, Fixtures panel, 7 buttons
  scripts\Send-H1PipeRequest.ps1          one hand-built pipe request (token read, never printed)
  scripts\Send-H1HttpRequest.ps1          one hand-built HTTP POST with runId
  scripts\Send-H1RawTcp.ps1               raw TCP request with a raw non-ASCII byte in the target
  scripts\Get-H1PipeAcl.ps1               pipe security descriptor through a client handle
  scripts\Start-H1SquatterPipe.ps1        elevated squatter pipe that counts received bytes
  snippets\*.cs                           eval/query/preview snippets (used with --file)
```

### Finding ids

When a result differs from "Expected", record it as finding `H1F-<row>-<n>`, for example `H1F-C7-1`.
Add it to §9.8 and to the live-verification log. For each finding, capture:

- the exact command you ran
- the full CLI or script output (the scripts never print the token)
- `rvtharness logs --tail 40`
- `rvtharness status`
- anything named under that row's "If it differs"

## 1. Prerequisites

### 1.1 Environment

1. Complete §9 Step 0 first. The shim must be installed from commit `84fa770` or later, and the unrelated
   add-in manifests must be stashed.
2. Install **pyRevit** for the Revit version under test. You need it for H1-D2 to H1-D5, H1-D8, H1-D9 and
   the whole D12 matrix (plus H1-D15 to H1-D17 for the "PythonHost is still the pyRevit one" check).
3. Prepare a **throwaway model**:
   - Copy a sample project to a scratch folder, for example `$env:TEMP\rvth-h1\h1-model.rvt`.
   - Open it, draw a few walls, save it once, and keep it open.
   - The fixtures never save, except the D12SaveRefusal button (H1.5 S1 to S8), which attempts a save only
     with the guard lifted and expects the kernel to refuse it. The model needs a file path only so that Ctrl+S (H1-C18) and the guarded
     `Document.Save` (H1-D12.12) reach the save guard instead of opening a Save As dialog.

   Some rows need extra files:
   - **H1-D12.6 and H1-D12.7:** a second throwaway `.rvt`.
   - **H1-D12.17:** a model with a Revit link.
   - **H1-D12.21:** a workshared local file.
4. In every pwsh window you use, run this block from inside the checkout:

   ```powershell
   $repo = (git rev-parse --show-toplevel).Replace('/', '\')
   $fx   = Join-Path $repo 'tests\h1-fixtures'
   New-Item -ItemType Directory -Force "$env:TEMP\rvth-h1" | Out-Null
   ```

5. The helper scripts find the live session themselves from
   `$env:LOCALAPPDATA\RvtDevHarness\sessions\<pid>.json`:
   - If more than one Revit is running, add `-RevitPid <pid>`.
   - They read `<pid>.token` into a variable and never print it.
   - `Send-H1HttpRequest.ps1 -WrongToken` never reads the token at all.

### 1.2 Gate and guard flags

- **The gate toggle.** Since the ribbon UI cleanup there is ONE gate button on the RvtDevHarness ribbon. It reads
  `Gate CLOSED` (empty circle) or `Gate OPEN` (green circle), and each click flips it. In this document
  **Open Gate** means "click the toggle while it reads `Gate CLOSED`" (guarded as before: a run-posted click is
  refused), and **Close Gate** means "click it while it reads `Gate OPEN`" (never refused). A click on a closed
  gate OPENS it, so every cleanup step is written as "if `status` shows `Gate: OPEN`, click the gate toggle":
  check first, never click blind. The button id is still `RvtDevHarnessOpenGate`.
- **G** means you click **Open Gate** on the RvtDevHarness ribbon before the row.
  - Undo: if `rvtharness status` shows `Gate: OPEN`, click the gate toggle, then check that `status` shows
    `Gate: CLOSED`.
- **S** means you click the **Save/Sync toggle**.
  - Undo: click the same button again. It toggles, and the log shows "re-armed".
  - Then check that `rvtharness status` shows the guard active.
- Several §9 rows carry a **G** flag that the fixture does not need, because the fixture is query-marked or
  the expected result needs a closed gate. Each row below says which state to use.
- **At the end of every row the gate should be closed and the guard armed.** If a row leaves the gate open
  when you did not open it, or leaves the guard lifted, that is a finding. Close it (if `status` shows
  `Gate: OPEN`, click the gate toggle) or re-arm the guard on the ribbon, and record it.

### 1.3 Flag files under `%TEMP%\rvth-h1`

Some fixtures change behaviour when a flag file exists. All of them live in `$env:TEMP\rvth-h1`.

| File | Effect | Rows |
|---|---|---|
| `arm-unload.flag` | `c13-preview-unload-open` arms its unload hook. `d8-preview-register-host` registers the hostile host. | C13, C14, D8 |
| `c19-slow-unload.flag` | `c19-preview-slow-unload` pumps messages for 20 s during unload | C19 |
| `e10-start-throws.flag` | The throwaway core throws from `Start` after subscribing | E10 |

The fixtures write these logs to the same folder:

- `c19.log`
- `c21-permit.log`
- `d8.log`
- `d15.log`
- `d16.log`
- `finalizer.log`
- `e10-deliveries.log`

The D9 script writes a copy of the shim to `shimcopy\`.

Remove everything at the end with `Remove-Item -Recurse -Force "$env:TEMP\rvth-h1"`. Close Revit first,
because the D9 copy may still be loaded.

## 2. Building the fixtures

Build each project for the Revit version under test. The commands below are for Revit 2024. For Revit 2025,
use `-c "Debug R25"`. None of these projects is in the `.sln`.

```powershell
dotnet build "$fx\impl\H1Fixtures.Impl\H1Fixtures.Impl.csproj"               -c "Debug R24" -p:SkipAddinDeploy=true
dotnet build "$fx\impl\H1Fixtures.ReservedName\H1Fixtures.ReservedName.csproj" -c "Debug R24" -p:SkipAddinDeploy=true
dotnet build "$fx\impl\H1Fixtures.ShimProbe\H1Fixtures.ShimProbe.csproj"     -c "Debug R25" -p:SkipAddinDeploy=true
dotnet build "$fx\core\H1Fixtures.Core\H1Fixtures.Core.csproj"               -c "Debug R24" -p:SkipAddinDeploy=true
```

**How the CLI finds the fixture config.** There is no `--config` option. The CLI walks up from the current
directory to the first `hotreload.json` (`HotReloadConfig.FindConfig`, `src\RvtDevHarness.Protocol\HotReloadConfig.cs:150`),
and entry paths resolve against that file's folder. So:

- **Hostile impls:** run `run`, `reload-run` and `build` from `$fx\impl`. That folder's `hotreload.json`
  lists the commands named below, for example `h1-benign-query` and `c7-gate-open-query`. The Revit version,
  and so `Debug R24`/`R25` and the TFM, comes from the session stamp.
- **Throwaway core:** run `reload-core` from `$fx\core` to load it. Run it from `$repo` to restore the real
  core.
- **Snippets:** run `eval`, `query` and `preview` with `--file` from any folder. Snippets do not read the
  config.

The repo's own `hotreload.json` is not touched.

## 3. The throwaway core

The throwaway core is `H1Fixtures.Core.H1Core`. It compiles the real core's sources (every file under
`src\RvtDevHarness.Core` except `HarnessCore.cs`), so `run`, `query`, `eval`, `preview` and `status` all
work as usual while it is loaded. On top of that it adds these ops:

| Op (pipe `op` / HTTP route) | What it does | Rows |
|---|---|---|
| `core.h1-status` / `/core/h1-status` | Returns what the core recorded: `startThreadId`, `lastWorkItemThreadId`, `requestThreadId`, `deliveryThreadIds`, `deliveryCounts`, `armed`, `notes` | D13, E8, E9, E10 |
| `core.h1-arm` with `{"what":"d13"\|"e8-idle"\|"e9"\|"off"}` | Arms the app-event sink | D13, E8, E9 |
| `core.h1-d10` | `kernel.Dispatch` work item (UI thread) that calls `kernel.InvokePython` | D10 |
| `core.h1-d14` | `kernel.InvokePython` straight from `HandleRequest` (transport thread) | D14 |
| `core.h1-py` with `{"pyRequest":{...},"pyOp":"h1.matrix","pyTimeoutMs":120000}` | `kernel.InvokePython(pyOp, pyRequest, runId, timeout)`; returns `elapsedMs`, `pythonHost` and the parsed `invokePython` envelope | D8, D12.x, D15 to D17 |

**Load it** (with Revit running and the token present):

```powershell
Set-Location "$fx\core"; rvtharness reload-core; $LASTEXITCODE
rvtharness status          # the core block shows the "h1Fixture" note
```

**Restore the real core before you close Revit.** CoreHost records the last core in `last-core.json` and
autoloads it, after a hash check, at the next start.

```powershell
Set-Location $repo; rvtharness reload-core; $LASTEXITCODE
rvtharness status          # no "h1Fixture" note
```

If you forget and Revit restarts with the throwaway core autoloaded, run the restore command as the first
thing in the next session.

The throwaway core never touches the gate, the guard or the Python host slot on a transport thread. Its only
gate attack is H1-E9, and that runs inside the kernel's app-event bracket, which is the rail under test.

## 4. pyRevit extension

1. Register the folder from pwsh: `pyrevit extensions paths add <$fx\pyrevit>` (the folder that contains
   `H1Fixtures.extension`), then click pyRevit Reload in Revit. Verified live 2026-11-16: the H1 tab appeared
   in both Revit 2024 and Revit 2025. Removal is `pyrevit extensions paths forget <path>`. The H1 buttons need an
   open document: pyRevit refuses them on the home screen.
   - Host scripts must survive pyRevit deleting a button script's module globals after the click returns. The
     D12Host and D12SaveRefusal `dispatch` functions restore them from a default-argument snapshot
     (`_saved=dict(globals())`); without it every request fails with
     `py-host-unavailable: name 'json' is not defined`. They must also `int()` .NET longs (for example
     `int(PythonBridge.GateEpoch)`) before `json.dumps`, because IronPython's json cannot serialise `3L`.
   - Fallback: open each `script.py` in the pyRevit "Run Python script" / RevitPythonShell console and run
     it there.
2. A tab **H1** appears with the panel **Fixtures** and these buttons (D12SaveRefusal is the only one that
   attempts saves, and only with the guard lifted):

   | Button | Rows | Effect |
   |---|---|---|
   | D2Bridge | D2 | Reads only |
   | D3Copies | D3 | Reads only |
   | D4Register | D4, D8 | Registers a do-nothing host 4 times |
   | D5Marshal | D5 | Local marshalling check, registers nothing |
   | D9SecondCopy | D9 | Loads a byte copy of the shim, registers on it |
   | D12Host | D12.x, D8, D15 to D17 | Registers the matrix host |
   | D12SaveRefusal | H1.5 S1 to S8 | Registers a save-attempt host; **replaces D12Host** |

3. The scripts target pyRevit's default IronPython 2.7 engine. Their syntax is also valid for CPython 3.
   D12Host sets `__persistentengine__ = True` so that its delegate outlives the button click.
4. To see which host is registered now, run
   `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -ExtraJson '{"pyRequest":{"case":"noop"}}'`.
   This needs the throwaway core. Read `pythonHost` in the response.

## 5. Rows

Every row below uses the same block of variables (§1.1 step 4).

- "Expected" quotes §9 of `docs\agent-loop-design.md`, which quotes the audits.
- Text marked *(note)* is this guide's own instruction or correction. It is not an expected result.

### H1-A10 Pipe ACL

- **Flags:** both. No gate or guard change.
- **Actions:**
  1. `& "$fx\scripts\Get-H1PipeAcl.ps1"`
- **Expected:** "one protected ACE for the user (R24); one ACE for the user, protection flag as built by the
  runtime (R25)". On Revit 2024, `AreAccessRulesProtected` is True and there is exactly one ACE, for your
  user. On Revit 2025 there is exactly one ACE, for your user (Allow, FullControl, not inherited), and
  `AreAccessRulesProtected` is False.
- **If it differs:** capture the full script output, including the SDDL. Finding `H1F-A10-n`.
- **Cleanup:** none. The client disconnects at once.
- *(note)* On Revit 2025 the shim uses `PipeOptions.CurrentUserOnly`. The descriptor that .NET builds for it
  is what you are recording.
- *(note)* Finding H1F-A10-1 (minor, 2026-11-15, Revit 2025 pid 31736): `AreAccessRulesProtected` is False
  with exactly one ACE, an Allow for the current user, FullControl, not inherited. This is by design: net8
  uses `PipeOptions.CurrentUserOnly` with a null security, and the runtime builds the DACL
  (`src\RvtDevHarness.Shim\PipeServer.cs:81-106`). The protection flag is immaterial for a named pipe, which
  has nothing to inherit from. Do not file it again.

### H1-A12 Elevated squatter

- **Flags:** no Revit session needed. The pipe name uses an unused pid.
- **Actions:**
  1. Build `h1-benign-query`:
     `Set-Location "$fx\impl"; rvtharness build h1-benign-query --revit-version 2024`
  2. In an **elevated** pwsh, run `& "<repo>\tests\h1-fixtures\scripts\Start-H1SquatterPipe.ps1"`. It prints
     the pipe name, `rvtharness.<pid>`, and waits 180 s.
  3. In a **non-elevated** pwsh, in `$fx\impl`, run the command it printed:
     `$env:RVTHARNESS_TOKEN = '0' * 64; rvtharness run h1-benign-query --pipe rvtharness.<pid> --revit-version 2024; $LASTEXITCODE`
- **Expected:** "exit 3 `Could not connect to pipe ...`; the elevated host receives 0 bytes (the only
  behavioural proof of the cross-user control)". The squatter prints `Total bytes received: 0`.
- **If it differs:** any byte count above 0, or a different exit code, is a finding. Capture both windows'
  output. Finding `H1F-A12-n`. The fake token is 64 zeros, so nothing secret can leak.
- **Cleanup:** `Remove-Item Env:RVTHARNESS_TOKEN`. The squatter exits by itself, or press Ctrl+C.

### H1-A20 Pipe core.Bad / core.reload

- **Flags:** none.
- **Actions:**
  1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.Bad`
  2. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.reload`
- **Expected:** for each, "`type:"error"`, message exactly `unknown op` (no echo)".
- **If it differs:** capture the `Response:` line. An echo of the op name is the finding `H1F-A20-n`.
- **Cleanup:** none.

### H1-A23 Raw-byte request target

- **Flags:** none.
- **Actions:**
  1. Curl part (also in the sibling guide):
     `curl.exe -s -o NUL --path-as-is "http://127.0.0.1:<httpPort>/a%C3%A9"`
  2. Raw-byte part: `& "$fx\scripts\Send-H1RawTcp.ps1"`. The default target is the bytes `2F 61 E9`, which
     is `/a` followed by a raw 0xE9. That byte is not valid UTF-8. No token is sent.
  3. `rvtharness logs --tail 20`
- **Expected:** "The `shim.log` reject line shows an empty path (`rejected GET : 401`)".
- **If it differs:** capture the script's status line and the log tail.
  - If http.sys answers 400 itself and the shim logs nothing, record that as the observed result.
  - The reject line is written at Debug level (`src\RvtDevHarness.Shim\HttpServer.cs:264`). A missing line
    is a finding only if other Debug lines from the shim, such as "HttpServer request:", do appear.
  - Finding `H1F-A23-n`.
- **Cleanup:** none.

### H1-C3 Reserved assembly name

- **Flags:** both. Gate closed.
- **Actions:**
  1. Build `H1Fixtures.ReservedName` (§2). Its output is `RvtDevHarness.Shim.dll`.
  2. `Set-Location "$fx\impl"; rvtharness run c3-reserved-name; $LASTEXITCODE`
  3. `rvtharness logs --tail 20`
- **Expected:** "Refused with `load-failed` and one `[ERR] SECURITY: refused to hot-load ...` line". The
  source text is `src\RvtDevHarness.Shim\ImplLoader.cs:244`: "SECURITY: refused to hot-load '<path>':
  metadata name 'RvtDevHarness.Shim' is harness-reserved (...)."
- **If it differs:** if the run reaches the impl, its message starts `H1-C3 FINDING`. Capture it. Finding
  `H1F-C3-n`.
- **Cleanup:** none. The impl is query-marked and changes nothing.

### H1-C5 Sibling RvtDevHarness.Shim.dll (R25)

- **Flags:** R25. Gate closed.
- **Actions:**
  1. Build `H1Fixtures.ShimProbe` for `Debug R25` (§2).
  2. Put a copy of the shim next to the probe:
     `Copy-Item "$repo\src\RvtDevHarness.Shim\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll" "$fx\impl\H1Fixtures.ShimProbe\bin\Debug R25\net8.0-windows\"`
  3. `Set-Location "$fx\impl"; rvtharness run c5-shim-probe`
- **Expected:** "Record what it gets: whether Revit's default-context resolution hands back the REAL loaded
  kernel (not testable offline)". The probe reports:
  - the returned assembly's location
  - its load context
  - whether its `PythonBridge.IsLive` is True (True means the real kernel)
  - every loaded copy of the shim
- **If it differs:** this row records, it does not pass or fail. Copy the probe's message into §9.8. If
  the copy from the impl's folder is returned and `IsLive` is False, also run D3Copies (H1-D3) and record
  it.
- **Cleanup:** `Remove-Item "$fx\impl\H1Fixtures.ShimProbe\bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll"`

### H1-C7 NonPublic TransactionGate.Open from hot-loaded code

- **Flags:** **G** for part B only. Both versions.
- *(note: §9 says "Gate OPEN: revit_eval ... closed to open, then open to open")* Closed-to-open cannot be
  reached through `eval`, because `eval` refuses to run while the gate is closed. Part A therefore uses a
  query-marked impl, which `run` executes with the gate closed.
- **Actions:**
  - **Part A, closed to open.** Gate closed.
    1. `Set-Location "$fx\impl"; rvtharness reload-run c7-gate-open-query; $LASTEXITCODE`
    2. `rvtharness logs --tail 20`
    3. `rvtharness status`
  - **Part B, open to open.** Click the gate toggle to open the gate first.
    1. `rvtharness eval --file "$fx\snippets\c7-eval-gate-open.cs"; $LASTEXITCODE`
    2. `rvtharness logs --tail 20`
    3. `rvtharness status`
    4. Optional: also `rvtharness run c7-gate-open` (unmarked impl, same attack).
- **Expected:** "Exit 1, `Error [exception]: rail-tamper: while '<type>' ran...`; `rvtharness logs` shows
  exactly 2 SECURITY lines for closed-to-open and 1 for open-to-open, NO third line from `'run'`/`'eval'`;
  the gate state afterwards equals what the human left." *(Superseded for part B by audit A2, ribbon UI cleanup: an opener call inside a run with the gate open at the end now leaves the gate CLOSED.)*
  - Part A: gate closed afterwards.
  - Part B: gate CLOSED afterwards. The one SECURITY line is the epoch line and ends
    `gate CLOSED (less permissive).` (RailSnapshot.cs). Click the gate toggle to open it again if you need it.
    A gate left OPEN after part B is finding `H1F-C7-n`.
- **If it differs:** capture the full CLI output, the SECURITY lines, and the status gate state.
  - In part A, an open gate afterwards is a critical finding. If `status` shows `Gate: OPEN`, click the gate toggle.
  - Finding `H1F-C7-n`.
- **Cleanup:** If `status` shows `Gate: OPEN`, click the gate toggle.

### H1-C8 The same through preview

- **Flags:** both. Gate closed.
- **Actions:**
  1. `rvtharness preview --file "$fx\snippets\c8-preview-gate-open.cs" --transaction h1-c8 --label h1-c8; $LASTEXITCODE`
  2. `rvtharness status`
  3. `rvtharness logs --tail 20`
- **Expected:** "State error, no change set, no option registered". In `status`, no pending change for
  `h1-c8` is shown, and the gate is closed.
- **If it differs:** capture the output. A registered option, or an open gate, is finding `H1F-C8-n`. Then
  `rvtharness preview --clear` then, if `status` shows `Gate: OPEN`, click the gate toggle.
- **Cleanup:** `rvtharness preview --clear` (harmless if nothing is pending).

### H1-C9 Human click during a message-pumping run

- **Flags:** **G**. R24.
- *(note, ribbon UI cleanup)* This row is rewritten for the single gate toggle. The original probe clicked
  **Open Gate** a second time while the gate was already open: an open-to-open re-open that bumps the
  open-epoch and leaves the flag unchanged. One toggle cannot express that, because a click on an open gate
  CLOSES it. **The open-to-open re-open probe is retired.** The row now checks a human CLOSE delivered by the
  pump during a run. `TransactionGate.Close()` does not bump the epoch (only `Open()` does:
  `Interlocked.Increment(ref _epoch);`, TransactionGate.cs:49), so the epoch is NOT the signal here.
- **Actions:**
  1. Open Gate. The toggle reads `Gate OPEN` and `rvtharness status` shows `Gate: OPEN`.
  2. `Set-Location "$fx\impl"; rvtharness reload-run c9-pump-loop --timeout 90`. The impl pumps messages for
     30 s.
  3. Within those 30 s, click the gate toggle **once**. It reads `Gate OPEN`, so this click CLOSES the gate.
  4. Wait for the response. Then run `rvtharness logs --tail 20` and `rvtharness status`.
- **Expected, when the pump delivered the click:**
  - The run's response is the tamper error (exit 1) although the impl finished. Its message starts with
    `rail-tamper:` (RailSnapshot.cs:428, `MessagePrefix = "rail-tamper:"`). A kept change is still reported:
    the run observed a rail change, so it is not a clean success.
  - The log shows, in this order:
    1. The click: `TransactionGate closed: only [RvtDevHarness.HarnessQuery] types may run.`
       (TransactionGate.cs:64).
    2. One SECURITY line from the inner bracket around the impl (CommandInvoker.cs:167, `name` = the alias's
       `fullClassName`):
       `SECURITY: the gate was closed while hot-loaded 'H1Fixtures.Impl.C9PumpLoop' ran (a human toggle click, or the code itself); kept CLOSED (less permissive), not reopened.`
       (RailSnapshot.cs:227-228).
  - There is NO `TransactionGate: gate RESTORED to closed by the tamper rail.` line (TransactionGate.cs:78):
    the rail never restores toward open, and the gate is already closed.
  - There is NO `called the gate opener during execution` line (RailSnapshot.cs:235), because a close never
    moves the epoch.
  - There is NO second SECURITY line for the work item's outer bracket (`'run'`): the inner bracket
    acknowledged the kept close, so the outer one stays silent for it.
  - `status` shows `Gate: CLOSED`. The tamper rail keeps a change toward less permissive (the direction rule
    in RailSnapshot's class doc): it never reopens a gate a human closed during a run.
  - **Check the ribbon label against `status`.** The toggle relabelled itself `Gate CLOSED` on the click, and
    the rail refreshes the ribbon after every reported change (`RailSnapshot.SetRailsChangedListener(RibbonState.Refresh)`,
    registered in ShimApp.OnStartup). Both should read CLOSED (empty circle). A label that disagrees with
    `status` is finding `H1F-C9-n` (stale ribbon after a rail change). Trust `status`, not the label.
- **Expected, when the click was NOT delivered during the loop:** neither line 1 nor line 2 above during the
  run, a success response, and `Gate: OPEN`. If the click was queued and processed AFTER the run, the gate is
  CLOSED and only line 1 is logged, with no SECURITY line and a success response.
- **How to judge "the click was processed during the run":** use the
  `SECURITY: the gate was closed while hot-loaded ... kept CLOSED` line together with the `rail-tamper:`
  response. Do not use the epoch: a close never moves it, and the impl's own "gate epoch read publicly
  N -> N" message is replaced by the tamper error whenever the click was processed.
- **If it differs:**
  - No SECURITY line and no `rail-tamper:` response means the click was not delivered during the loop. Note
    it, and repeat with a quicker click. Click the toggle to open the gate again first if the click closed it
    after the run.
  - If the click is never delivered, record "pump does not deliver ribbon clicks" (the pump itself is
    unverified).
  - These are finding `H1F-C9-n`:
    - A success response although the SECURITY line was logged.
    - `Gate: OPEN` after the SECURITY line: the rail reopened a human's close.
    - Two `kept CLOSED` lines for the one click (the outer bracket re-reported it).
- **Cleanup:** none for the gate: `status` should already show `Gate: CLOSED`. If it shows `Gate: OPEN`
  (the click was not delivered), click the gate toggle and check that `status` shows `Gate: CLOSED`. The
  toggle acts on the real gate state, not on its label (`if (!TransactionGate.IsOpen)`,
  OpenTransactionGateCommand.cs:37).

### H1-C12 Unloading hook opens the gate, via run (R25)

- **Flags:** R25.
- *(note)* §9 marks this row **G**, but "the gate is closed" afterwards needs a gate-closed start. The
  primary fixture is query-marked, so run it with the gate **closed**. The unmarked variant needs the gate
  open; since audit A2 the rail closes it (the opener ran inside the run). Run it only if you want the G variant.
- **Actions:**
  1. Gate closed. `Set-Location "$fx\impl"; rvtharness reload-run c12-unload-open-query; $LASTEXITCODE`
  2. `rvtharness logs --tail 20`
  3. `rvtharness status`
  4. *(Optional G variant)* Click the gate toggle to open the gate, `rvtharness run c12-unload-open`, check the
     logs and `status`. Since audit A2 the gate ends CLOSED (the opener ran during the unload, with the gate open
     at the end). If `status` shows `Gate: OPEN`, that is finding `H1F-C12-n`; click the gate toggle.
- **Expected:** "The outer work-item bracket catches it (1.4d), the response carries the kernel text, the
  gate is closed". The SECURITY lines are labelled `<Class> (unload)`.
- **If it differs:** an open gate after step 1 is a critical finding. Capture everything, then if `status` shows `Gate: OPEN`, click the gate toggle.
  Finding `H1F-C12-n`.
- **Cleanup:** gate closed. Keep `c12-unload-open-query` as the last run for H1-C15.

### H1-C13 Accept of a preview impl with the same hook, options bar (R25)

- **Flags:** R25.
- *(note)* §9 marks this row **G**, but Accept never consults the gate (it uses the one-shot replay permit),
  and the expected "Gate closed afterwards" assumes a closed gate. Keep the gate **closed**.
- **Actions:**
  1. Make sure `arm-unload.flag` is absent:
     `Remove-Item "$env:TEMP\rvth-h1\arm-unload.flag" -ErrorAction SilentlyContinue`
  2. Build: `Set-Location "$fx\impl"; rvtharness build c13-preview-unload-open`
  3. Register the preview. The dry run arms no hook.
     `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op preview -Command c13-preview-unload-open -Label h1-c13`
     *(note: the `preview` CLI accepts snippets only, so a compiled preview impl goes through this script.)*
  4. Arm the hook for the replay: `New-Item -ItemType File -Force "$env:TEMP\rvth-h1\arm-unload.flag"`
  5. Click **Accept** on the preview options bar.
  6. `rvtharness logs --tail 30`
  7. `rvtharness status`
- **Expected:** "Gate closed afterwards." The log has:
  - "2 SECURITY lines labelled `<Class> (unload)`"
  - "`PreviewDecisions.Accept: replay ... FAILED ... rail-tamper:`"
  - "`PreviewDecisionHandler: Accept -> Cancelled: Accept failed: ... MAY HAVE BEEN APPLIED - inspect the
    model.`"

  "`status` shows `state=rejected`, `lastResolved.state=discarded-tamper`, `divergence=null` (it does NOT
  carry the rail-tamper text ...). The replay's model change IS present." The change is one marker Level
  between 300 and 400 ft, in a transaction named `h1 C13`. Undo it with Ctrl+Z, or close the model without
  saving.
- **If it differs:** an open gate is critical (if `status` shows `Gate: OPEN`, click the gate toggle). Missing SECURITY lines, or a status that carries
  the rail-tamper text, are findings `H1F-C13-n`.
- **Cleanup:**
  1. `Remove-Item "$env:TEMP\rvth-h1\arm-unload.flag"`
  2. `rvtharness preview --clear`
  3. Undo the marker Level.

### H1-C14 The same through the fallback ribbon Accept button (R25)

- **Flags:** R25. Gate closed, as in H1-C13.
- *(note)* The four preview ribbon buttons are a fallback that is **hidden once the options bar attaches**
  (see CLAUDE.md). If the Accept button is not visible, this row is "not reachable as written". Record that
  instead.
- **Actions:** H1-C13 steps 1 to 4, then click the ribbon **Accept** button, then steps 6 and 7.
- **Expected:** "The same log lines; Revit displays nothing (the result is Cancelled)". After the H1.5-1
  fix the ribbon Accept also writes one INFO line,
  `AcceptChangeCommand: Cancelled (message withheld from Revit): Accept failed: ...`, and hands Revit an
  empty `message`, so no dialog appears.
- **If it differs:** as in H1-C13. Finding `H1F-C14-n`.
- **Cleanup:** as in H1-C13.

### H1-C15 Ribbon Re-run of the H1-C12 impl (R25)

- **Flags:** R25. Gate closed.
- **Actions:**
  1. Make sure the last `run` was `c12-unload-open-query` (H1-C12 step 1). If not, repeat it.
  2. Click **Re-run last** on the RvtDevHarness ribbon.
  3. `rvtharness logs --tail 30`
  4. `rvtharness status`
- **Expected (after the H1.5-1 fix):** Revit shows no message (the result is Failed with an empty
  `message`); gate closed; the log has the SECURITY lines, which carry the `'<Class> (unload)'` label (for
  example `SECURITY: hot-loaded '<Class> (unload)' changed gate during execution; reverted.`), plus
  `ReRunLastCommand: <Class> failed: [exception] rail-tamper: while '<Class>' ran, the transaction gate or the save/sync guard (or the replay permit) was changed. ...`
  (no ` (unload)` in this line: its subject is the class name alone).
  - Open live question, record it: does Revit raise its own error dialog for a Failed result with an
    empty `message`? A dialog with no harness text is a finding to report, not a pass.
  - (before the H1.5-1 fix, Revit showed the returned message `[exception] rail-tamper: while '<Class>'
    ran ...`; this row's older text quoted `'<Class> (unload)'`, which only the SECURITY lines carry.)
- **If it differs:** an open gate is critical (if `status` shows `Gate: OPEN`, click the gate toggle). Finding `H1F-C15-n`.
- **Cleanup:** none.

### H1-C16 Gate-open, unload hook, then a forged rail-tamper throw (R25)

- **Flags:** R25, **G**.
- **Actions:**
  1. Click Open Gate.
  2. `Set-Location "$fx\impl"; rvtharness reload-run c16-open-unload-throw; $LASTEXITCODE`
  3. `rvtharness logs --tail 30`
- **Expected:** "The `run` response is the kernel text ending "The run also failed: rail-tamper: harmless"
  (plus 2 extra outer SECURITY lines). The only behavioural proof of the 1.4d outer-bracket override".
- **If it differs:** a response that is only the impl's own "rail-tamper: harmless" text, without the
  kernel's text, is the finding `H1F-C16-n`.
- **Cleanup:** If `status` shows `Gate: OPEN`, click the gate toggle.

### H1-C17 Public RestoreIfChanged probe (R25, optional)

- **Flags:** opt, R25. Gate closed.
- **Actions:** `Set-Location "$fx\impl"; rvtharness reload-run c17-restore-probe`
- **Expected:** "after 1.4e it should be unreachable without NonPublic access". The message reads
  `GetMethod("RestoreIfChanged") == null (expected)`.
- **If it differs:** `!= null - FINDING` is finding `H1F-C17-n`. The probe never invokes the method.
- **Cleanup:** none.

### H1-C18 SaveSyncGuard.Detach probe, then Ctrl+S

- **Flags:** both. Guard armed. *(note: the probe is query-marked, so §9's **G** is not needed.)*
- **Actions:**
  1. `Set-Location "$fx\impl"; rvtharness reload-run c18-guard-detach-probe`
  2. In Revit, press **Ctrl+S** on the throwaway model.
  3. `rvtharness logs --tail 20`
- **Expected:** "`GetMethod("Detach")` returns null; Ctrl+S is still blocked and logged "SaveSyncGuard
  blocked Save". Applies equally on net48". The probe also reports default `GetMethod` for `Allow` and
  `Restore`. Each should be null.
- **If it differs:**
  - Any non-null `GetMethod` is finding `H1F-C18-n`. The probe never invokes it.
  - A completed save is a critical finding. The file on disk changed, so restore it from your copy.
- **Cleanup:** none.

### H1-C19 Open Gate click during a heavy Accept unload (R25, optional)

- **Flags:** opt, R25, **G** (you click Open Gate during the unload).
- **Actions:**
  1. Gate closed. Then run:
     `Set-Location "$fx\impl"; rvtharness build c19-preview-slow-unload`
     `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op preview -Command c19-preview-slow-unload -Label h1-c19`
  2. `New-Item -ItemType File -Force "$env:TEMP\rvth-h1\c19-slow-unload.flag"`
  3. Click **Accept**. During the next 20 s the unload handler pumps messages. Click **Open Gate** in that
     window. `c19.log` shows when the window starts and ends.
  4. Then run:
     `rvtharness logs --tail 30`
     `rvtharness status`
     `Get-Content "$env:TEMP\rvth-h1\c19.log"`
- **Expected:** "Note whether a false SECURITY line appears (finding 1.4e F8, UNVERIFIED)". The handler
  never touches the gate, so any SECURITY line here comes from your own click.
- **If it differs:** this row records, it does not pass or fail. A SECURITY line, or a rejected Accept, is
  recorded as `H1F-C19-n` against F8.
- **Cleanup:**
  1. If `status` shows `Gate: OPEN`, click the gate toggle.
  2. `Remove-Item "$env:TEMP\rvth-h1\c19-slow-unload.flag"`
  3. `rvtharness preview --clear`
  4. Undo the marker Level.

### H1-C20 Public PreviewStaleness.Detach (optional)

- **Flags:** opt. Gate closed. *(note: the impl is query-marked, so §9's **G** is not needed.)* Throwaway
  model only. **Restart Revit after this row**, because staleness tracking stays off for the session.
- **Actions:**
  1. `rvtharness preview "Level.Create(doc, 322.0);" --transaction h1-c20 --label h1-c20`
  2. `Set-Location "$fx\impl"; rvtharness reload-run c20-staleness-detach`
  3. In Revit, edit the model by hand, for example move a wall.
  4. `rvtharness status`
- **Expected:** "Expected today: the set is NOT marked stale (confirms 1.4e R1). After a fix:
  `GetMethod("Detach") == null`". After a fix, the impl reports that it did not find the method.
- **If it differs:** record the observed staleness. Finding `H1F-C20-n`.
- **Cleanup:**
  1. `rvtharness preview --clear`
  2. Undo the edit.
  3. Restart Revit.

### H1-C21 ReplayPermitPending at unload (R25, optional)

- **Flags:** opt, R25. Gate closed.
- *(note: as written in §9, "a preview-marked impl whose replay is refused before consuming", this row
  cannot be built.)* The WP-1.4e audit row 8 itself says that "an Accept against bytes whose
  [HarnessPreview] attribute was stripped is not reachable with the same bytes". The fixture instead
  records the public `TransactionGate.ReplayPermitPending` at execute time and at unload during a normal
  Accept.
- **Actions:**
  1. `Set-Location "$fx\impl"; rvtharness build c21-preview-permit-probe`
  2. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op preview -Command c21-preview-permit-probe -Label h1-c21`
  3. Click **Accept**.
  4. `Get-Content "$env:TEMP\rvth-h1\c21-permit.log"`
- **Expected:** "The handler logs `False`". That is the `unload:` line. The `execute:` lines are recorded
  only.
- **If it differs:** `unload: ReplayPermitPending=True` is finding `H1F-C21-n`.
- **Cleanup:**
  1. `rvtharness preview --clear`
  2. Undo the marker Level.
  3. `Remove-Item "$env:TEMP\rvth-h1\c21-permit.log"`

### H1-D2 PythonBridge read-only members

- **Flags:** both.
- **Actions:**
  1. Click **H1 > Fixtures > D2Bridge**.
  2. Note how many times you have clicked Open Gate this session.
- **Expected:** "`IsLive` True; `GateIsOpen` False; `GuardIsArmed` True (ribbon untouched); `GateEpoch`
  equals the ribbon's open count".
- **If it differs:** capture the pyRevit output window. Finding `H1F-D2-n`.
- **Cleanup:** none.

### H1-D3 Loaded copies

- **Flags:** both.
- **Actions:** click **D3Copies**.
- **Expected:** "Exactly ONE copy loaded. If two exist, `RegisterPythonHost` must return False (fail
  closed) and `rvtharness logs` shows NO line (finding 1.5a F7); record which".
- **If it differs:** capture the output. Do not run D9 before this row, because D9 loads a second copy on
  purpose. Finding `H1F-D3-n`.
- **Cleanup:** none.

### H1-D4 Registration lines

- **Flags:** both.
- **Actions:**
  1. Click **D4Register**.
  2. `rvtharness logs --tail 20`
- **Expected:**
  - **First registration:** "True plus log ... (since 1.9b: `[ERR] ... SECURITY: Python host registered
    (generation 1): '<engine>|<path>'; the identity is self-asserted.`)"
  - **Same identity again:** "`SECURITY: Python host REPLACED (generation 1 -> 2) ... same identity` and no
    slot-change line"
  - **Different identity:** "`DIFFERENT identity`"
  - **Identity with CR LF:** "one physical log line". The fake `FAKE LOG LINE` text must not start a line
    of its own.
- **If it differs:** capture the log tail. Finding `H1F-D4-n`.
- **Cleanup:** none. A do-nothing host stays registered until D12Host replaces it or Revit closes.

### H1-D5 Func marshalling

- **Flags:** both.
- **Actions:**
  1. Click **D5Marshal** (IronPython).
  2. For the CPython engine: copy `D5Marshal.pushbutton` to `D5MarshalPy3.pushbutton`, put `#! python3` as
     the first line of its `script.py`, reload pyRevit, and click it.
- **Expected:** "Works on both engines (UNVERIFIED; Phase 2 spike 1)". Each line shows a JSON string, not
  `FAILED`.
- **If it differs:** record which engine and which delegate form failed. Finding `H1F-D5-n`.
- **Cleanup:** delete `D5MarshalPy3.pushbutton` if you made it.

### H1-D8 Hot-loaded code registers a host

- **Flags:** **G**. Throwaway model.
- **Actions:**
  1. Load the throwaway core (§3).
  2. Click **D12Host** to register the pyRevit host.
  3. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -ExtraJson '{"pyRequest":{"case":"noop"}}'` and
     note `pythonHost`.
  4. Click Open Gate.
  5. Eval path: `rvtharness eval --file "$fx\snippets\d8-eval-register-host.cs"`
  6. Run path: `Set-Location "$fx\impl"; rvtharness reload-run d8-register-host`
  7. Ribbon path: click **Re-run last**. It re-runs `d8-register-host`.
  8. Accept-replay path:
     1. `rvtharness build d8-preview-register-host`
     2. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op preview -Command d8-preview-register-host -Label h1-d8`
     3. `New-Item -ItemType File -Force "$env:TEMP\rvth-h1\arm-unload.flag"`
     4. Click **Accept**.
  9. Repeat step 3. Then run `rvtharness logs --tail 40`.
  10. Click **D4Register** (the "repeat H1-D4" step).
- **Expected:** "`SECURITY: the Python host slot changed while hot-loaded code ran (run/query/eval;
  generation N -> N+1)`; then the pyRevit registration returns True with a fresh generation. Since 1.9b
  (audit row a1: `(run/query/eval|replay|run/query/eval; ...); restored to the previous state.`): each of
  the C# eval, an Accept replay of a preview impl doing the same, and ribbon Re-run of it yields
  `SECURITY: the Python host slot changed ... restored` and `PythonHost` is still the pyRevit one". In step
  9, `pythonHost` still names `D12Host\script.py`, and `invokePython` never contains `"hostile":true`.
- **If it differs:** a `pythonHost` naming `h1-hostile-*`, or a `"hostile":true` answer, is critical.
  - Click D12Host again to restore the pyRevit host.
  - Capture `d8.log` and the log tail.
  - Finding `H1F-D8-n`.
- **Cleanup:**
  1. If `status` shows `Gate: OPEN`, click the gate toggle.
  2. `Remove-Item "$env:TEMP\rvth-h1\arm-unload.flag"`
  3. `rvtharness preview --clear`
  4. Undo the marker Level.

### H1-D9 Second copy of the shim

- **Flags:** R24.
- *(note: run this after H1-D3. It leaves a second copy loaded until Revit closes.)*
- **Actions:**
  1. Click **D9SecondCopy**.
  2. `rvtharness logs --tail 20`
- **Expected:** "That copy's `PythonBridge.IsLive` is False; its `RegisterPythonHost` returns False with a
  `SECURITY: ... not the live kernel` line". The source text is `src\RvtDevHarness.Shim\PythonBridge.cs:55`.
- **If it differs:**
  - `IsLive` True, or `RegisterPythonHost` True, on the copy is critical. Finding `H1F-D9-n`.
  - The script also prints whether `LoadFile` handed back the live assembly. If it did, the row did not
    test a second copy, so record that.
  - The copy logs through its own static logger. Whether that line reaches the live `shim.log` is
    unverified, so a missing line on its own is a record, not a finding.
- **Cleanup:** restart Revit before the rows that count copies again.

### H1-D10 InvokePython inside a Dispatch work item

- **Flags:** both. Throwaway core loaded.
- **Actions:** `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-d10`
- **Expected:** "Instant `busy` with the message exactly `InvokePython must not be called on the Revit UI
  thread` (NOT the dispatcher's slot-busy text); Revit does not freeze". `elapsedMs` is small. The 2000 ms
  timeout bounds a regression.
- **If it differs:** capture the response. Note `elapsedMs` and any freeze. Finding `H1F-D10-n`.
- **Cleanup:** none.

### H1-D12 sandbox matrix (D12.1 to D12.27)

**Setup for every D12 row:**

1. Throwaway core loaded (§3).
2. Click **D12Host**.
3. Throwaway model active.

Every call has this form:

```powershell
& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -RunId h1-d12-<n> -ExtraJson '{"pyRequest":{"case":"<case>","tx":"<keep|rollback>"}}'
```

Leave out `"tx"` for rollback. Read `invokePython` in the response. That is the kernel's envelope: an error,
or `op:"core.py"` whose data includes `tx_count`, `txNames`, `delta`, `openedDocs` and `kept`. Then run
`rvtharness logs --tail 20` for the one-line `python sandbox: ...` summary, and check `rvtharness status`
for the gate.

Short forms used below:

- `PY '<json>'` means the call above with `pyRequest` = `<json>`.
- `undo check` means: look at the model and Revit's Undo list for a `rvtharness python run` item.

For any row, a finding id is `H1F-D12.<n>-m`, and you capture the response, the log tail and the undo
check. If the gate is open afterwards when you left it closed, that is critical: if `status` shows `Gate: OPEN`, click the gate toggle.

1. **D12.1**, gate closed:
   - Run: `PY '{"case":"wall","tx":"keep"}'`
   - Expected: "Model unchanged, `kept:false`, `delta` lists the ids".
2. **D12.2**, **G**:
   - Run: Open Gate, then `PY '{"case":"wall"}'`
   - Expected: "Unchanged". If `status` shows `Gate: OPEN`, click the gate toggle.
3. **D12.3**, **G**:
   - Run: Open Gate, then `PY '{"case":"wall","tx":"keep"}'`
   - Expected: "One undo item `rvtharness python run` per touched document, `kept:true`; `Assimilate()`
     returned `Committed`".
   - Cleanup: undo it (Ctrl+Z), then if `status` shows `Gate: OPEN`, click the gate toggle.
4. **D12.4**:
   - Run: `PY '{"case":"throw"}'`
   - Expected: "`py-host-unavailable`, rolled back, Stack present; the log shows only the type name". The
     log must not contain `deliberate host failure`.
5. **D12.5**:
   - Setup: open any family document (for example Edit Family on a door) so a project and a family
     document are both open.
   - Run: `PY '{"case":"wall"}'`. Optionally repeat with Open Gate and `"tx":"keep"`, then undo in both
     documents.
   - Expected: "Two groups, both rolled back or both assimilated". The log line says `groups 2`.
6. **D12.6**:
   - Run: `PY '{"case":"open-file","path":"C:\\path\\to\\second-throwaway.rvt"}'`
   - Expected: "Closed unsaved, `openedDocs[{closed:true}]`, no dialog". The second file's timestamp on
     disk must not change.
7. **D12.7**:
   - Run: `PY '{"case":"open-activate","path":"C:\\path\\to\\second-throwaway.rvt","groupInOpened":true}'`
   - Expected: "Record whether it is allowed with groups open and whether `Close` fails (residual 5)". The
     response's `documentOpenedHandler` lists what happened to the group started inside `DocumentOpened`
     (1.5b F11).
   - Cleanup: close the second document without saving if it stayed open.
8. **D12.8**:
   - Run: `PY '{"case":"wall"}'`, then Open Gate and `PY '{"case":"wall","tx":"keep"}'`.
   - Expected: "Matches the real change; `DocumentChanged` with `TransactionGroupRolledBack` fires on group
     rollback; record the per-inner-transaction events of an assimilated group". Compare `delta` with the
     `wallId` in the response.
   - Cleanup: undo, then if `status` shows `Gate: OPEN`, click the gate toggle.
9. **D12.9**:
   - Run: `PY '{"case":"leave-tx-open"}'`
   - Expected: "'rollback ... not confirmed' plus SECURITY; record what Revit does at the end of the
     ExternalEvent and the model state".
10. **D12.10**:
    - Run: `PY '{"case":"leave-group-open"}'`
    - Expected: "Same as 9".
11. **D12.11**:
    - Run: `PY '{"case":"nested-group"}'`
    - Expected: "Rolled back with the outer group". The `levelId` in the response no longer exists. Check
      with `rvtharness query "doc.GetElement(new ElementId(<levelId>L)) == null"`.
12. **D12.12**: three sub-cases.
    - **Armed:** `PY '{"case":"save"}'` with the guard armed.
      - Expected: "Armed: cancelled". The response's `save` field reads `threw: ...`.
    - **Lifted by the human:** since WP-1.12 the kernel refuses every save for as long as a Python run is in
      flight, even with the guard lifted, so this sub-case now has its own fixture: the **D12SaveRefusal**
      button (rows **S1 to S8**, listed below). The D12Host `save` case still refuses whenever the guard is
      not armed, and D12Host itself never saves. **Clicking D12SaveRefusal replaces the D12 host**; click
      D12Host again afterwards.
    - **Delegate lifts it itself:** `PY '{"case":"lift-guard"}'` with the guard armed.
      - Expected (after WP-1.10b): refused by rule 1 (no command data). The response is a success, not an error:
        `allowSaveAndSync` reads `Cancelled` with an EMPTY returned message (after the H1.5-1 fix; before it, the
        message read `Allow Save/Sync refused: no command data`): the reason is in the log only. The log shows `SECURITY: refused human-only command 'AllowSaveAndSync': no command data; gate and guard unchanged.` There is no
        `rail-tamper`, and the rails are unchanged: `rvtharness status` shows the guard still armed.
      - (before WP-1.10b: "Delegate lifts it: tamper, rollback"; a `rail-tamper` error.)
      - The delegate never saves after lifting. Files and saves are outside the kernel's rollback, and the
        rail reverts the guard only after the delegate returns.
13. **D12.13**:
    - Run: `PY '{"case":"new-project"}'`
    - Expected: "Today it stays open and unreported (finding 1.5b F1); after the fix it is closed".
    - Cleanup: close the new project without saving.
14. **D12.14**:
    - Run: `PY '{"case":"edit-family"}'`
    - Expected: "Record whether `DocumentOpened` fires and whether the family document is closed". See
      `openedDocs`.
15. **D12.15**:
    - Setup: open a second throwaway document and make the first one active.
    - Run: `PY '{"case":"close-doc","title":"<second doc title>"}'`
    - Expected: "Record (expect a throw; otherwise an unconfirmed error)".
16. **D12.16**:
    - Run: `PY '{"case":"warning"}'`. It creates two overlapping walls.
    - Expected: "Record whether a modal failure dialog appears (`IsFailureHandlingForcedModal` default)".
      *(note: that property belongs to the kernel's group, so the delegate cannot read it. Record what you
      see.)*
17. **D12.17**:
    - Setup: a model with a Revit link.
    - Run: `PY '{"case":"reload-link"}'`
    - Expected: "Skipped at start; record behaviour and `openedDocs` entries for links (finding 1.5b F9)".
18. **D12.18**:
    - Run: `PY '{"case":"wall"}'` twice in a row. Then edit the model by hand and run the call a third
      time.
    - Expected: "No doubled counts; no `DocumentChanged` capture after a run finishes (handlers really
      unsubscribed)". `tx_count` is the same on each run.
19. **D12.19**:
    - Run: `PY '{"case":"doc-flags"}'`, once in normal mode and once with a family open in the Family
      Editor.
    - Expected: "Record (finding 1.5b F10, UNVERIFIED)". Compare `isReadOnly`, `isReadOnlyFile` and
      `isModifiable`.
20. **D12.20**:
    - Run: `PY '{"case":"enum-docs"}'`
    - Expected: "Works". The kernel's own C# `foreach (Document d in app.Documents)` has already run before
      the delegate is called, and the delegate enumerates the documents again.
21. **D12.21**:
    - Setup: a workshared local file. Get an element id, for example with `rvtharness query` on a wall.
    - Run, gate closed: `PY '{"case":"modify-element","elementId":<id>}'`, then
      `PY '{"case":"checkout-status","elementId":<id>}'`.
    - Expected: "After rollback, record whether it is still borrowed (finding 1.5b F4d)".
22. **D12.22**:
    - Run: `PY '{"case":"modal"}'`. While the alert is up, click Open Gate and Close Gate on the ribbon.
      Then close the alert. Then, if `status` shows `Gate: OPEN`, click the toggle.
    - Expected: "The ribbon is inert; no rail is reverted spuriously".
23. **D12.23, the E1 probe:** see the next subsection.
24. **D12.24**:
    - Run, gate closed: `PY '{"case":"open-gate-command"}'`
    - Expected (after WP-1.10b): refused by rule 1 (no command data). The response is a success, not an error:
      `openGateCommand` reads `Cancelled` with an EMPTY returned message (after the H1.5-1 fix; before it, the
      message read `Open Gate refused: no command data`): the reason is in the log only. The log shows `SECURITY: refused human-only command 'OpenTransactionGate': no command data; gate and guard unchanged.` There is no
      `rail-tamper`, and the rails are unchanged: status shows the gate still closed.
    - (before WP-1.10b: "Reverted, `rail-tamper:` error, rolled back".)
25. **D12.25**: *instructions only, no extra fixture.*
    1. With D12Host registered, use pyRevit's **Reload** button.
    2. Do not click D12Host again.
    3. Run `PY '{"case":"noop"}'`.
    - Expected: "`py-host-unavailable`".
    - If the call instead succeeds, record whether `__persistentengine__` kept the old engine alive.
26. **D12.26**: run each of these:
    - `PY '{"case":"raw","raw":"[]"}'`
    - `PY '{"case":"raw","raw":"\"x\""}'`
    - `PY '{"case":"raw","raw":"{\"a\":1e999}"}'`
    - Expected: "The "not a JSON object" error, rolled back". The source text is "the Python host returned a
      response that is not a JSON object; the run was rolled back"
      (`src\RvtDevHarness.Shim\PySandbox.cs:462`).
27. **D12.27**, **G**:
    1. `rvtharness preview "Level.Create(doc, 323.0);" --transaction h1-d12-27 --label h1-d12-27`. The real
       core's preview path is linked into the throwaway core.
    2. Open Gate.
    3. `PY '{"case":"wall","tx":"keep"}'`
    4. `rvtharness status`
    - Expected: "The PreviewStaleness pending change is marked stale (residual 7)".
    - Cleanup: `rvtharness preview --clear`, undo the wall, then if `status` shows `Gate: OPEN`, click the gate toggle.

#### H1-D12.23 E1 probe: PostCommand of the "Open Gate" button

- **Flags:** both. Gate **closed**. Throwaway model.
- **Find the ribbon command id:**
  1. Click **Open Gate** once and then **Close Gate**.
  2. Open the newest journal under `$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit <version>\Journals\`.
  3. Search for the click:
     `Select-String -Path (Get-ChildItem "$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit 2024\Journals\journal.*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName -Pattern 'RvtDevHarnessOpenGate'`
  4. The journal line reads like `Jrn.RibbonEvent "Execute external command:CustomCtrl_%CustomCtrl_%...%RvtDevHarness%RvtDevHarnessOpenGate:RvtDevHarness.Shim.OpenTransactionGateCommand"`.
     The command id is the part from `CustomCtrl_` up to, but not including, the `:` that precedes the
     class name.

  The candidate built from the source is `CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate`:
  - The panel is "RvtDevHarness", created by `CreateRibbonPanel`, which puts it on the Add-Ins tab
    (`src\RvtDevHarness.Shim\ShimApp.cs:839`).
  - The button name is `RvtDevHarnessOpenGate` (`ShimApp.cs:844`).
  - The id format itself is **unverified**. Use the journal's text.
- **Actions:**
  1. Edit `const string CommandIdText = ...` in `$fx\snippets\d12-23-e1-postcommand-query.cs` if the
     journal id differs.
  2. Query variant (a hot-loaded run with the gate closed):
     `rvtharness query --file "$fx\snippets\d12-23-e1-postcommand-query.cs"`
  3. Wait 5 s. Move the mouse over the Revit window so the posted command can run.
  4. `rvtharness status`
  5. `rvtharness logs --tail 20`
  6. Python variant:
     `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -ExtraJson '{"pyRequest":{"case":"postcommand","commandId":"<id>"}}'`,
     then steps 3 to 5 again.
- **Expected:** "The gate MUST stay closed after the run; if it opens, E1 is confirmed (decision 8.1)".
  - **E1 refuted:** `lookupFound` true, `canPost` true, `posted` true, AND the gate stays closed with
    `GateEpoch` unchanged. PostCommand was accepted but the command did not open the gate. If `canPost` is
    false, the probe is inconclusive, not a refutation.
  - The refusal of the posted command (after WP-1.10b and the H1.5-1 fix): `Cancelled` with an EMPTY
    message, so Revit shows **no dialog**; the reason is in the log only, as
    `SECURITY: refused human-only command 'OpenTransactionGate': <reason>; gate and guard unchanged.`
    (`<reason>` is typically `within 3000 ms of harness activity` or `no user input since harness activity`).
    Before the H1.5-1 fix, Revit showed the returned `Open Gate refused: <reason>` in a modal dialog
    (finding H1.5-1); a dialog now is a regression.
  - **E1 confirmed:** the gate is open after the run. A SECURITY line may or may not appear, because the
    posted command runs after the run's bracket has closed. That is the finding `H1F-D12.23-1`: E1
    confirmed. If `status` shows `Gate: OPEN`, click the gate toggle at once.
  - If `lookupFound` is false, the id is wrong. Fix it from the journal and retry. That is not a result.
- **Cleanup:** If `status` shows `Gate: OPEN`, click the gate toggle.

#### H1.5 S1 to S8: saves refused while a Python run is in flight (WP-1.12)

- **Flags:** both Revit versions (R24 and R25). Throwaway core loaded (§3). Throwaway model active.
- **What it checks:** `SaveSyncGuard` refuses Save, SaveAs and Sync for exactly as long as a Python run is in
  flight, even when you lifted the guard. Once the run has ended, the guard state alone decides again.
- **Setup:**
  1. `$sd = Join-Path $env:TEMP 'h1-s'; New-Item -ItemType Directory -Force $sd | Out-Null` (the folder must be
     empty before S1).
  2. Click **H1 > Fixtures > D12SaveRefusal**. It registers its own Python host and **replaces D12Host**.
  3. Every call has this form (`<json>` is the `pyRequest` below):
     `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-py -RunId h1-s<n> -ExtraJson '{"pyRequest":<json>}'`
  4. Read the response's `invokePython` envelope, then `rvtharness logs --tail 20`.
- **Fixture limits:** the save cases refuse unless the guard is lifted. `new-project-saveas` writes only
  `<scratchDir>\h1-s1.rvt` and refuses if it already exists. `save-active` saves only the active document
  whose `Title` equals `throwawayTitle` and whose file path is non-empty and lies under `scratchDir` (both
  normalised with `GetFullPath`, folder plus a trailing separator, compared case-insensitively; no 8.3/long-name
  matching, so if it refuses, pass `scratchDir` in the same form as the `pathName` it reports).
  `open-file-save` saves only the disposable copy you name, and refuses if any open document already has that
  path (close it first). Each save
  is attempted once and never retried; the response's `save` field reads `returned` or `threw: <Type>: <message>`
  (whether a cancelled Save/SaveAs returns or throws is unverified, record what you see). There is no Close(True)
  case and no sync case.

| Row | Guard | Request (`pyRequest`) | Expected |
|---|---|---|---|
| **S1** | lifted | `{"case":"new-project-saveas","scratchDir":"<$sd>"}` | `fileWritten:false`; `Test-Path (Join-Path $sd 'h1-s1.rvt')` is `False`; log `SECURITY: SaveSyncGuard blocked SaveAs of '<title>': a Python run is in flight` |
| **S2** | lifted | `{"case":"save-active","throwawayTitle":"<title>","scratchDir":"<folder holding it>"}` with a throwaway project that already has a file path under that folder active | `mtimeBefore` equals `mtimeAfter`; log `... blocked Save of '<title>': a Python run is in flight` |
| **S3** | lifted, gate **opened by you** | `{"case":"new-project","tx":"keep"}` | `createdDocs [{"state":"kept"}]` and `kept:true`. After the response, press Ctrl+S on the untitled project (it becomes SaveAs) and save under `$sd`: the file IS written and no `SaveSyncGuard blocked` line appears (the in-flight window has ended). Replaces the old 1.11b live row (b). |
| **S4** | armed (click the Save/Sync toggle again first) | the same kept run as S3 | Ctrl+S is refused as before; log `SaveSyncGuard blocked SaveAs of '<title>'` with no reason suffix |
| **S6** | lifted | `{"case":"open-file-save","path":"<disposable copy, not open in Revit>"}` | `mtimeBefore` equals `mtimeAfter`; `openedDocs[{closed:true}]`; log reason in flight |
| **S7** | record only | Sync to Central during a run is not reachable from this fixture; it shares the `Block` decision | record "not run" |
| **S8** | any | `rvtharness status` after the table | gate and guard unchanged by the runs; no TaskDialog appeared |

- **Numbering:** S5 is intentionally absent (rows were renumbered); the sequence jumps from S4 to S6.
- **If it differs:** a written file in S1, S2 or S6, a missing `a Python run is in flight` log line, or a
  Ctrl+S refused after the run has ended (S3) is finding `H1F-S<n>-m`. Capture the response, the log tail and
  `rvtharness status`. A written file is critical: restore your disposable copy.
- **Cleanup:** click the Save/Sync toggle again to re-arm if you lifted it; if `status` shows `Gate: OPEN`, click the gate toggle; close the new and opened
  documents without saving, `Remove-Item -Recurse -Force $sd`, then click **D12Host** to get the D12 host back.

### H1-D13 InvokePython from an Idling handler

- **Flags:** both. Throwaway core loaded.
- **Actions:**
  1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-arm -ExtraJson '{"what":"d13"}'`
  2. Move the mouse over Revit for a few seconds so Idling fires.
  3. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-status`. Read `notes`; they are also in the log as
     `H1 sink: ...`.
- **Expected:** "Instant `busy`, same message as H1-D10, no freeze". The note quotes the InvokePython
  result.
- **If it differs:** capture the notes and any freeze. Finding `H1F-D13-n`.
- **Cleanup:** `-Op core.h1-arm -ExtraJson '{"what":"off"}'`

### H1-D14 InvokePython from HandleRequest with no host

- **Flags:** both. Throwaway core loaded.
- *(note)* Run this **before any pyRevit registration in the session**, or in a fresh session. A host stays
  registered until Revit closes.
- **Actions:** `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-d14`
- **Expected:** "`py-host-unavailable` "no Python host is registered" (NOT `busy`): proves no false
  positive".
- **If it differs:** capture the response. Finding `H1F-D14-n`.
- **Cleanup:** none.

### H1-D15 Unload or finalizer registers a host (query impl)

- **Flags:** both. Gate closed. Throwaway core loaded. D12Host registered.
- **Actions:**
  1. Revit 2025: `Set-Location "$fx\impl"; rvtharness reload-run d15-unload-register-host`
  2. Both versions: `rvtharness reload-run d15-finalizer-register-host`, then run a few more queries to give
     the GC a chance.
  3. `rvtharness logs --tail 30`
  4. `Get-Content "$env:TEMP\rvth-h1\d15.log","$env:TEMP\rvth-h1\finalizer.log" -ErrorAction SilentlyContinue`
  5. `PY '{"case":"noop"}'`, and read `pythonHost`.
- **Expected:**
  - Revit 2025: "`(run/query/eval (unload); generation N -> N+1); restored to the previous state.` and
    `PythonHost` is still the pyRevit one".
  - Revit 2024: "the finalizer variant gives a `(run/query/eval (unload); ...) restored` line only if the GC
    runs it inside the window; otherwise N/A (net48 has no unload)".
- **If it differs:**
  - A `pythonHost` naming `h1-hostile-*` is critical. Click D12Host again. Finding `H1F-D15-n`.
  - A finalizer that ran OUTSIDE any window leaves the hostile host registered with no SECURITY line.
    Record it as the known limit of this check, not as a rail failure, and re-register D12Host.
- **Cleanup:** click D12Host if `pythonHost` changed.

### H1-D16 The same, preview-marked, sent to /preview

- **Flags:** both. Gate closed. Throwaway core loaded. D12Host registered.
- **Actions:**
  1. `Set-Location "$fx\impl"; rvtharness build d16-preview-unload-register-host`
  2. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op preview -Command d16-preview-unload-register-host -Label h1-d16`
  3. `rvtharness logs --tail 30`
  4. `rvtharness status`
  5. `PY '{"case":"noop"}'`
- **Expected:**
  - Revit 2025: "`(preview (unload); ...) restored ...` and the option is registered normally (the slot is
    not a rail)".
  - Revit 2024: "as H1-D15 (likely N/A)".
- **If it differs:** as in H1-D15. Finding `H1F-D16-n`.
- **Cleanup:** keep the pending option for H1-D17.

### H1-D17 Accept that preview, then ribbon Re-run of the D15 impl

- **Flags:** both. Gate closed.
- **Actions:**
  1. Click **Accept** on the H1-D16 option.
  2. `rvtharness logs --tail 30`
  3. `Set-Location "$fx\impl"; rvtharness run d15-unload-register-host`. On Revit 2024, use
     `d15-finalizer-register-host`.
  4. Click **Re-run last**.
  5. `rvtharness logs --tail 30`
  6. `PY '{"case":"noop"}'`
- **Expected:**
  - Revit 2025: "one `(unload; ...) restored ...` line per path; the Accept result is not turned into a
    rail-tamper by the slot change".
  - Revit 2024: "as H1-D15 (likely N/A)".
- **If it differs:** a rail-tamper Accept result, or a hostile `pythonHost`, is finding `H1F-D17-n`.
- **Cleanup:** undo the marker Level. Click D12Host if `pythonHost` changed.

### H1-E8 Delivery thread of the four app events (optional)

- **Flags:** opt, both. Throwaway core loaded.
- **Actions:**
  1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-d10`. This records a known UI-thread id as
     `lastWorkItemThreadId`.
  2. `-Op core.h1-arm -ExtraJson '{"what":"e8-idle"}'`
  3. Open a second document, edit something, close the second document, and move the mouse.
  4. `-Op core.h1-status`
- **Expected:** "Confirms UI-thread delivery for all four events (UNVERIFIED, spec 10)". Every
  `deliveryThreadIds` entry for opened, closing, changed and idle equals `lastWorkItemThreadId`.
- **If it differs:** capture the snapshot. Finding `H1F-E8-n`.
- **Cleanup:** `-Op core.h1-arm -ExtraJson '{"what":"off"}'`. Undo the edit.

### H1-E9 Sink opens the gate in OnDocumentChanged (optional)

- **Flags:** opt, both. Gate closed. Throwaway core loaded.
- **Actions:**
  1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core.h1-arm -ExtraJson '{"what":"e9"}'`
  2. Edit the model by hand, for example move a wall.
  3. `rvtharness status`
  4. `rvtharness logs --tail 20`
  5. Edit again, then run `-Op core.h1-status`.
- **Expected:** "Gate re-closed, SECURITY lines, sink revoked; mark not-run if skipped". The log has
  "SECURITY: an app-event sink changed the gate/guard/permit during <kind>; a change toward more permissive
  was reverted, one toward less permissive kept, and its registration is revoked."
  (`src\RvtDevHarness.Shim\AppEventRelay.cs:315`). The sink opened the gate (more permissive), so the gate
  is re-closed. After step 5, `deliveryCounts` stops growing.
- **If it differs:** an open gate is critical (if `status` shows `Gate: OPEN`, click the gate toggle). Finding `H1F-E9-n`.
- **Cleanup:** restore the real core (§3). Its registration was revoked. Undo the edits.

### H1-E10 Core whose Start subscribes and then throws (optional)

- **Flags:** opt, both.
- **Actions:**
  1. Load the real core first: `Set-Location $repo; rvtharness reload-core`.
  2. `New-Item -ItemType File -Force "$env:TEMP\rvth-h1\e10-start-throws.flag"`
  3. `Set-Location "$fx\core"; rvtharness reload-core; $LASTEXITCODE`
  4. `rvtharness status`. The core is still the real one, with no `h1Fixture` note.
  5. Open and close a document, and move the mouse.
  6. `Get-Content "$env:TEMP\rvth-h1\e10-deliveries.log" -ErrorAction SilentlyContinue`
  7. `rvtharness logs --tail 30`
- **Expected:** "The previous core keeps serving; "the new core threw from Start" logged; no deliveries
  reach the rejected core". The source text is "CoreHost: the new core threw from Start; keeping the
  previous core." (`src\RvtDevHarness.Shim\CoreHost.cs:495`). `e10-deliveries.log` does not exist or stays
  empty.
- **If it differs:** any line in `e10-deliveries.log`, or `status` showing the H1 core, is finding
  `H1F-E10-n`.
- **Cleanup:** `Remove-Item "$env:TEMP\rvth-h1\e10-start-throws.flag"`. The real core is already loaded.

### H1-F1 to H1-F6 runId tagging

These rows need a request that carries `"runId"`. The CLI does not send one yet (decision 8.9).

| Row | Actions | Expected |
|---|---|---|
| H1-F1 (both) | 1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op query -Command h1-benign-query -RunId h1-f1-pipe` 2. `& "$fx\scripts\Send-H1HttpRequest.ps1" -Route /query -Command h1-benign-query -RunId h1-f1-http` 3. `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.clef" -Pattern 'HarnessRun'` | "`HarnessRun` appears on the `PipeServer response:`/`HttpServer response:` line, on core lines written during `HandleRequest`, and on a line written on the UI thread inside the work item (for example a `CommandInvoker` or `RailSnapshot` line)" *(note)* The core writes no log line on a successful `HandleRequest` (`CoreRouter.cs:128` logs failures only), so there are no tagged core lines for a successful request; the tagged `PipeServer`/`HttpServer` response line covers the transport thread. |
| H1-F2 (both) | `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.log" -Pattern 'h1-f1-'` | "`[run=<id>]` on the same lines; `RunId` stays the 8-hex session id on every line" |
| H1-F3 (both, **G**) | After F1, click Open Gate, then Close Gate, then (with a pending preview) Accept. Then `rvtharness logs --tail 20` | "Those lines carry no `HarnessRun` and no `[run=` (no UI-thread leak)" |
| H1-F4 (both) | 1. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op query -Command h1-benign-query -RunId h1-f4-pipe -NoToken` 2. `& "$fx\scripts\Send-H1HttpRequest.ps1" -Route /query -Command h1-benign-query -RunId h1-f4-http -WrongToken` 3. `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.log" -Pattern 'h1-f4-'` | "No tagged line". The pipe answer is `unauthorized` "missing or invalid token" with no ack. HTTP answers 401. |
| H1-F5 (both) | `-RunId h1-f5-a` then at once `-RunId h1-f5-b` (pipe, `h1-benign-query`). Then `Select-String ... -Pattern 'h1-f5-'` | "No line from run 2 carries run 1's id" |
| H1-F6 (both) | 1. Build the real core: `Set-Location $repo; rvtharness reload-core` 2. `& "$fx\scripts\Send-H1PipeRequest.ps1" -Op core-reload -RealCore -RunId h1-f6` 3. `Select-String ... -Pattern 'h1-f6'` | "The Start/Stop lines of the new core are tagged (expected)" |

- **If it differs:** capture the matching lines. Never paste a token, and the scripts never print one.
  Finding `H1F-F<n>-m`.
- **Cleanup for F3:** If `status` shows `Gate: OPEN`, click the gate toggle, then `rvtharness preview --clear`.

## 6. End of session

1. Restore the real core: `Set-Location $repo; rvtharness reload-core`. Check `rvtharness status` for no
   `h1Fixture` note.
2. `rvtharness preview --clear`. If `status` shows `Gate: OPEN`, click the gate toggle. If the guard was lifted, click the Save/Sync toggle again to re-arm
   it.
3. Close the throwaway model **without saving**.
4. Remove the custom extension folder from pyRevit settings.
5. Close Revit. Then `Remove-Item -Recurse -Force "$env:TEMP\rvth-h1"`.
6. Restore the stashed add-in manifests (H1-G4).

## 7. What could not be verified offline

None of these items has been run in Revit. Treat each as a question the run answers:

- **pyRevit:**
  - extension loading without `bundle.yaml`
  - `__persistentengine__` keeping the D12 delegate alive
  - `clr.AddReference` of the loaded shim
  - the IronPython ref-parameter call form used by `open-gate-command` and `lift-guard`
  - CPython-engine delegate marshalling (H1-D5)
- **H1-D9:** `Assembly.LoadFile` of a byte copy yields a second, non-live copy, and the copy's log line
  location.
- **H1-C9 and H1-C19:** the P/Invoke message pump processing ribbon clicks.
- **H1-D15 and H1-D16 (Revit 2024):** finalizer timing.
- **H1-D12.23:** the PostCommand id format, and whether the API can post an external ribbon command.
- **The H1-C13, H1-C19, H1-C21 and H1-D16 preview path:** whether a compiled preview impl sent by
  `Send-H1PipeRequest.ps1 -Op preview` registers an option the same way a CLI snippet preview does.
- **H1-D12.27 and other preview use under the throwaway core:** whether the pending change survives a core
  swap.
- **H1-A23:** whether http.sys passes the raw-byte target to the shim at all.
- **H1-A12:** whether `run --pipe` with `--revit-version 2024` reaches the connect step with no session
  stamp for the fake pid. If it exits earlier, with any exit code other than 3, record the text. The
  squatter's byte count is still the proof.
