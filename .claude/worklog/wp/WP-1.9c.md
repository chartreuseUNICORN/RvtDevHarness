# WP-1.9c - MCP serve keeps the token out of IConfiguration; ProcessRunner spawn builder pins the scrub [sec]

SPLIT NOTE. Sibling of WP-1.9a (shim) and WP-1.9d (CLI transports); disjoint file sets, may run concurrently. This WP holds audit `WP-1.3c-ii` F1 and the CLI half of `WP-1.3c-i` F2 (mutant M8). None of the in-flight files (`AppEventRelay.cs`, `KernelServices.cs`, `CoreHost.cs`, `ShimApp.cs`, `HarnessCore.cs`, the unit csproj, `AppEventRelayTests.cs`, `TestFakes.cs`, `MessagesTests.cs`) is touched, and the unit csproj needs no new item (no new source file). No shim change: only `rvtharness install-mcp` (Revit-open-safe) is needed, no shim reinstall.

## 1. Objective
Overwrite the `RVTHARNESS_TOKEN` value that `WebApplication.CreateBuilder` imports into `IConfiguration` so the token is never readable from configuration, make the test that guards this able to fail, and route `ProcessRunner.Run`'s start info through a spawn-free builder so a unit test pins the child-environment scrub.

## 2. Plan items covered
Phase 1 follow-ups: audit `WP-1.3c-ii` F1 (its F6 note, the env-config override path for the token key, closes with it); audit `WP-1.3c-i` F2 CLI half (M8, the `ScrubChildEnvironment` call in `Run`).

## 3. Analog
`src\RvtDevHarness.Mcp\ServeHost.cs` `Build` (the existing indexer write `builder.Configuration["AllowedHosts"] = "127.0.0.1;localhost";`) for item 1; `ProcessRunner.ScrubChildEnvironment` + `CliEnvironmentScrubTests.cs` for item 2.

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\ServeHost.cs` | modify | after `CreateBuilder`, overwrite the token key in `builder.Configuration`; comment |
| `tests\RvtDevHarness.Tests.Unit\McpBearerTests.cs` | modify | new test with the fake token set in the process env (try/finally) |
| `src\RvtDevHarness.Cli\CliEnvironment.cs` | modify | new `ProcessRunner.CreateStartInfo`; `Run` uses it |
| `tests\RvtDevHarness.Tests.Unit\CliEnvironmentScrubTests.cs` | modify | tests for `CreateStartInfo`; fixture doc comment |

Construction sites: no constructor/factory signature changes (`new ProcessRunner(` appears once, in `CliEnvironment.cs`, unchanged). `Program.cs`, `StdioHost`, `BridgeCore`: untouched.

## 5. Prescribed changes

### 5.1 `ServeHost.cs` (WP-1.3c-ii F1)
Why: `WebApplication.CreateBuilder(new string[0])` (quoted at `var builder = WebApplication.CreateBuilder(new string[0]);`) loads the environment-variables configuration source, so with the shim launcher's `RVTHARNESS_TOKEN` in the environment `IConfiguration["RVTHARNESS_TOKEN"]` holds the live token (auditor probe P3). The process environment itself MUST keep the variable: `SessionToken.Resolve` reads it for the in-process CLI fallback (WP-1.3c-i). Do NOT call `Environment.SetEnvironmentVariable` to clear it.
1. Immediately after the `AllowedHosts` line (`builder.Configuration["AllowedHosts"] = "127.0.0.1;localhost";`) add `builder.Configuration[TokenEnvVar] = null;`. It reuses the same indexer write the repo already makes on that line and overwrites the value held by the configuration providers (including the imported environment one) with null, so neither `IConfiguration[key]` nor `AsEnumerable()` can yield the token. Configuration keys are case-insensitive, so one write covers every casing of the variable name.
2. Reword the comment in `Build` that now reads `never put in IConfiguration` to: `Captured ONLY by the Bearer middleware's closure below: never registered in DI, never passed to a logger, and the copy CreateBuilder imports from the environment into IConfiguration is overwritten with null right after (the process environment itself keeps the variable for the in-process CLI fallback).`
3. No other member changes. Error path: if the new test in section 6 stays red after rule 1, STOP and report; do not substitute another configuration-source API (see section 10).

### 5.2 `CliEnvironment.cs` (WP-1.3c-i F2, M8)
1. Add to `ProcessRunner` (next to `ScrubChildEnvironment`): `internal static ProcessStartInfo CreateStartInfo(string fileName, string arguments, string? workingDirectory)`. Body = the existing initialiser quoted at `var psi = new ProcessStartInfo { FileName = fileName, Arguments = arguments, WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, };` moved verbatim, then `ScrubChildEnvironment(psi.Environment);`, then `return psi;`. It spawns nothing.
2. In `Run`, replace the initialiser and the following line `ScrubChildEnvironment(psi.Environment);` with `var psi = CreateStartInfo(fileName, arguments, workingDirectory);`. The `using var process = new Process { StartInfo = psi };` line and all after it are unchanged. After the edit the text `ScrubChildEnvironment(` occurs exactly twice in the file: the call inside `CreateStartInfo` and the definition.

## 6. Tests (3 new test cases)
`McpBearerTests.cs` (anchor: the section `// ---- 6.1.11 the token lives only in the middleware closure`, after `Build_DoesNotRegisterTheToken`):
- `Build_WithTheTokenInTheProcessEnvironment_KeepsItOutOfConfiguration` (new). Save `original = Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar)`. In `try`: `Environment.SetEnvironmentVariable(ServeHost.TokenEnvVar, Token)` (the fixture's fake 64-hex const `Token`), then `app = BuildServeHost(Token)` (not started, no port bound). Assert: sanity `Environment.GetEnvironmentVariable(ServeHost.TokenEnvVar) == Token`; `app.Configuration[ServeHost.TokenEnvVar]` is null or empty; every `app.Configuration.AsEnumerable()` value (`?? ""`) does not contain `Token` (ignore case); `app.Configuration["AllowedHosts"] == "127.0.0.1;localhost"` (the write did not disturb its neighbour). `finally`: restore the original (`SetEnvironmentVariable(name, original)`), then `app?.DisposeAsync().AsTask().GetAwaiter().GetResult()`. Red before: the first configuration assertion fails (probe P3: `IConfiguration[RVTHARNESS_TOKEN]` equals the token). Kills: removing the 5.1.1 line. Add to the comment of the existing `Build_DoesNotRegisterTheToken`: "vacuous without the variable set; see the env-set test below".
`CliEnvironmentScrubTests.cs` (change the fixture doc sentence "the real process environment is never read or written" to "except the `CreateStartInfo` scrub test, which sets a FAKE value and restores the original in `finally`"):
- `CreateStartInfo_ScrubsTheTokenFromTheChildEnvironment` (new). Save the original value of `SessionToken.EnvVarName`; in `try` set it to `FakeToken`; sanity: `new System.Diagnostics.ProcessStartInfo().Environment` has a key equal (OrdinalIgnoreCase) to `SessionToken.EnvVarName` (proves the plant reaches a start info) - remember its `Count` as `n`; call `ProcessRunner.CreateStartInfo("dotnet", "build", null)`; assert no key of `psi.Environment` equals the name ignoring case, no value equals `FakeToken`, and `psi.Environment.Count == n - 1` (other variables survive). `finally` restores. Red before: the method does not exist; with the scrub line deleted from `CreateStartInfo` the key assertion fails. Kills M8 and a builder that forgets the scrub.
- `CreateStartInfo_SetsTheDocumentedSpawnShape` (new): with `workingDirectory` `@"C:\x"`: `FileName`, `Arguments`, `WorkingDirectory` echo the inputs; `UseShellExecute == false`; `CreateNoWindow`, `RedirectStandardOutput`, `RedirectStandardError` true; with null `workingDirectory`: `WorkingDirectory == Environment.CurrentDirectory`. Kills a changed spawn shape (a shell-executed start would ignore the scrubbed block).
Residual: replacing the `CreateStartInfo` call in `Run` by an inline initialiser is not test-killable; the Done grep pins it.

## 7. Verification
Run builds one at a time; on MSB3027/MSB3021 retry once.
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` -> `0 Warning(s)` `0 Error(s)`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` -> 0 errors.
3. Definition-of-done builds (none edited here): shim `-c "Debug R24" -p:SkipAddinDeploy=true` and `"Debug R25"`, Core `"Debug R24"` / `"Debug R25"`, Tests.Revit `"Debug R24"`, project paths under `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness` as in CLAUDE.md -> 0 errors each.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~McpBearerTests|FullyQualifiedName~ServeHostIntegrationTests|FullyQualifiedName~BridgeRelayIntegrationTests|FullyQualifiedName~CliEnvironment"` -> `Failed: 0`; then the full script -> `Failed: 0`, total up by exactly 3 over the pre-change run (state both numbers).
5. Red proofs in a scratch copy under `$env:TEMP` (no `git stash`/`reset`/`checkout --`/`clean`): delete the 5.1.1 line, the new McpBearer test goes red; delete `ScrubChildEnvironment(psi.Environment);` from `CreateStartInfo`, the new scrub test goes red.
6. Greps (pwsh `Select-String`, counts): `src\RvtDevHarness.Mcp\ServeHost.cs` `-Pattern 'Configuration\[TokenEnvVar\] = null'` -> 1; `src\RvtDevHarness.Cli\CliEnvironment.cs` `-Pattern 'CreateStartInfo\('` -> 2 (definition + the call in `Run`) and `-Pattern 'ScrubChildEnvironment\('` -> 2; `Select-String -Recurse -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp -Include *.cs -Pattern 'SetEnvironmentVariable'` -> no hit. Comments must not spell `CreateStartInfo(` or `ScrubChildEnvironment(` with a parenthesis.
7. Human (H1): with the shim-launched `serve` running, the ribbon button, `/healthz` and the Bearer gate behave as before, and the in-process CLI fallback still authenticates (a harness tool call succeeds).

## 8. Boundaries
No change to: `BearerMatches`, `TryReadToken`, middleware order (Host 400, Origin 403, Bearer 401, Content-Type 415, routing), `Run`'s exit-7 path, `McpClientUpstream`, `StdioHost`, `BridgeCore`, `SessionToken`, Protocol, the shim, any csproj (no PackageReference). The process environment keeps `RVTHARNESS_TOKEN` (CLI fallback and the 1.3c-i grandchild scrub depend on it). Tests use only fake tokens, OS-chosen ports (no 51000-51300), `SessionStamp.BaseDirOverride` temp dirs, and restore every environment variable they set. No test spawns a process.
CLAUDE.md rails in scope, verbatim: "nothing MCP-shaped runs inside Revit itself, to avoid a `System.Text.Json`/`Microsoft.Extensions` version conflict with the shim's zero-dependency rule"; "Loopback only: the shim's HTTP listener binds `http://127.0.0.1:<port>/` and nothing else."; "Never add a PackageReference to it". Binding carry-forwards from audit WP-1.3c-i: `serve` never writes the token, a prefix or a hash to stdout/stderr; no MCP tool gains a port/pipe argument; no new spawn site bypasses `ProcessRunner`.
Threat model:
| Entry | Variant | Rule |
|---|---|---|
| `IConfiguration` readers (DI, a future config dump, a provider override) | env var in any casing | 5.1.1 overwrite with null; keys are case-insensitive; the carrier key is exactly `RVTHARNESS_TOKEN` |
| `ProcessRunner.Run` children | `dotnet build`/`test`, MSBuild tasks, test code; env name in any casing | scrub inside `CreateStartInfo` (5.2); test asserts case-insensitively |
| Other spawn sites | `McpServerLauncher.StartRealProcess` (the intended child) | WP-1.9a |
| Residual | a same-user process reading `serve`'s own environment block | accepted by audit WP-1.3c-i F8 |
Concurrent siblings: WP-1.9a (`HttpRouting.cs`, `HttpServer.cs`, `McpServerLauncher.cs`, `HttpRoutingTests.cs`, `McpServerLauncherTests.cs`), WP-1.9d (`PipeClient.cs`, `HttpTransport.cs`, `PipeClientTests.cs`, `HttpTransportTests.cs`), and the in-flight engineer's files. An unexpected diff there is theirs.

## 9. Done
- Only the four Files-table paths changed (`git diff --stat -- <those four paths>`).
- Verification 1-3 clean; 4 green with the exact +3; 5 red proofs fail the named tests; 6 greps give 1 / 2 / 2 / no hit.
- The new McpBearer test sets and restores the env var and fails without 5.1.1.
- The report states the residual (call-site pin by grep) and the H1 item.

## 10. Research gaps
- UNVERIFIED (non-blocking, proven by the new test): that `ConfigurationManager`'s indexer set writes `null` into the env-variables provider's data so both `IConfiguration[key]` and `AsEnumerable()` stop yielding the token. The indexer write itself is already used at `ServeHost.cs` (`builder.Configuration["AllowedHosts"] = ...`); its fan-out to every provider is in no fact sheet. If the new test stays red, the orchestrator must send a researcher for removing the unprefixed `EnvironmentVariablesConfigurationSource` from `builder.Configuration.Sources` (NOT prescribed here), or accept the audit's option (b): reword the comment to say the value is visible in configuration by design.
