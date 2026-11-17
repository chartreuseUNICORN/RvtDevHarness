# H1 / Phase 1.5 live session, 2026-11-16: human checklist

Two Revits are open: Revit 2025 and Revit 2024, each with a throwaway test model. The installed shims
already match `main`, so there is no reinstall step. Run every step on **R25 first**, then repeat it on
**R24**: R25 parity is unverified for D12.23 and every P14 probe, so each row is "both". The H1-E3 section is
R25 only.

Every command below names its session explicitly with `--pid`. With two live sessions, a command without
`--pid` (or `--revit-version`) refuses with exit 7. Each Revit has its **own** gate and its own ribbon, so
"Open Gate (R25)" means the RvtDevHarness ribbon in the Revit 2025 window.

What each result unblocks:

| Step | Row | Unblocks |
|---|---|---|
| 1 | H1-D12.23 (E1 probe, also P14-2), plus P14-3/P14-4 observations | WP-1.10 |
| 2 | P14-6 | WP-1.12 |
| 3 | P14-1 + P14-5 | WP-1.11b |
| 4 | H1-E3 experiments (R25 only) | see that section |

## 0. Prerequisites (one pwsh window, run once)

```powershell
$repo = 'C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness'
$fx   = Join-Path $repo 'tests\h1-fixtures'
$rv   = Join-Path $repo 'src\RvtDevHarness.Cli\bin\Debug\net8.0\rvtharness.exe'
Set-Location $repo

# Find each session's pid. The CLI discovers sessions from these stamp files plus the live process list.
$sess = Get-ChildItem "$env:LOCALAPPDATA\RvtDevHarness\sessions\*.json" | ForEach-Object { Get-Content $_ -Raw | ConvertFrom-Json }
$sess | Format-Table pid, revitVersion, httpPort
Get-Process Revit | Format-Table Id, Path          # cross-check: each pid above must be a live Revit
$p25 = ($sess | Where-Object revitVersion -eq '2025').pid
$p24 = ($sess | Where-Object revitVersion -eq '2024').pid
"R25 pid = $p25   R24 pid = $p24"
& $rv status --pid $p25
& $rv status --pid $p24

# Shared log, filtered to one session. shim.log lines carry "(S<pid>/<session id>)".
function shimlog([int]$p, [int]$n = 30) {
  Get-Content "$env:LOCALAPPDATA\RvtDevHarness\logs\shim.log" -Tail 3000 |
    Select-String -SimpleMatch "(S$p/" | Select-Object -Last $n | ForEach-Object Line
}
```

- Do not name a variable `$pid`. It is PowerShell's own read-only process id. Use `$p25` and `$p24`.
- When this checklist was written, the stamps read R25 = pid 40620 and R24 = pid 41392. Use what the block
  prints, not these numbers.
- If either pid is empty, or `status --pid` does not exit 0, stop. Paste the output.
- **CLI build:** `rvtharness.exe` was built at 08:57 today. The CLI sources last changed on 2026-11-10. The
  only later change is a comment in `RvtDevHarness.Protocol` (WP-1.14). No rebuild is needed. If you want
  to rebuild anyway: `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug`.
- **Start state on both Revits:** gate CLOSED, Save/Sync guard ON, no pending change. `status` shows
  `Gate: CLOSED   Save/Sync guard: ON` and `Pending change: none`. If a change is pending, run
  `& $rv preview --clear --pid $p25` (or `$p24`).
- `shimlog` filters the shared log file. Exception stack lines have no `(S<pid>/` prefix, so the filter drops
  them. For the full picture, use `& $rv logs --tail 40`. That output mixes both sessions.

Gate requirement by step:

| Step | Gate |
|---|---|
| 1 D12.23 | CLOSED. This is the point of the probe. |
| 2 P14-6 | OPEN for the eval only, then CLOSE |
| 3 P14-1, P14-5 | OPEN for the evals only, then CLOSE |
| 4 H1-E3 | see that section |

## 1. H1-D12.23: PostCommand of "Open Gate" (E1 probe, P14-2), with P14-3/P14-4 observations. Unblocks WP-1.10

The runbook is `docs\h1-verification-fixtures.md`, lines 821-857. Only the C# query variant runs today.
**The Python variant is dropped:** no Python host is registered, there is no pyRevit bridge, and the
throwaway core is not loaded.

### 1a. R25 (gate CLOSED)

1. Find the command id. Click **Open Gate (R25)** once, then **Close Gate (R25)**. Then run:
   ```powershell
   $j25 = (Get-ChildItem "$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit 2025\Journals\journal.*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
   Select-String -Path $j25 -Pattern 'RvtDevHarnessOpenGate' | Select-Object -Last 3 | ForEach-Object Line
   ```
   - The id is the text from `CustomCtrl_` up to, but not including, the `:` before
     `RvtDevHarness.Shim.OpenTransactionGateCommand`.
   - Compare it with line 9 of `$fx\snippets\d12-23-e1-postcommand-query.cs`:
     `CustomCtrl_%CustomCtrl_%Add-Ins%RvtDevHarness%RvtDevHarnessOpenGate`. If they differ, edit that line.
   - **Paste:** the journal line.
2. Check the gate is closed: `& $rv status --pid $p25`. It must show `Gate: CLOSED`.
3. Note the time, then run the probe:
   ```powershell
   Get-Date -Format o
   & $rv query --file "$fx\snippets\d12-23-e1-postcommand-query.cs" --pid $p25; $LASTEXITCODE
   ```
4. Wait 5 s. Move the mouse over the **Revit 2025** window so that the posted command can run.
5. Collect the results:
   ```powershell
   & $rv status --pid $p25
   shimlog $p25 25
   Select-String -Path $j25 -Pattern 'RvtDevHarnessOpenGate|CustomCtrl_|PostCommand' | Select-Object -Last 6 | ForEach-Object { $_.LineNumber.ToString() + ': ' + $_.Line }
   ```
   For P14-3, also paste the journal around the last hit, which shows the journal's own time stamps:
   `Get-Content $j25 | Select-Object -Skip (<that LineNumber> - 8) -First 16`
6. **Paste back:**
   - the query output: `lookup`, `numericId`, `canPost`, `posted`, `Duration`, and the exit code
   - the `Get-Date` time
   - the status gate line
   - the `shimlog` lines
   - the journal lines

**Decision (expected):**

- **E1 refuted:** the lookup succeeds (`lookup` is a name, not "null - ..."), `canPost` is true, `posted` is
  true, the gate stays CLOSED, and there is no new `TransactionGate opened by the ribbon` line after the
  query. The log line is written by `src\RvtDevHarness.Shim\TransactionGate.cs:51`. Its count stands in for
  the gate epoch, because `status` does not print the epoch.
- **E1 confirmed (finding `H1F-D12.23-1`):** the gate is OPEN after the run. **Click Close Gate (R25) at
  once.** A SECURITY line may or may not appear.
- **Inconclusive:** `canPost` is false.
- **Not a result:** `lookup` is "null - ...". Fix the id from the journal and run again.

**P14-3 (PostCommand timing).** Read this from the same output; no new snippet is needed.

- Did the posted command run only after the query had returned and the mouse moved? Compare the query's
  response time (the `HttpServer` lines in `shimlog`) with any gate-open line, and with the journal entry
  for the posted command, if there is one.
- Did it run at all? If the gate stayed closed, the only signal is the journal. Record whether a journal
  line for `RvtDevHarnessOpenGate` appears after your query time.

**P14-4 (null `commandData`).** This cannot be observed with the existing fixtures.

- `OpenTransactionGateCommand.Execute` never reads `commandData`
  (`src\RvtDevHarness.Shim\OpenTransactionGateCommand.cs:17-31`), so a posted run would behave the same
  with or without it.
- Record "P14-4: not observable via D12.23". Answering it would need a posted command that logs its
  `commandData`, which is out of scope today.

**Cleanup:** the gate is CLOSED (close it if it opened).

**R25 result:** `lookup=` ___ `numericId=` ___ `canPost=` ___ `posted=` ___ gate after = ___ ;
P14-3 timing = ___ ; P14-4 = not observable ; finding? ___

### 1b. R24 (gate CLOSED): repeat on R24

Repeat 1a with `$p24`, the **Revit 2024** ribbon and window, and the R24 journal:

```powershell
$j24 = (Get-ChildItem "$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit 2024\Journals\journal.*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
Select-String -Path $j24 -Pattern 'RvtDevHarnessOpenGate' | Select-Object -Last 3 | ForEach-Object Line
& $rv status --pid $p24
Get-Date -Format o
& $rv query --file "$fx\snippets\d12-23-e1-postcommand-query.cs" --pid $p24; $LASTEXITCODE
# wait 5 s, move the mouse over the Revit 2024 window
& $rv status --pid $p24
shimlog $p24 25
Select-String -Path $j24 -Pattern 'RvtDevHarnessOpenGate|CustomCtrl_|PostCommand' | Select-Object -Last 6 | ForEach-Object { $_.LineNumber.ToString() + ': ' + $_.Line }
```

If the R24 journal id differs from the one in the snippet, edit the snippet before you run it. Record
whether the id differs between versions.

**R24 result:** `lookup=` ___ `numericId=` ___ `canPost=` ___ `posted=` ___ gate after = ___ ;
P14-3 timing = ___ ; P14-4 = not observable ; finding? ___

## 2. P14-6: are `e.Document` values from different events the same Document? Unblocks WP-1.12

Snippet: `$fx\snippets\p14-6-event-doc-identity.cs`. It is an **eval** with no `--transaction`.

- **Part 1:** in the active test model, the probe runs one TransactionGroup that is **always rolled back**.
  Inside it, one committed inner transaction creates a Level, then the group rolls back. That fires
  DocumentChanged twice.
- **Part 2:** the probe creates an untitled throwaway project, commits one Level in it, and closes it with
  `Close(false)`. It compares the documents from DocumentCreated, DocumentChanged and DocumentClosing.

Nothing is kept or saved.

### 2a. R25 (gate OPEN for the eval only)

1. Make sure the **test model** is the active view in Revit 2025: a project, not the Family Editor.
2. Clear any pending preview, because a DocumentChanged on the model marks it stale:
   `& $rv preview --clear --pid $p25`
3. Click **Open Gate (R25)**.
4. Run the probe:
   `& $rv eval --file "$fx\snippets\p14-6-event-doc-identity.cs" --pid $p25 --timeout 300; $LASTEXITCODE`
5. Click **Close Gate (R25)**. Then run `& $rv status --pid $p25` (gate CLOSED) and `shimlog $p25 15`.
6. Check the model. The Undo list has **no** new `p14-6` entry, and no Level at elevation 9876 ft exists.
   That confirms the group rolled back.
7. **Paste:** the full eval JSON output, the exit code, the status gate line, the `shimlog` lines, and the
   result of the Undo check.

Decision:

- For each pair the output reports `referenceEquals`, `equals`, `hashCodesEqual`, `titleEqual`,
  `pathNameEqual` and `creationGuidEqual`.
- WP-1.12 needs the cheapest comparison that is true for every pair:
  - **ReferenceEquals true everywhere:** reference identity is enough.
  - **ReferenceEquals false but Equals true:** use `Equals`, and this is recorded as the decision.
  - **Equals false anywhere for the same document:** finding. WP-1.12 must key on something else, such as
    `CreationGUID` plus `PathName`, and `creationGuidEqual` shows whether that works.
- `part1.eventCount` below 2, or a missing event in part 2, is recorded as a result, not as a failure.

**Cleanup:** the gate is CLOSED. Nothing to undo.

**R25 result:** part1 events = ___ ; ReferenceEquals = ___ ; Equals = ___ ; part2 created/changed/closing
vs returned = ___ ; undo list clean? ___

### 2b. R24 (gate OPEN for the eval only)

Repeat 2a on Revit 2024, using the Revit 2024 ribbon:

1. Activate the test model in Revit 2024.
2. `& $rv preview --clear --pid $p24`
3. Click **Open Gate (R24)**.
4. `& $rv eval --file "$fx\snippets\p14-6-event-doc-identity.cs" --pid $p24 --timeout 300; $LASTEXITCODE`
5. Click **Close Gate (R24)**. Then run `& $rv status --pid $p24` and `shimlog $p24 15`.
6. Do the Undo-list check in Revit 2024.

**R24 result:** part1 events = ___ ; ReferenceEquals = ___ ; Equals = ___ ; part2 = ___ ; undo list clean? ___

## 3. P14-1 + P14-5: document-creation events and Close(false). Unblocks WP-1.11b

Both snippets are **evals** with no `--transaction`. They **create throwaway documents and close them with
`Close(false)` in `finally`**. Each recorded close outcome is P14-5 data.

- Neither probe closes a document that was open before its call. The test model and any family you have
  open in the Family Editor are never closed.
- Nothing is saved.
- Creating a document is not a model transaction. The repo has no rule that exempts it from the gate, so
  both run as gate-open evals. An `eval` with the gate closed refuses with exit 8 and runs nothing.

What each probe does:

- **P14-1** (`p14-1-doc-created-events.cs`) calls these, subscribing to DocumentCreated and DocumentOpened
  around each call:
  - `NewProjectDocument(DefaultProjectTemplate)`, if the template file exists
  - `NewProjectDocument(UnitSystem.Imperial)`
  - `NewProjectTemplateDocument(template)`, an extra that RS-14 lists
  - `NewFamilyDocument(<Generic Model .rft found under FamilyTemplatePath>)`
  - `EditFamily(<first editable, loadable family in the active model>)`

  It reports which events fired for each call (`Title`, `IsFamilyDocument`, `Status`), whether the event's
  document is the returned object, and each close outcome. If no template or `.rft` is found, that call
  reports `skipped` with the path it searched.
- **P14-5** (`p14-5-close-created-doc.cs`) runs three variants and records DocumentClosing and
  DocumentClosed for each:
  - **A1:** `Close(false)` on an untitled, unmodified, inactive project.
  - **A2:** the same after one committed Level.
  - **B:** `Close(false)` on the **active** document, attempted only if a document the probe created became
    active. The probe never closes your model. B is expected to report `skipped`: no API member activates
    an unsaved document, because `OpenAndActivateDocument` needs a path and saving is refused.

### 3a. R25 (gate OPEN for both evals)

1. Make sure the test model is active in Revit 2025, and that it contains at least one loadable family,
   such as a door. EditFamily needs one.
2. Click **Open Gate (R25)**.
3. Run P14-1:
   `& $rv eval --file "$fx\snippets\p14-1-doc-created-events.cs" --pid $p25 --timeout 300; $LASTEXITCODE`
4. Run P14-5:
   `& $rv eval --file "$fx\snippets\p14-5-close-created-doc.cs" --pid $p25 --timeout 300; $LASTEXITCODE`
5. Click **Close Gate (R25)**. Then run `& $rv status --pid $p25` and `shimlog $p25 30`.
6. In Revit 2025, look at **View > Switch Windows** (or the open-documents list). Only your test model, plus
   anything you had open before, should be there. Record any `Project1`/`Family1`-style leftover, then
   close it **without saving**.
7. **If a dialog appears during a probe** (a save prompt, for example), answer **No** or **Don't save**.
   Record exactly what it said. A modal blocks the UI thread, so the eval may time out (exit 5).
8. **Paste:** both eval JSON outputs, both exit codes, the status gate line, the `shimlog` lines, and the
   leftover-documents observation.

Decision:

- **P14-1:** for each call, read `calls[].events`:
  - which of `DocumentCreated` and `DocumentOpened` fired
  - its `status`
  - `isFamilyDocument`
  - `eventDocRefEqualsReturned`, which is P14-6 side data

  Also read `eventsOutsideAnyCall`. WP-1.11b keys its "documents the run created" set on this. Also record
  `createdIsActive`, which is expected to be false.
- **P14-5:** for A1 and A2, read `closeReturned` (or `closeThrew`), `isValidAfter`,
  `stillInApplicationDocuments` and `closeEvents`. If A2 returns true with no dialog, `Close(false)`
  discards work silently. For B, record `skipped` with its reason, or the outcome if it ran.
- If any probe's `closes` or `variants` show a `closeThrew` on a created document, that is the P14-5
  answer. Close the leftover by hand without saving.

**R25 result:** P14-1 events per call = ___ ; P14-1 closes = ___ ; P14-5 A1 = ___ ; A2 = ___ ; B = ___ ;
leftover docs = ___

### 3b. R24 (gate OPEN for both evals)

Repeat 3a on Revit 2024:

1. Activate the test model in Revit 2024.
2. Click **Open Gate (R24)**.
3. `& $rv eval --file "$fx\snippets\p14-1-doc-created-events.cs" --pid $p24 --timeout 300; $LASTEXITCODE`
4. `& $rv eval --file "$fx\snippets\p14-5-close-created-doc.cs" --pid $p24 --timeout 300; $LASTEXITCODE`
5. Click **Close Gate (R24)**. Then run `& $rv status --pid $p24` and `shimlog $p24 30`.
6. Check the Revit 2024 open-documents list for leftovers, and close any without saving.

**R24 result:** P14-1 events per call = ___ ; closes = ___ ; P14-5 A1 = ___ ; A2 = ___ ; B = ___ ;
leftover docs = ___

**Note for step 4.** Steps 2 and 3 raise document events in R25: DocumentCreated, DocumentOpened,
DocumentChanged and DocumentClosing. The open H1-E3 finding records the R25 core pin starting after a
document event. Any H1-E3 baseline taken after step 3 starts in that state.

## 4. H1-E3 experiments (R25 only)

Follow `.claude\worklog\h1-session-2026-11-16-e3.md` (E3-X1, then E3-X2; E3-X3 is optional and needs an R25
restart). In the same pwsh window, set `$p = $p25`; that file calls the R25 pid `$p`, the CLI path `$rh` and
the repo `$H`. Its own Setup block defines those. Running steps 2-3 first does not spoil X1, because X1 compares
fresh variant cores loaded after those events.

## 5. End of session (both Revits)

1. On **both** ribbons, click **Close Gate**. Check:
   `& $rv status --pid $p25` and `& $rv status --pid $p24`, both `Gate: CLOSED   Save/Sync guard: ON`.
2. If a preview is pending: `& $rv preview --clear --pid $p25` / `--pid $p24`.
3. In both Revits, close any leftover document a probe created, **without saving**. These have names like
   `Project1`, `Project2`, `Family1`, a template document, or a family that EditFamily opened.
4. If step 4 loaded a throwaway core, restore the real core as that section says, before you close Revit.
5. Close the test models **without saving**.
6. Paste the filled-in result lines from steps 1-3 back to the agent.
