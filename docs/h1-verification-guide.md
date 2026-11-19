# H1 live-verification guide (Phase 1, branch `feat/kernel-v3`)

This guide turns the terse H1 checklist in `docs\agent-loop-design.md` §9 into steps you can copy and run.
It covers every §9 row that needs no purpose-built test code. The rows that need code (throwaway impls,
throwaway cores, pyRevit delegates, hand-built pipe requests) are in `docs\h1-verification-fixtures.md`;
section 1.4 lists them.

No row has been run. Every "Expected" below quotes an audit or the §9 checklist; where an audit says
"record" or "UNVERIFIED", this guide says so. Where this guide adds a detail taken from source code (an exact
log line or error message), it says "from source".

Record results in the §9.8 table of `docs\agent-loop-design.md` and summary rows in its §3 log (section 7).

## 1. What H1 is

### 1.1 What it proves

Phase 1 (session token, MCP bearer, rails, Python sandbox wiring, app-event relay, run-scope logging) is
implemented, unit-tested and audited, but nothing has run inside a live Revit. H1 checks the parts that only a
live Revit can show:

- the token file, the HTTP and pipe authentication and the request filters on the real listener (group A);
- the MCP server's bearer check and the stdio bridge in real clients (group B);
- the gate, guard, loader and Accept paths with the real kernel (group C);
- the Python bridge liveness at startup and shutdown (group D);
- the app-event relay against real Revit events (group E);
- no token in any log, and the token file removed at exit (group G).

### 1.2 Time estimate

| Part | Revit 2024 | Revit 2025 repeat |
|---|---|---|
| Step 0 (stash, build, install, start) | 30-45 min | 20-30 min |
| Group A (token, HTTP, pipe) | 60-75 min | 30 min |
| Group B (MCP server and bridge) | 40-50 min | not repeated |
| Group C (rails, loader) | 25-35 min | 20 min |
| Group D (Python bridge, no-code rows) | 10 min | 5 min |
| Group E (app-event relay) | 25-30 min | 25 min |
| Group G (closing checks) | 10-15 min | 10 min |
| Optional and elevated rows (A11, A14, A22) | 45-60 min | included in A11 |

Total: about 3.5 h for the minimum pass on 2024, plus about 2 h for the 2025 repeat. The fixtures file adds its
own time.

### 1.3 Minimum pass and full pass

The audits do not define a merge gate. The split below is this guide's proposal; override it if you want.

- **Minimum pass** (before the branch is merged): every non-optional row of this guide on Revit 2024, plus the
  rows flagged **both** on Revit 2025 (section 6), EXCEPT H1-A11. In addition, four fixture rows are conditions
  named by the audits and belong to the minimum: H1-A12 (WP-1.3a re-audit: R3/M8 were accepted "on the
  condition that H1-a runs"; WP-1.9d: "still the only behavioural proof of the cross-user control"), and
  H1-D10, H1-D13, H1-D14 (WP-1.9b closes 1.5c F3 and 1.6b F1 "conditional on H1-D10, H1-D13, H1-D14").
- **Full pass**: the minimum, plus H1-A11 (the elevation matrix: the audits call it an open question to
  record, 1.2b G2), the optional rows H1-A14 and H1-A22, and every row of the fixtures file.

Optional rows in this guide: H1-A14, H1-A22.

### 1.4 Rows covered in `docs\h1-verification-fixtures.md`

These rows need purpose-built code. They are not described here.

| Group | Row ids |
|---|---|
| A | H1-A10, H1-A12, H1-A20, H1-A23 (raw-byte target only; the `curl.exe` part is in this guide) |
| C | H1-C3, H1-C5, H1-C7, H1-C8, H1-C9, H1-C12, H1-C13, H1-C14, H1-C15, H1-C16, H1-C17, H1-C18, H1-C19, H1-C20, H1-C21 |
| D | H1-D2, H1-D3, H1-D4, H1-D5, H1-D8, H1-D9, H1-D10, H1-D12 (all sub-rows, H1-D12.1 to H1-D12.27), H1-D13, H1-D14, H1-D15, H1-D16, H1-D17 |
| E | H1-E8, H1-E9, H1-E10 |
| F | H1-F1, H1-F2, H1-F3, H1-F4, H1-F5, H1-F6 (all need a hand-built request carrying `runId`) |

### 1.5 Suggested order (Revit 2024)

Several rows need a Revit restart. This order keeps restarts to four.

| Revit session | Rows |
|---|---|
| Session 1 | Step 0; H1-A1 to H1-A7, H1-A9, H1-A13, H1-A15 to H1-A19, H1-A21, H1-A23, H1-A24; H1-B1 to H1-B6, H1-B8 to H1-B10; H1-C1, H1-C2, H1-C4, H1-C10, H1-C11 (first half), H1-C22; H1-D1, H1-D7; H1-E3 to H1-E6; H1-A8 last (renames the token file); optionally H1-A14. Close Revit with a document open: H1-C11 (second half), H1-D6 (first close), H1-E2, H1-E7, H1-G2, H1-C6 |
| Session 2 | H1-B7 (client stays open), H1-E1 (autoload from `last-core.json`), H1-D6 (reopen), H1-G1 |
| Session 3 (optional) | H1-A22 (token publication forced to fail) |
| Session 4 (optional) | Restore after H1-A22; H1-A11 elevation matrix (also on Revit 2025) |

Then the Revit 2025 repeat (section 6) and the wrap-up (section 7, includes H1-G3 and H1-G4).

## 2. Safety and ground rules

- **Disposable model.** For every row flagged **G** (gate) or **S** (save guard), work in a disposable model:
  File > New > Project from the default template, never saved. Never open a production model during H1.
- **Gate.** Rows flagged **G** need the gate open. Only you open it: ribbon Add-Ins > RvtDevHarness >
  **Open Gate**. Click **Close Gate** as soon as the row is done. Before the next row, `rvtharness status` must
  print `Gate: CLOSED`. Since the ribbon UI cleanup there is ONE gate toggle button (label `Gate CLOSED` with an
  empty circle, or `Gate OPEN` with a green circle). In this guide, **Open Gate** means "click the toggle while it
  reads `Gate CLOSED`" (guarded exactly as before: a run-posted click is refused) and **Close Gate** means "click
  it while it reads `Gate OPEN`" (never refused). The button id is still `RvtDevHarnessOpenGate`.
- **Save guard.** Rows flagged **S** need the **Save/Sync toggle** lifted (it reads ALLOWED). Click it again to re-arm as soon as the row is
  done; `rvtharness status` must print `Save/Sync guard: ON` before you continue. Do not save anything while it
  is lifted unless the row asks for it.
- **Token.** The token is a 64-character hex secret in `sessions\<pid>.token`. Never print it, never paste it
  into a chat (including to the agent), never commit it, never put it in a file other than the one the shim
  writes. The commands below read it into `$tok` and use it only as `$tok`. Do not run `curl.exe -v`,
  `--trace` or `--trace-ascii` with a token header: they print the header. Do not type `$tok` alone at the
  prompt. The pwsh history stores the text `$tok`, not its value.
- **Renamed files.** H1-A8 and H1-B8 rename the token file; H1-A22 changes the sessions folder ACL. Each row
  has a restore step. Restore before you close Revit or start the next row.
- **No workarounds.** No command in this guide opens the gate, lifts the guard or bypasses a rail. If a row
  seems to need that, stop and report.
- **One Revit at a time.** With two Revit sessions open every CLI verb exits 7. Close one first.
- **Failures.** Section 7.4 lists which failures stop the run and which you record and continue.

## 3. Step 0: setup

Do Step 0 with every Revit closed. All commands are PowerShell 7.3 or later (`pwsh`). The CLI is not on PATH;
Step 0 builds it and section 4 defines an `rvtharness` function that runs the built copy from the repo root.

**0.1 Check that nothing is running.** Both commands must print nothing.

```powershell
Get-Process -Name Revit -ErrorAction SilentlyContinue
Get-Process -Name RvtDevHarness.Mcp -ErrorAction SilentlyContinue
```

If `RvtDevHarness.Mcp` is listed: quit Claude Desktop fully (tray icon > Quit, not only the window) and close
every Claude Code session that has the `rvtharness` MCP server open, then check again.

**0.2 Check the branch.** The 1.9a and 1.9b rows need commits `1c69d68` and `84fa770` or later.

```powershell
$repo = 'C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness'
git -C $repo branch --show-current
git -C $repo log --oneline -1
git -C $repo merge-base --is-ancestor 84fa770 HEAD; "contains 84fa770: $($LASTEXITCODE -eq 0)"
git -C $repo merge-base --is-ancestor 1c69d68 HEAD; "contains 1c69d68: $($LASTEXITCODE -eq 0)"
git -C $repo status --short
```

Expected: branch `feat/kernel-v3`, both `True`, and no uncommitted source changes.

**0.3 Stash unrelated add-in manifests** (skill "Add-in manifest stash"). Revit reads manifests only at
startup, so do this before starting Revit.

```powershell
$V = '2024'
$A = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$V"
$stash = Join-Path $A '_inactive'
New-Item -ItemType Directory -Force -Path $stash | Out-Null
# Shared-assembly conflicts: any DLL name that appears under two add-in folders.
Get-ChildItem -Path "$A\*\*.dll" -File | Group-Object Name | Where-Object Count -gt 1 | Select-Object Name, Count
# Manifests already stashed by an earlier session (left alone).
$already = @(Get-ChildItem -Path "$stash\*.addin" -File -ErrorAction SilentlyContinue | ForEach-Object Name)
# FILES only; keep the shim and the ricaun RevitTest listener manifests.
$keep = '^(RvtDevHarness\.Shim\.addin|.*RevitTest.*\.addin)$'
$toMove = @(Get-ChildItem -Path "$A\*.addin" -File | Where-Object { $_.Name -notmatch $keep })
$toMove | Select-Object Name
```

Check the printed list: only `.addin` files, none of them `RvtDevHarness.Shim.addin` or a `*RevitTest*.addin`.
Every add-in that carries a duplicated DLL from the first listing must be in the list. Then move them and log
what this session stashed:

```powershell
$toMove | Move-Item -Destination $stash
$line = "stashed by H1 $(Get-Date -Format o): $(($toMove | ForEach-Object Name) -join ', ')"
Add-Content -LiteralPath (Join-Path $stash '_stash-log.txt') -Value $line
Add-Content -LiteralPath (Join-Path $stash '_stash-log.txt') -Value "already present: $($already -join ', ')"
"stashed $($toMove.Count) manifest(s) to $stash"
```

**0.4 Build.** Shim, Core and the sample add-in per Revit configuration; CLI and MCP as plain Debug.

```powershell
dotnet build "$repo\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj" -c 'Debug R24'
dotnet build "$repo\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj" -c 'Debug R24'
dotnet build "$repo\samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj" -c 'Debug R24' -p:SkipAddinDeploy=true
dotnet build "$repo\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj" -c Debug
dotnet build "$repo\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj" -c Debug
dotnet build "$repo\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj" -c "Debug R24" -p:SkipAddinDeploy=true
```

Each must end with `Build succeeded` and `0 Error(s)`.

**0.5 Load the helpers without a session** (section 4 explains the script), then install the shim and the MCP
server. `install-shim` refuses while any Revit runs; `install-mcp` refuses while `RvtDevHarness.Mcp` runs.

```powershell
. "$repo\scripts\h1\Set-H1Session.ps1" -NoSession
rvtharness install-shim --revit-version 2024; "install-shim exit=$LASTEXITCODE"
rvtharness install-mcp; "install-mcp exit=$LASTEXITCODE"
```

Expected: both exit 0. `install-shim` prints `Core: <source> -> <deployed> (stamp <s>)` (skill).

**0.6 Check `mcp.json`** (needed for every B row). It must hold a top-level `repo` and an `allowedRepos` array
that contains this repo (H0.0). It holds no secret.

```powershell
Get-Content -LiteralPath "$env:LOCALAPPDATA\RvtDevHarness\mcp.json"
```

If `repo` or `allowedRepos` is missing, add them by hand before starting Revit (the `repo` key is read only at
Revit startup).

**0.7 Install the ricaun RevitTest listener manifest** (needed for H1-A17). It must be present when Revit starts.

```powershell
& "$repo\scripts\ensure-revittest-app.ps1"
```

**0.8 Start Revit 2024** yourself, approve the add-in security dialog for RvtDevHarness, wait for the ribbon,
and create the disposable model (File > New > Project, default template, do not save). The ribbon tab
Add-Ins shows a panel RvtDevHarness with: Re-run last, Gate CLOSED (empty circle), Save/Sync BLOCKED (empty circle),
MCP Server (OFF, empty circle; NOT INSTALLED or N/A also show the empty circle). The four Accept/Reject/Prev/Next
buttons are hidden: they appear only while a change is pending and the preview options bar is not showing it.

**0.9 First smoke check.** Load the session (section 4) and run `status`.

```powershell
. "$repo\scripts\h1\Set-H1Session.ps1"
rvtharness status; "exit=$LASTEXITCODE"
```

A healthy output (from `StatusCommand.cs`; values vary):

```text
Revit sessions with a shim pipe: 1
  pid 12345, Revit 2024, shim <version>, canConstructCommandData=True, http=51100
Selected session: pid 12345, Revit 2024, shim <version>, canConstructCommandData=True, http=51100
Gate: CLOSED   Save/Sync guard: ON
Pending change: none
Core: loaded  <assembly path>  stamp <stamp>  contract v3  alcLeaks 0
  <core status lines>
Status: <discovery message>
Exit code: 0
hotreload.json: <repo>\hotreload.json (valid)
```

What matters: exit 0, one session, `http=` a port (not `none`), `Gate: CLOSED`, `Save/Sync guard: ON`, a
`Core: loaded` line, and NO `HTTP ping failed:` line. An `HTTP ping failed: ... minimal unauthenticated
reply ...` line means the token was not accepted: stop and report. `http=none` means the installed shim is not
this build: close Revit and repeat 0.5.

Warm the snippet build once (the first `query` pays a NuGet restore; H1-A13 needs a warm cache):

```powershell
rvtharness query 'doc == null ? "no document" : doc.Title'; "exit=$LASTEXITCODE"
```

Expected: the document title, `Canary OK`, exit 0.

## 4. Session variables

`scripts\h1\Set-H1Session.ps1` sets the variables and helpers every later command uses. Dot-source it once per
Revit session (after every Revit start, because the pid, ports and token change):

```powershell
. 'C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\h1\Set-H1Session.ps1'
```

With two Revit processes, pass the pid: `-RevitPid 12345`. With `-NoSession` it loads paths and helpers only.

It prints `revitPid=... revitVersion=... httpPort=... mcpPort=...` and `token: loaded (64 lower-case hex
characters, not shown)`. It never prints the token, never sets `RVTHARNESS_TOKEN` and writes no file.

| Variable or helper | Value | Verified in |
|---|---|---|
| `$repo` | repo root (two folders above the script) | |
| `$rvtExe` | `src\RvtDevHarness.Cli\bin\Debug\net8.0\rvtharness.exe` | `RvtDevHarness.Cli.csproj` (`AssemblyName` rvtharness, net8.0) |
| `$sessionDir` | `%LOCALAPPDATA%\RvtDevHarness\sessions` | `SessionStamp.SessionDir` |
| `$stampPath` | `$sessionDir\<pid>.json` | `SessionStamp.PathFor` |
| `$tokPath` | `$sessionDir\<pid>.token` | `SessionSecret.PathFor`, `SessionToken.FileNameFor` |
| `$httpPort`, `$mcpPort`, `$revitVersion` | stamp fields `httpPort`, `mcpPort`, `revitVersion` | `SessionStamp.Save` |
| `$tok` | token file content: exactly 64 lower-case hex bytes, no newline | `SessionSecret.Publish`, `SessionToken.ReadTokenFile` |
| `$logDir`, `$log`, `$clef` | `%LOCALAPPDATA%\RvtDevHarness\logs`, `shim.log`, `shim.clef` | `ShimLog.LogDir` |
| `$auditDir` | `%LOCALAPPDATA%\RvtDevHarness\audit` (MCP ledger `mcp-yyyyMMdd.ndjson`) | `McpAuditLog` |
| `rvtharness ...` | runs `$rvtExe` with the repo root as working directory | |
| `Update-H1McpPort` | re-reads `mcpPort` (0 until "MCP Server" is ON) | |
| `Set-H1LogMark` | remembers the current end of `shim.log` and `shim.clef` | |
| `Find-Log -Pattern P [-SimpleMatch] [-SinceMark] [-Clef] [-AllSessions] [-Last N]` | lines of this session (text lines carry `(S<pid>/`) matching P | `ShimLog.BuildTextLine` |
| `Test-H1TokenIn -Path ...` | counts exact token occurrences; prints file and line number only | |
| `Get-H1Journal` | the newest Revit journal for `$revitVersion` | skill troubleshooting table |

Two details are not verified: `Find-Log -Clef` filters on `"Session":<pid>` and assumes the CLEF writer puts no
space before the number other than whitespace the regex allows (from `ShimLog.BuildClefLine`, not seen in a live
file). The other fields and paths were read from source.

Snippets used by several rows. Paste this block once per pwsh window:

```powershell
# Read-only: the active document's title.
$qTitle = 'doc == null ? "no document" : doc.Title'
# Read-only: the number of walls in the active document.
$qWalls = 'doc == null ? -1 : new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount()'
# Model change (used with --transaction): one 20 ft wall on the first level.
$wall = 'var lvl = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().First(); Wall.Create(doc, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(20, 0, 0)), lvl.Id, false);'
# Gated but changes nothing (an eval is gated by its type, not by what it does).
$eTitle = 'result = doc == null ? "no document" : doc.Title;'
```

`Wall.Create(Document, Curve, ElementId, bool)`, `Line.CreateBound(XYZ, XYZ)` and
`FilteredElementCollector.OfClass`/`GetElementCount` were checked against the revit-api 2024 reference.

## 5. Rows

Each row: flags (G = gate, S = save guard, opt = optional, both = 2024 and 2025, R25 = 2025 only; unflagged
rows are Revit 2024 only), the steps, the expected result quoted from the audit or §9, what to capture if it
differs, and what to record in §9.8.

Before each row, run `Set-H1LogMark` so `Find-Log -SinceMark` shows only that row's lines.

### Group A: session token, HTTP and pipe

#### H1-A1: token file ACL

Flags: both.

```powershell
icacls $tokPath
```

Expected (1.2a audit): "one ACE and no `(I)`" (inheritance absent), readable by the current user only. The
output shows the path and one line such as `DOMAIN\user:(F)` with no `(I)`.

If it differs: copy the `icacls` output (it contains no token). Relates to 1.2a spec 9 and F8.

Record: §9.8 H1-A1, the ACE text and "no (I)" or what you saw.

#### H1-A2: no token gives 401

Flags: both.

```powershell
curl.exe -s -i -X POST -H 'Content-Type: application/json' -d '{}' "http://127.0.0.1:$httpPort/run"
curl.exe -s -i -X POST -H 'Content-Type: application/json' -d '{}' "http://127.0.0.1:$httpPort/query"
```

Expected (§9, 1.2a, 1.3a): 401 for both. From source (`HttpRouting.Evaluate`): the body is an error with code
`unauthorized` and message `missing or invalid X-RvtHarness-Token`.

If it differs: copy both responses. A 200 or any routed answer is a stop-and-report failure.

Record: §9.8 H1-A2, the two status codes.

#### H1-A3: any Origin gives 403

```powershell
curl.exe -s -i -X POST -H 'Origin: http://x' -H 'Content-Type: application/json' -d '{}' "http://127.0.0.1:$httpPort/run"
```

Expected (1.2a spec 9): 403. From source: message `cross-origin requests are refused`.

If it differs: copy the response.

Record: §9.8 H1-A3, the status code.

#### H1-A4: bad Host with a valid token gives 400

```powershell
curl.exe -s -i -X POST -H "Host: evil:$httpPort" -H "X-RvtHarness-Token: $tok" -H 'Content-Type: application/json' -d '{}' "http://127.0.0.1:$httpPort/run"
```

Expected (1.2a spec 9, 1.3a spec): 400. From source: message `bad Host header` (the Host check runs before the
token check).

If it differs: copy the response. Note (1.2a F5): an absolute-form request line makes http.sys replace the
Host; curl does not send that form here.

Record: §9.8 H1-A4, the status code.

#### H1-A5: valid token, wrong Content-Type gives 415

```powershell
curl.exe -s -i -X POST -H "X-RvtHarness-Token: $tok" -H 'Content-Type: text/plain' -d '{}' "http://127.0.0.1:$httpPort/run"
```

Expected (1.2a spec 9): 415. From source: message `Content-Type must be application/json`.

If it differs: copy the response.

Record: §9.8 H1-A5, the status code.

#### H1-A6: minimal and full ping

```powershell
curl.exe -s -i "http://127.0.0.1:$httpPort/ping"
curl.exe -s -i -H "X-RvtHarness-Token: $tok" "http://127.0.0.1:$httpPort/ping"
```

Expected (§9, 1.2a, 1.3b): without the token, only `{"ok":true,"v":2}`. With it, the full body with
`gateOpen`, `saveGuardActive`, `httpPort` and more.

If it differs: copy both bodies (neither contains the token; check that before pasting with
`(curl.exe -s -H "X-RvtHarness-Token: $tok" "http://127.0.0.1:$httpPort/ping").Contains($tok)`, which must be
`False`).

Record: §9.8 H1-A6, "minimal / full" or what you saw.

#### H1-A7: HEAD request gets no answer

```powershell
Set-H1LogMark
curl.exe -i -X HEAD --max-time 10 "http://127.0.0.1:$httpPort/ping"; "curl exit=$LASTEXITCODE"
Start-Sleep -Seconds 1
Find-Log -SinceMark -Pattern '\[ERR\]'
```

Expected (1.2a audit carry-forward, finding 1.2a F4): no answer (no `HTTP/1.` status line); curl ends with a
connection error. `shim.log` gains error entries ("two stack-trace log entries per request").

If it differs: an `HTTP/1.1` status line means the behaviour changed; copy it. This row confirms a known
follow-up (log flooding), so record and continue.

Record: §9.8 H1-A7, "no status line, N error entries".

#### H1-A8: tokenless requests give exit 10, 20 out of 20

Flags: both. Destructive to the session's token file: restore it at the end of the row.

1. Hide the token file and clear the environment fallback.

```powershell
Rename-Item -LiteralPath $tokPath -NewName "$revitPid.token.h1-renamed"
Remove-Item -Path Env:\RVTHARNESS_TOKEN -ErrorAction SilentlyContinue
Test-Path -LiteralPath $tokPath
```

The last line must print `False`.

2. `status` and one `query`, then 20 `query` runs and 20 pipe `run` runs.

```powershell
rvtharness status; "status exit=$LASTEXITCODE"
rvtharness query $qTitle; "query exit=$LASTEXITCODE"
$qCodes = foreach ($i in 1..20) { rvtharness query $qTitle *> $null; $LASTEXITCODE }
"query x20 exit codes: " + (($qCodes | Group-Object | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ', ')
$rCodes = foreach ($i in 1..20) { rvtharness run hello *> $null; $LASTEXITCODE }
"run x20 exit codes: " + (($rCodes | Group-Object | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ', ')
```

The `run hello` loop covers the pipe path that WP-1.2b (d) and WP-1.3a (c) ask for ("tokenless `rvtharness
run` gives `unauthorized` 20/20"); the `query` loop is the §9 wording. `hello` is gated, but with no token the
request is refused before the gate is read.

3. Restore the token file and check it.

```powershell
Rename-Item -LiteralPath "$tokPath.h1-renamed" -NewName "$revitPid.token"
Test-Path -LiteralPath $tokPath
rvtharness status; "status exit=$LASTEXITCODE"
```

`Test-Path` must print `True` and `status` must show no `HTTP ping failed:` line.

Expected (§9; 1.2b (d), 1.3a spec, 1.3b): each run exit 10 (`unauthorized`) with the lockstep message, 20/20;
`status` still exits 0 (decision 8.3) and prints the `httpPingProblem` text. From source: the lockstep message
starts `The shim rejected the session token (unauthorized).`, and `status` prints `HTTP ping failed: The shim on
port N answered /ping with the minimal unauthenticated reply (protocol v2): it did not accept the session
token.` followed by the lookup reason (`token file '...' not found`).

If it differs: any exit 5 is the reply-loss defect of WP-1.2b F1 (the CLI then prints `The shim closed the pipe
before sending a result.`); copy one full output of a failing run. Any exit 0 or 8 means a request was accepted
without a token: stop and report.

Record: §9.8 H1-A8, the two count lines and the `status` exit code.

#### H1-A9: everything works with the token present

Flags: both; the `run` and `eval` parts are **G**.

1. Ungated verbs (gate closed):

```powershell
Set-H1LogMark
rvtharness status; "status exit=$LASTEXITCODE"
rvtharness query $qTitle; "query exit=$LASTEXITCODE"
rvtharness preview $wall --transaction 'h1 preview wall' --label 'h1 wall'; "preview exit=$LASTEXITCODE"
rvtharness preview --clear; "preview --clear exit=$LASTEXITCODE"
rvtharness reload-core; "reload-core exit=$LASTEXITCODE"
```

After `preview` the light-blue overlay and the options bar appear; `preview --clear` removes them.

2. Gated verbs: click **Open Gate**, then:

```powershell
rvtharness run hello; "run exit=$LASTEXITCODE"
rvtharness eval $eTitle; "eval exit=$LASTEXITCODE"
```

Click **Close Gate**, then `rvtharness status` must show `Gate: CLOSED`.

Expected (1.3a spec, 1.8b H1-5): exit 0 each, same behaviour as before. The `preview` state in its output is
`awaiting-human`.

If it differs: copy the failing command's full output and `Find-Log -SinceMark -Pattern '\[ERR\]'`. An exit 10
here means the CLI and the shim are different builds (repeat Step 0.4 and 0.5).

Record: §9.8 H1-A9, the seven exit codes.

#### H1-A11: elevation matrix (record, do not assume)

Flags: R25 and R24. Not part of the minimum pass. Needs Revit started with "Run as administrator" for some
cells and an elevated pwsh ("Run as administrator") for others. In each pwsh window dot-source
`Set-H1Session.ps1` first.

With the gate closed, `rvtharness run hello` answers exit 8 (`gate-closed`) when the pipe connection and the
token are accepted, and exit 3 (`Could not connect to pipe ...`) when the client refuses the pipe.

| Cell | Revit | CLI shell | Expected (1.3a (a), 1.2b (c)) |
|---|---|---|---|
| 1 | 2024 normal | elevated | REFUSED, exit 3 |
| 2 | 2024 elevated | normal | record (1.2b (c): "also check a non-elevated CLI with `CurrentUserOnly` against an elevated R24 shim") |
| 3 | 2025 elevated | normal | REFUSED |
| 4 | 2025 elevated | elevated | record ("whether any elevated process is admitted") |
| 5 | either, normal | normal | connects (exit 8 with the gate closed) |

In each cell:

```powershell
. 'C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\h1\Set-H1Session.ps1'
Test-Path -LiteralPath "\\.\pipe\rvtharness.$revitPid"
rvtharness run hello; "run exit=$LASTEXITCODE"
```

The `Test-Path` line only shows that the pipe exists. Also run `icacls $tokPath` in cell 2 and cell 3 and note
the owner shown (1.2b G2: with elevated Revit the owner may become BUILTIN\Administrators).

If it differs: copy the `run` output per cell. Relates to 1.2b G2, 1.3a (a).

Record: §9.8 H1-A11, one exit code per cell (2024 cells in the 2024 column, 2025 cells in the 2025 column).

#### H1-A13: the CLI ignores HTTP_PROXY

Run the warm-up query of Step 0.9 first, so the snippet build needs no NuGet download.

```powershell
$cap = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$cap.Start()
$capPort = $cap.LocalEndpoint.Port
$env:HTTP_PROXY = "http://127.0.0.1:$capPort"
$env:HTTPS_PROXY = "http://127.0.0.1:$capPort"
$env:ALL_PROXY = "http://127.0.0.1:$capPort"
rvtharness status; "status exit=$LASTEXITCODE"
rvtharness query $qTitle; "query exit=$LASTEXITCODE"
"capture listener has a pending connection: $($cap.Pending())"
```

If the last line says `True`, read what connected (one line, no token is sent to a proxy by design):

```powershell
$c = $cap.AcceptTcpClient(); $c.ReceiveTimeout = 3000
([System.IO.StreamReader]::new($c.GetStream())).ReadLine()
$c.Dispose()
```

Clean up in every case:

```powershell
$cap.Stop()
Remove-Item -Path Env:\HTTP_PROXY, Env:\HTTPS_PROXY, Env:\ALL_PROXY -ErrorAction SilentlyContinue
```

Expected (1.3a (b)): both succeed directly; the capture listener sees 0 connections (`False`).

If it differs: a request line naming `127.0.0.1:<httpPort>` is a failure of the 1.3a F1 fix: stop and report. A
`CONNECT api.nuget.org:443` line comes from the `dotnet build` child, not from the CLI's own client: record it
and rerun the row after another warm-up query.

Record: §9.8 H1-A13, the two exit codes and `Pending` value.

#### H1-A14: reply loss across processes

Flags: opt. Gate closed.

```powershell
$runs = foreach ($i in 1..50) {
    $o = (rvtharness run hello 2>&1 | Out-String)
    [pscustomobject]@{ Exit = $LASTEXITCODE; Lost = $o.Contains('The shim closed the pipe before sending a result.') }
}
$runs | Group-Object Exit, Lost | Select-Object Name, Count
```

Each `rvtharness` call is a new process, so 50 calls are 50 client processes.

Expected (§9 from 1.3a (c), 1.2b): the audit text is only "Unchanged: the first-audit F3 count across
processes." Expected: 0 lost replies (the 1.2b re-audit measured 0). With the gate closed every run should be
`8, False`.

If it differs: copy the grouped table and one full output of a lost run.

Record: §9.8 H1-A14, the grouped counts.

#### H1-A15: no pipe-create SECURITY line

Flags: both. Run at the end of a normal session (before closing Revit).

```powershell
@(Find-Log -SimpleMatch -Pattern 'SECURITY: PipeServer could not create').Count
```

Expected (1.2b (e)): 0. "If one appears a pipe instance was lost to a squatter or the create failed: report it."

If it differs: copy the matching lines (`Find-Log -SimpleMatch -Pattern 'SECURITY: PipeServer could not create'`)
and the 10 lines before each.

Record: §9.8 H1-A15, the count.

#### H1-A16: status output carries no token

```powershell
rvtharness status; "exit=$LASTEXITCODE"
$j = (rvtharness status --json | Out-String); "exit=$LASTEXITCODE"
$j | ConvertFrom-Json | Select-Object -ExpandProperty selected | Select-Object gateOpen, saveGuardActive, coreLoaded, coreAssembly, coreStamp, coreContractVersion, coreAlcLeaks
"token in status --json: $($j.Contains($tok))"
"token in status: $((rvtharness status | Out-String).Contains($tok))"
```

Expected (1.9d H1-b): `status` and `status --json` show the same gate, guard and core fields as before; no token.
Both `token in` lines print `False`.

Note: a check for "64 hex characters" in this output is not useful: `status --json` carries `shimHash`, a
SHA-256 in lower-case hex. Use the exact comparison above.

If it differs: a `True` is a stop-and-report failure; do not paste the output, report only the `True`. A field
mismatch between the two outputs: copy both outputs.

Record: §9.8 H1-A16, "fields match, token absent".

#### H1-A17: dogfood HTTP ping test on net48

Needs the RevitTest listener (Step 0.7) loaded at Revit start. Revit must be responsive: the script kills a
Revit that is "running but not responding".

```powershell
& "$repo\scripts\run-revit-tests.ps1" -Filter 'FullyQualifiedName~ShimCoexistence_HttpPingReachable'; "exit=$LASTEXITCODE"
```

Expected (1.3b H1): passes with the token (proves `HttpWebRequest.Headers[...]` on net48). With a filter the
script still expects 6 tests, so it prints `TRX total=1 does not match the expected 6` and exits 1. Judge the
row by the `TRX totals:` line: `total=1 passed=1 failed=0`.

If it differs: copy the `TRX totals:` line and the test's failure message from
`$repo\logs\dev\testresults\revit-latest.trx`.

Record: §9.8 H1-A17, the `TRX totals:` line.

#### H1-A18: POST /core/status

Flags: both. Run after `rvtharness reload-core` (H1-A9 step 1 did one).

```powershell
curl.exe -s -i --path-as-is -X POST -H "X-RvtHarness-Token: $tok" -H 'Content-Type: application/json' -d '{}' "http://127.0.0.1:$httpPort/core/status"
```

Expected (1.8b H1-1, 1.8a H1): `type:"result"`, `op:"core.status"`, `ok:true`, `data` with five keys
(`coreVersion`, `startedUtc`, `requestsHandled`, `lastOp`, `contractVersion`).

If it differs: copy the response body.

Record: §9.8 H1-A18, "5 keys" or what you saw.

#### H1-A19: near-miss routes

Flags: both.

```powershell
Set-H1LogMark
$targets = '/core/Status', '//core/status', '/core/a%2fb', '/core/%2e%2e/run', '/run?x=1'
foreach ($t in $targets) {
    $with = curl.exe -s --path-as-is -X POST -H "X-RvtHarness-Token: $tok" -H 'Content-Type: application/json' -d '{}' -w '  [HTTP %{http_code}]' "http://127.0.0.1:$httpPort$t"
    $without = curl.exe -s -o NUL --path-as-is -X POST -H 'Content-Type: application/json' -d '{}' -w '%{http_code}' "http://127.0.0.1:$httpPort$t"
    '{0,-18} with token: {1}' -f $t, $with
    '{0,-18} without token: HTTP {1}' -f $t, $without
}
Get-H1Journal | Select-Object FullName, LastWriteTime
```

The body `{}` cannot run anything even if a target were routed.

Then open the newest journal (the path printed last) and look at its last lines for anything written during the
row (an exception or `API_ERROR`).

Expected (1.8b H1-2, H1-3): with the token, 404 `unknown route ...` on net48 AND net8, nothing in the journal.
Without: 401 for each (or an http.sys 400 for the targets http.sys rejects). From source, the 404 message is
`unknown route; use GET /ping or POST /run|/query|/eval|/core/reload|/core/<name>|/preview|/preview/clear`.

If it differs: copy the loop output. A 200 with the token for any target is a stop-and-report failure.

Record: §9.8 H1-A19, the five with/without codes.

#### H1-A21: query strings stay out of the logs

```powershell
Set-H1LogMark
curl.exe -s -o NUL "http://127.0.0.1:$httpPort/run?token=abc"
Start-Sleep -Seconds 1
Find-Log -SinceMark -Pattern 'HttpServer rejected'
"shim.log lines with abc: $(@(Find-Log -SinceMark -SimpleMatch -Pattern 'abc').Count)"
"shim.clef lines with abc: $(@(Find-Log -Clef -SinceMark -SimpleMatch -Pattern 'abc').Count)"
```

Expected (1.8b H1-6, 1.9a H1-a): lines show `?<query>`, never `abc`. 1.9a gives the line:
`HttpServer rejected POST /run?<query>: 401` (or GET; curl sends GET here). Both counts are 0.

If it differs: copy the `HttpServer rejected` line.

Record: §9.8 H1-A21, the rejected line and the two counts.

#### H1-A22: token publication forced to fail

Flags: opt, destructive. Needs two extra Revit restarts. Do it in a separate session (section 1.5).

The §9 example "a read-only sessions dir" does not work on Windows: the read-only attribute on a folder does not
stop file creation. This guide denies the current user "add file" on the folder instead. That also stops the
session stamp from being written, so the CLI will not find the session in this row; that is expected.

1. Close Revit. Then deny "add file" on the sessions folder:

```powershell
$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
icacls $sessionDir /deny "${me}:(WD)"
icacls $sessionDir
```

The listing must show a `(DENY)` line with `(WD)` for your account.

2. Start Revit 2024. Click **MCP Server** on the ribbon once. Then, in pwsh:

```powershell
$p = (Get-Process -Name Revit).Id
Select-String -LiteralPath $log -SimpleMatch -Pattern "(S$p/" | ForEach-Object Line | Select-String -Pattern 'SESSION SECRET|no session secret|MCP server' | ForEach-Object Line
```

3. Close Revit. Remove the deny entry and check:

```powershell
icacls $sessionDir /remove:d $me
icacls $sessionDir
```

The `(DENY)` line must be gone. Start Revit again and run `rvtharness status`: it must be healthy (Step 0.9).

Expected (§9, 1.3c-ii (d), 1.9a H1): the MCP ribbon button stays off, no dialog, and the shim log has one
fail-closed line (`no usable session secret (...)`). 1.9a H1-c gives the full text: exactly one `MCP server: no
usable session secret (...); not started - fail closed.` line, no stack trace. From source, startup also logs
`SESSION SECRET: could not publish the token file (fail closed)`, `SECURITY: no session secret; HTTP transport
NOT started (fail closed, no unauthenticated fallback).` and `SECURITY: no session secret; pipe server NOT
started (fail closed).`

If it differs: copy the filtered lines. A started MCP server, an HTTP port or a pipe in this state is a
stop-and-report failure.

Record: §9.8 H1-A22, the button label and the count of `no usable session secret` lines.

#### H1-A23: non-ASCII path (curl part)

The raw-byte target of this row is in the fixtures file.

```powershell
Set-H1LogMark
curl.exe -s -o NUL --path-as-is "http://127.0.0.1:$httpPort/a%C3%A9"
Start-Sleep -Seconds 1
Find-Log -SinceMark -Pattern 'HttpServer rejected'
```

Expected (1.9a H1-b): the `shim.log` reject line shows an empty path (`rejected GET : 401`).

If it differs: copy the line.

Record: §9.8 H1-A23, the line (note "curl part"; the fixtures file adds the raw-byte part).

#### H1-A24: the MCP server starts normally

Run together with H1-B1 (one click).

Expected (1.9a H1-d): the server starts healthy (backstop for mutant A14: the child's environment block still
carries `RVTHARNESS_TOKEN`). The `serve` process refuses to start without that variable (from source:
`rvtharness MCP server refuses to start: RVTHARNESS_TOKEN is missing ...`), so a healthy H1-B1 and H1-B4 are the
proof.

Record: §9.8 H1-A24, "button ON, healthz 200" from H1-B1/B4.

### Group B: MCP server and bridge

Prerequisite: Step 0.5 and 0.6 done; no client had the bridge open during `install-mcp`.

#### H1-B1: ribbon toggle ON

Click **MCP Server** on the ribbon. Then:

```powershell
Update-H1McpPort
Find-Log -Pattern 'MCP server' -Last 5
```

Expected (1.3c-i spec, 1.3c-ii H1 2): the button reads ON (`ON :<port>`); `mcpPort` appears in
`sessions\<pid>.json` (a non-zero `mcpPort` printed by `Update-H1McpPort`).

If it differs: copy the button label and the log lines. A button that stays OFF usually means `mcp.json` lacks
`repo` or `allowedRepos` (H0 finding 1); the log then names `exit code 7`.

Record: §9.8 H1-B1, the label.

#### H1-B2: no Bearer gives 401

```powershell
curl.exe -s -i -X POST "http://127.0.0.1:$mcpPort/mcp"
```

Expected (1.3c-ii H1 3, 1.9c H1 2): 401 plus a `WWW-Authenticate: Bearer` header.

If it differs: copy the status line and headers.

Record: §9.8 H1-B2, the status code and whether the header is present.

#### H1-B3: Bearer from the token file gives 200

A bare POST is not a valid MCP request, so this uses an `initialize` call (the H0.4 baseline did the same). The
body file goes to `$env:TEMP` and holds no secret.

```powershell
$initBody = Join-Path $env:TEMP 'h1-mcp-initialize.json'
Set-Content -LiteralPath $initBody -NoNewline -Encoding utf8NoBOM -Value '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"h1-check","version":"0.0.1"}}}'
curl.exe -s -i -X POST -H "Authorization: Bearer $tok" -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' --data-binary "@$initBody" "http://127.0.0.1:$mcpPort/mcp"
Remove-Item -LiteralPath $initBody
```

Expected (1.3c-ii H1 3): 200. The `protocolVersion` value is not verified against the SDK's list; the server is
expected to answer with the version it supports.

If it differs: copy the status line and body. A 401 with the correct Bearer is a stop-and-report failure; a
400/406 means the request body or headers were rejected, not the Bearer: record it.

Record: §9.8 H1-B3, the status code.

#### H1-B4: healthz

```powershell
curl.exe -s -i "http://127.0.0.1:$mcpPort/healthz"
```

Expected (1.3c-ii H1 3, 1.9c H1 2): 200 `{"ok":true}`.

Record: §9.8 H1-B4, the status code and body.

#### H1-B5: the serve command line carries no token

```powershell
$cl = @((Get-CimInstance Win32_Process -Filter "Name='RvtDevHarness.Mcp.exe'").CommandLine)
$cl
"command lines with 64 hex characters: $(@($cl | Where-Object { $_ -match '[0-9a-f]{64}' }).Count)"
"command lines with the token: $(@($cl | Where-Object { $_.Contains($tok) }).Count)"
```

Stdio bridges (Claude clients) also run as `RvtDevHarness.Mcp.exe ... stdio ...`; look at the `serve` line.

Expected (1.3c-ii (b)): shows `serve --port N --pid P [--repo ...]` and no 64-hex string. Both counts are 0.

If it differs: a non-zero count is a stop-and-report failure; do not paste that command line.

Record: §9.8 H1-B5, the `serve` arguments without the repo path, and the counts.

#### H1-B6: Claude Code and Claude Desktop through the stdio bridge

1. Claude Code: start a session in the repo folder (it uses the checked-in `.mcp.json`). Run `/mcp` and check
   that `rvtharness` is connected with 11 tools. Ask: "Call harness_status and show structuredContent.exitCode."
   Then: "Call revit_query with snippet `doc == null ? "no document" : doc.Title` and show the exit code."
2. Claude Desktop: start the app (the `rvtharness` entry in `claude_desktop_config.json` already exists from
   H0). Check that the rvtharness tools are listed, then ask for the same two calls.

Expected (1.3c-ii H1 4, 1.3b H1, 1.9c H1 3): 11 tools; `harness_status` exit 0 (proves the in-process CLI
fallback still authenticates with the token in serve's environment); the query exits 0.

If it differs: copy the tool result text (it carries no token) and `Find-Log -Pattern 'MCP' -Last 20`.

Record: §9.8 H1-B6, per client: tool count, the two exit codes.

#### H1-B7: restart Revit, client keeps working

Do this at the start of Revit session 2 (section 1.5). Keep the Claude Code session from H1-B6 open.

1. Close Revit. Start Revit 2024, approve the dialog, open the disposable model again.
2. Dot-source `Set-H1Session.ps1` again (new pid, ports and token).
3. Click **MCP Server**. Run `Update-H1McpPort`.
4. In the still-open Claude Code session, ask for `harness_status` again.

Expected (1.3c-ii H1 5): the next tool call succeeds without restarting the client.

If it differs: copy the tool result text.

Record: §9.8 H1-B7, the exit code of the first call after the restart.

#### H1-B8: missing token file in the MCP path

Destructive to the session's token file: restore it at the end of the row. Claude Code open from H1-B6.

The stdio bridge reads the token file only when it connects, so an open connection keeps working. This guide
forces a reconnect by turning the server off and on while the file is renamed.

1. Rename the file, then reconnect the server:

```powershell
Rename-Item -LiteralPath $tokPath -NewName "$revitPid.token.h1-renamed"
Test-Path -LiteralPath $tokPath
```

Click **MCP Server** (OFF), then **MCP Server** again (ON). Run `Update-H1McpPort`.

2. In Claude Code ask for `harness_status`, then `revit_query` with the title snippet. Copy both tool results.

3. Restore and retry:

```powershell
Rename-Item -LiteralPath "$tokPath.h1-renamed" -NewName "$revitPid.token"
Test-Path -LiteralPath $tokPath
```

Ask for `harness_status` again.

4. Check the results and the ledger for the token:

```powershell
Test-H1TokenIn -Path "$auditDir\mcp-*.ndjson"
```

Expected (1.3c-ii H1 6, 1.3b H1): while renamed, the tool result names the token file / `exitCode 10`,
`exitName "Unauthorized"`, lockstep text; the token is absent from the result and from the `mcp-*.ndjson`
ledger (excluding `argsHash`). After restore, the next call recovers.

From source (`McpClientUpstream.ResolveBearerToken`), the bridge's message while renamed is expected to be
`RvtDevHarness MCP server is not active ... (no usable session token for Revit pid N: token file '...' not
found. The MCP server cannot be reached without it; restart Revit if the token file is missing.)`. The 1.3b
`exitCode 10` expectation predates WP-1.3c: since then `serve` also holds the token in its environment, and the
CLI falls back to it when the file is missing, so exit 10 may not appear. Record which of the two you see.

If it differs: copy both tool results (they contain no token). `token occurrences` above 0 is a stop-and-report
failure.

Record: §9.8 H1-B8, the message seen while renamed, the exit code after restore, the ledger count.

#### H1-B9: bridge ignores a proxy

Starting a whole client with a dead `HTTPS_PROXY` would also break the client's own internet traffic. This guide
sets the proxy only for a second, temporary bridge entry in Claude Code. The `claude mcp add` flags below are
not verified here: check `claude mcp add --help` first.

```powershell
$exe = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\mcp\RvtDevHarness.Mcp.exe'
claude mcp add --scope local -e HTTP_PROXY=http://127.0.0.1:9 -e HTTPS_PROXY=http://127.0.0.1:9 rvtharness-h1proxy -- $exe stdio --repo $repo
```

Start a new Claude Code session in the repo, run `/mcp`, and call `harness_status` through
`rvtharness-h1proxy`. Then remove the entry:

```powershell
claude mcp remove rvtharness-h1proxy --scope local
```

Expected (1.3c-ii H1 7): the bridge still works.

If it differs: copy the tool result.

Record: §9.8 H1-B9, the exit code through the proxied entry.

#### H1-B10: the build child does not see the token

This creates a temporary `Directory.Build.targets` at the repo root (none exists; only `Directory.Build.props`).
Delete it at the end of the row.

```powershell
$targets = Join-Path $repo 'Directory.Build.targets'
Test-Path -LiteralPath $targets   # must be False before you create it
Set-Content -LiteralPath $targets -Encoding utf8NoBOM -Value @'
<Project>
  <Target Name="H1TokenLength" BeforeTargets="Build">
    <Message Text="len=$(RVTHARNESS_TOKEN.Length)" Importance="high" />
  </Target>
</Project>
'@
```

In Claude Code ask: "Call harness_build with name hello and show the stdout lines that start with len=."

Then delete the file and check the tree:

```powershell
Remove-Item -LiteralPath $targets
git -C $repo status --short
```

Expected (1.3c-i (c), 1.3c-ii (c), 1.9c H1 4): prints `len=0`; the build succeeds. The `<Message>` line is the
audit's example.

If it differs: `len=64` is a stop-and-report failure (the token reached a grandchild).

Record: §9.8 H1-B10, the `len=` value and the build exit code.

### Group C: rails, loader and tamper

#### H1-C1: sample add-in hot-loads and runs

Flags: both; `reload-run` of `hello` (not query-marked) is **G**.

```powershell
Set-H1LogMark
rvtharness query $qWalls; "walls before, exit=$LASTEXITCODE"
rvtharness preview $wall --transaction 'h1 preview wall' --label 'h1 wall'; "preview exit=$LASTEXITCODE"
```

Click **Accept** on the options bar (the strip under the ribbon). Then:

```powershell
rvtharness status
rvtharness query $qWalls; "walls after, exit=$LASTEXITCODE"
```

Click **Open Gate**, then:

```powershell
rvtharness reload-run hello; "reload-run exit=$LASTEXITCODE"
```

Click **Close Gate**.

Expected (1.4b H1 1): works on R24 and R25. In detail: `preview` exit 0 with state `awaiting-human`; after
Accept, `status` shows `last: h1 wall -> accepted` (or `accepted-diverged`) and the wall count is one higher;
`reload-run` exit 0 with `Canary OK`.

If it differs: copy the outputs and `Find-Log -SinceMark -Pattern '\[ERR\]'`.

Record: §9.8 H1-C1, the exit codes and the Accept result.

#### H1-C2: reload-core of the real Core

Flags: both.

```powershell
rvtharness reload-core; "reload-core exit=$LASTEXITCODE"
rvtharness status
```

Expected (1.4b H1 2): loads on both. `status` shows a `Core: loaded ...` line.

Record: §9.8 H1-C2, the exit code.

#### H1-C4: R24 Accept replay

§9 flags this row **G**. From source, `CommandInvoker.Replay` needs the one-shot replay permit from the human's
Accept and never reads the gate. The H1-C1 Accept was done with the gate closed; that already covers this row.
If you want to follow the §9 flag literally, repeat the H1-C1 preview and Accept with the gate open and record
both.

Expected (1.4b H1 4): works (the net48 `CheckBytes` temp-file path).

Record: §9.8 H1-C4, the Accept result and the gate state during Accept.

#### H1-C6: no namecheck files left

Flags: both. Run after Revit has closed at the end of the session.

```powershell
Get-ChildItem -Path "$env:TEMP\RvtDevHarness\namecheck-*.dll" -ErrorAction SilentlyContinue | Select-Object Name, Length, LastWriteTime
"namecheck files: $(@(Get-ChildItem -Path "$env:TEMP\RvtDevHarness\namecheck-*.dll" -ErrorAction SilentlyContinue).Count)"
```

Expected (1.4b H1 6): empty.

If it differs: copy the listing. Relates to 1.4b F6 (a partial `namecheck-*.dll` left if the write fails).

Record: §9.8 H1-C6, the count.

#### H1-C10: ordinary paths log no SECURITY line

Flags: both; the `run`, `eval` and Re-run parts are **G**.

1. `Set-H1LogMark`.
2. Repeat H1-A9 steps 1 and 2 (gate open for step 2).
3. With the gate still open, click **Re-run last** on the ribbon (it reruns `hello`).
4. Repeat the H1-C1 preview and Accept.
5. Click **Close Gate**.

```powershell
"SECURITY lines: $(@(Find-Log -SinceMark -SimpleMatch -Pattern 'SECURITY').Count)"
rvtharness status
```

Expected (1.4c (e), 1.4e H1 5): unchanged behaviour ("Change accepted: ..." / the impl's own Result); no
SECURITY lines.

If it differs: copy `Find-Log -SinceMark -SimpleMatch -Pattern 'SECURITY'`.

Record: §9.8 H1-C10, the SECURITY count.

#### H1-C11: save guard and gate buttons still wired

Flags: both; clicking the **Save/Sync toggle** is the **S** lift.

1. Startup line (any time in the session):

```powershell
Find-Log -SimpleMatch -Pattern 'SaveSyncGuard attached (active=True)'
```

2. Click the **Save/Sync toggle**, then click it again to re-arm. Then:

```powershell
Find-Log -Pattern 'SaveSyncGuard (DISARMED|re-armed)' -Last 2
rvtharness status
```

`status` must show `Save/Sync guard: ON`.

3. Click **Open Gate**, then **Close Gate**:

```powershell
Find-Log -Pattern 'TransactionGate (opened|closed)' -Last 2
```

4. After Revit has closed at the end of the session:

```powershell
Find-Log -SimpleMatch -Pattern 'SaveSyncGuard detached.'
```

Expected (1.4e row 6, 1.4a spec 9): logs "SaveSyncGuard attached (active=True)"; then "DISARMED" and "re-armed";
at shutdown "SaveSyncGuard detached."; ribbon "Open Gate" still works. From source, the gate lines are
`TransactionGate opened by the ribbon: ...` and `TransactionGate closed: ...`.

If it differs: copy the lines found.

Record: §9.8 H1-C11, which of the four lines appeared.

#### H1-C22: R24 happy path for Accept and Re-run

Flags: **G** for the Re-run part. Revit 2024 only. On net48 the unload runs no impl code, so this checks only
that nothing changed.

1. `Set-H1LogMark`.
2. Preview and Accept on the options bar (as in H1-C1).
3. Open the gate, `rvtharness run hello`, then click **Re-run last**. Close the gate.
4. If the fallback ribbon buttons (Accept Change and the others) are visible, also preview again and Accept
   through the ribbon button. They are hidden once the options bar attaches; then this step is N/A.

```powershell
"SECURITY lines: $(@(Find-Log -SinceMark -SimpleMatch -Pattern 'SECURITY').Count)"
rvtharness status
```

Expected (1.4e H1 net48 paragraph): only the unchanged happy path: no SECURITY lines; Accept and Re-run behave as
before (unload runs no impl code).

Record: §9.8 H1-C22, the SECURITY count and whether the fallback button was available.

### Group D: Python host (rows without a caller)

#### H1-D1: Python bridge live once at startup

Flags: both.

```powershell
"live lines: $(@(Find-Log -SimpleMatch -Pattern 'Python bridge live: a Python host may now register').Count)"
"NOT marked live lines: $(@(Find-Log -SimpleMatch -Pattern 'NOT marked live').Count)"
```

Expected (1.5c H1 1): exactly one `Python bridge live: a Python host may now register` line and no `NOT marked
live` line.

If it differs: copy the matching lines.

Record: §9.8 H1-D1, the two counts.

#### H1-D6: bridge state across a restart

1. At the end of session 1, close Revit. Then:

```powershell
"stop failures: $(@(Find-Log -SimpleMatch -Pattern 'Failed to stop the Python bridge').Count)"
```

2. In session 2, after dot-sourcing `Set-H1Session.ps1` again, run the H1-D1 commands for the new pid.
3. If you ran the pyRevit rows of the fixtures file (H1-D2, H1-D4) in session 1, repeat the H1-D2 read of
   `PythonBridge.IsLive` and the registration state in session 2.

Expected (1.5a H1-5, 1.5c H1 8): the previous registration is gone; `IsLive` is True only in the new session; at
close the log has no `Failed to stop the Python bridge` line.

Record: §9.8 H1-D6, the stop-failure count and the session 2 D1 counts.

#### H1-D7: status shows no new field

Run after the fixtures file's H1-D4 registered a host (otherwise run it anyway and note "no host registered").

```powershell
rvtharness status
(rvtharness status --json | ConvertFrom-Json).selected | Get-Member -MemberType NoteProperty | Select-Object Name
```

Expected (1.5c H1 5): shows no new field (expected; finding 1.5c F2). The `selected` fields are the session
fields plus `gateOpen`, `saveGuardActive`, `coreLoaded`, `coreAssembly`, `coreStamp`, `coreContractVersion`,
`coreAlcLeaks`, `coreStatus`, `pendingChange` (from `StatusCommand.WriteJson`).

Record: §9.8 H1-D7, "no Python field".

#### H1-D11: sandbox matrix

This row is the umbrella for H1-D12.1 to H1-D12.27, which all need a registered delegate and a throwaway core.
They are in the fixtures file. Record H1-D11 as the summary of those rows.

### Group E: app-event relay

#### H1-E1: source attached at startup with autoload

Flags: both. Needs a `last-core.json` record, which exists after any `reload-core`. Do this row at the start of
session 2.

Before starting Revit for session 2:

```powershell
Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'RvtDevHarness\core\2024\last-core.json')
```

It must be `True`. After the start and the dot-source:

```powershell
Find-Log -SimpleMatch -Pattern 'AppEventRevitSource attached:'
"SubscribeAppEvents ignored: $(@(Find-Log -SimpleMatch -Pattern 'SubscribeAppEvents ignored').Count)"
```

Expected (1.6b (a), 1.6a H1-a): `AppEventRevitSource attached: opened=True closing=True changed=True
idling=True.`; any False is a defect; no "SubscribeAppEvents ignored" line.

If it differs: copy the attached line and any `AppEventRevitSource` error lines.

Record: §9.8 H1-E1, the attached line's four values.

#### H1-E2: open, close, and close Revit with a document open

Flags: both.

1. `Set-H1LogMark`. Open any project (File > Open, a disposable copy), then close it.

```powershell
Find-Log -SinceMark -Pattern 'AppEventRevitSource|app-event'
```

2. At the end of the session, close Revit while the disposable model is still open. After Revit exits:

```powershell
Find-Log -Pattern 'AppEventRevitSource' -Last 5
"relay error lines: $(@(Find-Log -Pattern '\[ERR\].*(AppEventRevitSource|app-event)').Count)"
```

Expected (1.6b (b)): no relay error lines; no exception and no `AppEventRevitSource:` error line when closing
with a document open; `AppEventRevitSource detached.` at shutdown.

Record: §9.8 H1-E2, the error count and whether `detached.` appeared.

#### H1-E3: reload-core twice

Flags: both.

```powershell
Set-H1LogMark
rvtharness reload-core; "reload 1 exit=$LASTEXITCODE"
rvtharness status
rvtharness reload-core; "reload 2 exit=$LASTEXITCODE"
rvtharness status
Find-Log -SinceMark -SimpleMatch -Pattern 'core started'
"bad lines: $(@(Find-Log -SinceMark -Pattern 'SubscribeAppEvents ignored|app-event subscription failed|kernel already holds').Count)"
```

Expected (1.6a H1-b, 1.6b (c)): each OK; the new core's `core started` lines; no `SubscribeAppEvents ignored`, no
`app-event subscription failed`, no "kernel already holds 8" line. Since WP-1.15 `alcLeaks` counts unloaded CORE
load contexts only (snippet and impl contexts are not counted), so 0 is expected unless a Revit document event
arrived while a core was current (open item H1-E3, R25). Read `alcLeaks` from each `status` `Core:` line; `status`
`coreAlcLeaks` must equal the `reload-core` summary's `alcLeaks`. A non-zero count logs `CoreHost: N unloaded CORE
load context(s) still alive after the core swap. Requests route only to the current core, so a pinned old core is
retained memory, not stale code. ...` (no "stale code risk" wording). Record the number you see.

Record: §9.8 H1-E3, the two exit codes, the two `alcLeaks` values, the bad-line count.

#### H1-E4: idle and editing cause no relay errors

Flags: both.

1. `Set-H1LogMark`. Leave Revit idle for 1 minute.
2. Open a project, edit it by hand (move an element), close it and answer No to saving.

```powershell
"relay problems: $(@(Find-Log -SinceMark -Pattern 'app-event sink threw|app-event sink took|SECURITY').Count)"
rvtharness status
```

Expected (1.6a H1-c): no "app-event sink threw", no "app-event sink took", no SECURITY line; the gate stays
closed (`status`).

Record: §9.8 H1-E4, the count and the gate state.

#### H1-E5: gate follows the human's clicks

Flags: both, **G**.

1. `Set-H1LogMark`. Click **Open Gate**. Run `rvtharness status` (expect `Gate: OPEN`).
2. Edit the disposable model by hand (draw a wall).
3. Click **Close Gate**. Run `rvtharness status` (expect `Gate: CLOSED`).

```powershell
"SECURITY lines: $(@(Find-Log -SinceMark -SimpleMatch -Pattern 'SECURITY').Count)"
Find-Log -SinceMark -Pattern 'TransactionGate'
```

Expected (1.6a H1-d): gate state follows the human's clicks exactly (no revert by the relay); no SECURITY line.

Record: §9.8 H1-E5, the two gate states and the SECURITY count.

#### H1-E6: nothing else changed

Flags: both. H1-A9, H1-C1, H1-C10 and H1-C11 already exercise `run`/`query`/`eval`/`preview` and the guard.
Add the staleness check:

1. `rvtharness preview $wall --transaction 'h1 preview wall' --label 'h1 stale'`.
2. Move any element by hand.
3. `rvtharness status`.
4. `rvtharness preview --clear`.

Expected (1.6b (d)): unchanged; no idle slowdown in normal use. For step 3, the skill states that an outside
model change marks a pending set `stale`.

Record: §9.8 H1-E6, the pending-change state after step 3 and any slowdown you noticed.

#### H1-E7: clean exit

Flags: both. After closing Revit at the end of the session:

```powershell
$s = @(Find-Log -Pattern '.')
$i = -1
for ($k = 0; $k -lt $s.Count; $k++) { if ($s[$k].Contains('core stopped and unloaded at shutdown')) { $i = $k } }
if ($i -lt 0) { 'shutdown line not found' } else { $s | Select-Object -Skip ($i + 1) | Where-Object { $_ -match '\[ERR\]' } }
```

Expected (1.6a H1-e): clean exit; no log error after "core stopped and unloaded at shutdown". The command prints
nothing when that holds. The full line is `CoreHost: core stopped and unloaded at shutdown.` (from source).

Record: §9.8 H1-E7, "no errors after shutdown line" or the lines found.

### Group F

All rows (H1-F1 to H1-F6) need a hand-built request carrying `runId`. They are in the fixtures file.

### Group G: closing checks

#### H1-G1: no token in any log

Flags: both. Run while Revit is still open (the token is needed to compare), at the end of the session.

```powershell
Test-H1TokenIn -Path "$logDir\*"
Test-H1TokenIn -Path "$auditDir\mcp-*.ndjson"
# The checklist's regex, without printing the lines. shim.log logs shimHash (a SHA-256) at every start.
Select-String -Path "$logDir\*" -Pattern '[0-9a-f]{64}' | Where-Object { $_.Line -notmatch 'shimHash=' } | Select-Object Path, LineNumber
# The ledger, with argsHash removed first.
@(Get-Content -Path "$auditDir\mcp-*.ndjson" | ForEach-Object { $_ -replace '"argsHash":"[0-9a-f]{64}"', '' } | Select-String -Pattern '[0-9a-f]{64}').Count
```

Expected (1.2b (a), 1.3c-i (a), 1.3c-ii 8, 1.9c H1 5): no token anywhere. Both `token occurrences` lines print 0.
The regex listings are context: if they list lines, open each line yourself and check what the hex string is
(for example a hash); do not paste the lines.

If it differs: `token occurrences` above 0 is a stop-and-report failure. Report only the file and line numbers.

Record: §9.8 H1-G1, the two token counts and the number of other 64-hex lines.

#### H1-G2: token file removed at exit

Flags: both. After Revit has exited:

```powershell
Get-ChildItem -LiteralPath $sessionDir | Select-Object Name, LastWriteTime
"token file still present: $(Test-Path -LiteralPath $tokPath)"
```

Expected (1.2a H1): the `<pid>.token` file is gone after Revit exits (`False`).

If it differs: copy the listing (names only). If a renamed copy (`.h1-renamed`) is listed, H1-A8 or H1-B8 was
not restored; delete that copy by hand.

Record: §9.8 H1-G2, `True`/`False`.

#### H1-G3: skill file still parses

Run in the wrap-up (section 7).

```powershell
rvtharness skill show | Out-Null; "skill show exit=$LASTEXITCODE"
$fm = Get-Content -LiteralPath "$repo\.claude\skills\rvtharness\SKILL.md" -TotalCount 10
$end = [array]::IndexOf($fm, '---', 1)
"opens with ---: $($fm[0] -eq '---')  closes at line: $($end + 1)"
"name: $(@($fm[1..($end - 1)] | Where-Object { $_ -match '^name: \S' }).Count)  description: $(@($fm[1..($end - 1)] | Where-Object { $_ -match '^description: \S' }).Count)"
```

Expected (H0.6 row 3): exit 0 and the frontmatter parses. Here: `opens with ---: True`, a closing line number
above 2, `name: 1  description: 1`.

Record: §9.8 H1-G3, the exit code and the three checks.

#### H1-G4: restore stashed manifests

Done in section 7.1. Record: §9.8 H1-G4, the number of manifests restored per Revit version.

## 6. Revit 2025 repeat

Rows to redo on Revit 2025: every row flagged **both** in this guide:

H1-A1, H1-A2, H1-A8, H1-A9, H1-A15, H1-A18, H1-A19; H1-C1, H1-C2, H1-C6, H1-C10, H1-C11; H1-D1;
H1-E1, H1-E2, H1-E3, H1-E4, H1-E5, H1-E6, H1-E7; H1-G1, H1-G2.

Plus the 2025 cells of H1-A11 (full pass only). H1-C4 and H1-C22 are Revit 2024 only. The fixtures file lists
its own 2025 rows (most C rows there are R25 only).

Setup, with every Revit closed:

```powershell
Get-Process -Name Revit -ErrorAction SilentlyContinue   # must print nothing
dotnet build "$repo\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj" -c 'Debug R25'
dotnet build "$repo\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj" -c 'Debug R25'
dotnet build "$repo\samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj" -c 'Debug R25' -p:SkipAddinDeploy=true
rvtharness install-shim --revit-version 2025; "install-shim exit=$LASTEXITCODE"
```

Stash the 2025 manifests: repeat Step 0.3 with `$V = '2025'`. Start Revit 2025, approve the dialog, create a
disposable model, dot-source `Set-H1Session.ps1` and run Step 0.9.

Differences on 2025: in H1-E1 check `core\2025\last-core.json`; `Get-H1Journal` uses the 2025 journal folder;
H1-A17 (net48 dogfood) is not repeated.

Record the 2025 results in the "Revit 2025 result" column of §9.8.

## 7. Wrap-up

### 7.1 Restore the stashed manifests (H1-G4)

With Revit closed, for each version you stashed (`2024`, then `2025`):

```powershell
$V = '2024'
$A = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$V"
$stash = Join-Path $A '_inactive'
$last = Get-Content -LiteralPath (Join-Path $stash '_stash-log.txt') | Where-Object { $_ -like 'stashed by H1 *' } | Select-Object -Last 1
$names = @((($last -split ': ', 2)[1] -split ', ') | Where-Object { $_ })
$names
$names | ForEach-Object { Move-Item -LiteralPath (Join-Path $stash $_) -Destination $A }
"restored $($names.Count) manifest(s) to $A"
Get-ChildItem -Path "$stash\*.addin" -File | Select-Object Name
```

The last listing shows manifests that were already in `_inactive` before H1; leave them.

Also run `Remove-Item -LiteralPath (Join-Path $repo 'Directory.Build.targets') -ErrorAction SilentlyContinue`
and `git -C $repo status --short` to confirm H1-B10 left nothing behind.

### 7.2 Where to write results

- `docs\agent-loop-design.md` §9.8: one line per row, in the Revit 2024 or Revit 2025 column, plus the date.
  Write "pass", "fail: ..." or "recorded: ..." with the key value the row's "Record" line names.
- `docs\agent-loop-design.md` §3: add summary rows in the existing format
  (`| # | Check | Expected | Revit 2024 | Revit 2025 | Status |`), one row per group, for example
  `| H1-A | token, HTTP, pipe | §9.1 | 18/19 pass, A7 recorded | ... | pass (date) |`.
- Any new unverified item or surprise: one bullet in §4 of the design doc, the way the H0 findings are written.

### 7.3 What to send back to the agent

Paste:

- the §9.8 table as you filled it;
- for every failed or recorded row: the command, its exit code and its output;
- `rvtharness logs --errors --tail 50` output for each Revit session (it holds no token unless G1 failed);
- for H1-A11: one exit code per cell;
- for H1-B6 to H1-B9: the tool result texts.

Never paste: the token, the content of `sessions\*.token`, any line that `Test-H1TokenIn` reported, the output of
a command run with `curl.exe -v`, or a `RvtDevHarness.Mcp.exe` command line that a check flagged. If a token
ever appeared somewhere, say where (file and line number) instead.

### 7.4 Failures: stop or continue

Stop and report (do not continue to the next row; close the gate and re-arm the guard first):

- a token found anywhere: H1-A16, H1-B5, H1-B8, H1-B10 (`len=64`), H1-G1;
- a request accepted without a valid token or with a bad Host or Origin: H1-A2 to H1-A5, H1-A8 (exit 0 or 8),
  H1-A19 (200 with the token), H1-B2;
- the CLI's traffic reaching the proxy listener in H1-A13;
- a transport running after a failed token publication in H1-A22;
- the gate or guard changing without your click, or a SECURITY line in an ordinary path: H1-C10, H1-C11, H1-C22,
  H1-E4, H1-E5;
- Revit freezing, crashing or showing a dialog from the shim.

Record and continue:

- the rows whose expectation is "record": H1-A7 (number of error entries), H1-A11, H1-A14, H1-B8 (message versus
  exit 10), H1-C4 (gate state), H1-C22 (fallback button), H1-E3 (`alcLeaks` value);
- a single exit 5 in H1-A8 or H1-A14 (reply loss): record the count, finish the row, then report;
- any difference in wording only (same meaning, different text).
