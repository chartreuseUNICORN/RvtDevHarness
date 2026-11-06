# Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`

Auditor: opus (medium), 2026-11-06. Diff scope: `scripts\run-unit-tests.ps1`, `src\RvtDevHarness.Mcp\HarnessToolArgs.cs`,
`src\RvtDevHarness.Mcp\HarnessTools.cs` (only `HarnessTest`/`HarnessLogs`), `tests\RvtDevHarness.Tests.Unit\HarnessToolArgsTests.cs`.

**Verdict: FAIL** — one major (F1, spec-induced), three minors, four notes. Spec conformance and all verification steps reproduce.
Disposition (orchestrator): escalated to `security-executor` per strategy §2 (first FAIL on a `[sec]` WP); F1–F4, F7, F8 folded into spec §11 Amendment A1; re-audit PASS (below).

## Findings

| id | severity | file:line | what is wrong | failure scenario | minimal fix |
|---|---|---|---|---|---|
| F1 | **major** | `HarnessToolArgs.cs:116` (`TestFilterPattern` allows `&\|()!=`) with `Cli\Commands\TestCommand.cs:54,86-90` (`QuoteArg` quotes only on whitespace; `.cmd`/`.bat` runners launch directly so `cmd.exe` parses the line) | Whitespace-free values reach a `.cmd`/`.bat` runner unquoted; cmd metacharacters execute. | Real MCP path, scratch repo with `testRunner: echo.cmd`: `HarnessTest(runner, "x&whoami", null)` printed `Running test runner: ...\echo.cmd -filter x&whoami` then ran `whoami`; `x&hostname&ver` ran both; `=` acts as a cmd separator (`x&ping=-n=1=127.0.0.1` reached ping). With a space (`a b&whoami`) the value was quoted and NOT executed. This repo's runner is `.ps1` → not exploitable as configured. | Quote in `TestCommand.QuoteArg` on cmd metacharacters (or always); unit test with a `.cmd` runner + fake `IProcessRunner`. Needs `TestCommand.cs` (outside WP files) → amendment. Dropping `&\|()!` from the regex would break compound NUnit filters. |
| F2 | minor | `HarnessToolArgs.cs:116-117` | `$` matches before a final `\n` in .NET, so one trailing LF passes. | `TryValidateTestFilter("Foo\n")` → true; PS 5.1 got `FILTER=[Foo<LF>]`; through `.cmd` the line was cut at the LF. No injection (only one LF possible). | Anchor with `\z`. |
| F3 | minor (spec) | `HarnessToolArgs.cs:94-97` with `LogsCommand.cs` (CLEF-only parser) | `shim` → `shim.log` is plain text (`ShimLog.cs:113`); `LogsCommand` renders only CLEF. One enum value always returns nothing. | `HarnessLogs(file:"shim")` → exit 0, `skipped 2665 malformed lines`, zero entries, though the description promises `"shim" (shim.log)`. | Map `shim` to the renderable log, or remove it, or teach `LogsCommand` plain text; fix the description. |
| F4 | minor | `HarnessToolArgs.cs:116,117` | Leading `-` accepted for filter/project. | `-filter -project` → PS 5.1 `Missing an argument for parameter 'filter'` (exit 1): DoS only; no cross-binding observed (`-filter -x -project -y` bound exactly). Whether `dotnet test --filter -x` treats it as an option: unconfirmed (scratch classlib exit 0 either way). | Reject a leading `-` in both validators. |
| F5 | note | `HarnessTools.cs:364-370` | `file` is a JSON `string` in the schema; the closed set is prose only. | Agent cannot discover values from `inputSchema`. | Optional: C# enum parameter so the SDK emits `enum`. |
| F6 | note | `HarnessToolArgs.cs:132-153` | Containment is lexical against a fixed anchor; no test-project or reparse check. | `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj` accepted (`dotnet test` builds, runs nothing, exit 0); `scripts\x.cmd` accepted but `dotnet test evil.cmd` fails MSB4025 without side effects; an in-repo `.dll` would load as a test container. All in-repo code, same trust as `harness_build` → in scope per the plan. | None required; optionally restrict to `.csproj`/`.sln`/directory. |
| F7 | note | `HarnessToolArgs.cs:109,126,138,143,149` | Error messages echo unbounded input; a 261-char project is reported as "contains characters outside". | 100000-char `file` → 100060-char error. | Truncate the echo; separate length message. |
| F8 | note | `HarnessToolArgsTests.cs` | No tool-level test proves invalid `filter`/`project`/`file` returns exit 7 WITHOUT calling the runner (§5.2 rule 1); no tests for 261 chars, trailing LF, cmd metacharacters. | A regression that calls the CLI before validating still passes. | `HarnessTools` tests with a throwing environment factory. |

## Reproduced verification

1. Mcp build → `0 Warning(s) 0 Error(s)`. 2. Cli build → `0 Warning(s) 0 Error(s)`.
3. `scripts\run-unit-tests.ps1` → `Passed! - Failed: 0, Passed: 981, Skipped: 0, Total: 981`, EXIT 0.
4. `-filter "FullyQualifiedName~HarnessToolArgsTests"` → `Passed: 35 ... Total: 35`, EXIT 0, under both pwsh and Windows PowerShell 5.1 `-File`.
5. `-project tests/RvtDevHarness.Tests.Unit -filter ...` → `Total: 35` (so `-project` binds). 6. PS 5.1 `|` compound filter → `Total: 7`.
7. `-project tests/Nope` → `MSB1009`, EXIT 1.
Spec conformance: §5.1–§5.5 verbatim with §8 reconciliation; every claimed line number checks out; §9 greps empty; 12 §6 tests present
(35 `[Test]` in file); nothing beyond spec added; the "diff against WP-0.2a tip" criterion not mechanically checkable (0.2a uncommitted).

## Rail probes

`TryResolveLogFile`: `shim`/`clef`/`cli` → true, `%LOCALAPPDATA%\RvtDevHarness\logs\{shim.log, shim.clef, cli.log}`. `SHIM`, `shim `,
`shim\0`, ` shim`, `shim\n`, `cli\r`, `..\..\x`, `C:\Windows\x`, `shim.log`, Cyrillic `ѕhim`, fullwidth `ｓhim` → false (exact,
case-sensitive). Empty/whitespace → true, null path. 100000 chars → false (F7). MCP path: `..\..\x`, `C:\Windows\win.ini`, `SHIM` → exit 7
without CLI; `cli` → exit 7 "Log file not found at '...\cli.log'" (sane); `clef`/omitted → `shim.clef`; `shim` → zero entries (F3).
`TryValidateTestFilter`: accepted `FullyQualifiedName~Foo`, `-project`, `-ExecutionPolicy`, `-File`, `a b`, `x&calc`, `x|calc`, `(a)`,
`!a`, `*`, `Name=*`, `Foo\n` (F2), 200 chars, `   `; rejected `--%`, `Foo\r\n`, `Foo;rm`, `$(calc)`, `a\`, `a \`, 201 chars, NBSP, TAB,
U+2028. PS 5.1 `-File`: every accepted value bound to `$filter` exactly, `$args` empty; `a -project x` quoted as one token;
`-filter`/`-project` as values → MissingArgument exit 1; no rebinding. dotnet receives `--filter x&calc` / `(a)|!b` as single argv tokens
(launched without cmd → inert). `.cmd` runner: `x&whoami` ran whoami; `x&hostname&ver` ran both; `(a)|!b` became a pipe (F1).
Trailing-backslash quote trick impossible (`\` rejected). VSTest grammar: `*`/`()` only select tests.
`TryValidateTestProject`: rejected `..\x`, `tests\..\..\x`, `C:\x`, `\x`, `\\srv\share`, `/x`, `//srv/share`, `C:x`, `tests/../..`,
`x\..`, `.`, `..`, `..\ `, `tests\Foo\..\..\..\..\Windows`, `tests\x\..\..\..`, 261 chars; accepted `tests\RvtDevHarness.Tests.Unit`,
`src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj`, `scripts\x.cmd`, `scripts\run-unit-tests.ps1`, 260 chars, `...\x`, `.. \x`,
`tests\.. \..\x` (→ `anchor\tests\x`), `-project`/`-filter` (F4), `tests\x\n` (F2). `.cmd` runner: `tests\x&whoami` → exit 7 (`&` not
allowed). `a \` → `"a \"` → PS bound `PROJECT=[a "]`, value is last on the line, nothing absorbed.
ps1 under PS 5.1: `param()` after comment help valid; both params bind; splatting argv correct (`X -c Debug --filter <value>`); no params → 981.
Seam: `ShimLog.cs:41-44`, `HarnessToolArgs.cs:100-101`, `LogsCommand.cs:88` (via `env.LocalAppDataRoot` = `GetFolderPath(LocalApplicationData)`,
`CliEnvironment.cs:208`) identical. `LogsCommand --file` does `GetFullPath` with no containment — safe now only because MCP passes one of
three fixed paths. Remaining off-directory read: repo `hotreload.json` `logs.clef` (repo-configured, pre-existing).
Tests real: all §6 tests fail to compile without the change (CS1501/CS0117); weak against a permissive regex (F1/F2/F4 uncaught); no tool-level test (F8).

## Spec quality notes

1. §5.3's regex was judged only against PowerShell `-File` and the VSTest grammar; `TestCommand` also launches `.cmd`/`.bat` directly —
   the plan's threat line (".ps1 under Bypass") did not cover it. 2. §5.1's `shim` → `shim.log` not checked against what `LogsCommand`
   renders (F3). 3. Anchor with `\z`. 4. §9 "diff against the tip of WP-0.2a" uncheckable while 0.2a is uncommitted.

## Re-audit after Amendment A1 (same auditor, 2026-11-06)

**Verdict: PASS.** F1–F4 closed; F7, F8 addressed; no regressions from the always-quote quoter.

- F1: `TestCommand.QuoteArg` (`TestCommand.cs:107`, called at :55) quotes every argument by CommandLineToArgvW rules (2N trailing backslashes
  before the closing quote, 2N+1 before an embedded `"`, `"` → `\"`); tests `CmdRunner_QuotesEveryForwardedArgument`, `QuotesByCommandLineToArgvRules` (7 cases),
  `ForwardedArguments_RoundTripThroughCommandLineToArgvW` (real shell32 round trip). `.cmd` probes: `x&whoami`, `x&hostname&ver`, `(a)|!b`, with project `tests\Foo\`
  → `CMDARGS=["-filter" "x&whoami"]` etc., exit 0, nothing executed.
- F2: both regexes end in `\z` (`HarnessToolArgs.cs:142-143`); `Foo\n` / `tests\x\n` → exit 7. F4: `StartsWithDash` (`TrimStart(' ')`, before length/regex);
  `-project`, ` -x`, `-filter` → exit 7 "must not start with '-'". F3: `shim`/`clef` → `shim.clef`, `cli` → `cli.log` (Ordinal); description at `HarnessTools.cs:369-370`; §10 note.
- F7: `Echo` truncates to 80 chars + `…`; length checks precede the regex with their own message. F8: `HarnessToolsArgValidationTests.cs` (throwing factory, `_factoryCalls == 0`, 4 rejections + control).
- Quoter regression probes (.ps1 under PS 5.1 `-File`): `Full Name~a b`, `a -project x` (`PROJECT=[]`, `$args` empty), `Name=*`, project `tests\My Proj\`, `tests\Foo\` (emitted `"tests\Foo\\"`),
  `tests\Foo\\` (emitted `"tests\Foo\\\\"`) all bound exactly; quoted `"-filter"`/`"-project"` still bind as named parameters.
- Binaries fresh: `RvtDevHarness.Mcp.dll` / `rvtharness.dll` hashes identical between bin and the e2e harness.
- Suite: `Passed!  - Failed:     0, Passed:  1010, Skipped:     0, Total:  1010`; filtered three-fixture run `Total: 73`; Cli and Mcp builds 0/0.
- New notes: N1 a `.cmd` runner reads `%1` raw (no MSVC unescaping), so it sees the doubled trailing backslash — harmless, stays inert under quoting;
  N2 trailing-LF rejection message echoes the raw LF (cosmetic). Unchanged notes F5 (`file` not a schema enum), F6 (lexical containment).
- Residual, agreed out of scope: direct `rvtharness test` CLI + `.cmd` runner + embedded `"` (BatBadBut class) — unreachable via MCP (`"`, `%`, `^` outside both sets, every
  such probe rejected); anyone typing `rvtharness test` already has a shell. Follow-up hardening candidate: refuse `"`, `%`, CR/LF when the runner is `.cmd`/`.bat`.
