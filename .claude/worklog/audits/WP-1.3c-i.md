VERDICT: PASS

# Audit WP-1.3c-i - MCP launcher hands the session token to the `serve` child (env only); grandchildren are scrubbed [sec]

No blocker or major. 2 minor findings and 6 notes. The token reaches the `serve` child only through `ProcessStartInfo.EnvironmentVariables` on both net48 and net8, proven with a real spawn probe against the built R24 and R25 shims (the implementer's net48 UNVERIFIED is now closed). Nothing in argv, logs, stamp, exception text or the OS command line carries the token. Without a well-formed token `Start()` spawns nothing, probes no port and writes no stamp. `ProcessRunner.Run` strips the variable in every casing from its children (real spawn probe through the snapshot's `rvtharness.dll`). `Start` is still reached only from `ToggleMcpServerCommand`. Public-only reflection cannot reach the token source, its closure or the secret. The two minor findings are a false claim about the log-line count, with a misleading log text on two of the three fail-closed paths (F1), and two wiring lines that no unit test pins (F2: mutants M8 and M10 survive).

## Snapshot identity

The six staged blobs match the snapshot `$env:TEMP\wp13ci-audit-tree` (`git ls-files -s` compared with `git hash-object --path=<p> <snapshot file>`, which normalises CRLF). Line-normalised SHA-256 of `git show :<p>` and the snapshot file also match.

| path | index blob | snapshot (filtered) |
|---|---|---|
| src/RvtDevHarness.Shim/McpServerLauncher.cs | 7aa98f6 | 7aa98f6 |
| src/RvtDevHarness.Shim/ShimApp.cs | b1a42be | b1a42be |
| src/RvtDevHarness.Shim/SessionSecret.cs | 58e516e | 58e516e |
| src/RvtDevHarness.Cli/CliEnvironment.cs | dabbde8 | dabbde8 |
| tests/RvtDevHarness.Tests.Unit/McpServerLauncherTests.cs | 7388bd6 | 7388bd6 |
| tests/RvtDevHarness.Tests.Unit/CliEnvironmentScrubTests.cs | 0c3cb0f | 0c3cb0f |

The snapshot has no `PySandbox*.cs` or `PySandboxDecisionTests.cs`, and its unit csproj equals HEAD's. Things that moved during the audit, none of them in this WP: HEAD went from 4bfcde3 to aac8f12 (WP-1.7 committed). WP-1.5b's files are now staged. **`src/RvtDevHarness.Shim/ShimApp.cs` now carries an UNSTAGED foreign hunk** (a `core.<name>` validity check at about :609, from a sibling WP). The index blob b1a42be is still exactly HEAD plus this WP's one line (`git diff --cached -U0` shows 1 hunk, 1 line). **Commit the index blob only; do not `git add` the working-tree ShimApp.cs with this WP.**

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Shim/McpServerLauncher.cs:245, :418 | The claim "exactly one log line" on fail-closed is false for a throwing source: `ReadToken` logs "reading the session secret threw" with the exception, then `Start` logs "no session secret (the token file could not be published at startup)". That second text is also wrong for the malformed and throwing cases, because the file was published. The exception object goes to `ShimLog.Error` whole. With today's source (`() => secret?.Reveal()`, which cannot throw with token text) this leaks nothing, but a future source whose exception message carried the value would log it. The spec prescribes both lines (5.1.3) and also says "one log line" (section 8 table), so the spec contradicts itself. Test 4 asserts `Has.Exactly(1).Contains("...threw")` and does not check the total. | Probe on net8 and net48 (public ctor, fake source throwing `"boom-"+64a`): `[throws] start=False probes=0 spawns=0 logLines=2: MCP server: reading the session secret threw; not started. EX:boom-aaaa... \|\| MCP server: no session secret (the token file could not be published at startup); not started - fail closed.` `[malformed] ... logLines=1: MCP server: no session secret (the token file could not be published at startup)...` | Make the Start line source-neutral, e.g. "MCP server: no usable session secret; not started - fail closed.", and either drop the `ReadToken` line or have its catch log only `ex.GetType().Name` (no `ex`) and return a flag so that `Start` does not log a second line. Amend the spec so section 8 and 5.1.3 agree. Assert the total message count in test 4. |
| F2 | minor | src/RvtDevHarness.Cli/CliEnvironment.cs:129; McpServerLauncher.cs:754 | The two wiring lines that carry the whole guarantee are not pinned by any unit test. Removing `ScrubChildEnvironment(psi.Environment);` from `Run` (M8) or `ApplyChildEnvironment(startInfo, token);` from `StartRealProcess` (M10) leaves all 45 fixture tests green. The backstops: for M8, only the spec's Done grep ("2 hits"); for M10, the H1 live check once 1.3c-ii makes `serve` refuse to start without the variable (the button would stay off). | Mutant table: M8 `Passed! - Failed: 0, Passed: 45`; M10 `Passed! - Failed: 0, Passed: 45`. | Extract spawn-free builders: `ProcessRunner.CreateStartInfo(fileName, args, wd)` (scrub inside) and `McpServerLauncher.CreateStartInfo(exe, args, token)` (ApplyChildEnvironment inside). `Run`/`StartRealProcess` use them. Test the builders: `Environment` contains no RVTHARNESS_TOKEN after the planted key is added to the psi through a wrapper; launcher psi `EnvironmentVariables[TokenEnvVar]==token` and `Arguments` token-free. Neither test spawns anything. A follow-up WP is fine. |
| F3 | note | McpServerLauncher.cs:375 | The lazy-vs-eager `Reveal` property (spec token-path table row 1) is untested: mutant M4 (`CreateDefault` reveals at construction and captures the string) survives. Lazy reading does not change exposure (the `SessionSecret` object holds `_hex` for the whole session either way). Once a child starts, the token string is reachable through `_child` -> `RealChildProcess._process.StartInfo.EnvironmentVariables` for the child's lifetime. That is the SAME string instance as `SessionSecret._hex` (`Reveal` returns the field), so no new copy, and it is private. Spec 5.1.4 "never stored in a field" holds literally, not transitively. | M4: `Passed! - Failed: 0, Passed: 45`. Source reading. | Accept. Optionally reword the spec rule to "no new copy; reachable only through private state". |
| F4 | note | McpServerLauncher.cs:395 | When Revit itself inherited the variable in another casing, the child gets ONE variable with the inherited NAME casing and the new value (net8 `Dictionary` OrdinalIgnoreCase and net48 `StringDictionary` both keep the first key). With no inherited variable, the name is `RVTHARNESS_TOKEN` on both (net48 checked through Windows PowerShell 5.1). Not a defect, because Windows env lookup is case-insensitive. It does bind the consumer: see carry-forward. | envprobe, both TFMs: `psi keys matching: rvtharness_token`; child `set RVTHARNESS` prints `rvtharness_token=f00d...`, `childVarCount=1 childHasFake=True childHasStale=False`. | Carry-forward to 1.3c-ii (binding). |
| F5 | note (pre-existing, not worsened) | McpServerState.cs:18; McpServerLauncher.cs:73,:141,:222,:365 | `McpServerState.Launcher` (public get/set), the public `McpServerLauncher` ctor, `Start()` and `CreateDefault(..., SessionSecret?)` are public (WP-1.4e audit R3). Hot-loaded code that resolves the shim assembly via `AppDomain.GetAssemblies` can call `Start()` without the ribbon. After this WP that spawns `serve` WITH the token in its env. Through public members it cannot obtain the token: `_tokenSource` and the compiler closure are private, no public member returns a `SessionSecret` instance (`Generate`/`Publish` only make NEW ones), and the token is never returned from `Start`. Reading it from the child's PEB, or through private reflection on `SessionSecret._hex`, needs a capability that already reads the owner-only token file. So this adds no new disclosure. | Public-surface dump of the built R25 shim for the three types (probe `surfprobe`). No member typed `SessionSecret`/`Func<string>` except the ctor parameter. | The R3 hygiene WP: make `McpServerState.Launcher`'s setter, the launcher ctor, `CreateDefault` and `Start` internal (ToggleMcpServerCommand/ShimApp are in the same assembly; the tests use the link-compile). |
| F6 | note | (consequence; Cli SessionToken.cs, WP-1.3a F6) | This WP is the first to put a REAL token in a long-lived CLI host's process env (`serve`). WP-1.3a F6, "the env token is sent to any `--port`/`--pipe` that no stamp vouches for", becomes live for any CLI verb that runs in-process under `serve`. Today no MCP tool exposes `--port`/`--pipe` (grep of `HarnessTools*.cs`/`CliToolRunner.cs` finds none), so an MCP caller cannot point the CLI at an arbitrary listener. | Grep: no `port`/`pipe` parameter in the MCP tool surface; `CliToolRunner.cs:205` only constructs a `PipeProber`. | Binding carry-forward: no MCP tool may gain a port/pipe/endpoint argument while `serve` holds the env token, unless F6 is fixed first (send the env token only to a stamp-vouched port). |
| F7 | note | McpServerLauncherTests.cs, CliEnvironmentScrubTests.cs | Deviation rulings, all accepted: (a) `Hex` is `static readonly`, because the spec's `const string Hex = new string('a',64)` does not compile (spec error). (b) `Start_MalformedTokenRows_HaveTheIntendedShape`: an unrequested but harmless guard against miscounted literals; it asserts test data, not behaviour; keep it. (c) `ApplyChildEnvironment` null-argument check: unrequested, harmless, constant message. (d) `Constructor_RejectsMissingSeams` became 2 `[TestCase]` rows with a `ParamName` assertion, which is stronger than the spec's "gains a row". (e) The spec typo: no impact on code. | Diff reading. | None. |
| F8 | note | residual | The child's environment block can be read by any same-user process at the same or higher integrity level (`OpenProcess` + PEB read). The owner-only token file can be read by the same principals, and also by a same-user LOW-integrity process (no-read-up is not the default for files, but process objects deny it). So the env channel is equal to the file's exposure or narrower. The OS command line has no token (probe). The child's stdout is discarded. Its stderr is forwarded to the shim log as `mcp: <line>`, so `serve` must never print the token (1.3c-ii). | envprobe `child cmdline=... containsToken=False` on both TFMs. | Record as an accepted residual (the spec already does, for same user). |

## Conformance (spec section 5)

| item | status |
|---|---|
| 5.1.1 `public const string TokenEnvVar = "RVTHARNESS_TOKEN"` with mirror comment | present (:95). Pinned by `TokenEnvVar_IsRvtharnessToken` |
| 5.1.2 required `Func<string?> tokenSource` after `log`, before optional `sleep`; null -> ANE; `_startProcess` 3-arg; XML docs | present (:141-160) |
| 5.1.3 `ReadToken` after the already-running branch and before the port loop; `IsWellFormedToken` = 64 chars in `[0-9a-f]`, ordinal, no regex | present (:240-247, :409-443). `Installed()` runs before it, as in the spec ("after the already-running branch") |
| 5.1.4 `_startProcess(_config.ExePath, arguments, token)`; token never concatenated or logged | present (:267). The grep of code lines with `token` lists only the local, the seam call, the validation and the env assignment |
| 5.1.5 `StartRealProcess(..., token, log)` + `ApplyChildEnvironment` (refuses UseShellExecute, sets only the variable) | present (:743-754, :383-396) |
| 5.1.6 `CreateDefault(..., SessionSecret? secret)` required last; `() => secret?.Reveal()` the only new Reveal | present (:365-375) |
| 5.1.7 class-doc bullet | present (:62-65) |
| 5.1.8 `Stop`/`PublishStampPort`/`BuildArguments`/`DefaultHealthOk` unchanged | confirmed (not in the diff) |
| 5.2 ShimApp one line, passes `_secret` | 1 hunk, 1 line (:241) |
| 5.3 SessionSecret comment-only | every +/- line of the diff starts with `///` |
| 5.4 `ScrubChildEnvironment` (OrdinalIgnoreCase, collect then remove, null -> ANE) called right after the psi initialiser in `Run` | present (CliEnvironment.cs:129, :147-167). It is the first statement after the psi initialiser and precedes `new Process`/`Start` on the only path through `Run` |
| Files = section 4 table | the WP's staged change set is exactly the six paths. Other staged/unstaged paths are siblings' (WP-1.5b, a ShimApp core-name hunk, WP-1.3c-ii Mcp files) |
| No PackageReference / dialog / InternalsVisibleTo in the shim / Protocol / ExitCodes / SECURITY text change | confirmed: the shim csproj and Protocol are not in the diff; no `TaskDialog`/`MessageBox` added; no shim `InternalsVisibleTo` |

## Attack items

1. **Leak paths: no leak.** Every code use of `token` is listed above: a local, the seam argument, the env assignment. There is no field (only the transitive reference in F3). argv comes from `BuildArguments(port)`, which does not see the token. Log lines on every `Start` failure path print `_config.ExePath`, `arguments`, port and attempt numbers, never the token. Test 5 also checks the success, no-secret and child-exits paths. Exception texts: `ApplyChildEnvironment` throws a constant message (probe: `msgHasToken=False` on both TFMs). A failed `Process.Start` with the token in the env block gives `Win32Exception` with no token in `ToString()` (pwsh/net: `containsToken=False msg=An error occurred trying to start process 'C:\nope\RvtDevHarness.Mcp.exe' with working directory ...`; Windows PowerShell/net48: `containsToken=False msg=The system cannot find the file specified`). The stamp holds only `mcpPort` (test 5 reads it). `mcp.json` is not touched. Real spawn probe (fake token `f00dface`x8) on **net48 (R24 shim) and net8 (R25 shim)**: the child sees exactly one variable with the fake value, the stale parent value is overridden and not duplicated, the parent env is unchanged (`parent after: RVTHARNESS_TOKEN=stale-parent-value`), and the OS command line (`Get-CimInstance Win32_Process`) does not contain the token.
2. **Who else can read it.** Same-user residual stated in F8. Spawn sites in `src` (grep `Process.Start|ProcessStartInfo|UseShellExecute|new Process|CreateProcess`): `CliEnvironment.cs:119-135` (`ProcessRunner`, scrubbed) and `McpServerLauncher.cs:745-779` (the intended child). Everything else only enumerates (`ProcessLister`/`ProcessFinder`). `build`/`reload-run`/`test` (dotnet build/test, MSBuild nodes, VBCSCompiler, testhost, ricaun) all descend from a scrubbed `ProcessRunner` child. Tests-only spawns (`RepoPolicyTests.cs:86,256`) are not reachable from `serve`. Real probe of `ProcessRunner.Run` (snapshot `rvtharness.dll`, child `cmd /c set RVTHARNESS`), with the parent variable set as `RVTHARNESS_TOKEN`, `rvtharness_token` and `RvtHarness_Token`: `grandchildHasFake=False nearMissKept=True parentStillHas=True` in all three cases. The child output was only `RVTHARNESS_TOKEN_X=keep-me`.
3. **Reachability and rails.** `Start()` callers in src: only `ToggleMcpServerCommand.cs:43`. `CreateDefault` callers: only `ShimApp.cs:241`. `new McpServerLauncher(` in src: only inside `CreateDefault`. `Reveal(`: `SessionSecret.cs:91` (definition), `:162` (inside `Publish`), `McpServerLauncher.cs:375`. That is exactly one new call site. Core and Protocol do not reference the launcher (Core references no shim). No pipe/HTTP/core op reaches it. Public-surface: F5 (pre-existing, not worsened).
4. **Fail-closed and validation.** Fuzzing private `IsWellFormedToken` through reflection on both shims returns False for: null, empty, 63, 65, upper, mixed case, trailing space, tab, NUL, Arabic-Indic zero, fullwidth `1`, fullwidth `a`, Turkish dotless i, surrogate pair. True for `0123456789abcdef`+`f`x48 and 64x`a`. Public-ctor probe: null, malformed, throwing and alternating (`flip`) sources give `start=False probes=0 spawns=0` (no port probe, no spawn). Logs: 1 line, except 2 for the throwing source (F1). A source that alternates null/valid is read once per `Start`: the first call fails closed and the second proceeds (`[flip second] spawns=1`). Double Start: the second returns true without reading the source (test 6, `reads == 1`). Start after Stop re-reads it lazily (existing `StartAfterStop_SpawnsAFreshChild` plus the default source). Concurrent toggles are serialised by `_gate`, and `ReadToken` runs inside the lock.
5. **Scrub correctness.** It works on net8 `psi.Environment` for any casing, absent variable and near-miss names (real probe plus 5 unit tests). It runs before `new Process`/`Start`, on the only path through `Run`. `serve`'s own CLI keeps its env: `SessionToken.Resolve` reads the process env (`getEnv(EnvVarName)`, SessionToken.cs:125), and the scrub edits only the child's `psi.Environment` (probe: `parentStillHas=True`).
6. **Hygiene.** See the conformance table. Comments match the code. The SessionSecret doc ("callers in src are Publish and McpServerLauncher.CreateDefault") matches the grep, because `:162` is inside `Publish`.
7. **Test quality.** 12 mutants in a separate copy: 9 killed, 3 survived (M4 F3; M8, M10 F2). The tests set no real process env (dictionary and psi only; `new ProcessStartInfo()` merely snapshots the test process env). They spawn nothing, open no ports (port seam), and use the existing `SessionStamp.BaseDirOverride` temp-dir pattern. Neither file references `LOCALAPPDATA`.
8. **Verification.** All green, see below.

## Reproduced verification (snapshot, one at a time, `--no-incremental`)

```
shim Debug R24 (-p:SkipAddinDeploy=true): Build succeeded.  0 Warning(s)  0 Error(s)  -> bin\Debug R24\net48\RvtDevHarness.Shim.dll
shim Debug R25 (-p:SkipAddinDeploy=true): Build succeeded.  0 Warning(s)  0 Error(s)  -> bin\Debug R25\net8.0-windows\RvtDevHarness.Shim.dll
Core Debug R24: Build succeeded.  0 Warning(s)  0 Error(s)
Core Debug R25: Build succeeded.  0 Warning(s)  0 Error(s)
Cli:            Build succeeded.  0 Warning(s)  0 Error(s)
Mcp -c Debug:   Build succeeded.  0 Warning(s)  0 Error(s)
Tests.Revit -c "Debug R24": Build succeeded.  0 Warning(s)  0 Error(s)
```

Fixtures (`dotnet test --no-build --filter "FullyQualifiedName~McpServerLauncher|FullyQualifiedName~CliEnvironment"`):
```
Total tests: 45
     Passed: 45
```
That is 40 McpServerLauncherTests (22 pre-existing + 18 new: 1 ctor row, 7 malformed rows, 10 other tests) + 5 CliEnvironmentScrubTests = 22 + 23. This matches the implementer's count.

Full unit suite, snapshot (`scripts\run-unit-tests.ps1`):
```
Passed!  - Failed:     0, Passed:  1834, Skipped:     1, Total:  1835, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)
```
Baseline T0: the same tree with the six paths reverted to HEAD and the new test file removed:
```
Passed!  - Failed:     0, Passed:  1811, Skipped:     1, Total:  1812, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)
```
N = 1835 - 1812 = 23 (spec: N >= 20). The snapshot is HEAD 4bfcde3 plus the then-staged WP-1.7 log-scope files plus this WP. The skipped test is the pre-existing `Resolve_LinkedTokenFile_IsRefused`.

Spec 7.2 (sessions-dir count) was NOT run: the audit brief forbids reading the real `$env:LOCALAPPDATA\RvtDevHarness`, and the permission system refused it. The tests' own isolation was checked by source reading (attack 7) instead.

Structural greps (spec 7.8 / Done):
```
Reveal( in Shim: McpServerLauncher.cs:375 () => secret?.Reveal());
                 SessionSecret.cs:91 internal string Reveal() => _hex;
                 SessionSecret.cs:162 ... GetBytes(secret.Reveal());
ScrubChildEnvironment in CliEnvironment.cs: 129 (call), 147 (definition)  -> 2 hits
```
No code line puts `token` into `arguments` or a `Log(` call.

## Probes (all under `$env:TEMP\wp13ci-probe`, fake tokens only, no ports in 51000-51300 opened)

| probe | result |
|---|---|
| envprobe net48 vs R24 shim (reflection on internal `ApplyChildEnvironment`, child `cmd /c set RVTHARNESS & ping -n 4 127.0.0.1`) | `childVarCount=1 childHasFake=True childHasStale=False`; cmdline `containsToken=False`; parent unchanged; shell-execute refused, `msgHasToken=False` |
| envprobe net8 vs R25 shim | identical results |
| net48 fresh key casing (Windows PowerShell 5.1, .NET 4.0.30319.42000) | `RVTHARNESS_TOKEN` preserved |
| runnerprobe (`ProcessRunner.Run` from the snapshot `rvtharness.dll`) with the parent var in 3 casings | `grandchildHasFake=False nearMissKept=True parentStillHas=True` in all 3 |
| Process.Start failure with the token in env, pwsh(net) and powershell(net48) | `Win32Exception containsToken=False` |
| surfprobe: public surface of McpServerLauncher/McpServerState/SessionSecret (R25) | no public member exposes a `SessionSecret` instance or a `Func<string>` other than the ctor parameter |
| surfprobe: `IsWellFormedToken` fuzz (14 bad, 2 good) on net8 and net48 | all bad False, both good True |
| surfprobe: fail-closed paths through the public ctor | `probes=0 spawns=0` for every path; logLines 1/2/1/1 (F1) |

## Mutants (copy `$env:TEMP\wp13ci-mut`, fixtures filter)

| id | mutation | result |
|---|---|---|
| M1 | token appended to argv | killed (4: Passes...ArgvClean, PicksTheFirstFreePort..., AppendsTheQuotedRepo, DropsTheRepo) |
| M2 | token in the "started" log line | killed (Start_NeverLogsOrStampsTheToken) |
| M3 | validation removed (any non-null accepted) | killed (7 malformed rows) |
| M4 | `Reveal` eager in CreateDefault | **survived** (F3, untestable without a Reveal counter) |
| M5 | UseShellExecute check removed | killed (ApplyChildEnvironment_RefusesShellExecute) |
| M6 | port probed before the token check | killed (Start_NoSecret_FailsClosed) |
| M7 | scrub case-sensitive (Ordinal) | killed (Removes_AnyCasing) |
| M8 | scrub call removed from `Run` | **survived** (F2) |
| M9 | `TokenEnvVar` value renamed | killed (3) |
| M10 | `ApplyChildEnvironment` call removed from `StartRealProcess` | **survived** (F2) |
| M11 | empty string passed to the seam instead of the token | killed (Passes...ArgvClean) |
| M12 | throwing source rethrows instead of failing closed | killed (Start_TokenSourceThrows_FailsClosed) |

## BINDING carry-forward for WP-1.3c-ii

- `serve` must read the variable case-insensitively: `Environment.GetEnvironmentVariable(TokenEnvVar)` as the production `getEnv`. Never an exact-case lookup over `Environment.GetEnvironmentVariables()` keys. The child receives Revit's inherited casing when Revit has one (F4).
- `serve` must never write the token, a prefix of it or a hash of it to stderr or stdout. Its stderr lands in the shim log as `mcp: <line>` (`McpServerLauncher.cs:771-776`), and the shim log is outside the token file's ACL. This covers startup errors, Kestrel/MCP-SDK logging of options or headers, and the refusal line for a missing or malformed variable (no echo of the bad value).
- `/healthz` stays unauthenticated and token-free. The launcher's `HttpWebRequest` probe sends no header (`Proxy = null` is already set). If it ever carries the Bearer, add `AllowAutoRedirect = false` (WP-1.3a carry-forward).
- No MCP tool may gain a `port`/`pipe`/endpoint argument while `serve` holds the env token, unless WP-1.3a F6 is fixed first (F6 above).
- `serve` must not spawn any process except through `ProcessRunner`. A new spawn site has to call `ProcessRunner.ScrubChildEnvironment` or go through `Run`.
- Every `HttpClient` that carries the Bearer, including the MCP SDK's `HttpClientTransport`: `UseProxy = false`, `AllowAutoRedirect = false`, pinned by proxy and redirect tests (WP-1.3a carry-forward, restated).

## H1 live checks (human, after 1.3c-ii lands)

- (a) As in spec section 9: shim reinstall with Revit closed, restart, `install-mcp` with no `RvtDevHarness.Mcp.exe` running. The ribbon toggle ON gives the button ON and `mcpPort` in the stamp. Then the human greps the shim logs for `[0-9a-f]{64}`, which must find nothing.
- (b) While `serve` runs, the human checks its command line: `(Get-CimInstance Win32_Process -Filter "Name='RvtDevHarness.Mcp.exe'").CommandLine` shows `serve --port N --pid P [--repo ...]` and no 64-hex string.
- (c) Grandchild scrub, live: through MCP, run `harness_build` on a project whose build runs a task or target that writes `$(RVTHARNESS_TOKEN)` length to the build output (e.g. `<Message Text="len=$(RVTHARNESS_TOKEN.Length)" Importance="high" />`). It must print `len=0`.
- (d) Fail-closed, live (optional, destructive to the session): only if the human wants to, start Revit with the token file publication forced to fail (e.g. a read-only sessions dir). The MCP button stays off, no dialog appears, and the shim log has one fail-closed line.

## Spec quality notes

- SQ1: 5.1.3 prescribes two log lines on the throwing-source path (ReadToken's catch plus Start's line), while section 8's table says "one log line". The Start line's text blames the token-file publication on every null path, including malformed and throwing sources (F1).
- SQ2: 6.1 "`const string Hex = ... new string('a', 64)`" cannot compile; it should be `static readonly`.
- SQ3: The spec's red proofs and Done greps leave the two wiring lines (scrub call in `Run`, `ApplyChildEnvironment` call in `StartRealProcess`) to a grep and a later H1. Specs for [sec] wiring should prescribe a spawn-free builder seam so that a unit test pins the line (F2).
- SQ4: Spec 7.2 asks the engineer/auditor to enumerate the real `$env:LOCALAPPDATA\RvtDevHarness\sessions`. That conflicts with the standing rule against reading that tree, and the permission system refuses it. Prove test isolation by source (`BaseDirOverride`) or with a sandboxed `LOCALAPPDATA` instead.
- SQ5: The token-path table's "no new field copy / never stored in a field" should say "no new copy; reachable only through private state", because `Process.StartInfo` keeps a reference for the child's lifetime (F3).
- SQ6: The threat model should state that this WP activates WP-1.3a F6 inside `serve`, and should make "no port/pipe argument on MCP tools" an explicit invariant (F6).