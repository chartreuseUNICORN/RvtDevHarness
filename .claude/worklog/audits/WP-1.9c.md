VERDICT: PASS

# Audit WP-1.9c - MCP serve keeps the token out of IConfiguration; spawn-free ProcessRunner.CreateStartInfo pins the child-environment scrub [sec]

There are no blockers or majors. There are 0 minor findings and 5 notes.

The one-line fix works. `builder.Configuration[TokenEnvVar] = null;` (ServeHost.cs:135) writes null into every provider, so the live variable no longer surfaces through any `IConfiguration` read: indexer in any casing, `GetSection`, `GetChildren`, `AsEnumerable`, `GetDebugView()`, or the instance resolved from DI. The result is the same after `StartAsync`, after a served request, after an `appsettings.json` reload-on-change, and after `Sources.Add`. The process environment keeps the variable, as the spec requires.

Three things bring the token back, all confirmed by probe: `IConfigurationRoot.Reload()`, `Sources.Insert`, and a write to `IConfigurationBuilder.Properties`. This is the engineer's admitted caveat A1. Nothing in the repo, the MCP SDK assemblies or the hosting pipeline does any of them, and the value sits in the process environment anyway (accepted residual WP-1.3c-i F8). A1 is therefore graded a note, not a defect.

`CreateStartInfo` moves the initialiser verbatim and keeps the scrub on the dictionary the child receives. Both new tests are real: 7 of 9 CLI-side mutants are killed. The new McpBearer test is red against HEAD's ServeHost.cs.

## Snapshot identity

The snapshot is `$env:TEMP\wp19c-audit-tree`: HEAD `1d32ca7` plus the four WP files plus the spec. Each of the four snapshot files is byte-equal (line-joined) to its index blob (`git show :<path>`): `same=True` x4. Spot-checked sibling files `HttpTransport.cs`, `HttpServer.cs` and `PipeClient.cs` equal HEAD in the snapshot (`eqHEAD=True`), so the sibling WPs 1.9a/1.9d do not leak into this audit.

`git diff --cached --stat -- <4 paths>`: `4 files changed, 104 insertions(+), 13 deletions(-)`. There are no unstaged changes on the four paths. No csproj or props file is in the staged name list. `git diff HEAD --stat -- src/RvtDevHarness.Protocol src/RvtDevHarness.Core *.csproj *.props` is empty. The WP touches no shim file.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| N1 | note (A1) | src/RvtDevHarness.Mcp/ServeHost.cs:135 | The null write is a one-time overwrite of provider data. Any later full re-load of the providers restores the token into `IConfiguration`. | Probe P3 (fake token in the env, app built and started): `after Sources.Add: idx=False ... asEnum=False`; `after Properties write: idx=True lower=True section=True children=True asEnum=True debugView=True`; `after Reload(): idx=True ...`; `after Sources.Insert: idx=True ...`. Scenario: a future change calls `((IConfigurationRoot)app.Configuration).Reload()` or adds a source with `Insert`, so `IConfiguration["RVTHARNESS_TOKEN"]` holds the live token again and no test notices, because the new test checks only right after `Build`. Nothing does this today: no `IConfiguration`, `Reload(`, `Sources.` or `.Properties[` in Mcp/Cli sources, and the ModelContextProtocol(.AspNetCore) DLLs do not reference `IConfigurationRoot` or `Reload` (byte scan of bin). An `appsettings.json` reload-on-change reloads only its own provider (probe: `appsettings reloaded A=2` -> `idx=False asEnum=False`). The value is in the process environment by design, so there is no new capability, only a fragile invariant. | Optional hardening (Phase 2/3): also remove the unprefixed `EnvironmentVariablesConfigurationSource` from `builder.Configuration.Sources` (the original WP-1.3c-ii F1 option a), keeping the null write as the belt. Or extend the test: after `Build`, call `Sources.Add(new MemoryConfigurationSource())` and assert again. That pins the no-reload property of today's path, but cannot pin future reload calls. |
| N2 | note | ServeHost.cs:132 (`CreateBuilder` env import) | The null write covers only the key `RVTHARNESS_TOKEN`. If the same value is placed in a variable under another name, it is visible under that name. | Probe P3b, with `ASPNETCORE_RVTHARNESS_TOKEN`, `DOTNET_RVTHARNESS_TOKEN` and `RVTHARNESS__TOKEN` all set to the fake token: `keys holding token = [RVTHARNESS:TOKEN, DOTNET_RVTHARNESS_TOKEN, ASPNETCORE_RVTHARNESS_TOKEN] idx=False`. The unprefixed provider imports prefixed variables under their full names, and `__` maps to `:`. The shim launcher sets only `RVTHARNESS_TOKEN`, so this is out of the threat table ("the carrier key is exactly `RVTHARNESS_TOKEN`"). | None. Removing the unprefixed env source (N1) would close the unprefixed-name variants too. |
| N3 | note | ServeHost.cs:135 | Mutant M2 (`= ""` instead of `= null`) survives. It is equivalent: the empty string carries no token, and the spec's assertion is `Is.Null.Or.Empty`. | Mutant table. | None. |
| N4 | note (admitted) | src/RvtDevHarness.Cli/CliEnvironment.cs:119 | Mutant M6 survives: `Run` builds its own unscrubbed inline `ProcessStartInfo` instead of calling `CreateStartInfo`. | Mutant table (151/151 pass). Pinned only by the spec grep (`CreateStartInfo\(` = 2, `ScrubChildEnvironment\(` = 2, both reproduced). Scenario: a refactor reintroduces an inline initialiser in `Run`, `dotnet build`/`test` children inherit the token again, and the suite stays green. | Later: an `IProcessStarter` seam, or a source-text test that asserts `Run`'s body contains no `new ProcessStartInfo`. |
| N5 | note | src/RvtDevHarness.Mcp/ServeHost.cs:135 | With the variable unset (the in-process test fixtures), the write leaves an entry `RVTHARNESS_TOKEN = null` in `AsEnumerable()`. | Probe P3c: `no-env: key entries=1 exists=False AllowedHosts=127.0.0.1;localhost`. It is harmless: `GetSection(...).Exists()` is false, and production `Run` always has the variable set. | None. |

## Status of the closed findings

- **WP-1.3c-ii F1: CLOSED.** In probe P3 (fake token in the env), the value is not readable through any `IConfiguration` surface after `Build`, after `StartAsync`, or after a served request. The previously vacuous test now has a real companion. It is red against HEAD's ServeHost.cs (`Expected: null or <empty>  But was:  "0123...cdef"`) and green with the fix. The comment at :122-125 is now true, with the caveat N1.
- **WP-1.3c-ii F6 note (env override of logging config): narrowed, not closed.** Only the token key is overwritten. A `Logging__...` variable in serve's environment still configures logging, because the env source is kept. Only the shim launcher controls that environment, so it stays a note.
- **WP-1.3c-i F2, CLI half (mutant M8): CLOSED.** Removing the scrub from `CreateStartInfo` (my M5) fails `CreateStartInfo_ScrubsTheTokenFromTheChildEnvironment` (`Expected: False  But was:  True`). Scrubbing a copy instead (M11) and clearing the whole block (M8) are also killed. The call-site residual is N4.

## Conformance (spec sections 4, 5, 6, 9)

- **Files:** exactly the four section 4 paths. There is no csproj, Protocol, shim, Core, `Program.cs`, `StdioHost`, `BridgeCore` or `SessionToken` change. No PackageReference was added.
- **5.1.1:** the line sits immediately after the `AllowedHosts` line (:134/:135). **5.1.2:** the comment text matches the prescribed wording. **5.1.3:** no other member changed. The diff hunk is the comment plus one line. `BearerMatches`, `TryReadToken`, the middleware order Host 400 -> Origin 403 -> Bearer 401 -> 415, the `/healthz` exemption, `AllowedHosts`/`HostFilteringOptions` and the `Run` exit-7 path are byte-identical to HEAD. The 151 tests of McpBearer/ServeHostIntegration/BridgeRelay/CliEnvironment* pass, including the WP-1.3c-ii M6/M7 order killers and `Run_WithoutAWellFormedTokenVariable_Exits7_AndEchoesNothing`. A probe also confirmed `AllowedHosts == "127.0.0.1;localhost"` after the write.
- **In-process CLI fallback** still reads the process environment: `SessionToken.cs:152/170` `var getEnv = EnvOverride ?? Environment.GetEnvironmentVariable;`. It never reads `IConfiguration` (grep: no `IConfiguration` in Cli/Mcp sources except the comment). There is no `SetEnvironmentVariable` in `src\RvtDevHarness.Mcp` (count 0). The new test asserts the variable is still set after `Build`.
- **5.2.1/5.2.2:** `CreateStartInfo` is `internal static ProcessStartInfo CreateStartInfo(string, string, string?)`. Its initialiser is verbatim from HEAD (diff context lines: `FileName`, `Arguments`, `WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory`, `RedirectStandardOutput/Error = true`, `UseShellExecute = false`, `CreateNoWindow = true`; neither HEAD nor the new code sets an encoding). It is followed by `ScrubChildEnvironment(psi.Environment); return psi;`. `Run` calls it and is otherwise unchanged. The scrub works on `psi.Environment`, the block the child receives when `UseShellExecute=false`. On Windows that dictionary is case-insensitive, and the scrub uses OrdinalIgnoreCase. The existing `Removes_AnyCasing` test kills an Ordinal mutant (M9).
- **Other spawn sites** (grep `Process.Start|new ProcessStartInfo` over src): Cli has only `CliEnvironment.cs:139` (inside `CreateStartInfo`), and Mcp has none. `McpServerLauncher.cs:745` (shim) is the intended child and belongs to WP-1.9a.
- **Section 6:** 3 new tests, as named. The fixture doc sentence and the `Build_DoesNotRegisterTheToken` comment were updated as prescribed. Both env-setting tests save the original, set a FAKE value inside `try`, and restore it in `finally`. The McpBearer test restores before disposing the app.
- **Section 9 greps:** 1 / 2 / 2 / no hit (reproduced).

## Reproduced verification (snapshot; builds one at a time with `--no-incremental`)

- Cli `-c Debug`: `0 Warning(s)` `0 Error(s)`.
- Mcp `-c Debug`: `0 Warning(s)` `0 Error(s)`.
- Shim `Debug R24 -p:SkipAddinDeploy=true`: `0 Warning(s) | 0 Error(s)`. Shim `Debug R25`: `0 Warning(s) | 0 Error(s)`.
- Core `Debug R24`: `0 Warning(s) | 0 Error(s)`. Core `Debug R25`: `0 Warning(s) | 0 Error(s)`.
- Tests.Revit `Debug R24`: `0 Warning(s) | 0 Error(s)`.
- Tests.Unit build: `0 Error(s)`.
- Full suite (`scripts\run-unit-tests.ps1`), run 1: `Passed!  - Failed:     0, Passed:  2366, Skipped:     1, Total:  2367, Duration: 1 m 4 s - RvtDevHarness.Tests.Unit.dll (net8.0)`.
- Full suite, run 2: `Passed!  - Failed:     0, Passed:  2366, Skipped:     1, Total:  2367, Duration: 1 m 4 s - RvtDevHarness.Tests.Unit.dll (net8.0)`.
- Baseline (HEAD's four files in scratch copy `$env:TEMP\wp19c-mut`): `Passed!  - Failed:     0, Passed:  2362, Skipped:     2, Total:  2364`. The difference is exactly +3. The baseline's extra skip is the SKILL.md live check, which skips in a copy without `.claude` ("RvtDevHarness.sln not found above the test assembly; skipping live SKILL.md check").
- Red proof (scratch copy: HEAD ServeHost.cs, plus the scrub line deleted from `CreateStartInfo`), full suite: `Failed!  - Failed:     2, Passed:  2368, Skipped:     2, Total:  2372`. The two failures are exactly `CreateStartInfo_ScrubsTheTokenFromTheChildEnvironment` (`Expected: False / But was: True`) and `Build_WithTheTokenInTheProcessEnvironment_KeepsItOutOfConfiguration` (`Expected: null or <empty> / But was: "0123...cdef"`, the fake). The total includes 5 audit probe tests.

## Rail probes (scratch copy `$env:TEMP\wp19c-mut`, in-process `ServeHost.Build(..., fakeToken, portOverride: 0)`, OS-chosen loopback port, fake token, every variable restored in finally)

- **P3, only `RVTHARNESS_TOKEN` set** (`idx` is the indexer in upper case; `lower` is the lower-case key; `section` is `GetSection().Value`; `children` is `GetChildren()`; `asEnum` is `AsEnumerable()`; `debugView` is `GetDebugView()`):
  - `built: idx=False lower=False section=False children=False asEnum=False debugView=False`
  - `DI same object as app.Configuration: True type=ConfigurationManager`, and `di:` gave the same all-False result.
  - `healthz=200`, then `started: all False`.
  - `appsettings reloaded A=2`, then `after appsettings reload: all False`. An `appsettings.json` was written in the content root, which is the test bin dir of the scratch copy.
  - `after Sources.Add: all False`.
  - `after Properties write: all True`; `after Reload(): all True`; `after Sources.Insert: all True` (N1).
  - Sources after Build: `Memory, Env(ASPNETCORE_), Memory, Env(DOTNET_), Json, Json, Env(), Chained`. There is a single configuration manager, so the host and app configuration split does not apply in .NET 8 `WebApplicationBuilder`, and the DI `IConfiguration` is the same object.
- **P3b, prefixed and other names:** see N2.
- **P3c, variable unset:** see N5.
- **Token-leak sentinel:** a test asserting `RVTHARNESS_TOKEN` is null ran after both new tests had failed in the red run: `sentinel: RVTHARNESS_TOKEN set at sentinel = False`, passed. Restore-on-assertion-failure holds. Two full green runs had 0 failures, so no later test depends on the variable. The audit shell had no `RVTHARNESS_TOKEN` and no `ASPNETCORE_`/`DOTNET_` variables.
- **Tests:** the new tests use the fixture's fake constants. The McpBearer test builds but never starts its app (no port). The CLI tests spawn nothing. No `LOCALAPPDATA` or 51000-51300 reference was added; the only hit is a pre-existing comment at McpBearerTests.cs:51.
- **Shim:** untouched, so it gained no PackageReference and no dialog. There is no protocol, gate, guard or hot-load surface in this WP.

## Mutants (scratch copy; fixtures McpBearerTests | ServeHostIntegrationTests | BridgeRelayIntegrationTests | CliEnvironment*, 151 tests, `--no-incremental` rebuild each)

| id | mutant | result |
|---|---|---|
| M1 | null-write line removed | killed (1: `Build_WithTheTokenInTheProcessEnvironment_KeepsItOutOfConfiguration`) |
| M2 | `= ""` instead of `= null` | **survives** (equivalent, N3) |
| M3 | wrong key (`TokenEnvVar + "_X"`) | killed (1, same test) |
| M4 | null write followed by `IConfigurationRoot.Reload()` before Build | killed (1, same test) |
| M5 | scrub call removed from `CreateStartInfo` (spec red proof, old M8) | killed (1: `CreateStartInfo_ScrubsTheTokenFromTheChildEnvironment`) |
| M6 | `Run` uses its own inline, unscrubbed initialiser | **survives** (admitted, N4) |
| M7 | `UseShellExecute = true` | killed (1: `CreateStartInfo_SetsTheDocumentedSpawnShape`) |
| M8 | `psi.Environment.Clear()` instead of the scrub | killed (1: scrub test, count n-1) |
| M9 | scrub compares Ordinal | killed (1: `Removes_AnyCasing`) |
| M10 | default working directory `string.Empty` | killed (1: spawn-shape test) |
| M11 | scrub applied to a copy of the block | killed (1: scrub test) |
| M12 | `CreateNoWindow = false` | killed (1: spawn-shape test) |
| M13 | `RedirectStandardError = false` | killed (1: spawn-shape test) |

## H1 live-check rows (human, Revit 2024; only `rvtharness install-mcp` is needed, which is Revit-open-safe, with no shim reinstall)

1. With no `RvtDevHarness.Mcp` process running, run `rvtharness install-mcp`. Then the ribbon "MCP Server" button starts `serve`, and `mcpPort` appears in the stamp.
2. `curl.exe -i http://127.0.0.1:<mcpPort>/healthz` -> 200 `{"ok":true}`. `curl.exe -i -X POST http://127.0.0.1:<mcpPort>/mcp` -> 401 + `WWW-Authenticate: Bearer`.
3. Through the stdio bridge (Claude Code), `harness_status` returns exit 0. This proves the in-process CLI fallback still authenticates with the token from serve's process environment.
4. A `harness_build` tool call succeeds. Its `dotnet build` child must not carry the variable: optional check with Process Explorer on the child's Environment tab, or a build task that echoes `$(RVTHARNESS_TOKEN)` empty.
5. `Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\logs\*" -Pattern '[0-9a-f]{64}'` shows no token, excluding `argsHash`.

## Carry-forward

- N1/N2: removing the unprefixed env configuration source is optional hardening that makes the property reload-proof. Track with WP-1.3c-ii's Phase 2/3 list.
- N4: the call-site pin for `CreateStartInfo` is by grep only. A future spawn-site refactor must keep `Run` routed through it. The binding rule "no new spawn site bypasses `ProcessRunner`" still stands.
- WP-1.3c-ii F6: the env-driven logging override is unchanged (shim-launcher-controlled).
- WP-1.3c-i F2, shim half (`McpServerLauncher.StartRealProcess`): WP-1.9a.

## Spec quality notes

- Section 10 rated the indexer fan-out UNVERIFIED and gave a fallback. The fan-out is real (the reproduced red/green proves it), but the spec did not say the overwrite is one-time. A reload, `Sources.Insert` or a `Properties` write restores the value (N1). Future specs that claim "never in configuration" should name this lifetime limit or prescribe removing the source.
- The threat table says "keys are case-insensitive, so one write covers every casing". That is true for the key, but it does not cover other variable names that the default builder maps (prefixed, or `__` -> `:`) (N2). This is harmless here because the carrier name is fixed.
- The section 6 assertion `Is.Null.Or.Empty` admits the equivalent mutant `= ""` (N3). That is fine, but say so in the spec, so a reviewer does not read the survivor as a gap.
- Section 7.4 "total up by exactly 3" is well-defined only against a same-environment baseline. A snapshot without `.claude` skips one extra test (SKILL.md live check), so state the baseline per environment.