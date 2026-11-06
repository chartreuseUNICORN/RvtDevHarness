# Audit — WP-0.4 [sec] MCP audit log + backpressure

Auditor: opus (adversarial auditor role), 2026-11-06. Diff scope (uncommitted): `src\RvtDevHarness.Mcp\McpAuditLog.cs` (new),
`src\RvtDevHarness.Mcp\CliToolRunner.cs`, `src\RvtDevHarness.Mcp\HarnessTools.cs` (toolName hunks only),
`tests\RvtDevHarness.Tests.Unit\McpAuditLogTests.cs` (new), `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs`.
Spec: `.claude\worklog\wp\WP-0.4.md` with §11 Amendment A1 controlling.

**Verdict: FAIL** — one blocking (F1: the unit suite writes into the user's REAL `%LOCALAPPDATA%\RvtDevHarness\audit` ledger,
partly spec-induced), three non-blocking, five notes. Code conformance to §5/§11, backpressure, never-throw, NDJSON validity and
redaction of the prescribed set all reproduce; every verification command reproduces green.

Present but NOT audited here (WP-0.3, already accepted): `HarnessToolResult.cs`, `StaticCatalogTests.cs`, the `ReadOnly=/Destructive=/
Idempotent=/OpenWorld=` attribute hunks in `HarnessTools.cs`, the `ToCallToolResult` envelope hunk in `CliToolRunner.cs` (lines ~136-190)
and the 9 `ToCallToolResult_*`/`CapUtf8_*`/`Tail_*` tests in `CliToolRunnerTests.cs`.

## Claims checked

| # | claim / item | result | evidence |
|---|---|---|---|
| C1 | Mcp build 0 errors | holds | `dotnet build ...RvtDevHarness.Mcp.csproj -c Debug` → `Build succeeded.` / `0 Warning(s)` / `0 Error(s)` |
| C2 | unit suite 1040/1040 | holds | `run-unit-tests.ps1` → `Passed!  - Failed:     0, Passed:  1040, Skipped:     0, Total:  1040, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`. 1021 + 13 (`McpAuditLogTests`) + 6 new WP-0.4 tests in `CliToolRunnerTests` = 1040 (A1 §7). |
| C3 | filtered run green | holds | `dotnet test ... --filter "FullyQualifiedName~McpAuditLog\|FullyQualifiedName~CliToolRunnerTests"` → `Passed!  - Failed:     0, Passed:    38, Skipped:     0, Total:    38, Duration: 521 ms - RvtDevHarness.Tests.Unit.dll (net8.0)` (stderr also shows `McpAuditLog: failed to write a line.` once — the unwritable-dir test's warn-once, expected). |
| C4 | Tests.Revit `Debug R24` builds | holds | `Build succeeded.` / `0 Warning(s)` / `0 Error(s)` |
| C5 | shim untouched | holds | `git diff --stat -- src/RvtDevHarness.Shim` → empty. Also `src/RvtDevHarness.Protocol` → empty. |
| C6 | no PackageReference / csproj change | holds | `git diff --stat -- '*.csproj'` → empty. `McpAuditLog` uses only BCL (`System.Security.Cryptography`, `System.Text.Json`, already referenced). |
| C7 | (item 1) every `[McpServerTool]` `runner.Run` carries a non-null `toolName` | holds | 11 `McpServerTool(` attributes; 13 `runner.Run(` sites in `HarnessTools.cs` (lines 60, 77, 130, 142, 151, 239, 301, 317, 332, 346, 367, 386, 397) all pass `toolName`. `EvalOrPreview` forwards to all three inner calls (130/142/151), `PreviewOptions` to its one (239); callers pass `"revit_eval"` / `"revit_preview"`. No other `runner.Run` in `src\RvtDevHarness.Mcp` (grep). |
| C8 | HarnessTools.cs diff = toolName additions + 2 trailing optional params (+ WP-0.3 attribute hunks) | holds | Non-attribute hunks are only `toolName:` named args, `string? toolName = null` on `EvalOrPreview`/`PreviewOptions`, and the positional `"revit_eval"`/`"revit_preview"` at the two call sites. No Description/Name change. |
| C9 | (item 4) backpressure: 5 admitted, 6th refused with exit 5, command not invoked, `_inFlight` back to 0 on every path | holds | `CliToolRunner.cs:79-86` refusal decrements, audits, returns `ExitCodes.BusyOrTimeout`; `:121-124` `finally` decrements admitted calls incl. env-factory-throws and command-throws. Probe P5 (50 concurrent): `InFlight while blocked: 5`, `codes: 1x5,5x45; factoryCalls=5; InFlight after=0`, `audit lines: 50; all parse: True`. |
| C10 | (item 5) `Record` never throws, warn-once, real result still returned | holds | `McpAuditLog.cs:63-73` `catch (Exception)` around the whole path incl. `Directory.CreateDirectory` and `BuildLine`; static `_warned` + `Interlocked.Exchange` → once per process. Probe P6. `Redact(null)` NREs but is inside the try. |
| C11 | (item 3) NDJSON validity / escaping | holds | `JsonSerializer.Serialize(Dictionary)`, default encoder. Probe P4: tool `t"o\o<LF>l<U+0001><>é`, arg `x"y\z<CR><LF>` → one physical line, `"tool":"t\u0022o\\o\nl\u0001\u003C\u003E\u00E9"`, round-trips equal. Side effect → F3. |
| C12 | (item 2) redaction of the A1 set; `--using` spelling | holds for the prescribed set | `HarnessToolArgs.cs:254` emits `--using`; `McpAuditLog.cs:114` matches it. Probes P1. Leaks outside the prescribed set → F2. |
| C13 | argsHash over UNREDACTED args incl. verb | holds | `BuildLine` hashes `args` (`:83`); `Run` passes `originalArgsForAudit` captured before verb stripping (`CliToolRunner.cs:67`). Brute-forceability → F4. |
| C14 | `runId` null; exit codes not renumbered | holds | `McpAuditLog.cs:84` `["runId"] = null`; `ExitCodes.cs:22 BusyOrTimeout = 5`; Protocol diff empty. |
| C15 | (item 6) tests never write under the real `%LOCALAPPDATA%\RvtDevHarness\audit` | **FAILS** | F1. |
| C16 | `[Timeout(10000)]` replaced by bounded `Task.Run(...).Wait(10 s)` | accepted | Deviation from A1 §3 justified in the test comment; the bounded wait turns a regression (no cap → 6th blocks on `_gate.Wait()`) into an assertion failure instead of a hang (leaks one blocked pool thread only in that failure case). |
| C17 | spec Verification step 5 "scoped diff lists FIVE paths" | not literally checkable | `git diff --stat` lists 3 because `McpAuditLog.cs`/`McpAuditLogTests.cs` are untracked (`??`). No out-of-scope path changed by this WP. |
| C18 | tests are real | mostly | All 19 new tests fail to compile without the change (`McpAuditLog`, 3-arg ctor, `InFlight`, 4-arg `Run`). Gaps → F5, F8. |

## Findings

**F1 — blocking — `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs:286` (new `Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth`), `CliToolRunnerTests.cs:98,112,124,136,147,159,170` (pre-existing), and the unmodified factories in `HarnessToolsArgValidationTests.cs:25`, `HarnessToolsPreviewTests.cs:59`, `ServeHostIntegrationTests.cs:55`, `BridgeRelayIntegrationTests.cs:105`; root cause `src\RvtDevHarness.Mcp\CliToolRunner.cs:54` (`auditLog ?? McpAuditLog.CreateDefault()`).**
Every `CliToolRunner` built with the 2-arg constructor now audits to the production ledger, so the unit suite writes fake entries into the
user's real `%LOCALAPPDATA%\RvtDevHarness\audit\mcp-20261106.ndjson`.
Evidence: the file already held 60 lines when this audit started, first line `"ts":"2026-11-06T19:22:45..."` (created by the engineer's own
test runs; contents: `"tool":null` x55, `"harness_status"` x4, `"harness_test"` x1). After my full suite run: 60 → 98 (+38). After my filtered
run: 98 → 112 (+14). Lines added by one full run include `"tool":"harness_status","redactedArgs":["status","--json"]` x4 and
`"tool":"harness_test","redactedArgs":["test","-filter","\u003Clen=22\u003E","-project","tests\\Foo\\"]` — indistinguishable from real MCP
calls. The new six-call test alone writes 6 lines (the one WP-0.4 test that omits a temp `McpAuditLog`).
Why blocking: the WP's product is a durable audit ledger a human may later rely on or share; every developer test run now forges entries into
it, and the brief's test-hygiene rule (item 6) is violated. The pre-existing writers are spec-induced (§6 "existing call sites ... compiling and
passing unmodified" + default = `CreateDefault()`); the new six-call test is not.
Fix (describe only): (a) in scope: give `Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth` and every 2-arg site in
`CliToolRunnerTests.cs` a temp-dir `McpAuditLog` (the file already has `NewTempAuditDir`/`DeleteIfExists`); (b) needs an amendment for the four
other test files: either pass a temp-dir `McpAuditLog` from each test factory, or invert the default — make the 2-arg ctor use a null/no-op log
and have the two production sites (`ServeHost.cs:167`, `StaticCatalog.cs:52`) pass `McpAuditLog.CreateDefault()` explicitly, with a test pinning
that `ServeHost` does. Add a guard test (e.g. a `[SetUpFixture]` that snapshots the real ledger's line count before/after, or a check that no
`CreateDefault()` runner is ever `Run` in tests). Then tell the human the real file currently contains only test traffic and can be deleted
(this audit did not delete it).

**F2 — non-blocking (spec gap) — `McpAuditLog.cs:98-120` vs `HarnessToolArgs.cs:58-82,195-230,290-299`.**
Model-supplied free text outside the A1 redaction set is written in cleartext: the `run`/`reload-run`/`build` command `name` (positional args[1]),
the `-project` value (`harness_test`; seen in the real file as `"-project","tests\\Foo\\"`), the `--revit-version` value (an unvalidated string the
model chooses), and the `--file` value (a resolved absolute path under `%LOCALAPPDATA%`, i.e. it carries the Windows user name). Probe:
`Redact(["run","SECRETNAME","--json"])` → unchanged; `Redact(["status","--json","--revit-version","SECRETVER"])` → unchanged. Conformant with
§5/A1 §6 as written, so not blocking; it contradicts the §8 rationale ("model-supplied free text ... never in cleartext") for an agent that
smuggles text through those fields.
Fix: amend the rule to an allow-list (keep verbs, flag names, and `--pid`/`--timeout`/`--tail` values that parse as integers; tag everything else),
or at minimum add `-project`, `--revit-version`, `--file` and positional args[1] for `run`/`reload-run`/`build`.

**F3 — non-blocking — `McpAuditLog.cs:88` (`JsonSerializer.Serialize(fields)` with the default `JavaScriptEncoder`).**
`<` and `>` are HTML-escaped, so every placeholder is written as `\u003Clen=8\u003E`, never as the literal `<len=8>`; non-ASCII text is `\uXXXX`.
JSON-valid and safe, but spec §9 Done ("contains ... only `<len=N>` placeholders — confirmed by reading the temp-dir file") cannot be confirmed by a
human reading or grepping the file: `grep '<len='` over the real ledger returns nothing.
Fix: serialize with `JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }` (still escapes `"`, `\` and control chars)
or a placeholder without `<>`; add a test that reads the raw line.

**F4 — note — `McpAuditLog.cs:91-96`.** `argsHash` is unsalted SHA-256 of `\0`-joined args, and the tag discloses the exact length: a low-entropy
snippet/label (e.g. `doc.Title`, `Option A`) is confirmable offline by anyone holding the file plus a guess list. The join is not injective:
`HashArgs([])` == `HashArgs([""])` (`e3b0c442...b855`) and `HashArgs(["a\0b"])` == `HashArgs(["a","b"])` (probe: `True`). Prescribed verbatim by §5,
so accepted; carry forward (HMAC with a per-install key; length-prefixed encoding) before the ledger leaves the machine.

**F5 — non-blocking — `McpAuditLogTests.cs:117-135`, `CliToolRunnerTests.cs:196-217`.** No test pins the controlling rail at the FILE level:
`Record_WritesOneNdjsonLineWithTheSevenFields` writes `"SELECT *"` but asserts nothing about `redactedArgs`, and no runner test asserts a snippet is
absent from the file. Mutation by reasoning: change `McpAuditLog.cs:82` to `["redactedArgs"] = args` → all 19 new tests still pass (the `Redact_*`
tests call `Redact` directly). Fix: in `Record_WritesOneNdjsonLineWithTheSevenFields` assert `redactedArgs[1] == "<len=8>"` and that the raw file
text does not contain `SELECT *`; same in one runner test with a `query` vector.

**F6 — note — `McpAuditLog.cs:108`.** Positional redaction is by verb only, so `preview --clear` (`HarnessToolArgs.cs:53`) is logged as
`["preview","<len=7>","--json"]`; a withdrawal is distinguishable from a 7-char preview snippet only via `argsHash`. Leaks nothing.
Fix (optional): leave args[1] literal when `args[0]=="preview" && args[1]=="--clear"` exactly.

**F7 — note — `CliToolRunner.cs:79-86`.** A refused caller's transient increment can make a concurrent caller see `> 5` while only 4 are admitted,
producing a spurious exit 5 at the boundary. Fail-safe direction (admission needs a post-increment value ≤ 5 and transients only inflate it, so
never more than 5 admitted). Accept; document exit 5 as retryable.

**F8 — note — `CliToolRunnerTests.cs:268-275`.** `Run_WithNoAuditLogArgument_DefaultsToCreateDefault` asserts only that construction does not throw;
it passes with any default (or none). Spec-shaped (§6). The test-only `InFlight` is public API on a production type (A1 §2 asked for it). The temp
parents `%TEMP%\RvtDevHarnessMcpAuditTests` and `%TEMP%\RvtDevHarnessTests` are left behind empty (per-test subdirs are deleted).

**F9 — note — `CliToolRunner.cs:91`.** `_gate.Wait()` is still unbounded for the 4 admitted waiters: if the running command hangs, they wait as
long as it does (the cap bounds queue length, not wait time). Outside this WP's objective; carry forward.

## Reproduced verification

1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` → `Build succeeded.` `0 Warning(s)` `0 Error(s)`
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` → `Passed!  - Failed:     0, Passed:  1040, Skipped:     0, Total:  1040, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
3. `dotnet test ...\RvtDevHarness.Tests.Unit.csproj --filter "FullyQualifiedName~McpAuditLog|FullyQualifiedName~CliToolRunnerTests"` → `Passed!  - Failed:     0, Passed:    38, Skipped:     0, Total:    38, Duration: 521 ms - RvtDevHarness.Tests.Unit.dll (net8.0)`
4. `dotnet build ...\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` → `Build succeeded.` `0 Warning(s)` `0 Error(s)`
5. Scoped `git diff --stat` (5 paths) → `CliToolRunner.cs | 89`, `HarnessTools.cs | 66`, `CliToolRunnerTests.cs | 323`, `3 files changed, 431 insertions(+), 47 deletions(-)`; the two new files are untracked (`??`).
6. `git diff --stat -- src/RvtDevHarness.Shim` → empty. `git diff --stat -- '*.csproj'` → empty.
7. Real ledger line count: 60 (before) → 98 (after step 2) → 112 (after step 3) (F1).

## Rail probes

Scratch console in the session scratchpad referencing the built `RvtDevHarness.Mcp.dll`; probe audit dir under `%TEMP%\probe04-audit-<guid>`, deleted
afterwards (`tmp deleted: True`); the real ledger stayed at 112 lines across the probe run. Probe project deleted.

- P1 Redact edge cases:
  - flag as last arg `["eval","s","--using"]` → `[eval | <len=1> | --using]` (no OOB, nothing to leak)
  - repeated flag `["eval","s","--label","A1","--label","B22"]` → `[eval | <len=1> | --label | <len=2> | --label | <len=3>]`
  - snippet with LF, quotes, é, emoji → `[query | <len=8> | --json]` (UTF-16 length)
  - verb not at args[0] `["--json","eval","SECRET"]` → `[--json | eval | SECRET]` (leak, but unreachable: every `HarnessToolArgs` builder puts the verb first)
  - `-filter` value starting with `-` `["test","-filter","-secret"]` → `[test | -filter | <len=7>]`
  - flag in positional slot 1 `["query","--label","SECRET"]` → `[query | <len=7> | SECRET]` (leak, but unreachable: `Snippet()` always puts the snippet at [1])
  - redacted value equal to a flag name `["eval","s","--using","--transaction","SECRET"]` → `[eval | <len=1> | --using | <len=13> | SECRET]` (the value is tagged in place before the loop reaches it, so it cannot re-arm; trailing `SECRET` is a positional no builder emits)
  - case `["Query","SECRET"]` → unchanged (unreachable: verbs are lowercase constants)
  - `preview --clear` → `[preview | <len=7> | --json]` (F6); `run SECRETNAME`, `--revit-version SECRETVER` → cleartext (F2); `[]` → `[]`; `Redact(null)` → NRE (caught by `Record`)
- P2 hash: `HashArgs([])` = `HashArgs([""])` = `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`; `["a\0b"]` vs `["a","b"]` collide → `True` (F4).
- P3 null tool: `BuildLine(null, [], 5, 0)` → `"tool":null`, `"runId":null`, 7 keys.
- P4 NDJSON escaping: see C11 — one physical line, exact round-trip.
- P5 burst of 50 concurrent `Run` calls (factory blocks inside the gate, then throws `IOException`): `InFlight while blocked: 5`; `codes: 1x5,5x45; factoryCalls=5; InFlight after=0`; `audit lines: 50; all parse: True`. Refused calls never reached the factory/command; the counter returned to 0 after the exception path.
- P6 audit write failure (auditDir = an existing file) during a real `Run`: `exit=1 stderr=Unhandled error: nope inflight=0`; exactly one `McpAuditLog: failed to write a line.` on stderr.
- P7 gate/guard/preflight/trust boundary: WP touches none. No protocol path added; `CliToolRunner` is reached only from `[McpServerTool]` methods (and `StaticCatalog`'s DI registration); the stdio bridge still never constructs a runner (grep). No dialog, no shim change, no PackageReference.

## Spec quality notes

- SQ1 (caused F1): §6 required the existing 2-arg call sites to stay unmodified while §5.2 made the 2-arg default the production ledger; together
  they guarantee test traffic in `%LOCALAPPDATA%`. The spec should have injected a temp log in every test factory or had the production sites pass
  `CreateDefault()` explicitly. A1 §3 described the six-call test as "one runner" without requiring a temp log; only its companion test got one.
- SQ2 (F2): the redaction set is a deny-list of known free-text flags, while §8 states the rail as "model-supplied free text never in cleartext";
  a deny-list cannot guarantee that as tool parameters grow. Prefer an allow-list of literal tokens.
- SQ3 (F3): §9's "confirmed by reading the file" did not anticipate `System.Text.Json`'s default HTML-safe escaping of `<`/`>`.
- SQ4: Verification step 5 (`git diff --stat` over the file set) cannot list untracked new files; use `git status --short -- <paths>` or `git add -N` first.
- SQ5: A1 §3 asked for `[Timeout]`, which NUnit does not support on net8 (the engineer's deviation, C16, is correct); future specs should prescribe the bounded-`Wait` shape.

## Residuals / carry-forward

1. F1 must be fixed (amendment needed for the four test files outside the table, or the default inverted via `ServeHost.cs`/`StaticCatalog.cs`).
2. Human action after F1 lands: inspect and delete `%LOCALAPPDATA%\RvtDevHarness\audit\mcp-20261106.ndjson` (112 lines at audit end, all test traffic as far as this audit can tell).
3. F2/F3/F5: fold into the same amendment (allow-list redaction, relaxed encoder, file-level redaction assertion).
4. F4: revisit (HMAC, injective encoding) before the ledger is shared off-machine or Phase 3 links it to `runId`.
5. F9: the 4 admitted waiters still wait unboundedly behind a hung command; a bounded `_gate.Wait(timeout)` returning exit 5 is a later WP.
6. No live-Revit behaviour in scope; the real `serve` path audits only after `install-mcp` (not run by this audit).

## Re-audit (A2) — same auditor, 2026-11-06

**Verdict: PASS.** F1, F3 and F5 are closed. No blocking or non-blocking findings remain; two new notes (R1, R2). F2, F4 and F6-F9 carry
forward per A2 §8.

### Real-ledger criterion (F1) — read-only, `$env:LOCALAPPDATA\RvtDevHarness\audit\mcp-20261106.ndjson`

| when | lines | bytes | LastWriteTime |
|---|---|---|---|
| before any run (re-audit start) | 126 | 27049 | 2026-11-06T13:42:37.8137081-06:00 |
| after full suite | 126 | 27049 | 2026-11-06T13:42:37.8137081-06:00 |
| after filtered run + Tests.Revit build | 126 | 27049 | 2026-11-06T13:42:37.8137081-06:00 |
| after the F3 probe | 126 | 27049 | 2026-11-06T13:42:37.8137081-06:00 |

Unchanged throughout, so F1 passes. The 112 → 126 growth since the first audit is the engineer's red run (19:42:37Z = 13:42:37 local), made
before the constructor change. The file is still there; the human decides what to do with it. This audit did not modify it.

**"Absent" discrepancy:** the engineer's "absent before and after" is false. Bash is not the likely cause: in this environment Bash's
`$LOCALAPPDATA` = `C:\Users\mattycakes\AppData\Local` and `test -f` finds the file. The single check run: in pwsh, `Test-Path '%LOCALAPPDATA%\RvtDevHarness\audit\mcp-20261106.ndjson'`
→ `False` (cmd-style `%VAR%` is not expanded in PowerShell), while `Test-Path "$env:LOCALAPPDATA\..."` → `True`. Most likely cause: the engineer
checked the cmd-style path in pwsh. Spec §12.7 step 9 itself writes the path as `%LOCALAPPDATA%`, which invites this (SQ6).

### Claims checked (A2)

| # | claim | result | evidence |
|---|---|---|---|
| A1 | 3rd ctor param required, null = no audit | holds | `CliToolRunner.cs:55` `McpAuditLog? auditLog` with no default; `:58` stores it; `:89` and `:117` use `_auditLog?.Record(...)`. `<param>` doc says what A2 §1 asked. |
| A2 | production sites | holds | `ServeHost.cs:167` passes `McpAuditLog.CreateDefault()`; `StaticCatalog.cs:52` passes `auditLog: null` plus the appended comment. Each diff is one code line (+ one comment line in StaticCatalog). |
| A3 | every `new CliToolRunner(` has a 3rd argument | holds | grep across `src` and `tests`: 2 src sites + 17 test sites. 7 single-line sites in `CliToolRunnerTests` show `auditLog: null` (98, 112, 124, 136, 147, 159, 170) and the six-call test (277) also uses `auditLog: null`; 4 sites use a temp `McpAuditLog(tempDir)` (203, 227, 250, 324). The 4 multi-line sites (`BridgeRelayIntegrationTests.cs:105`, `HarnessToolsArgValidationTests.cs:25`, `HarnessToolsPreviewTests.cs:59`, `ServeHostIntegrationTests.cs:55`) gained `auditLog: null` (diffs read). The 2-arg form no longer compiles, so a missed site would have broken the build. |
| A4 | no test passes `McpAuditLog.CreateDefault()` | holds | `grep -rn CreateDefault src tests` (source files): the only `McpAuditLog.CreateDefault` call is `ServeHost.cs:167`. No test source references it. |
| A5 | A1 default test deleted | holds | `grep DefaultsToCreateDefault tests/...` → no hits. |
| A6 | F3: relaxed encoder | holds | `McpAuditLog.cs:43-46` static `JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }`, used at `:99`. Probe (temp dir, same vector as the F5 test): `{"ts":...,"tool":"revit_eval","redactedArgs":["eval","<len=21>","--transaction","<len=16>"],...}`: literal `<len=`, `contains sentinel: False`, one physical line, `JsonDocument.Parse` ok. Hostile second record (tool `t<U+2028>x<LF>"<&>'`, arg `a<CR><LF>b<NUL>c<U+2029>`) → `"tool":"t\u2028x\n\"<&>'"`, `"a\r\nb\u0000c\u2029"`: still one physical line (`physical lines: 2` for 2 records), parses. `<&>'` is now raw, which is fine for an NDJSON file. Temp dir deleted. |
| A7 | F5 test is real | holds | `McpAuditLogTests.cs:191-207` asserts the literal `<len=21>`/`<len=16>` (computed from the sentinels), `Does.Not.Contain` for both sentinels on the raw line, and a successful `JsonDocument.Parse`. Mutation by reasoning: if `BuildLine` wrote raw `args`, the line contains `SENTINEL_SNIPPET_7f3a` and the assertion on `:204` fails. Under A1's default encoder the `<len=` assertion on `:202` fails (the stated red). |
| A8 | real-dir guard test | holds as written; weak (R1) | `:210-231` records exists / file count / today's file length for the default dir, runs one `Record` into a temp dir, asserts all three unchanged. It only reads the real directory. |
| A9 | totals | holds | 15 `[Test]` in `McpAuditLogTests` (13 + 2); 1040 − 1 + 2 = 1041. |
| A10 | rails | holds | `git diff --stat -- src/RvtDevHarness.Shim '*.csproj' src/RvtDevHarness.Protocol` → empty. |

### Reproduced verification (A2)

1. Mcp build `-c Debug` → `0 Warning(s)` `0 Error(s)`
2. `run-unit-tests.ps1` → `Passed!  - Failed:     0, Passed:  1041, Skipped:     0, Total:  1041, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)`
3. Filtered `FullyQualifiedName~McpAuditLog|FullyQualifiedName~CliToolRunnerTests` → `Passed!  - Failed:     0, Passed:    39, Skipped:     0, Total:    39, Duration: 483 ms - RvtDevHarness.Tests.Unit.dll (net8.0)`
4. Tests.Revit `-c "Debug R24"` → `0 Warning(s)` `0 Error(s)`
5. Ledger 126/27049 B/13:42:37.8137081 before and after steps 2-3 (table above).

### New findings (A2)

**R1 — note — `McpAuditLogTests.cs:210-231`.** `Record_ToTempDir_NeverTouchesTheDefaultAuditDirectory` is close to tautological. It proves that a
temp-dir `McpAuditLog` does not write to the default dir, but it cannot catch the F1 regression class: another test building a runner with
`CreateDefault()`. That class is now prevented structurally (required parameter, and no test source references `CreateDefault`), plus the
before/after ledger check in verification step 9. Optional hardening: a `[SetUpFixture]` that compares the real ledger's length at assembly
start and end, or a source-scan test that fails if any file under `tests\` contains `McpAuditLog.CreateDefault`.

**R2 — note — `McpAuditLog.cs:43-46`.** The encoder now lives in a static field initializer, which runs before `Record`'s `try`. A type-init
failure therefore escapes the never-throw contract as a `TypeInitializationException`. Observed only in a scratch probe that lacked the
`System.Text.Json` 10.0 runtime dependency (`The type initializer for 'RvtDevHarness.Mcp.McpAuditLog' threw an exception` → FileNotFound
`System.Text.Json, Version=10.0.0.0`). Not reachable in the shipped `RvtDevHarness.Mcp` bin, which carries that assembly. Optional: create the
options lazily inside the `try`.

### Spec quality notes (A2)

- SQ6: §12.7 step 9 writes the ledger path as `%LOCALAPPDATA%\...` for a pwsh command (`Get-Content ... | Measure-Object -Line`). In pwsh that
  does not expand, and it is the likely origin of the false "absent" report. Specs should write `$env:LOCALAPPDATA` for pwsh steps.
- SQ7: §12.5 states the expected placeholders as `"<len=20>"` and `"<len=14>"`, but the sentinels are 21 and 16 characters. The engineer's test
  computes the lengths, so it is right; the spec's arithmetic was wrong.

### Residuals after A2

F2 (allow-list redaction of `-project`/`--file`/`--revit-version`/run-build `name`), F4 (unsalted hash, `\0`-join collisions), F6, F7, F8 (public
`InFlight`, empty `%TEMP%` parents), F9 (unbounded wait behind a hung command), R1, R2. Human: decide on the 126-line test-only real ledger
`mcp-20261106.ndjson`.
