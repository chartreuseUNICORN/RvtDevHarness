# WP-0.4 — Audit log and backpressure

## 1. Objective
Give `CliToolRunner` a per-call NDJSON audit log and a bounded waiter queue that refuses the N+1th concurrent MCP tool call with exit 5 instead of queuing forever.

## 2. Plan items covered
Phase 0 item 5, "Audit log and backpressure" (plan lines 160-163).

## 3. Analog
`src\RvtDevHarness.Shim\ShimLog.cs` — the repo's existing append-per-write, never-throw, zero-dependency file logger under `%LOCALAPPDATA%\RvtDevHarness\...`. `McpAuditLog` follows the same shape (open-append-flush-close per line, try/catch swallows I/O failures) but writes NDJSON instead of CLEF, and lives in `RvtDevHarness.Mcp` instead of the shim because the audit log is written only by the MCP process (CLAUDE.md: "Put new request handling and features in Core/Mcp, not the shim").

## 4. Files
| path | new/modify | what changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\McpAuditLog.cs` | new | NDJSON audit writer + redaction + the ambient tool-name context. |
| `src\RvtDevHarness.Mcp\CliToolRunner.cs` | modify | bounded waiter count (exit 5 refusal), audit-log call on every exit path. |
| `tests\RvtDevHarness.Tests.Unit\McpAuditLogTests.cs` | new | redaction, hashing, NDJSON shape, directory creation, write-failure swallowing. |
| `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` | modify | backpressure refusal test, audit-log-invoked-on-every-path tests. |

Nothing outside this table may be touched.

## 5. Prescribed changes

### `src\RvtDevHarness.Mcp\McpAuditLog.cs` (new)

```
namespace RvtDevHarness.Mcp
{
    public sealed class McpAuditLog
    {
        private readonly string _dir;              // injected; prod default below
        private readonly object _gate = new object();

        public McpAuditLog(string auditDir) { _dir = auditDir; }

        /// Production default: %LOCALAPPDATA%\RvtDevHarness\audit
        public static McpAuditLog CreateDefault() =>
            new McpAuditLog(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RvtDevHarness", "audit"));

        public void Record(string? toolName, string[] args, int exitCode, long durationMs)
        {
            try
            {
                Directory.CreateDirectory(_dir);
                var path = Path.Combine(_dir, $"mcp-{DateTime.UtcNow:yyyyMMdd}.ndjson");
                var line = BuildLine(toolName, args, exitCode, durationMs);
                lock (_gate)
                {
                    using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var w = new StreamWriter(fs, new UTF8Encoding(false));
                    w.WriteLine(line);
                    w.Flush();
                }
            }
            catch (IOException) { Console.Error.WriteLine("McpAuditLog: failed to write a line."); }
            catch (UnauthorizedAccessException) { Console.Error.WriteLine("McpAuditLog: failed to write a line."); }
        }

        internal static string BuildLine(string? toolName, string[] args, int exitCode, long durationMs)
        {
            var fields = new Dictionary<string, object?>
            {
                ["ts"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                ["tool"] = toolName,
                ["redactedArgs"] = Redact(args),
                ["argsHash"] = HashArgs(args),
                ["runId"] = null,            // Phase 3 mints this; always null until then (WP-0.3 invariant)
                ["exitCode"] = exitCode,
                ["durationMs"] = durationMs,
            };
            return JsonSerializer.Serialize(fields);
        }

        internal static string HashArgs(string[] args)
        {
            var joined = string.Join("\0", args ?? Array.Empty<string>());
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(joined));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        internal static string[] Redact(string[] args)
        {
            // rule: verbs and flag NAMES pass through literally; the values below are model-supplied
            // free text and are replaced by "<len=N>" (N = UTF-16 char count of the original value).
            //   - args[1] when args[0] is "query", "eval" or "preview"  -> the snippet
            //   - the value immediately following "-filter"            -> NUnit filter expression
            //   - the value immediately following "--label"            -> preview option label
            //   - the value immediately following "--transaction"      -> transaction name
            var result = (string[])args.Clone();
            if (result.Length > 1 && (result[0] == "query" || result[0] == "eval" || result[0] == "preview"))
            {
                result[1] = Tag(result[1]);
            }
            for (var i = 0; i < result.Length - 1; i++)
            {
                if (result[i] == "-filter" || result[i] == "--label" || result[i] == "--transaction")
                {
                    result[i + 1] = Tag(result[i + 1]);
                }
            }
            return result;
        }

        private static string Tag(string value) => $"<len={(value ?? string.Empty).Length}>";
    }
}
```

Rule 1: `SHA256.HashData(byte[])` is the static one-shot overload — confirmed against the local reference XML docs:
`C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref\8.*\ref\net8.0\System.Security.Cryptography.xml` member
`M:System.Security.Cryptography.SHA256.HashData(System.Byte[])` returning `byte[]`. (`FileHasher` in
`CliEnvironment.cs:95-98` uses the instance `SHA256.Create()`/`ComputeHash` pattern instead because it hashes a
stream; here the whole input is already an in-memory byte array, so the static one-shot overload is the smaller
call — same type, same assembly, no new dependency.)

Rule 2: ambient tool-name context, no signature change to `EvalOrPreview`/`PreviewOptions` (both are called
directly, without passing through a top-level `[McpServerTool]` wrapper, by
`tests\RvtDevHarness.Tests.Unit\HarnessToolsPreviewTests.cs`, which is **not** in this WP's file set — changing
either signature would require editing that file). Add to the same file:

```
internal static class McpToolContext
{
    private static readonly AsyncLocal<string?> _current = new AsyncLocal<string?>();
    public static string? Current => _current.Value;
    public static IDisposable Push(string toolName)
    {
        var previous = _current.Value;
        _current.Value = toolName;
        return new Pop(previous);
    }
    private sealed class Pop : IDisposable
    {
        private readonly string? _previous;
        public Pop(string? previous) { _previous = previous; }
        public void Dispose() => _current.Value = _previous;
    }
}
```

### `src\RvtDevHarness.Mcp\HarnessTools.cs` (NOT in this WP's file set — listed here only so the engineer sees
why `McpToolContext.Current` will be non-null in practice; do not edit this file under WP-0.4. If the orchestrator
wants the wrapping done now, it is a second, mechanical WP: wrap each of the 11 `[McpServerTool]` method bodies
— `HarnessStatus` (`HarnessTools.cs:54`), `RevitQuery` (`:67`), `RevitEval` (`:91`), `RevitPreview` (`:176`),
`RevitPreviewClear` (`:288`), `RevitRun` (`:302`), `HarnessBuild` (`:320`), `HarnessReloadCore` (`:331`),
`HarnessTest` (`:344`), `HarnessLogs` (`:364`), `HarnessConfig` (`:383`) — in
`using (McpToolContext.Push("<mcp tool Name>")) { ... existing body ... }`. Until that wrapping lands,
`toolName` in the audit log is `null` for every real call; `McpAuditLogTests`/`CliToolRunnerTests` drive
`toolName` directly through `Run(..., toolName: "x")` or by pushing the context themselves, so they do not
depend on that wrapping.

### `src\RvtDevHarness.Mcp\CliToolRunner.cs`

1. Add `using RvtDevHarness.Protocol;` and a field/constant block after `_gate` (`CliToolRunner.cs:37`):
   ```
   private readonly McpAuditLog _auditLog;
   private int _inFlight;
   private const int MaxQueued = 4; // waiters behind the one holding the gate
   ```
2. Add an optional constructor parameter, keeping the existing 2-arg call sites (`ServeHost.cs:167`,
   `CliToolRunnerTests.cs` throughout) source-compatible:
   ```
   public CliToolRunner(Func<string?, CliEnvironment> environmentFactory, string? defaultRepo, McpAuditLog? auditLog = null)
   {
       ...
       _auditLog = auditLog ?? McpAuditLog.CreateDefault();
   }
   ```
3. Change `Run`'s signature (`CliToolRunner.cs:52`) to add a trailing optional parameter, so every existing
   3-arg call site (`HarnessTools.cs`, `CliToolRunnerTests.cs`) still compiles unchanged:
   ```
   public ToolOutcome Run(ICommand command, string[] args, string? repo, string? toolName = null)
   ```
   `toolName` defaults to `toolName ?? McpToolContext.Current` at the top of the method body (so a caller that
   does not pass it explicitly still gets whatever the ambient context carries, once `HarnessTools.cs` is
   wrapped — see note above; until then it is `null`, which is a valid `tool` field value).
4. Backpressure, wrapping the existing body. Current body (`CliToolRunner.cs:52-87`):
   ```
   _gate.Wait();
   try { ... }
   finally { _gate.Release(); }
   ```
   becomes:
   ```
   var started = Stopwatch.StartNew();
   var inFlight = Interlocked.Increment(ref _inFlight);
   if (inFlight > MaxQueued + 1)
   {
       Interlocked.Decrement(ref _inFlight);
       var refusal = new ToolOutcome(ExitCodes.BusyOrTimeout, string.Empty,
           $"rvtharness MCP queue is full ({MaxQueued} already waiting); try again shortly.");
       _auditLog.Record(toolName, OriginalArgsForAudit, refusal.ExitCode, started.ElapsedMilliseconds);
       return refusal;
   }
   try
   {
       _gate.Wait();
       try
       {
           ... existing body unchanged, args already stripped of the leading verb ...
           var outcome = new ToolOutcome(exitCode, Text(env.Out), Text(env.Error)); // or the exception path
           return outcome;
       }
       finally { _gate.Release(); }
   }
   finally
   {
       Interlocked.Decrement(ref _inFlight);
   }
   ```
   `OriginalArgsForAudit` is the full argument vector **including the leading verb**, captured before the
   existing verb-stripping block (`CliToolRunner.cs:54-59`) mutates `args` — the CLI verb is part of what was
   actually invoked and must survive into `argsHash`/`redactedArgs`.
5. Every exit path of `Run` (success, command-throws, environment-factory-throws, and the new busy refusal)
   must call `_auditLog.Record(toolName, OriginalArgsForAudit, outcome.ExitCode, started.ElapsedMilliseconds)`
   exactly once before returning. Smallest correct shape: compute the `ToolOutcome` in a local, call
   `_auditLog.Record` right before each `return`, rather than one `finally`-based call (a `finally` cannot see
   the chosen outcome without an extra mutable variable — acceptable too if the engineer prefers it, as long as
   every `return outcome`/`return new ToolOutcome(...)` in the method is covered).
6. The decrement of `_inFlight` must happen on every exit path (the `finally` in step 4 covers this for the
   non-refusal path; the refusal path decrements explicitly before returning).

## 6. Tests

### `tests\RvtDevHarness.Tests.Unit\McpAuditLogTests.cs` (new)
- `Redact_WithQueryVerb_RedactsThePositionalSnippetOnly` — `Redact(new[]{"query","SELECT *","--json"})` →
  `["query","<len=8>","--json"]`.
- `Redact_WithFilterFlag_RedactsTheFollowingValue` — `-filter` value replaced, `-filter` itself literal.
- `Redact_WithTransactionFlag_RedactsTheFollowingValue`.
- `Redact_WithLabelFlag_RedactsTheFollowingValue`.
- `Redact_WithStatusVerb_LeavesEverythingLiteral` — `["status","--json"]` unchanged (red case before the
  change: there is no `Redact` method at all, so this and the above do not compile).
- `HashArgs_IsDeterministicAndSensitiveToOrder` — same vector twice → same hash; reordered vector → different
  hash; hash is lowercase hex, length 64.
- `HashArgs_HashesTheUnredactedValues` — `HashArgs(new[]{"query","secret snippet"})` differs from
  `HashArgs(Redact(new[]{"query","secret snippet"}))` (proves the hash is computed before redaction, not after).
- `Record_WritesOneNdjsonLineWithTheSevenFields` — construct `new McpAuditLog(tempDir)`, call `Record("revit_query", args, 0, 12)`, read the one file under `tempDir`, `JsonSerializer.Deserialize` it, assert exactly the
  seven keys `ts,tool,redactedArgs,argsHash,runId,exitCode,durationMs` and `runId` is JSON null.
- `Record_CreatesTheAuditDirectoryOnFirstWrite` — pass a tempDir subpath that does not yet exist; assert the
  file now exists under it.
- `Record_UsesUtcDateInTheFileName` — assert the written file name matches `mcp-{DateTime.UtcNow:yyyyMMdd}.ndjson`.
- `Record_AppendsASecondLineOnASecondCall` — two `Record` calls same day → file has two lines, each valid JSON.
- `Record_WhenTheDirectoryIsUnwritable_DoesNotThrow` — point `auditDir` at a file path (not a directory) so
  `Directory.CreateDirectory` throws `IOException`/`UnauthorizedAccessException`; assert `Record` returns
  normally (red case before the change: no `try/catch` exists yet to assert against — this test exists to
  pin the behaviour, not to find a pre-existing bug).

### `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` (modify)
Follow the existing `Env(string?)` factory (`CliToolRunnerTests.cs:76-86`) and `FakeCommand`/`OverlapDetectingCommand`
fakes already in the file (`:23-74`) — do not introduce a second fake command type.
- `Run_OnSuccess_RecordsOneAuditLineWithTheToolNameAndExitCode` — construct
  `new CliToolRunner(Env, null, new McpAuditLog(tempDir))`, call
  `runner.Run(command, new[]{"fake","--json"}, null, "revit_query")`, read the one NDJSON line from `tempDir`,
  assert `tool == "revit_query"` and `exitCode == 0`. Red case: today `CliToolRunner` has no `McpAuditLog`
  constructor parameter, so this does not compile.
- `Run_WhenTheCommandThrows_StillRecordsAnAuditLine` — reuse `FakeCommand{Throw=...}`; assert one line with
  `exitCode == 1`.
- `Run_WhenTheEnvironmentFactoryThrows_StillRecordsAnAuditLine` — same pattern as the existing
  `Run_WhenTheEnvironmentFactoryThrows_ReportsExitCodeOne` test (`:150-158`) plus an audit-file assertion.
- `Run_WithFiveConcurrentSlowCalls_LetsFourThroughAndRefusesTheFifth` — reuse `OverlapDetectingCommand`'s
  `ManualResetEventSlim Release` pattern (`:54-74`), but start `MaxQueued + 1` (5) `Task.Run` calls against one
  runner whose command blocks on a shared `ManualResetEventSlim`, confirm 4 are now blocked inside `_gate.Wait()`
  (e.g. via a counter the fake increments on entry) and the 5th returns immediately with
  `ExitCode == ExitCodes.BusyOrTimeout` and a message naming the queue limit, without ever entering the command.
  Then `Release.Set()` and assert all four real calls complete. Red case: today there is no waiter cap, so a
  6th/Nth caller just blocks forever on `_gate.Wait()` instead of returning — this test would hang today.
- `Run_WithTheFifthConcurrentCall_RecordsTheRefusalWithExitCodeFive` — same arrangement, assert the refused
  call's audit line has `exitCode == 5` and a `durationMs` of roughly 0 (`< 50`).
- `Run_WithNoAuditLogArgument_DefaultsToCreateDefault` — `new CliToolRunner(Env, null)` still constructs
  without throwing (keeps the existing 2-arg constructor call sites, including every pre-existing test in this
  file, compiling and passing unmodified).
- Existing `Run_WithTwoConcurrentCalls_SerializesThem` (`:160-175`) must still pass unmodified — proves
  backpressure did not change the one-at-a-time execution guarantee.

## 7. Verification
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` → `0 Error(s)`.
2. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` → `Failed: 0`,
   total test count increased by the number of new tests in §6 over the pre-WP baseline (confirm the baseline by
   running the script once before touching any file in the Files table).
3. Filtered run of only the new/changed fixtures:
   `dotnet test C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj --filter "FullyQualifiedName~McpAuditLog|FullyQualifiedName~CliToolRunnerTests"` → all pass.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` → `0 Error(s)` (no behavior to live-verify in Revit for this WP; it touches no shim/Revit code).
5. `git diff --stat -- src\RvtDevHarness.Mcp\McpAuditLog.cs src\RvtDevHarness.Mcp\CliToolRunner.cs tests\RvtDevHarness.Tests.Unit\McpAuditLogTests.cs tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` from the repo root → only these four paths listed.
6. `git diff --stat -- src\RvtDevHarness.Shim` → empty output (proves no shim file changed).

## 8. Boundaries
- No new `PackageReference` anywhere (`McpAuditLog` uses only `System.*` BCL types already referenced by `RvtDevHarness.Mcp`/`RvtDevHarness.Cli`).
- Nothing under `src\RvtDevHarness.Shim` changes — the audit log is written only by the MCP process (CLAUDE.md,
  `RvtDevHarness.Mcp` section: "no Revit references"; the shim's own `ShimLog` is a different file and stays
  untouched).
- No `[McpServerTool]` `Description`/`Name` attribute in `HarnessTools.cs` changes, and `HarnessTools.cs` itself
  is not edited by this WP (see §5's note on the ambient-context wrapping being a follow-up WP).
- Redaction must never write snippet, filter, label or transaction-name text into the audit file in cleartext —
  only `<len=N>`. This is the controlling rail: the audit file is durable and under the user's own
  `%LOCALAPPDATA%`, which a human may later copy/share without re-reading it line by line.
- `runId` stays `null` until Phase 3 — same invariant WP-0.3 already established for the tool-result envelope
  (`CliToolRunner.cs:135`); do not mint one here.
- Exit 5 stays `ExitCodes.BusyOrTimeout` (`src\RvtDevHarness.Protocol\ExitCodes.cs:21-22`); do not renumber or
  introduce a new exit code for the queue-full case.
- Sibling WP-0.5 (docs) may concurrently edit `.claude\skills\rvtharness\SKILL.md`, `templates\README.md`,
  `src\RvtDevHarness.Mcp\BridgeOptions.cs` (comment only), `docs\agent-loop-design.md` — untouchable by this WP;
  an unexpected diff there is WP-0.5's, not this WP's.
- Threat-model list (entry points this WP's rails must cover):
  - **`serve` HTTP transport, each `[McpServerTool]` method in `HarnessTools.cs` calling `runner.Run(...)`**
    (`HarnessStatus`/`RevitQuery`/`RevitEval`→`EvalOrPreview`/`RevitPreview`→`PreviewOptions`/`RevitPreviewClear`/
    `RevitRun`/`HarnessBuild`/`HarnessReloadCore`/`HarnessTest`/`HarnessLogs`/`HarnessConfig`) — covered by rule 5
    (every `Run` exit path is audited) and rule 2 (every call that reaches `Run` is bounded by `_inFlight`).
  - **`stdio` bridge (`StdioHost.cs`)** — it relays to the `serve` HTTP endpoint and never calls `CliToolRunner`
    directly (per `ServeHost.cs`/`Program.cs`'s `stdio` case comment: "the bridge's repo never reaches the
    harness"); no separate audit/backpressure path is needed there, and this WP adds none.
  - **The N+1th-and-beyond concurrent caller, whether that is five fast calls, five slow calls, or a mix of
    `serve` requests arriving from one or several MCP clients** — covered by rule 2's `_inFlight` counter, which
    counts calls into `Run` regardless of client identity or request shape.
  - **A caller that races the refusal itself (many simultaneous callers at the boundary count)** — covered by
    `Interlocked.Increment`/`Decrement` on `_inFlight` (no lock needed; the test in §6 exercises this with 5
    concurrent tasks).
  - **Audit-log write failure (disk full, directory replaced by a file, permissions)** — covered by rule 1's
    catch of `IOException`/`UnauthorizedAccessException`: a tool call must still return its real outcome to the
    MCP client even when the audit write fails.

## 9. Done
- Every path listed in the Files table matches the Prescribed changes in §5.
- `git diff --stat` scoped exactly as in Verification step 5 shows only those four paths.
- Verification steps 1-6 all produce the stated observation.
- No `[McpServerTool]`-decorated method signature or attribute in `HarnessTools.cs` changed (file untouched).
- The audit NDJSON file written by a manual local run of `McpAuditLogTests` contains no literal snippet/filter/
  label/transaction text — only `<len=N>` placeholders — confirmed by reading the temp-dir file the test itself
  wrote.

## 10. Research gaps
None. `SHA256.HashData(byte[])` is confirmed against the local reference assembly XML docs
(`C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref\8.*\ref\net8.0\System.Security.Cryptography.xml`,
member `SHA256.HashData(System.Byte[])`); `AsyncLocal<T>`, `Interlocked.Increment/Decrement`, `Directory.CreateDirectory`,
`FileStream`/`StreamWriter` append pattern and `System.Text.Json.JsonSerializer.Serialize` are all already used
elsewhere in this repo (`ShimLog.cs`, `CliEnvironment.cs`, `CliToolRunner.cs` itself) or are plain BCL with no
Revit-API edge case.

## 11. Amendment A1 (orchestrator, 2026-11-06, before dispatch)

Supersedes the conflicting parts of §5/§6/§9. Engineer starts only after the orchestrator confirms WP-0.3's
amendment has landed in the tree (`HarnessTools.cs` is shared with it).

1. **No `McpToolContext`/`AsyncLocal`.** Delete that block from §5. Instead `src\RvtDevHarness.Mcp\HarnessTools.cs`
   JOINS the file table (modify): every `runner.Run(...)` call site gets a trailing named argument
   `toolName: "<mcp tool Name>"` — `:59` harness_status, `:76` revit_query, `:295` revit_preview_clear, `:311`
   revit_run, `:324` harness_build, `:338` harness_reload_core, `:358` harness_test, `:377` harness_logs, `:387`
   harness_config (line numbers as of the current tree; re-locate by grep). `EvalOrPreview` (`:114`) and
   `PreviewOptions` (`:194`) each gain a trailing optional parameter `string? toolName = null` that they forward
   to their inner `runner.Run` calls (`:128`, `:140`, `:148`, `:234`); the callers at `:101` (revit_eval) and
   `:185` (revit_preview) pass it. `tests\RvtDevHarness.Tests.Unit\HarnessToolsPreviewTests.cs` calls the helpers
   positionally and compiles unchanged (it is NOT in the file table). Attribute lines, descriptions and bodies
   otherwise untouched. The §5 "HarnessTools.cs (NOT in this WP's file set)" note is void.
2. **Visibility.** `RvtDevHarness.Mcp` has no `InternalsVisibleTo`; `BuildLine`, `HashArgs`, `Redact` are
   `public static`. `CliToolRunner` gains `public int InFlight => Volatile.Read(ref _inFlight);` (tests only).
3. **Backpressure arithmetic.** `MaxQueued = 4` waiters behind the one running call, so FIVE calls are admitted
   and the SIXTH is refused (`inFlight > MaxQueued + 1`). Replace the two concurrency tests with:
   - `Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth`: one runner with a fake command that signals
     an `Entered` event and blocks on a shared `ManualResetEventSlim`; start call 1 on a task, wait `Entered`;
     start calls 2-5 on tasks; spin-wait (≤ 5 s, `Thread.Sleep(10)`) until `runner.InFlight == 5`; call 6
     synchronously → `ExitCode == ExitCodes.BusyOrTimeout`, stderr contains "queue is full", the fake's entry
     count is still 1; `Release.Set()`; await the five tasks → all `ExitCode == 0`, entry count 5, `InFlight == 0`.
     Red: without the cap the sixth call blocks forever (guard the test with a 10 s `[Timeout]` so a regression
     fails rather than hangs).
   - `Run_WithTheSixthConcurrentCall_RecordsTheRefusalWithExitCodeFive`: same arrangement with
     `new McpAuditLog(tempDir)`; after completion the file has 6 lines, exactly one with `exitCode == 5`, whose
     `durationMs < 50`, and the fake never saw a sixth entry.
4. **`Record` never throws.** `catch (Exception)` around the whole write path (directory creation included);
   the stderr warning is written at most once per process (`Interlocked.Exchange(ref _warned, 1) == 0`).
5. **Semantics to state in the `McpAuditLog` class doc:** one line per CLI invocation, so a single tool call may
   emit several lines sharing `tool` (revit_eval/revit_preview run `status` first); `durationMs` includes time
   spent waiting for the gate.
6. **Redaction set:** positional `args[1]` after `query`/`eval`/`preview`, and the value after `-filter`,
   `--label`, `--transaction`, and whatever flag `HarnessToolArgs.Query`/`Eval` use for the `usings` text (engineer
   quotes the exact flag spelling from `HarnessToolArgs.cs` in the report and adds it to the list in `Redact`
   and to a `Redact_WithUsingsFlag_RedactsTheFollowingValue` test).
7. **Totals.** Baseline after WP-0.3 A1: 1021. New tests: 13 in `McpAuditLogTests` (12 listed + usings), 6 in
   `CliToolRunnerTests` → expected **1040**. Verification step 5's scoped diff lists FIVE paths (adds
   `HarnessTools.cs`); add step 7: `git diff -- src\RvtDevHarness.Mcp\HarnessTools.cs` shows only `toolName`
   additions and the two optional parameters (no attribute/description hunk).

## 12. Amendment A2 (orchestrator, 2026-11-06, after audit F1/F3/F5)

Audit `.claude\worklog\audits\WP-0.4.md` returned FAIL on F1: the 2-arg `CliToolRunner` constructor defaults
to `McpAuditLog.CreateDefault()`, so every test that omits the third argument writes into the user's REAL
`%LOCALAPPDATA%\RvtDevHarness\audit\mcp-yyyyMMdd.ndjson`. This amendment supersedes §5/§6/§9/A1 where they
conflict. The orchestrator decided to make the parameter REQUIRED (not a silent no-op default) so that no
future construction site can reach the real log by omission; the four test files outside the original file
table JOIN the file table for the mechanical call-site edit only.

1. **`CliToolRunner` constructor** (`src\RvtDevHarness.Mcp\CliToolRunner.cs:50-55`): the third parameter
   becomes `McpAuditLog? auditLog` with NO default value. `null` means "no audit log" and is documented in
   the `<param>` doc as "null disables auditing — only for tests and for hosts that register the runner
   without ever invoking it (the static catalog)". Store as `private readonly McpAuditLog? _auditLog;` and
   call `_auditLog?.Record(...)` at every existing `Record` site. The §A1 test
   `Run_WithNoAuditLogArgument_DefaultsToCreateDefault` is DELETED (the 2-arg form no longer compiles).
2. **Production sites pass it explicitly:**
   - `src\RvtDevHarness.Mcp\ServeHost.cs:167` → `new CliToolRunner(CliToolRunner.CreateProductionEnvironment, options.Repo, McpAuditLog.CreateDefault())`.
   - `src\RvtDevHarness.Mcp\StaticCatalog.cs:52` → `new CliToolRunner(CliToolRunner.CreateProductionEnvironment, null, auditLog: null)`
     (the comment above it already says the runner is never invoked there; append "and it audits nothing").
   No other line in either file changes.
3. **Test call sites outside the original table** (mechanical: add a trailing `auditLog: null` argument, nothing
   else): `tests\RvtDevHarness.Tests.Unit\BridgeRelayIntegrationTests.cs:105`,
   `HarnessToolsArgValidationTests.cs:25`, `HarnessToolsPreviewTests.cs:59`, `ServeHostIntegrationTests.cs:55`.
   In `CliToolRunnerTests.cs` every remaining `new CliToolRunner(Env, ...)` / `new CliToolRunner(_ => ..., null)`
   gains `auditLog: null` EXCEPT where the test is about auditing, which already passes a temp-dir log.
   `Run_WithSixConcurrentSlowCalls_AdmitsFiveAndRefusesTheSixth` passes `auditLog: null` (its sibling
   `..._RecordsTheRefusalWithExitCodeFive` keeps its temp log).
4. **F3 — readable placeholders.** `McpAuditLog.BuildLine` serialises with
   `new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }`
   (a single `private static readonly JsonSerializerOptions` field), so `<len=N>` is written literally rather
   than as `<len=N>`. Engineer verifies the member name against the installed BCL (grep the
   `System.Text.Encodings.Web` reference assembly or an existing repo usage) and quotes the verification in
   the report; output must still be ONE physical line per record (existing escaping test stays green).
5. **F5 — file-level redaction test.** Add `Record_WritesRedactedPlaceholders_NeverTheCleartext` to
   `McpAuditLogTests`: `Record("revit_eval", ["eval", "SENTINEL_SNIPPET_7f3a", "--transaction", "SENTINEL_TX_9c1b"], 0, 1)`
   into a temp dir; read the file text; assert it contains `"<len=20>"` and `"<len=14>"` literally (the lengths
   of the two sentinels), does NOT contain either sentinel, and `JsonDocument.Parse` of the single line succeeds.
   Red proof: this test fails against the current tree because of the `<` escaping (A2.4 turns it green) —
   state the verbatim failure message in the report.
6. **Real-log guard test.** Add `Record_ToTempDir_NeverTouchesTheDefaultAuditDirectory` to `McpAuditLogTests`:
   compute the default path exactly as `CreateDefault` does (`LocalApplicationData\RvtDevHarness\audit`), record
   `Directory.Exists` + file count + the length of today's `mcp-yyyyMMdd.ndjson` if present BEFORE, run one
   `Record` against a temp-dir log, assert the three observations are unchanged AFTER. This reads the real
   directory and never writes to it.
7. **Totals.** 1040 − 1 (deleted A1 test) + 2 = **1041**. Verification step 5's scoped diff now lists ELEVEN paths
   (the five from A1 plus `ServeHost.cs`, `StaticCatalog.cs`, and the four test files above; the
   shim diff stays empty). Add verification step 8: `grep -rn "new CliToolRunner(" src tests` — every hit has
   a third argument. Add step 9: BEFORE the first test run, note the line count of the real
   `%LOCALAPPDATA%\RvtDevHarness\audit\mcp-20261106.ndjson` (read-only; `Get-Content ... | Measure-Object -Line`,
   or "absent"); AFTER the full suite and the filtered run, re-read and quote both counts — they must be equal.
   Do NOT delete, truncate or otherwise modify that file; the human decides what to do with it.
8. **Carry-forward, not in this WP** (recorded in the audit as residuals): F2 allow-list redaction of
   `-project`/`--file`/`--revit-version`; F4 unsalted hash + `\0`-join collisions; F6 `preview --clear` logged
   as `preview <len=7>`; F7 transient false exit 5 at the boundary; F8 public `InFlight`, leftover `%TEMP%`
   folders; F9 unbounded wait behind a hung command.
