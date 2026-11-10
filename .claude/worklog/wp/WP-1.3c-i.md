# WP-1.3c-i - MCP launcher hands the session token to the `serve` child (env only); grandchildren are scrubbed [sec]

SPLIT NOTICE: WP-1.3c as one unit is ~14 files (launcher, ShimApp, SessionSecret, CliEnvironment, ServeHost, McpClientUpstream, Cli AssemblyInfo, 5 test files) - over the 6-file cap. 1.3c-i (this file) = the Revit-side half: the shim puts the token in the child's environment, the CLI runner scrubs it from grandchildren. 1.3c-ii (`WP-1.3c-ii.md`) = both ends of the HTTP wire: `ServeHost` requires the Bearer, the stdio bridge reads the token file and sends it. Order: after 1.2a (landed), 1.2b, 1.3a, 1.3b; then 1.3c-i, then 1.3c-ii. 1.3c-i is green alone (the child gets an env var the old `serve` ignores). Do not run H1 until both are in. Docs (SKILL.md / templates for direct Streamable-HTTP clients) are a follow-up for the C8 wrap-up.

## 1. Objective

The ribbon-started `serve` child receives the per-session token only in the `RVTHARNESS_TOKEN` environment variable (never argv, log, `mcp.json` or the stamp), the MCP server is not launched when the shim has no secret, and the CLI's external-process runner strips that variable from every process it spawns.

## 2. Plan items covered

Phase 1 item 5, first sentence: "`McpServerLauncher.cs`: the token reaches the `serve` child in the `RVTHARNESS_TOKEN` environment variable, never on argv." (`we-need-to-harden-adaptive-mist.md:202-203`); test line 252 "`McpServerLauncherTests` (env var set, argv clean)"; the "env inherited by grandchildren" threat from the orchestrator brief.

## 3. Analog

`src\RvtDevHarness.Shim\McpServerLauncher.cs` itself: every external effect is an injected seam, every failure is logged and swallowed, nothing throws out of `Start` (`McpServerLauncher.cs:199-279`). Tests follow `McpServerLauncherTests.cs` (`Build` helper with defaulted seams `:341-374`, `StartCall` record `:376`, `_messages` capture `:334`).

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\McpServerLauncher.cs` | modify | `tokenSource` ctor seam; `_startProcess` gains a `token` arg; `Start()` fails closed without a well-formed token; `ApplyChildEnvironment`; `CreateDefault` takes the secret |
| `src\RvtDevHarness.Shim\ShimApp.cs` | modify | the one call `McpServerLauncher.CreateDefault(...)` at `:241` passes `_secret` (nothing else; 1.2b owns the pipe stage and startup-order comment) |
| `src\RvtDevHarness.Shim\SessionSecret.cs` | modify | doc comments only (`:23-24`, `:86`): `Reveal` now has two src callers |
| `src\RvtDevHarness.Cli\CliEnvironment.cs` | modify | `internal static void ScrubChildEnvironment(IDictionary<string,string?>)`; called in `ProcessRunner.Run` (`:114-123`) |
| `tests\RvtDevHarness.Tests.Unit\McpServerLauncherTests.cs` | modify | new seam in `Build`/`StartCall`/ctor test, new tests |
| `tests\RvtDevHarness.Tests.Unit\CliEnvironmentScrubTests.cs` | new | pure tests of `ScrubChildEnvironment` |

Construction sites (grep `new McpServerLauncher(`): `McpServerLauncher.cs:332` (inside `CreateDefault`), `McpServerLauncherTests.cs:321` and `:360`. `CreateDefault` callers: `ShimApp.cs:241` only. No constructor/factory default resolves to a real location: `tokenSource` is a REQUIRED ctor parameter, `secret` a REQUIRED `CreateDefault` parameter (null is a legal value meaning "no secret"; it is not defaulted). Unit csproj untouched: it already link-compiles `McpServerLauncher.cs` and `SessionSecret.cs` (`Tests.Unit.csproj:143,166`). `ToggleMcpServerCommand.cs`, `McpLauncherConfig.cs`, `McpServerState.cs`, `RibbonState.cs` are NOT changed.

## 5. Prescribed changes

### 5.1 `McpServerLauncher.cs`
How the child starts today: `ProcessStartInfo{FileName=exePath, Arguments=arguments, UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput/Error=true}` (`:648-656`), argv from `BuildArguments` = `serve --port N --pid P [--repo "<repo>"]` (`:418-435`), no environment set, so the child inherits Revit's. `UseShellExecute=false` is what allows an env block (kept).

1. Add `public const string TokenEnvVar = "RVTHARNESS_TOKEN";` (mirror comment: `ServeHost.TokenEnvVar` and `SessionToken.EnvVarName`, pinned equal by test 6.2.10).
2. Ctor: new REQUIRED parameter `Func<string?> tokenSource` placed after `log` and before the optional `sleep` (`:126-127`); `?? throw new ArgumentNullException(nameof(tokenSource))`; field `_tokenSource`. Change the `startProcess` type and field `_startProcess` (`:92`, `:123`) to `Func<string, string, string, IChildProcess?>` = `(exePath, arguments, token)`. Update the XML `<param>` docs (`:109`).
3. `Start()`: after the already-running branch (`:211-215`) and before `var offset = 0;` (`:217`) insert:
   `var token = ReadToken(); if (token == null) { Log("MCP server: no session secret (the token file could not be published at startup); not started - fail closed.", null); return false; }`
   `private string? ReadToken()` calls `_tokenSource()` inside try/catch (`catch (Exception ex)` -> `Log("MCP server: reading the session secret threw; not started.", ex); return null`), returns the value only when `IsWellFormedToken` else null. `private static bool IsWellFormedToken(string? s)`: non-null, `Length == 64`, every char in `[0-9a-f]` (ordinal compare; no regex). Nothing was spawned, no port probed, no stamp written when it returns false.
4. `:235` becomes `child = _startProcess(_config.ExePath, arguments, token);`. The `token` local is never concatenated into `arguments`, a log message, an exception message or a field; the two existing log lines that print `arguments` (`:239`, `:245`) stay and are token-free by construction.
5. `StartRealProcess(string exePath, string arguments, string token, Action<string, Exception?> log)` (`:646`): after the `startInfo` initialiser (`:648-656`) call `ApplyChildEnvironment(startInfo, token);`. New `internal static void ApplyChildEnvironment(ProcessStartInfo startInfo, string token)`: `if (startInfo.UseShellExecute) throw new InvalidOperationException("The MCP child must start with UseShellExecute=false so its environment block applies.");` then `startInfo.EnvironmentVariables[TokenEnvVar] = token;` (overrides any `RVTHARNESS_TOKEN` Revit itself inherited). Nothing else in the environment is added or removed. UNVERIFIED (non-blocking, section 10): `ProcessStartInfo.EnvironmentVariables` indexer set on net48 and net8; both TFM builds prove it compiles.
6. `CreateDefault(McpLauncherConfig config, int revitPid, SessionStamp stamp, SessionSecret? secret)` (`:331`): REQUIRED new last parameter; passes `() => secret?.Reveal()` as `tokenSource` and `(exePath, arguments, token) => StartRealProcess(exePath, arguments, token, DefaultLog)`. This lambda is the ONLY new `Reveal(` call site in src.
7. Class doc (`:47-62`): add a bullet "the session token reaches the child ONLY through its environment block (`ApplyChildEnvironment`); it is never on argv, in any log line, in `mcp.json` or in the session stamp."
8. `Stop()`, `PublishStampPort`, `BuildArguments`, `DefaultHealthOk` are unchanged. `/healthz` stays unauthenticated (1.3c-ii keeps it exempt), so the 1-second `HttpWebRequest` probe (`:618-639`) sends no header.

### 5.2 `ShimApp.cs`
`:241` `McpServerState.Launcher = McpServerLauncher.CreateDefault(mcpConfig, _pid, stamp);` becomes `... CreateDefault(mcpConfig, _pid, stamp, _secret);`. `_secret` (`private SessionSecret? _secret;` `:35`) is assigned at `:182`, before this stage; it is null exactly when `Publish` failed (`:184-188`). Add no log line here (the `Start` refusal logs). No other line of the file changes. Error path: with `_secret == null` the launcher is still built (ribbon state reads `Stopped`), a click calls `Start()` which logs the fail-closed line and returns false; `ToggleMcpServerCommand` sets `message = "MCP server failed to start; see shim log."` (`:52`) which Revit discards (`ToggleMcpServerCommand.cs:21-23`) and shows NO dialog (`:19`). Residual: the button silently stays off, the shim log carries the cause (the H0 "silent off" finding is accepted, not worsened).

### 5.3 `SessionSecret.cs` (comments only)
`:23-24` "...its ONLY caller in <c>src</c> is <see cref="Publish"/>." -> "...its callers in <c>src</c> are <see cref="Publish"/> and <c>McpServerLauncher.CreateDefault</c> (the MCP child's environment, WP-1.3c-i)." `:86` summary likewise. No code change. 1.2a's verification step 6 (`Reveal(` hits only in `SessionSecret.cs`) is superseded: expect exactly one extra hit, in `McpServerLauncher.cs`.

### 5.4 `CliEnvironment.cs`
Hooks into `ProcessRunner.Run` (`:112-123`): the `psi` initialiser is `:114-123`, `process.Start()` `:129`. Reachability: `serve` runs CLI verbs in-process (`CliToolRunner`), and the only external processes any Mcp/Cli path spawns are via `IProcessRunner` (`build`, `reload-run`, `test` -> `dotnet build`/`dotnet test`, arbitrary MSBuild tasks and test code). Grep of `src` for `Process.Start|ProcessStartInfo|new Process` finds exactly: `CliEnvironment.cs:114,125` (this runner) and `McpServerLauncher.cs:648,671` (the shim, which spawns the intended child). `ProcessLister`/`ProcessFinder` only enumerate.
1. Add `internal static void ScrubChildEnvironment(IDictionary<string, string?> environment)` on `ProcessRunner`: for every key equal to `SessionToken.EnvVarName` (`"RVTHARNESS_TOKEN"`, defined by 1.3a in the same assembly) under `StringComparison.OrdinalIgnoreCase`, remove it (collect keys first, then remove). Null argument -> `ArgumentNullException`. Add `using System.Collections.Generic;` if absent.
2. In `Run`, directly after the `psi` initialiser (`:123`): `ScrubChildEnvironment(psi.Environment);`. UNVERIFIED (non-blocking): `ProcessStartInfo.Environment` is `IDictionary<string,string?>` on net8 (the CLI is net8); the build proves it.
3. Why scrubbing the runner and not the serve process: the in-process CLI reads `RVTHARNESS_TOKEN` as its fallback token source (1.3a, `SessionToken.Resolve` rule 3) and the same variable is the bearer for `serve` (1.3c-ii). Clearing it from the `serve` process environment would break its own shim calls; so it stays in the process and is removed from every child it spawns. One variable serves two uses by design; consequence: anyone holding the MCP bearer holds the shim token (same user, same trust level).

## 6. Tests

### 6.1 `McpServerLauncherTests.cs` (existing tests untouched except the helper plumbing)
Plumbing: `StartCall` gains `string Token`; `Build` gains `Func<string?>? tokenSource = null` (default `() => new string('a', 64)`) and wraps `startProcess` as `(exe, args, token) => { _starts.Add(new StartCall(exe, args, token)); return inner(exe, args); }` (the `inner` lambdas at `:119,133,146` keep their 2-arg shape); `:321-322` gets `, () => null` after `Log`. `const string Hex = ...` is `new string('a', 64)`.
1. `Start_PassesTheTokenToTheChildSeam_AndKeepsArgvClean`: `_starts[0].Token == Hex`; `_starts[0].Arguments == "serve --port 51200 --pid 4242"`; `Arguments` and `ExePath` do not contain `Hex`. Red: no `Token` plumbing exists (does not compile) / argv would carry it if put there.
2. `Start_NoSecret_FailsClosed`: `tokenSource: () => null` -> `Start()` false, `_starts` empty, `Status == Stopped`, no `4242.json` stamp file, exactly one message containing `"no session secret"`. Red: today `Start` spawns regardless.
3. `Start_MalformedToken_FailsClosed` `[TestCase]` rows: `""`, 63 x `a`, 65 x `a`, 64 x `A` (upper), 64 x `g`, `Hex + "\n"`, `" " + Hex` -> false, nothing spawned.
4. `Start_TokenSourceThrows_FailsClosed`: source throws `InvalidOperationException("boom")` -> false, nothing spawned, a message logged, `Start` does not throw.
5. `Start_NeverLogsOrStampsTheToken`: success run, then a no-secret run, then a child-exits-immediately run: no entry of `_messages` contains `Hex`; after the success run `File.ReadAllText(StampPath)` does not contain `Hex`.
6. `Start_AlreadyRunning_DoesNotRequireOrReadTheToken`: second `Start()` after success with a source that now returns null -> true (idempotent branch is before the token check).
7. `ApplyChildEnvironment_SetsOnlyTheTokenVariable`: `new ProcessStartInfo{UseShellExecute=false, Arguments="serve"}`; after the call `EnvironmentVariables["RVTHARNESS_TOKEN"] == Hex`, `Arguments == "serve"`, `FileName` unchanged.
8. `ApplyChildEnvironment_Overrides_AnInheritedValue`: pre-set the variable to `"stale"` on the psi -> becomes `Hex`.
9. `ApplyChildEnvironment_RefusesShellExecute`: `UseShellExecute=true` -> `InvalidOperationException`.
10. `TokenEnvVar_IsRvtharnessToken`: `McpServerLauncher.TokenEnvVar == "RVTHARNESS_TOKEN"`; `Constructor_RejectsMissingSeams` gains a row with `tokenSource: null` -> `ArgumentNullException`.
### 6.2 `CliEnvironmentScrubTests.cs` (new; `ProcessRunner.ScrubChildEnvironment` via the Cli `InternalsVisibleTo`, `Cli\AssemblyInfo.cs:3`)
1. `Removes_TheVariable`; 2. `Removes_AnyCasing` (`rvtharness_token`, `RvtHarness_Token`); 3. `Leaves_OtherVariablesAlone` (`PATH`, `RVTHARNESS_TOKEN_X`, `XRVTHARNESS_TOKEN`); 4. `NoVariable_IsANoOp`; 5. `NullDictionary_Throws`. Plain `Dictionary<string,string?>`; no process is spawned. Red: type member absent.
Expected new cases N >= 20 (count `[Test]`+`[TestCase]` rows; report `after - before` verbatim).

## 7. Verification (no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. Baseline: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> record T0, `Failed`.
2. `(Get-ChildItem "$env:LOCALAPPDATA\RvtDevHarness\sessions" -Force -ErrorAction SilentlyContinue | Measure-Object).Count` before and after step 5: equal (tests never touch the real dir).
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 errors, no new warnings (proves `EnvironmentVariables` on both TFMs).
4. `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj`, `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`, `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> green.
5. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, total = T0 + N (N >= 20).
6. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds (not run).
7. Red proof without git: in a scratch COPY of `McpServerLauncherTests.cs` invert test 1 (`Arguments` expected to contain `Hex`) and test 2 (expect `Start()` true); both fail; discard.
8. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\*.cs -Pattern 'Reveal\('` -> hits only in `SessionSecret.cs` plus exactly ONE in `McpServerLauncher.cs`. `Select-String ...\McpServerLauncher.cs -Pattern 'token'` -> no line concatenates `token` into `arguments` or a `Log(` call.

## 8. Boundaries and threat model
Must NOT change: `src\RvtDevHarness.Mcp\*` (1.3c-ii), `ToggleMcpServerCommand.cs`, `McpLauncherConfig.cs` (no token in `mcp.json`), `SessionStamp`/`Protocol` (no token or hash in the stamp; frozen), the pipe stage of `ShimApp.cs`, `BuildArguments`, the unit csproj. No `PackageReference` added to the shim; no dialog; no protocol op reaches the launcher (`McpServerLauncher.cs:49-54`).
Rails (CLAUDE.md, verbatim): "the server is spawned only by the shim's ribbon \"MCP Server\" button, never by a protocol path" (summarised in `McpServerLauncher.cs:47-62`; the only caller stays `ToggleMcpServerCommand`); "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code"; "It must stay **zero-dependency**"; "no protocol path opens the gate or lifts the guard".
Concurrent: 1.2b (`PipeServer.cs`, `ShimApp.cs` pipe stage, unit csproj, `PipeServerAuthTests`), 1.3a (`Cli\SessionToken.cs` + Cli transports; this WP uses `SessionToken.EnvVarName` from it), 1.3b (Mcp result/tools/`ServeHost.cs:38-39`, docs). An unexpected diff there is theirs.

Token-path table (every hop):

| Hop | Rule |
|---|---|
| `SessionSecret` in `ShimApp._secret` -> `CreateDefault` closure | no new field copy; `Reveal()` called lazily inside `Start()` only |
| `Start()` local `token` | validated 64 lower-hex; never logged, concatenated, stored in a field, or put in an exception |
| `startProcess` seam -> `ApplyChildEnvironment` | `psi.EnvironmentVariables["RVTHARNESS_TOKEN"]` only; `UseShellExecute=false` enforced |
| child argv / `mcp.json` / session stamp / shim log / `mcp:` stderr forwarding | token absent (tests 1,5; `serve` never prints it, 1.3c-ii) |
| child -> grandchildren (`dotnet build`, `dotnet test`, MSBuild tasks, test code) | `ScrubChildEnvironment` in `ProcessRunner.Run`; the only spawn site reachable from `serve` |
| secret absent / malformed / source throws | `Start()` false, nothing spawned, one log line, no dialog |

Residuals: the child's environment block is readable by any same-user process (process inspection) - same trust boundary as the owner-only token file, which that user can already read. A grandchild spawned by something other than `ProcessRunner` would inherit it; none exists today (grep above), and step 7.8 plus the Done grep keep it that way. The silent-off ribbon button on fail-closed (5.2). Revit's own environment is never modified.

## 9. Done
- Files changed = exactly the section 4 table (`git diff --stat` over the 5 existing paths + the new test file).
- Verification 3-6 green; `Failed: 0`; unit total = T0 + N, N >= 20; sessions dir count unchanged.
- `Start()` with no/invalid secret spawns nothing and writes no `mcpPort` (tests 2-4); the child seam receives the token and argv is byte-identical to today (tests 1, existing `:83,95,108`).
- No log line or stamp contains the token (test 5); `Select-String` in 7.8 as stated.
- `ScrubChildEnvironment` is called in `ProcessRunner.Run` (`Select-String ...\CliEnvironment.cs -Pattern 'ScrubChildEnvironment'` -> 2 hits: definition + call).
- Deferred to H1 (human, after 1.3c-ii too): shim reinstall with Revit closed, restart Revit; `rvtharness install-mcp`, and confirm no `RvtDevHarness.Mcp.exe` is running first (`Get-Process RvtDevHarness.Mcp -ErrorAction SilentlyContinue` -> nothing) because a running exe blocks the copy; ribbon toggle ON starts the server (button reads ON, `mcpPort` appears in `$env:LOCALAPPDATA\RvtDevHarness\sessions\<pid>.json`); `Get-Content "$env:LOCALAPPDATA\RvtDevHarness\logs\*" | Select-String '[0-9a-f]{64}'` shows no token (human runs this; an agent must not read the token file).

## 10. Research gaps
- UNVERIFIED (non-blocking): `ProcessStartInfo.EnvironmentVariables[name] = value` on net48 and net8 (shim, 5.1.5); no fact sheet or repo use; the R24 and R25 builds prove it compiles, H1 proves behaviour. Fallback if either fails to compile: none needed on net8; on net48 `EnvironmentVariables` is the long-standing member, `Environment` is the net8/net462+ one.
- UNVERIFIED (non-blocking): `ProcessStartInfo.Environment` as `IDictionary<string,string?>` on net8 (Cli, 5.4.2); build proves it.
