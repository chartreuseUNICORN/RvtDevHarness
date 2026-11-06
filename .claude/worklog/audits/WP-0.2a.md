# Audit — WP-0.2a [sec] remove model-supplied `repo`; `allowedRepos` allow-list at `serve` start

Auditor: opus (medium), 2026-11-06. Diff scope: `BridgeCore.cs`, `HarnessTools.cs`, `Program.cs`, `RepoPolicy.cs` (new),
`BridgeCoreTests.cs`, `RepoPolicyTests.cs` (new), `BridgeRelayIntegrationTests.cs`, `StaticCatalogTests.cs` (the last two per §11 A1).

**Verdict: PASS** — no blockers/majors; 5 minors (F1–F5), 6 notes (N1–N6).
Disposition (orchestrator): F1–F5 + N4 folded into spec §12 Amendment A2 and sent back to the same engineer; N1, N5 carried to WP-0.5 docs; N2/N3/N6 no action.

## Findings

| id | severity | file:line | what is wrong | failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | minor | `RepoPolicy.cs:137-140` (rule 7) | `if (!Directory.Exists(running)) continue;` fails open: `Directory.Exists` is false on access-denied, so a junction ancestor whose attributes the user cannot read is skipped. | Reproduced (probe H1): `P\J` junction → `T`; deny `(RA,REA)` on the link and `(RD)` on `P`; `Check(P\J\repo)` → **Allowed**. Same layout without ACLs is refused. No admin needed. Impact bounded: the check runs once at start and the same attacker can edit `mcp.json`. Spec defect. | Deny on uninspectable ancestor; wrap `File.GetAttributes` in a try that denies on `IOException`/`UnauthorizedAccessException`. |
| F2 | minor | `RepoPolicy.cs:81`, `:142` | `UnauthorizedAccessException` is outside both guarded sets; `Main` has no catch. | Reproduced (C12): read-denied config → `UNHANDLED System.UnauthorizedAccessException`, `serve` dies with a CLR fault code instead of exit 7 (still fails closed; launcher logs "exited immediately"). | Add `UnauthorizedAccessException` to the rule-3 filter and the rule-7 guard. |
| F3 | minor | `RepoPolicy.cs:103-114` (rule 6) | Allow-list entries need not be fully qualified; `"."`, `"repo"`, `"C:repo"`, `"C:"` resolve against the serve cwd. Plan says "canonical full paths". | Probes C1–C3, E8 → Allowed. `"allowedRepos":["."]` approves whatever directory `serve` starts in. | `if (!Path.IsPathFullyQualified(entry)) continue;` + one test. |
| F4 | minor | `RepoPolicy.cs:22-25` | Class doc still says "before `serve`/`stdio` starts"; `stdio` no longer checks (A1). | Misleads the next reader. | Fix the doc. |
| F5 | minor | `Program.cs:37-45` + `CliToolRunner.cs:155`, `HarnessResources.cs:28` | With no `--repo` the policy checks `Environment.CurrentDirectory` at start, but runner/resources re-read cwd lazily per call. | Not exploitable today (no `SetCurrentDirectory` under `src`); a future cwd change would silently re-target calls to an unchecked repo. | `options.Repo = effectiveRepo;` after the allow. |
| N1 | note | `Protocol\HotReloadConfig.cs:150-163` | `FindConfig` searches upward: an allowed dir without `hotreload.json` uses an ancestor's `testRunner`. | Human approves `C:\src\repoA\sub`; `C:\src\repoA\hotreload.json` runs. | Later WP: require the file in the allowed dir, or document. |
| N2 | note | working tree | `git diff --stat` shows WP-0.1's files and the pre-existing `CLAUDE.md` graphify section. | §9 diff criterion not literally checkable until commit. | Don't stage `CLAUDE.md` with this WP. |
| N3 | note | `RepoPolicy.cs:153` | `TrimEnd` turns `C:\` into drive-relative `C:`. | E7: root on both sides → Allowed by symmetric trimming. Harmless. | Optional: skip trim when `path == GetPathRoot(path)`. |
| N4 | note | `RepoPolicyTests.cs:141-153` | Missing/not-array test asserts only `Allowed == false`. | Passes under rule reorder. | Also assert `Does.Contain("must contain a top-level")`. |
| N5 | note | `BridgeOptions.cs:19` | Doc says bridge repo is "injected as the `repo` argument of every tool call" — now dead. | Doc drift. | WP-0.5. |
| N6 | note | `RepoPolicyTests.cs:186-189` | Junction test ignores mklink exit code. | Checked: not a false pass (a failed mklink → "does not exist" → assert fails). | None. |

## Reproduced verification

- `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` → `0 Warning(s) 0 Error(s)`.
- `scripts\run-unit-tests.ps1` → `Passed! - Failed: 0, Passed: 967, Skipped: 0, Total: 967`. TRX confirms all 8 `Check_*`, the two
  `BridgeCoreTests` cases, `Tools_NoTool_DeclaresARepoPropertyInItsInputSchema`, both relay tests and the 4 `StdioBridgeRoundTripTests` passed.
- `grep -c RepoDescription HarnessTools.cs` → 0.
- Live exit-7: `%LOCALAPPDATA%\RvtDevHarness\mcp.json` confirmed absent (before and after); `RvtDevHarness.Mcp.exe serve --port 0` from a
  scratch cwd → exit 7, stderr `No MCP allow-list found at '...\mcp.json'. Create it with {"allowedRepos":["C:\\path\\to\\repo"]} before starting the MCP server.`
- Spec conformance: §5.1 rules 1–8 in order at `RepoPolicy.cs:42-148` (only `Canonicalize`/`Deny` helpers added); §5.2 all 11 tools pass
  `null`, `RepoDescription` gone, `EvalOrPreview`/`PreviewOptions` keep `repo`; §5.3 overwrite unconditional + `Remove`; §5.4+A1 `serve`
  checks at `Program.cs:37-43`, `stdio` unchecked with a comment; A1 test edits as specified.

## Rail probes (scratch net8 console compiled against a copy of `RepoPolicy.cs`)

Path forms: 8.3 short vs long either side → Allowed (net8 `GetFullPath` expands); trailing `.`/space → Allowed (same dir); `\\?\`/`\\.\`/UNC
candidate vs plain entry → Denied; same prefix both sides → Allowed; nonexistent UNC share → "does not exist"; forward slashes, upper case,
`repo\..\repo` → Allowed. No false allow of a different directory found.
Links: junction above (listed through link) → Denied reparse; real path listed, candidate via junction → Denied not-in-list; junction IS
allowed path → Denied; junction inside tree off the candidate path → Allowed (correct); dangling junction → Denied; `mklink /D` untestable
(no privilege); ACL-hidden junction ancestor → **Allowed** (F1).
Relative entries `"."`, `"repo"`, `"C:repo"`, `"C:"` → Allowed (F3).
Config: mixed non-string entries skipped; only non-strings → Denied; empty array → Denied; duplicate dir → Allowed; duplicate key last wins;
shared with launcher keys → Allowed; UTF-8/UTF-16 BOM → Allowed; trailing commas/empty file → "not valid JSON"; root array → "must contain";
config is a directory → "No MCP allow-list found"; exclusively locked → "not valid JSON: ... being used by another process".
Candidate: NUL → "not a usable path"; whitespace → "No repo"; 40k chars → too long; file → does not exist; `C:\` both sides → Allowed (N3);
ACL deny on a plain ancestor → Allowed (no throw); read-denied config → UNHANDLED (F2). `PathTooLongException : IOException` confirmed.

## End-to-end and the stdio decision

Only the `serve` process's `--repo` (or its cwd) reaches `CliToolRunner`: every tool passes `null`; `CliToolRunner.Run:61` falls back to
`_defaultRepo` from `ServeHost.Run`/`options.Repo`, else cwd at `:155`; `ResourcePaths.CreateDefault(options.Repo)` same; checked at
`Program.cs:37-43`. Ribbon launch: `McpServerLauncher.BuildArguments:418-434` appends `--repo` only from `McpLauncherConfig.Repo`
(`mcp.json` key `repo`, read at Revit startup, human config); otherwise the child's cwd is the exe dir, which must itself be allowed.
Residual: `repo`, `exePath`, `allowedRepos` share one user-writable file; a gate-closed `revit_query` snippet can write it (preflight does
not refuse `System.IO.File`) — the plan's "does not stop the agent itself" row, not a WP defect. Dropping the stdio check (A1) is sound:
the bridge's repo is used only in `WithDefaultRepo` and dropped by every tool; resources forward URIs unchanged; upstream selection comes
from the session stamp + `--pid`, never the bridge's cwd/`--repo` (rogue stamps → WP-1.3 token).

## Spec quality notes

1. Rule 7's `Directory.Exists → continue` guard fails open (F1). 2. Rule-3 exception set copied the `JsonDocument` analog and missed
`UnauthorizedAccessException` (F2). 3. "Canonical full paths" not carried into rule 6 (F3). 4. Rule 7 is a one-time start check
(TOCTOU) — say so in the threat model. 5. `mcp.json` is shared with `McpLauncherConfig`; `install-mcp` merges keys but does not add the
repo to `allowedRepos`, so a fresh install exits 7 until the human edits the file — WP-0.5 docs + H0. 6. §9 diff-stat criterion not
mechanically checkable with sibling work uncommitted (N2).

## Re-audit after Amendment A2 (same auditor, 2026-11-06)

**Verdict: PASS.** F1–F5 and N4 fixed; nothing new above note level.

- F1: `RepoPolicy.cs:145-150` denies on an uninspectable ancestor; `:152-160` guards `File.GetAttributes` (`IOException || UnauthorizedAccessException`). Probe H1 now denies ("could not be inspected for reparse points").
- F2: `:82-86` filter extended; read-denied config (C12) → denied "could not be read", no throw.
- F3: `:108-111` skips non-fully-qualified entries; C1–C3, E8 now deny. B4 (junction inside the tree off the candidate path) still allowed; B1/B3/B5 still denied; D4/E5/E7 still allowed.
- F4 doc fixed (`:21-27`); F5 `Program.cs:47` pins `options.Repo`; N4 assertions at `RepoPolicyTests.cs:183,188`.
- Plain-ancestor ACL probe: deny `(RA)`, `(RA,REA)` or `(RD)` alone → still Allowed (.NET falls back to the parent listing); only `(RA)` + `(RD)` on its parent → Denied. Auditor's view: acceptable, normal profile ACLs are listable by the user; WP-0.5 docs should add "if `serve` reports 'could not be inspected', move the repo or fix that folder's ACL".
- icacls test cleanup: TearDown always runs; `(R)` deny excludes DELETE so the file is removed regardless; `%TEMP%\RvtDevHarness-RepoPolicyTests-*` empty after the run.
- New notes: N7 message reads "...reparse points.: {msg}" (period then colon, as A2 literally asked — optional cosmetic); N8 fixture fields (`_unreadableConfigPath`, `_junctionLink`, `_configPaths`, `_tempDirs`) never cleared, so later TearDowns re-run `icacls /remove:d` on a gone file (harmless). Both deferred to the Phase 0 wrap-up.
- Suite: `Passed! - Failed: 0, Passed: 981, Skipped: 0, Total: 981`; Mcp build 0 errors; all 10 `Check_*` tests Passed (none Ignored).
- Still open from the first audit (not A2 scope): N1 (`FindConfig` upward search), N2, N3, N5 (`BridgeOptions.cs:19` doc) → WP-0.5.
