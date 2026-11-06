# WP-0.2b [sec] — `harness_logs.file` becomes a closed enum; `harness_test` gets a validated `filter`/`project` schema

## 1. Objective

`harness_logs.file` must resolve only to one of three named files under the shim's fixed log
directory; `harness_test`'s free-form `args` must become a validated `filter`/`project` pair — neither
reaching the CLI/runner script until checked.

## 2. Plan items covered

Plan lines 66-68 ("Tool arguments reach too far": `harness_logs.file` reads any path,
`HarnessTools.cs:371`; `testRunner` forwards args verbatim to a `.ps1` under `-ExecutionPolicy Bypass`)
and Phase 0 item 2 (lines 140-145): `file` becomes enum `shim | clef | cli` resolved only under
`ShimLog.LogDir`; `harness_test` gets `filter` (safe-character regex) + `project` (stays inside the
repo). Strategy §3 invariant: enum values `shim | clef | cli` (line 142), WP-0.2 row (Group A). The
`repo`-removal half of P0-2 is WP-0.2a, already landed; this WP is the `file`/`harness_test` half.

Rail quoted from `RvtDevHarness\CLAUDE.md`: "Preflight is defense-in-depth; the shim-side rails are the
real controls." This WP adds MCP-boundary defense-in-depth only; `SnippetPreflight`, the transaction
gate and the save/sync guard are untouched. "Loopback only" / "no protocol path" rails are untouched
too (no transport files in scope).

## 3. Analog

`HarnessToolArgs.cs` + `HarnessToolArgsTests.cs` — every builder takes already-decided values and
returns `string[]`, never validating. Validation failures follow `HarnessTools.PreviewOptions`
(`HarnessTools.cs:212-228`): build `new ToolOutcome(UsageExitCode, string.Empty, "<message>")`, return
`CliToolRunner.ToCallToolResult(...)`, never call the CLI. This WP adds two pure validator/resolver
methods to `HarnessToolArgs.cs`, called from `HarnessTools.cs` the same way `PreviewOptions` already
pre-validates.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\HarnessToolArgs.cs` | modify | Add `TryResolveLogFile`, `ShimLogDir`, `TryValidateTestFilter`, `TryValidateTestProject`; replace `Test(IEnumerable<string>? args)` with `Test(string? filter, string? project)`. `Logs(...)` body unchanged. |
| `src\RvtDevHarness.Mcp\HarnessTools.cs` | modify | `HarnessLogs` (`:363-375`): resolve `file` via `TryResolveLogFile` first. `HarnessTest` (`:352-361`): replace `args` with `filter`/`project`, validate each, call `HarnessToolArgs.Test(filter, project)`. |
| `scripts\run-unit-tests.ps1` | modify | Add `param([string]$filter, [string]$project)`; `$project` picks the test csproj; `$filter` forwards `--filter`. |
| `tests\RvtDevHarness.Tests.Unit\HarnessToolArgsTests.cs` | modify | Replace `Test_WithPassthroughArgs_AppendsThemVerbatim`/`Test_WithNullArgs_EmitsOnlyTheVerb` (`:170-181`) with §6's cases. `Logs_With*` tests (`:184-198`) unchanged. |

Confirmed by read: `templates\**\*.ps1` has no matches — `templates\hotreload.sample.json:14` names
`scripts/run-revit-tests.ps1` but no such file exists, so no second runner to update.
`TestCommand.cs` is read-only here: it already forwards its `args` array verbatim to the runner
process (`:54,70-79`), so whatever tokens `HarnessToolArgs.Test` emits reach the script unchanged —
no edit needed.

## 5. Prescribed changes

### 5.1 `HarnessToolArgs.cs` — log-file enum (new methods; `Logs()` itself untouched)

Add `using System.IO;` and `using System.Text.RegularExpressions;` to `:1-3`.

```csharp
private static readonly Dictionary<string, string> LogFileNames = new Dictionary<string, string>
{
    ["shim"] = "shim.log", ["clef"] = "shim.clef", ["cli"] = "cli.log",
};

// %LOCALAPPDATA%\RvtDevHarness\logs — same computation as ShimLog.LogDir (Shim\ShimLog.cs:41-44) and
// LogsCommand's fallback (Cli\Commands\LogsCommand.cs:88); duplicated because Mcp must not reference
// Shim, and LogsCommand exposes no static for it.
public static string ShimLogDir => Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RvtDevHarness", "logs");

public static bool TryResolveLogFile(string? file, out string? resolvedPath, out string? error)
{
    resolvedPath = null; error = null;
    if (string.IsNullOrWhiteSpace(file)) { return true; }
    if (!LogFileNames.TryGetValue(file, out var fileName))
    {
        error = "harness_logs 'file' must be one of: shim, clef, cli. Got '" + file + "'.";
        return false;
    }
    resolvedPath = Path.Combine(ShimLogDir, fileName);
    return true;
}
```

Rules: (1) null/blank -> `true`/`resolvedPath=null` (no `--file`, today's default). (2) not exactly
`shim`/`clef`/`cli` -> `false` naming the three values. (3) one of the three -> `true`,
`resolvedPath = Combine(ShimLogDir, mapped name)`; no user string reaches `Path.Combine` directly.
Filenames confirmed (`Shim\ShimLog.cs:66-67`): `_logPath`=`Combine(LogDir,"shim.log")`,
`_clefPath`=`Combine(LogDir,"shim.clef")`. `cli`->`cli.log` has no writer yet (§10).

### 5.2 `HarnessTools.cs` — `HarnessLogs` (`:363-375`)

Keep `[McpServerTool]`; update the `file` param's `[Description]` to
`"Which log to read: \"shim\" (shim.log), \"clef\" (shim.clef, structured) or \"cli\" (cli.log, " +
"reserved for a future run ledger). Omit for the default shim log."`.

```csharp
public static CallToolResult HarnessLogs(
    CliToolRunner runner, int tail = 50, bool errorsOnly = false, bool sinceRun = false,
    string? file = null, string? repo = null)
{
    if (!HarnessToolArgs.TryResolveLogFile(file, out var resolvedFile, out var fileError))
    {
        return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, fileError!));
    }
    return CliToolRunner.ToCallToolResult(
        runner.Run(new LogsCommand(), HarnessToolArgs.Logs(tail, errorsOnly, sinceRun, resolvedFile), repo));
}
```

Rules: (1) invalid `file` -> exit-7 `ToolOutcome`, CLI never invoked. (2) valid/omitted `file` ->
`LogsCommand` gets no `--file`, or `--file <ShimLogDir>\<mapped name>`, never the raw string.

### 5.3 `HarnessToolArgs.cs` — test-arg schema

```csharp
private static readonly Regex TestFilterPattern = new Regex(@"^[A-Za-z0-9_.~|&!()=* -]{0,200}$", RegexOptions.Compiled);
private static readonly Regex TestProjectCharPattern = new Regex(@"^[A-Za-z0-9_.\\/ -]{1,260}$", RegexOptions.Compiled);
private const string TestProjectAnchor = @"C:\__rvtharness_anchor__";

public static bool TryValidateTestFilter(string? filter, out string? error)
{
    error = null;
    if (string.IsNullOrEmpty(filter)) { return true; }
    if (!TestFilterPattern.IsMatch(filter))
    {
        error = "harness_test 'filter' contains characters outside [A-Za-z0-9_.~|&!()=* -]: '" + filter + "'.";
        return false;
    }
    return true;
}

public static bool TryValidateTestProject(string? project, out string? error)
{
    error = null;
    if (string.IsNullOrEmpty(project)) { return true; }
    if (Path.IsPathRooted(project))
    {
        error = "harness_test 'project' must be relative, not rooted: '" + project + "'.";
        return false;
    }
    if (!TestProjectCharPattern.IsMatch(project))
    {
        error = "harness_test 'project' contains characters outside [A-Za-z0-9_.\\/ -]: '" + project + "'.";
        return false;
    }
    var full = Path.GetFullPath(Path.Combine(TestProjectAnchor, project));
    if (!full.StartsWith(TestProjectAnchor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    {
        error = "harness_test 'project' escapes its base directory: '" + project + "'.";
        return false;
    }
    return true;
}

public static string[] Test(string? filter, string? project)
{
    var result = new List<string> { "test" };
    if (!string.IsNullOrWhiteSpace(filter)) { result.Add("-filter"); result.Add(filter!); }
    if (!string.IsNullOrWhiteSpace(project)) { result.Add("-project"); result.Add(project!); }
    return result.ToArray();
}
```

`TryValidateTestFilter` rules: (1) null/empty -> `true`. (2) 0-200 chars all in
`[A-Za-z0-9_.~|&!()=* -]` -> `true`. (3) else -> `false` naming the value. `TryValidateTestProject`
rules: (1) null/empty -> `true`. (2) rooted -> `false`. (3) chars outside `[A-Za-z0-9_.\/ -]` or
length outside 1-260 -> `false`. (4) `GetFullPath(Combine(anchor, project))` not starting with
`anchor + separator` (any `..` escape) -> `false`. (5) else -> `true`. The anchor is a fixed literal,
not the real repo root. `Test(...)` emits `-filter`/`-project` (single-dash — PowerShell's named-
parameter form, matched by §5.5's `param()`; **not** `--filter`, which `param()` does not bind) only
when non-blank. Replaces `Test(IEnumerable<string>? args)` (`:91-105`) — same name, new signature.

### 5.4 `HarnessTools.cs` — `HarnessTest` (`:352-361`)

```csharp
public static CallToolResult HarnessTest(
    CliToolRunner runner,
    string? filter = null,
    string? project = null,
    string? repo = null)
{
    if (!HarnessToolArgs.TryValidateTestFilter(filter, out var filterError))
    {
        return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, filterError!));
    }
    if (!HarnessToolArgs.TryValidateTestProject(project, out var projectError))
    {
        return CliToolRunner.ToCallToolResult(new ToolOutcome(UsageExitCode, string.Empty, projectError!));
    }
    return CliToolRunner.ToCallToolResult(runner.Run(new TestCommand(), HarnessToolArgs.Test(filter, project), repo));
}
```

`[Description]`s: `filter` -> `"NUnit --filter expression forwarded as '-filter <value>'."`;
`project` -> `"Repo-relative test project path forwarded as '-project <value>'; must not be rooted or " +
"escape the repo via '..'."`. Replace the tool's own `[Description]` tail ("Extra arguments are passed
through to that script verbatim.") with `"...with an optional NUnit filter and/or test project." +
ExitCodeTail`.

### 5.5 `scripts\run-unit-tests.ps1` — accept `-filter`/`-project`

Three edits to the 19-line file (line numbers per §Read above):

1. Insert after line 5 (`#>`), before line 7 (`$ErrorActionPreference = 'Stop'`):
   ```powershell
   param(
       [string]$filter,
       [string]$project
   )
   ```
2. Replace line 10 (`$testProject = Join-Path $repoRoot 'tests\RvtDevHarness.Tests.Unit'`) with:
   ```powershell
   $testProject = if ($project) { Join-Path $repoRoot $project } else { Join-Path $repoRoot 'tests\RvtDevHarness.Tests.Unit' }
   ```
3. Replace line 13 (`dotnet test $testProject -c Debug --logger "trx;LogFileName=unit-latest.trx" --results-directory $resultsDir`) with:
   ```powershell
   $testArgs = @($testProject, '-c', 'Debug', '--logger', 'trx;LogFileName=unit-latest.trx', '--results-directory', $resultsDir)
   if ($filter) { $testArgs += @('--filter', $filter) }
   dotnet test @testArgs
   ```

Rules: (1) neither param -> identical to today (full unit suite). (2) `-filter X` -> `dotnet test`
gets `--filter X` appended. (3) `-project P` -> `$testProject` becomes `<repoRoot>\P`.

## 6. Tests

All in `HarnessToolArgsTests.cs`, same `Assert.That(...)` pattern as the existing file.

| Test name | Assertion | Red case today |
|---|---|---|
| `Test_WithFilterAndProject_EmitsBothTokens` | `Test("Foo","tests\\Foo\\Foo.csproj")` == `{"test","-filter","Foo","-project","tests\\Foo\\Foo.csproj"}` | `Test()` takes `IEnumerable<string>? args` — compile error |
| `Test_WithNullFilterAndProject_EmitsOnlyTheVerb` | `Test(null,null)` == `{"test"}` | same |
| `TryValidateTestFilter_WithSemicolon_IsRejected` | `TryValidateTestFilter("Foo;rm -rf", out _)` == `false` | method absent; `;` passes through today |
| `TryValidateTestFilter_WithDollarParenInjection_IsRejected` | `TryValidateTestFilter("$(calc)", out _)` == `false` | same |
| `TryValidateTestFilter_WithNunitExpression_IsAccepted` | `TryValidateTestFilter("FullyQualifiedName~Foo", out var e)` == `true`, `e==null` | new capability |
| `TryValidateTestProject_WithParentTraversal_IsRejected` | `TryValidateTestProject("..\\x", out _)` == `false` | no validation; `..\x` reaches the runner verbatim |
| `TryValidateTestProject_WithRootedPath_IsRejected` | `TryValidateTestProject(@"C:\x", out _)` == `false` | same |
| `TryValidateTestProject_WithRelativeCsproj_IsAccepted` | `TryValidateTestProject("tests\\Foo\\Foo.csproj", out var e)` == `true`, `e==null` | new capability |
| `TryResolveLogFile_WithShimClefCli_ResolveToMappedNames` | for `"shim"/"clef"/"cli"`: `TryResolveLogFile(v, out var p, out _)` == `true`, `p == Combine(ShimLogDir, mapped)` | `file` read verbatim today, no mapping |
| `TryResolveLogFile_WithNull_ReturnsNullResolvedPath` | `TryResolveLogFile(null, out var p, out var e)` == `true`, `p==null`, `e==null` | preserves today's default-log behaviour |
| `TryResolveLogFile_WithDotDotTraversal_IsRejected` | `TryResolveLogFile("..\\..\\x", out _, out _)` == `false` | today reads any path verbatim |
| `TryResolveLogFile_WithAbsoluteWindowsPath_IsRejected` | `TryResolveLogFile(@"C:\Windows\x", out _, out _)` == `false` | `HarnessTools.cs:371` reads any path |

`Logs_WithEveryOption_EmitsFullVector`/`Logs_WithDefaultsOff_OmitsFlagsAndFile` (`:184-198`) stay
unmodified and must still pass — `Logs()`'s body is unchanged by this WP.

## 7. Verification

Run from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`:

1. `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` — clean, 0 errors.
2. `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` — clean, 0 errors
   (confirmation build; `TestCommand`/`LogsCommand` are read but not edited).
3. `scripts\run-unit-tests.ps1` — `Failed: 0`, all §6 cases plus every pre-existing
   `HarnessToolArgsTests` case green.
4. `scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~HarnessToolArgsTests"` — exits 0, output
   shows only `HarnessToolArgsTests` cases ran (proves `-filter` narrows `dotnet test`).

Both shim TFMs and both Core TFMs are untouched — record that in the engineer report. No live-Revit
behaviour: pure argument validation, exercised entirely by unit tests + builds.

## 8. Boundaries

- **Reconciliation with WP-0.2a (orchestrator, post-spec):** WP-0.2a deletes the `repo` parameter from every
  `[McpServerTool]` method and passes literal `null` as `CliToolRunner.Run`'s third argument. The §5.2 and §5.4
  snippets above were written before that landed: implement them WITHOUT the `string? repo = null` parameter and
  with `null` in place of `repo` in the `runner.Run(...)` calls, matching the post-0.2a shape of the sibling tools.
- **Runs after WP-0.2a** (removes `repo` from `HarnessTools.cs`, adds `RepoPolicy.cs`/`Program.cs`);
  this WP's `HarnessTools.cs` edits land on top of that diff.
- **Do not touch:** `ServeHost.cs`, `ServeHostIntegrationTests.cs` (WP-0.1); `CliToolRunner.cs`,
  `StaticCatalog.cs` (WP-0.3/0.4); `BridgeCore.cs`, `RepoPolicy.cs`, `Program.cs` (WP-0.2a); anything
  under `src\RvtDevHarness.Shim\` (read-only, §5.1 filename confirmation only); `TestCommand.cs`,
  `LogsCommand.cs` (read-only — see §4).
- **No new `PackageReference`** — `System.Text.RegularExpressions`/`System.IO` are BCL.
- Rail quoted from `RvtDevHarness\CLAUDE.md`: "Preflight is defense-in-depth; the shim-side rails are
  the real controls." This WP adds defense-in-depth only; `SnippetPreflight`, the transaction gate and
  the save/sync guard are untouched.
- No path reaches `Path.Combine`/`Path.GetFullPath` except with the fixed `ShimLogDir`/
  `TestProjectAnchor` literals and an already checked user value (§5.1/§5.3 ordering: characters, then
  traversal, then combine).
- Scope cap: ≤ 6 files (touches 4), one build cluster (Mcp; CLI build in §7 is confirmation-only).

## 9. Done

- `HarnessToolArgs.cs` has `TryResolveLogFile`, `ShimLogDir`, `TryValidateTestFilter`,
  `TryValidateTestProject`, `Test(string? filter, string? project)`
  (`grep -n "IEnumerable<string>? args" HarnessToolArgs.cs` -> nothing).
- `HarnessTools.cs`'s `HarnessLogs` calls `TryResolveLogFile`; `HarnessTest` takes `filter`/`project`,
  not `args`.
- `scripts\run-unit-tests.ps1` has `param([string]$filter, [string]$project)` and forwards `--filter`
  conditionally.
- `HarnessToolArgsTests.cs` has all 12 §6 tests; `Test_WithPassthroughArgs_AppendsThemVerbatim`/
  `Test_WithNullArgs_EmitsOnlyTheVerb` are gone (`grep -n "AppendsThemVerbatim"
  HarnessToolArgsTests.cs` -> nothing).
- §7's four commands all exit 0, `Failed: 0` in both `run-unit-tests.ps1` invocations.
- `git diff --stat` against the tip of WP-0.2a lists only the four paths in §4.

## 10. Research gaps

- **`cli` is reserved, no backing file.** `cli.log` is for Phase 3's run ledger; nothing writes it
  today, so `file:"cli"` resolves correctly but `LogsCommand` returns its existing exit-7 "Log file
  not found" (`LogsCommand.cs:92-96`) until Phase 3 lands — not a defect, just unreachable content.
- **`shim` → `shim.log` mapping dropped (Amendment A1 item 4, audit F3).** The plan's `shim | clef | cli` enum
  originally mapped `shim` to the plain-text `shim.log` (`ShimLog.cs:113`), but `LogsCommand` parses CLEF only,
  so `file:"shim"` always returned zero entries ("skipped N malformed lines"). `shim` now resolves to
  `shim.clef` and `clef` is kept as an alias of it; `shim.log` is not reachable through `harness_logs`.
  Caveat: when `file` is omitted, `LogsCommand` prefers the repo's `hotreload.json` `logs.clef` over the
  `%LOCALAPPDATA%` fallback, so "the default" in the `[Description]` holds only for repos without that override.
- **PowerShell single-dash binding** (`-filter` not `--filter`): ordinary PowerShell syntax, not a
  BCL/Revit signature, so not `UNVERIFIED` — but §7 step 4 is exactly the confirmation for it.
- **NUnit `--filter` character set** `^[A-Za-z0-9_.~|&!()=* -]{0,200}$` is taken verbatim from this
  WP's commissioning instructions, not independently re-verified against NUnit's grammar docs here —
  flagged since it constrains valid agent filters; widen the set, don't relax the anchor check (§5.3),
  if a legitimate filter is later rejected.

## 11. Amendment A1 (orchestrator, from audit FAIL — F1 major, F2/F3/F4 minor, F7/F8 notes)

Executor: `security-executor` (first FAIL on a `[sec]` WP). Files added to the table:
`src\RvtDevHarness.Cli\Commands\TestCommand.cs`, `tests\RvtDevHarness.Tests.Unit\TestCommandTests.cs`, and a new
`tests\RvtDevHarness.Tests.Unit\HarnessToolsArgValidationTests.cs`.

1. **F1 — quote for cmd.exe in `TestCommand.QuoteArg`.** Quote every forwarded argument unconditionally (`"` + value with `"`
   escaped as `\"` + `"`) — `.ps1` runners go through `powershell -File` (CommandLineToArgvW rules; `\"` is the escape) and
   `.cmd`/`.bat` runners go through `cmd.exe`, where a double-quoted `&|()<>^` is literal. Keep the existing `\"` escape.
   Document in the method comment that cmd `%VAR%` expansion still happens inside quotes, so `%` and `^` MUST stay outside the
   MCP character sets (they already are). Update `Running test runner:` echo expectations in `TestCommandTests` if they assert the
   unquoted form (read them first). Add `TestCommandTests.CmdRunner_QuotesEveryForwardedArgument` using the existing
   `FakeProcessRunner`: a `.cmd` runner with args `{"-filter","x&whoami"}` → `LastArguments` contains `"-filter" "x&whoami"`
   (quoted, verbatim) and nothing unquoted containing `&`.
2. **F2 — anchor both regexes with `\z`** instead of `$`. Tests: `TryValidateTestFilter_WithTrailingNewline_IsRejected`,
   `TryValidateTestProject_WithTrailingNewline_IsRejected`.
3. **F4 — reject a leading `-`** in both validators (after the null/empty rule, before the regex): message
   `"harness_test '<name>' must not start with '-'"`. Tests: `TryValidateTestFilter_WithLeadingDash_IsRejected`,
   `TryValidateTestProject_WithLeadingDash_IsRejected`.
4. **F3 — `shim` must resolve to a log the tool can render.** Decision: `shim` → `shim.clef` and `clef` → `shim.clef` (alias; both
   are the shim's structured log, which is also the default when `file` is omitted), `cli` → `cli.log`. Update the `[Description]`:
   `"Which log to read: \"shim\" (the shim's structured log, shim.clef — the default; \"clef\" is an alias) or \"cli\" (cli.log, reserved for a future run ledger)."`
   Update `TryResolveLogFile_WithShimClefCli_ResolveToMappedNames` accordingly. Record in §10 that the plan's `shim.log` mapping was
   dropped because `LogsCommand` parses CLEF only (audit F3).
5. **F7 — bound the echo.** Add `private static string Echo(string? v)` returning the first 80 chars plus `…` when longer; use it in
   every error message. Give length failures their own message (`"harness_test 'project' must be 1–260 characters"`; filter
   `"... at most 200 characters"`), checked before the character regex.
6. **F8 — tool-level tests.** New `HarnessToolsArgValidationTests.cs` (analog: `HarnessToolsPreviewTests.cs` — read it for how a
   `CliToolRunner` is built with a fake environment factory): construct `CliToolRunner` with a factory that throws
   `InvalidOperationException("runner must not be called")`; assert `HarnessTools.HarnessTest(runner, "x;y", null)`,
   `HarnessTest(runner, null, "..\x")` and `HarnessLogs(runner, file: "SHIM")` each return `IsError == true` with
   `structuredContent.exitCode == 7` and the validator message, and that the factory was never invoked.
7. Verification: Mcp + Cli builds 0 errors; `scripts\run-unit-tests.ps1` → `Failed: 0`, total ≥ 981 + 8; re-run the auditor's
   `.cmd` reproduction (scratch repo with `testRunner: echo.cmd`, call `HarnessTools.HarnessTest(runner, "x&whoami", null)` through a
   production `CliToolRunner`) and show `whoami` no longer executes and the echoed line shows `"-filter" "x&whoami"`.
