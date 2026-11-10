# WP-1.3b - client lockstep, surface half: MCP exit names/instructions, CLI usage text, Tests.Revit dogfood, docs [mech]

SIZE NOTICE: 9 files (strategy cap 6) but only 3 are logic-free edits to string/switch tables, 3 are docs, 1 is a one-test fix, 1 is a unit test. No new types. Offered cut if the orchestrator wants it: 1.3b-i = `HarnessToolResult.cs` + `HarnessTools.cs` + `ServeHost.cs` + `CliToolRunnerTests.cs` + `Program.cs` (5 files); 1.3b-ii = `DogfoodTests.cs` + `SKILL.md` + `templates\README.md` + `README.md` (4 files). Independent of WP-1.3a (disjoint files; 1.3a owns `Cli\SessionToken.cs`, `PipeClient.cs`, `HttpTransport.cs` and the three unit test files `SessionTokenTests`/`PipeClientTests`/`HttpTransportTests`) - they may run in parallel. WP-1.3c (Bearer on `serve`, `McpServerLauncher` env var, stdio-bridge token read; plan Phase 1 item 5) is NOT written and must run after this WP because this WP edits `ServeHost.cs:38-39`.

## 1. Objective

Make every agent-facing description of the CLI/MCP exit codes name 10 (unauthorized) and 11 (no Python host), fix the one live Tests.Revit test that parses an unauthenticated `/ping`, and correct the docs that describe the pre-token HTTP contract.

## 2. Plan items covered

Phase 1 item 10 (Lockstep, the Mcp half: "Update the MCP server instructions' exit-code list", `audits\WP-1.1.md:132-135`: `HarnessToolResult.ExitNameFor` returns "Unknown" for 10/11); item 13 (Tests.Revit dogfood adjustment); the WP-1.2a carry-forward "`DogfoodTests.cs:138-181` ... assigned to WP-1.3" (`WP-1.2a.md:38`); threat-model row 1 documentation.

## 3. Analog

`src\RvtDevHarness.Mcp\HarnessToolResult.cs` itself (the 0-9 `nameof` switch, `:7-20`) for the code edit; `WP-0.3`'s test `ToCallToolResult_WithGateClosedExitCode_MapsExitNameToGateClosed` (`CliToolRunnerTests.cs:416-424`) for the new tests; the existing exit-code table rows in SKILL.md `:279-290` for the docs.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Mcp\HarnessToolResult.cs` | modify | `ExitNameFor` gains 10 `Unauthorized`, 11 `PyHostUnavailable`; doc comment range |
| `src\RvtDevHarness.Mcp\HarnessTools.cs` | modify | class doc `:25-27` and `ExitCodeTail` `:35-38` list 10 and 11 |
| `src\RvtDevHarness.Mcp\ServeHost.cs` | modify | `ServerInstructions` `:32-39` exit-code list gains 10 and 11 (ONLY these lines) |
| `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` | modify | three new tests after `:433` |
| `src\RvtDevHarness.Cli\Program.cs` | modify | usage text `:141-152` gains exit 10 and 11 lines |
| `tests\RvtDevHarness.Tests.Revit\DogfoodTests.cs` | modify | `ShimCoexistence_HttpPingReachable` `:137-182` sends the token |
| `.claude\skills\rvtharness\SKILL.md` | modify | exit table rows, HTTP transport section |
| `templates\README.md` | modify | exit table `:278-289`, troubleshooting row |
| `README.md` | modify | exit table `:78-90` |

`SkillCommandTests` asserts against a hardcoded fixture, not this SKILL.md (CLAUDE.md "Layout"), so the SKILL edit is not test-protected: check the frontmatter by hand (section 7 step 6). No type is constructed or changed, so there are no new construction sites; no default resolves to a real location; the unit tests added here call static pure members only. No curl/`Invoke-WebRequest` example of the harness HTTP API exists in any tracked doc (grep of `*.md`,`*.ps1`,`*.json` for `curl|Invoke-WebRequest|Invoke-RestMethod|/ping` hits only `SKILL.md:255,295,368`, the worklog and `CLAUDE.md:75`); the SKILL.md HTTP section is the only wire-contract description.

## 5. Prescribed changes

### 5.1 `HarnessToolResult.cs`
Add before `_ => "Unknown"` (`:19`), in the file's existing spelling:
```
RvtDevHarness.Protocol.ExitCodes.Unauthorized => nameof(RvtDevHarness.Protocol.ExitCodes.Unauthorized),
RvtDevHarness.Protocol.ExitCodes.PyHostUnavailable => nameof(RvtDevHarness.Protocol.ExitCodes.PyHostUnavailable),
```
Doc comment `:6`: "anything outside 0-9" -> "anything outside 0-11". 42 and -1 stay `"Unknown"` (existing test `:426-433`). `ExitCodes.Unauthorized`/`PyHostUnavailable` exist (`ExitCodes.cs:37,40`).

### 5.2 `HarnessTools.cs`
1. Class summary `:25-27`: replace `...; 8 transaction gate closed; 9 core contract mismatch.` with `...; 8 transaction gate closed; 9 core contract mismatch; 10 unauthorized (session token missing or rejected); 11 no Python host registered.`
2. `ExitCodeTail` (`:35-38`): the last literal `"8 transaction gate closed - a human must click \"Open Gate\" on the RvtDevHarness ribbon; 9 core contract mismatch."` becomes `"8 transaction gate closed - a human must click \"Open Gate\" on the RvtDevHarness ribbon; 9 core contract mismatch; 10 unauthorized - the session token was missing or rejected, so the CLI and the installed shim are out of lockstep: ask the human to update both (rvtharness install-shim with Revit closed, then restart Revit) instead of retrying; 11 no Python host registered."`
Nothing else in the file changes (tool bodies, `UsageExitCode`, `:337-338` text untouched).

### 5.3 `ServeHost.cs` (`:38-39` only; the stdio bridge appends to this same constant, so one edit covers both surfaces, `ServeHost.cs:28-30`)
Replace `"CLI meaning (0 ok; 2 no Revit; 3 no shim; 5 busy/timeout; 7 usage or preflight refusal; 8 gate closed; 9 core " + "contract mismatch); read it before interpreting the text."` with the same concatenation shape ending `"... 8 gate closed; 9 core contract mismatch; 10 unauthorized - the session token was missing or rejected, so tell the user to update the CLI and shim together instead of retrying; 11 no Python host); read it before interpreting the text."` Do not touch `Build`, auth, routes or any other line (1.3c owns Bearer).

### 5.4 `Program.cs` (after `:152`)
Add, in the same style: `env.Out.WriteLine("  10 unauthorized (the shim rejected the session token - update the CLI and the shim together: install-shim with Revit closed, restart Revit)");` and `env.Out.WriteLine("  11 no Python host registered with the shim");`.

### 5.5 `DogfoodTests.cs` `ShimCoexistence_HttpPingReachable` (`:137-182`)
DECISION: send the token (do not assert the minimal body): the test's purpose is "the port the stamp advertises is the one the shim answers on" (`:140-142`); only the authenticated full ping carries `httpPort` for the equality check at `:180-181`, and the authenticated path proves the file-to-header contract end to end inside the real Revit. The port is found today via `SessionStamp.TryLoad(pid)` -> `stamp.HttpPort` (`:150-158`); unchanged. Insert after the `HttpPort == 0` ignore (`:155-156`) and before `var url` (`:158`):
```
var tokenPath = SessionSecret.PathFor(SessionStamp.SessionDir, pid);   // public static, Shim\SessionSecret.cs:115; Tests.Revit already `using RvtDevHarness.Shim;` (:11)
Assert.That(File.Exists(tokenPath), Is.True,
    "the shim advertises an HTTP port but wrote no session token file at '" + tokenPath + "'");
var token = File.ReadAllText(tokenPath, Encoding.ASCII);
```
and after `request.Proxy = null;` (`:164`): `request.Headers[SessionSecret.HeaderName] = token;` (`SessionSecret.HeaderName` is a public const, `SessionSecret.cs:35`). Nothing in any assertion message may contain `token`'s value (the existing messages at `:169,178,179` print only the response body, which for a full ping holds no token). Add one comment line: the token is read from the owner-only file the shim wrote for THIS pid, so no other session's token is touched. Also: a second `GET /ping` without the header asserting a body with exactly keys `ok`,`v` is NOT added (kept out to hold the diff small; the minimal body is unit-tested in 1.2a). UNVERIFIED (non-blocking): `HttpWebRequest.Headers` indexer set on net48 (standard `WebHeaderCollection`; not in a fact sheet or elsewhere in the repo) - the build proves compilation; behaviour is the H1 live run. Do not run this test from here (needs live Revit); the file stays inside the "never send a blocking pipe/HTTP run from a test" rule (`/ping` only).

### 5.6 Tests (`CliToolRunnerTests.cs`, after `:433`, same style as `:416-433`)
1. `ToCallToolResult_WithUnauthorizedExitCode_MapsExitNameToUnauthorized`: `new ToolOutcome(10, string.Empty, string.Empty)` -> `exitName == "Unauthorized"`, `ok == false`. Red today: returns `"Unknown"`.
2. `ToCallToolResult_WithPyHostUnavailableExitCode_MapsExitName`: code 11 -> `"PyHostUnavailable"`. Red today: `"Unknown"`.
3. `ServerInstructions_NameExitCodes10And11`: `Assert.That(ServeHost.ServerInstructions, Does.Contain("10 unauthorized").And.Contain("11 no Python host"))`; and still contains `"9 core contract mismatch"`. Red today: neither substring.
Existing test `...ExitNameIsUnknown` (42) stays green unmodified. No-leak proof: `McpAuditLog.BuildLine(string? toolName, string[] args, int exitCode, long durationMs)` (`McpAuditLog.cs:87`) has no token-bearing input, and `CliToolRunner` only forwards the verb's stdout/stderr, which 1.3a keeps token-free; add no test here for that (1.3a owns the transport-level leak tests); the verification greps below prove the Mcp sources never reference the token.

### 5.7 Docs (exact edits; wording below is the replacement text)
`SKILL.md` (frontmatter lines 1-5 untouched):
1. After row 9 (`:290`) add: `| 10 | unauthorized: the session token was missing, unreadable or rejected | nothing ran. Almost always the CLI and the installed shim are different builds, or Revit was not restarted after \`install-shim\`. Tell the human to run \`rvtharness install-shim\` with Revit closed and restart Revit. Never look for, print, copy or pass the token yourself. A v1 CLI shows this as exit 1 with \`Error [unauthorized]\` (it predates exit 10) |` and `| 11 | no Python host registered | not produced until the pyRevit bridge ships; treat as "feature unavailable" |`.
2. HTTP section `:292-302`: replace `:295-298` so it reads: every request except an unauthenticated `GET /ping` must carry header `X-RvtHarness-Token: <64 hex chars from sessions\<pid>.token next to the session stamp, readable only by the current Windows user>`; the CLI and MCP tools do this for you (file first, then env var `RVTHARNESS_TOKEN`); `GET /ping` without a valid token returns only `{"ok":true,"v":2}`; with it, the full body shown today; request bodies use `"v":2` instead of `"v":1`; the pipe envelope carries the same value as `"token"`. Replace `:299` ("Errors come back as HTTP 200 with `type:"error"` ... 400/404/413 only for malformed requests, unknown routes and oversized bodies") with: errors come back as `type:"error"` JSON; status codes: 200 normal protocol errors, 401 `unauthorized` (missing/wrong token), 400 bad Host (must be `127.0.0.1:<port>` or `localhost:<port>`), 403 any `Origin` header, 404 unknown route, 413 oversized body, 415 non-JSON POST. Add `unauthorized` to the code list at `:298`. Add one sentence: agents must not read or print the token file; the tools do.
3. `:255` and `:368` need no change (`GET /ping` is still safe from a test; it now needs the header for the full body - already covered by item 2).
`templates\README.md`: add rows `| **8** | transaction gate closed (a human must click Open Gate) |`, `| **9** | core contract mismatch (reinstall the shim) |`, `| **10** | unauthorized: session token missing or rejected - update the CLI and shim together |` after `:289`; add troubleshooting row after `:302`: `| exit **10** | The shim rejected the session token: the CLI and the installed shim are different builds, or Revit was not restarted after \`install-shim\`. | Human: \`rvtharness install-shim\` with Revit closed, then restart Revit. Never print the token. |`. (Rows 8-9 were already missing; added here to keep the table consistent.)
`README.md` (`:78-90`): add rows 9, 10 and 11 in the same table style (`**9** core contract mismatch (reinstall the shim)`, `**10** unauthorized (session token missing or rejected; update CLI and shim together)`, `**11** no Python host registered`).

## 6. Tests
Only section 5.6 (3 new unit tests, N = 3). `DogfoodTests.cs` is build-only (needs live Revit). Docs: no tests; hand checks in section 7.

## 7. Verification (no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. Baseline: `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> record T0.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` and `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> 0 errors, 0 new warnings. Regression: shim `-c "Debug R24"` / `"Debug R25"` with `-p:SkipAddinDeploy=true`; Core `-c "Debug R24"` / `"Debug R25"` -> green.
3. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, total = T0 + 3.
4. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds. Do not `dotnet test` it.
5. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\*.cs -Pattern 'RVTHARNESS_TOKEN|X-RvtHarness|\.Token\b'` -> no output (while 1.3c has not landed); `Select-String ...\src\RvtDevHarness.Mcp\*.cs -Pattern '10 unauthorized'` -> hits in `HarnessTools.cs` and `ServeHost.cs`.
6. SKILL.md frontmatter by hand: `Get-Content C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\.claude\skills\rvtharness\SKILL.md -TotalCount 6` -> line 1 is `---`, line 2 `name: ...`, line 3 `description: ...` on ONE line, a closing `---` follows, byte-identical to before (`git diff -- <SKILL.md>` shows no hunk in lines 1-6). Then `dotnet run --project C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -- skill` prints the same frontmatter and the new `| 10 |` row.
7. `dotnet run --project ...\RvtDevHarness.Cli.csproj -- ` (no args, prints usage; exit 7 is fine) -> output contains `10  unauthorized` and `11  no Python host`.
8. Red proof without git: invert test 1's expected name to `"Unknown"` in a scratch copy of the test file; it fails; discard.

## 8. Boundaries and threat model
Must NOT change: `src\RvtDevHarness.Protocol\`, `src\RvtDevHarness.Shim\` (all), `ServeHost.cs` outside `:38-39`, `McpServerLauncher`, `McpClientUpstream`, `SessionLocator` (WP-1.3c), `CliToolRunner.cs`, `McpAuditLog.cs`, anything of WP-1.3a's table, `TestFakes.cs`, the unit csproj, and the SKILL.md frontmatter (`:1-5`). Concurrent siblings: WP-1.3a (Cli transport + 3 unit test files), WP-1.2a/1.2b/1.4c/1.7/1.8 (Shim + `HttpRoutingTests`, `SessionSecretTests`, `PipeServerAuthTests`). An unexpected diff in those is theirs.
Rails (CLAUDE.md, verbatim): "Anything that can modify the model is behind a gate only the human can open ... there is no way to open it from here" (the instruction text keeps that sentence; the new text adds no path to the gate or guard); "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code" (no shim edit). The new exit-10 text tells the agent to ask the human, never to retrieve the token.
Threat-model list (entry points guarded -> variant -> rule): MCP tool results / server instructions -> must never contain the token (5.1-5.3 add only static text; verification step 5 greps Mcp sources); MCP audit ledger -> `Record(toolName, args, exitCode, durationMs)` takes no token source (`McpAuditLog.cs:59`); stdio bridge and `serve` listener -> NOT touched here (Bearer is 1.3c; the bridge never talks to the shim, only to the MCP HTTP server, so it needs the shim token only to build that Bearer); Tests.Revit dogfood -> reads only its OWN pid's token file (`PathFor(SessionStamp.SessionDir, pid)`), never lists the directory, never writes, never logs the value, runs inside Revit as the same user; docs -> instruct agents not to read/print the token file (a doc cannot enforce it; the owner-only ACL and "same user is inside the trust boundary" remain the control). Variants of the exit list: all five places that enumerate exit codes are covered (`HarnessToolResult`, `HarnessTools` x2 spots, `ServeHost`, `Program.cs`, three docs); `StdioHost` reuses `ServeHost.ServerInstructions`, so it is covered (grep `StdioHost.cs` for `Exit code`: none).

## 9. Done
- Files changed = exactly the section 4 table (`git diff --stat -- <the 9 paths>`).
- Verification 2-5 green; `Failed: 0`; unit total T0 + 3; Tests.Revit builds.
- `ExitNameFor(10) == "Unauthorized"`, `ExitNameFor(11) == "PyHostUnavailable"`, `ExitNameFor(42) == "Unknown"`.
- `ServeHost.ServerInstructions`, `HarnessTools` class doc + `ExitCodeTail`, `Program.cs` usage, SKILL.md/README/templates tables all list 10 (and 11 where stated); SKILL.md HTTP section names the header, the minimal ping, `"v":2` and the 401/400/403/415 statuses; frontmatter intact (step 6).
- `DogfoodTests.ShimCoexistence_HttpPingReachable` reads `SessionSecret.PathFor(...)` and sets `SessionSecret.HeaderName`; no assertion message contains the token variable.
- Deferred to H1 (human, live Revit 2024): run `ShimCoexistence_HttpPingReachable` via ricaun -> passes with the token; MCP `harness_status` and one `revit_query` return exit 0; a forced mismatch (rename the token file) returns `exitCode 10`, `exitName "Unauthorized"` and the lockstep text, with the token absent from the tool result and from `$env:LOCALAPPDATA\RvtDevHarness\audit\mcp-*.ndjson` (`Select-String -Path "$env:LOCALAPPDATA\RvtDevHarness\audit\mcp-*.ndjson" -Pattern '[0-9a-f]{64}'` -> nothing; note `argsHash` is a SHA-256 hex of 64 chars: exclude the `argsHash` field when reading hits).

## 10. Research gaps
- UNVERIFIED (non-blocking): `HttpWebRequest.Headers[name] = value` for a custom header on net48 (5.5); the build proves it compiles, the H1 run proves it works. Fallback if it misbehaves: `request.Headers.Add(name, value)` (same collection).
- Everything else is existing repo API (`nameof` switch, string constants, `File.ReadAllText`, `SessionSecret` members read at `SessionSecret.cs:35,115`).

> **Amendment A1 (orchestrator, 2026-11-09).** Section 5.5 was wrong that Tests.Revit can already see `SessionSecret`: it is not link-compiled there. Approved fifth file for the b-ii half: `tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj` gains one line, `<Compile Include="..\..\src\RvtDevHarness.Shim\SessionSecret.cs" Link="Shim\SessionSecret.cs" />`. The usage text in `Program.cs` keeps the spec's literal one-space form for codes 10 and 11; step 7's two-space grep is void.
