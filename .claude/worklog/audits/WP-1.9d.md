VERDICT: PASS (0 blockers, 0 majors; 2 minors, 5 notes). R1/F9, R2 (as specified) and R3 are closed. Residuals: an escaped token used as a JSON KEY inside the ping bags (spec 5.1.4 leaves keys alone), plus two test holes (mutants A1, A6).

# Audit WP-1.9d: CLI transports: caller-token validation on the pipe, escaped-echo scrub, PipeFactory seam [sec]

Auditor: Opus, fresh context, 2026-11-10. Spec: `.claude\worklog\wp\WP-1.9d.md`. Closes `audits\WP-1.3a.md` re-audit R1 (and F9), R2 and R3. All builds, tests, mutants and probes ran in copies under `$env:TEMP`:
- `wp19d-audit-tree`: the snapshot, HEAD 93f3d12 plus the four files.
- `wp19d-aud-mut`: mutants.
- `wp19d-aud-probe`: an added probe fixture, `AuditProbe19dTests.cs`.

The only write to the real repo is this file.

## Snapshot identity and scope

| File | staged blob | snapshot (`git hash-object --path`, autocrlf) |
|---|---|---|
| src/RvtDevHarness.Cli/PipeClient.cs | c94c4b92 | c94c4b92 |
| src/RvtDevHarness.Cli/HttpTransport.cs | 5467b199 | 5467b199 |
| tests/RvtDevHarness.Tests.Unit/PipeClientTests.cs | 8789a85a | 8789a85a |
| tests/RvtDevHarness.Tests.Unit/HttpTransportTests.cs | 3f463a95 | 3f463a95 |

- `git diff --cached --stat` over `src/RvtDevHarness.Cli`, `src/RvtDevHarness.Mcp` and the two test files lists exactly these four files: `4 files changed, 308 insertions(+), 24 deletions(-)`.
- Protocol, Core and every csproj are untouched by this WP.
- The staged Shim/Core paths (`AppEventRevitSource.cs`, `ShimApp.cs`, `HarnessCore.cs`) and the unstaged `ServeHost.cs` belong to sibling WPs.
- No PackageReference was added. No dialog was added (the shim is not touched).
- HEAD moved from 93f3d12 to 60a1189 during the audit (WP-1.6a commit and worklog). Neither commit touches the four files.
- Every other `src/RvtDevHarness.{Cli,Mcp,Protocol}` file and every unit-test file in the snapshot equals the HEAD blob. The exceptions are `AppEventRelayTests.cs` and the unit csproj, which differ only because of the WP-1.6a commit that landed after the snapshot.

## Findings

| id | sev | file:line | what is wrong | concrete failure scenario | minimal fix (described diff) |
|---|---|---|---|---|---|
| N1 | minor (spec-sanctioned residual of R2) | `src\RvtDevHarness.Cli\PipeClient.cs:336-339` (`RedactBag` rewrites values only); surfaced by `src\RvtDevHarness.Cli\Commands\StatusCommand.cs:249-251` (human output prints every `CoreStatus` key) and `:304`, `:307` (`--json` re-serializes `coreStatus` and `pendingChange` verbatim) | The token can come back \u-escaped as an object KEY inside `coreStatus` or `pendingChange`, at any depth. The literal raw-body scrub does not see the escaped form, and the bag scrub leaves keys alone, so the decoded key keeps the literal token. Spec 5.1.4 says keys are "covered by the raw-body scrub". That holds only for a literal key and is false for an escaped one. | Probe P2, token `fedcba98...` (fake), run through the exact `HttpTransport.Ping` post-receive steps. Body `{"type":"result","op":"ping","coreLoaded":true,"coreStatus":{"\u0066edcba...":1}}` gives `outcome=ping encoded=LEAK`, `coreStatus key LEAK`. `{"pendingChange":{"a":[{"\u0066edcba...":"v"}]}}` gives `encoded=LEAK`. `rvtharness status` would then print `  <token>: 1` to stdout, and `status --json` or the MCP `harness_status` result would carry it. Only a peer that already received the token can do this, which is the same precondition as accepted R2. | In `RedactBag`, after the value loop: for each key where `key.IndexOf(token, OrdinalIgnoreCase) >= 0`, remove it and re-add it under `Redact(key, token)`. On a collision, append `#n`. Add one row with an escaped key to `Redact_PingResult_...`. Amend spec 5.1.4. |
| N2 | minor (test hole) | `tests\...\PipeClientTests.cs:551` `CallerToken_NotWellFormed_IsNeitherSentNorUsedToRedact`; fixture `SetUp` sets `EnvOverride = _ => null` (`:33`), and `NewPipeName()` never matches `rvtharness.<pid>` | No test proves the second half of R1: a dropped caller token must NOT fall back to the file or env token. With env null and no file, a fallback looks exactly like "not sent". | Mutant A1: `priorToken != null && SessionToken.IsWellFormed(priorToken) ? CallerLookup(...) : SessionToken.ForPipe(pipeName)`. A malformed caller token then silently picks up the env/file token. Result: **survives**, `Passed!  - Failed: 0, Passed: 286, Skipped: 1, Total: 287`. The shipped code is correct: probe P1 with env = a second fake hex shows `sent=none` for all 9 malformed inputs. | Add a case (or a second fixture setup) with `SessionToken.EnvOverride = n => n == "RVTHARNESS_TOKEN" ? OtherHex : null`. Assert that `server.ReceivedLine` contains neither `OtherHex` nor `"token"`, and that the exit is 0. |
| N3 | note (test hole, structural limit) | `src\RvtDevHarness.Cli\PipeClient.cs:47-48` default `PipeFactory` | The R3 test (`:593`) captures what `ExecuteRun` passes to the factory, then delegates to the real default. Nothing pins that the DEFAULT factory forwards `options` to the constructor. | Mutant A6: the default becomes `new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous)`, so `CurrentUserOnly` is dropped again. Result: **survives** (286/1/287). The shipped default is correct (read at `:48`). A behavioural test needs a pipe with a different owner, which is H1-a. | Optional: keep the factory body a one-liner and rely on H1-a. Or assert the options of a stream the factory built, via its private `_pipeOptions` field (fragile). Do not block on this. |
| N4 | note | `PipeClient.cs:47` | `PipeFactory` is a settable `internal static`. Through `InternalsVisibleTo` (`AssemblyInfo.cs:3-4`) the unit tests and `RvtDevHarness.Mcp` can set it. Grep finds no production setter. The only test setter (`PipeClientTests.cs:601`) restores it in `finally` (`:617`), and the suite has no `[Parallelizable]` (0 hits), so it cannot leak to later tests. A replaced factory is in-process code, inside the trust boundary. A throwing factory propagates out of `ExecuteRun` uncaught (probe P4: `THREW InvalidOperationException`). So do the pre-existing invalid names (`"anonymous"` gives `ArgumentOutOfRangeException`, `""` gives `ArgumentException`), because the constructor was already outside the connect `try` at HEAD. | No new exposure; `Program.cs:124` prints only "Unhandled error: <msg>", which holds no token. | None required. Optionally move the factory call inside the connect `try` to map these to exit 3. |
| N5 | note | `PipeClient.cs:305-321` | Implementer's equivalent survivor (null guard removed) confirmed: my A10 survives. With a null or empty token, `Redact(string, null)` is the identity, and `RedactValue` writes back the same reference, so `Encode()` is byte-identical. The guard is only a fast path. | A10 survives (286/1/287). | None. |
| N6 | note (accepted residual, unchanged) | all scrubs | A split or partial echo is still not caught. | P2: `coreStamp` = first 32 characters and `coreAssembly` = last 32 gives `encoded=clean` per field, while `stamp+assembly == T: True`. This is the accepted R2 ruling. | None (accepted). |
| N7 | note (test fragility) | `PipeClientTests.cs` `EscapedTypeReply`/`EscapedPingReply` | The helpers hard-code `\u0061` as the escape of `hex[0]`, so they are correct only for a token that starts with `a`. Both fixtures use `new string('a', 64)`. Leading with a digit would not work either: `\u003d` ends in the digit d, so the literal scrub catches the reconstituted token (seen in my first probe run). The tests are not vacuous today, because each one asserts the positive `Unknown response type '<redacted>'` or `== "<redacted>"`. | A future fixture with another token would turn these into failing tests, not silently passing ones. | Optional: build the escape from `hex[0]` (`"\\u" + ((int)hex[0]).ToString("x4")`) and use a token whose first character is a letter. |

No blocker or major. The shipped code matches spec section 5 item for item. N1 is an inherited spec gap, not a deviation.

## Status of the findings this WP closes

| id | status | evidence |
|---|---|---|
| R1 (and F9) | **closed** (test hole N2 noted) | `PipeClient.cs:68` uses `HttpTransport.CallerLookup` and `:93` sends `lookup.Token` unconditionally. Restore is still in `finally` (`:97-100`). Probe P1 against a pipe that answers ok only when a `token` member is present, env null and env set. All 9 malformed inputs (upper-case 64 hex, 64 hex + LF, 63 + LF, CRLF-injected, 64 Arabic-Indic digits, 64 full-width `a`, embedded NUL, BOM + 63, 65 hex) give `exit=10 sent=none restored=True`. The 64 lower-case hex token gives `exit=0 sent=token-member`. `IsWellFormed` (`SessionToken.cs:79-96`) is a char-range check, so nothing Unicode slips through. User-visible text: "The shim rejected the session token (unauthorized). Token source: none - no token was sent. the caller-supplied token is not 64 lower-case hex characters (not sent). Check that ...". Legitimate callers: grep over `src\RvtDevHarness.Cli` and `src\RvtDevHarness.Mcp` finds no writer of `request.Token` outside the two transports' save/restore, so no in-repo caller changes behaviour. Spec rows "ok"/"true"/"e"/"a" are red under the spec's red proof (A14). |
| R2 | **closed as specified** (residuals N1 escaped keys, N6 partial echo) | All three `Malformed` sites wrap `ex.Message`: `PipeClient.cs:163`, `HttpTransport.cs:83`, `:157`. Full ping: `HttpTransport.cs:90` calls `Redact(PingResultResponse)`. Sweep of `src\RvtDevHarness.Cli` and `src\RvtDevHarness.Mcp` for `PipeResponse.Parse`/`ex.Message`: the only Parse sites are those three. The remaining `ex.Message` sites are config, file, install and MCP-upstream paths that carry no peer reply. `McpClientUpstream.cs:191` already scrubs. `HttpTransport.cs:96` follows `Redact(error)`. `:100`/`:186` print only the constant `parsed.Type`. Pipe `default: continue` drops ping and `core/` results unprinted. Probe P2 (escaped forms): lower escape in `type` gives `Unknown response type '<redacted>'`; upper-cased token gives redacted (case-insensitive); lone-surrogate prefix gives `'\ud800<redacted>'`; every character escaped gives redacted; `id`/`revitVersion`/`shimHash` escaped are clean; depth-60 list is clean; `coreStatus` given as a string drops to null (`as Dictionary`) and is clean; escaped error `code` gives `err [<redacted>]`; escaped `core/` result gives `other`, clean. Escaped KEY: **LEAK** (N1). Split: residual (N6). |
| R3 | **closed** (N3 note) | `PipeClient.cs:73` is the only construction site. Grep in `src\RvtDevHarness.Cli`/`Mcp`: `new NamedPipeClientStream(` = 1 (the default factory, `:48`), `PipeFactory(` = 1. No other pipe-opening path exists in the CLI or Mcp. A12 (options inlined as `Asynchronous`, the old M8) and A13 (a direct constructor call) are each red on `ExecuteRun_OpensTheClientPipeOnlyThroughPipeFactory_...`. |
| F9 | **closed** with R1 | Both transports now share one function (`HttpTransport.cs:195`). |

## Attack items

1. **R1 inputs:** see the table above. No input slipped through. A dropped token does not fall back (probe P1 with env set), but no test pins that (N2). The user sees exit 10 with the "(not sent)" note.
2. **R2 sweep and escaped forms:** see the table above. Scrubbed: escaped `type` (any case, surrogate-prefixed, fully escaped), every ping string field, bag values at any depth up to the codec limit, and the error code. Not scrubbed: an escaped key (N1) and a split echo (N6).
3. **`Redact(PingResultResponse)`:** mutates in place and returns the same instance (P3 `same-instance=True`). Only `JsonCodec` container types are walked. Null bags and null, bool, long and double values pass through. A 200,000-element list takes 19-20 ms with no leak. Total depth 64 succeeds with no leak. Depth 72 is refused by the codec ("JSON nesting deeper than 64") before any scrub, with no leak. No input made it throw. HTTP `Ping` parses a fresh object each call, so in-place mutation cannot touch shared state.
4. **R3:** see N4. The test restores the factory on every path. Nothing else bypasses the factory.
5. **Regressions:** `CreateHandler` is unchanged (`UseProxy = false, AllowAutoRedirect = false`, grep 1). `IsMinimalPing`, the header carrier and the check order (raw scrub, minimal, parse, typed scrub) are unchanged, per the diff. The HTTP body is still encoded with the token null. The pipe `finally` restore holds on the throw paths (existing `TransportThrowsMidExchange_*` tests green; P1 `restored=True` on every row).
6. **Test hygiene:** only fake tokens (`'a'*64`, `'b'*64`). Existing temp `BaseDirOverride` and `EnvOverride`. The new test lines contain no port literal, no `LOCALAPPDATA`, no `GetFolderPath` and no proxy. The real sessions directory listing was empty before and after. `RVTHARNESS_TOKEN` and `HTTP_PROXY` are not set in this environment.
7. **Repo rails:** four files only (see above).

## Mutants (fixture filter `PipeClientTests|HttpTransportTests|SessionTokenTests|McpBearerTests`, baseline 287 / 286 passed / 1 skipped)

| mutant | result | red tests |
|---|---|---|
| A1 malformed caller token falls back to file/env | **survives** | none (N2) |
| A2 pipe Malformed text redacted with `priorToken` | red 1 | `EchoingPeer_EscapedTypeField_MalformedText_NeverReturnsTheToken` |
| A3 `RedactValue` string case returns `s` unscrubbed | red 2 | `EchoingPeer_EscapedPingFields_...`, `Redact_PingResult_...` |
| A4 ping scrub skips `Id`, `RevitVersion`, `ShimHash` | red 1 | `Redact_PingResult_...` |
| A5 `RedactBag` scrubs top-level strings only | red 2 | `EchoingPeer_EscapedPingFields_...`, `Redact_PingResult_...` |
| A6 default `PipeFactory` ignores `options` | **survives** | none (N3) |
| A7 malformed caller token still sent raw (`lookup.Token ?? priorToken`) | red 7 | all 7 `CallerToken_NotWellFormed_...` rows |
| A8 HTTP ping scrub with a null token | red 1 | `EchoingPeer_EscapedPingFields_...` |
| A9 list recursion skips the last element | red 2 | `EchoingPeer_EscapedPingFields_...`, `Redact_PingResult_...` |
| A10 `Redact(ping)` null guard removed | survives, **equivalent** (N5) | none |
| A11 HTTP Execute Malformed redacted with `request.Token` | red 1 | `EchoingPeer_EscapedType_Execute_...` |
| A12 factory call with `PipeOptions.Asynchronous` (old M8) | red 1 | `ExecuteRun_OpensTheClientPipeOnlyThroughPipeFactory_...` |
| A13 direct constructor, bypassing the factory | red 1 | the same |
| A14 spec red proof (old caller lookup plus guarded send) | red 7 | `CallerToken_NotWellFormed_...` rows |

14 mutants: 11 red, 2 real survivors (A1, A6) and 1 equivalent (A10).

## Reproduced verification (snapshot, one at a time)

| Command | Tail |
|---|---|
| `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| Shim `-c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| Shim `-c "Debug R25" -p:SkipAddinDeploy=true --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| Core `-c "Debug R24"` / `"Debug R25"` `--no-incremental` | `0 Warning(s)` / `0 Error(s)` each |
| Tests.Revit `-c "Debug R24" --no-incremental` | `0 Warning(s)` / `0 Error(s)` |
| `pwsh -NoProfile -File scripts\run-unit-tests.ps1` (full) | `Skipped Resolve_LinkedTokenFile_IsRefused [12 ms]` / `Passed!  - Failed:     0, Passed:  2355, Skipped:     1, Total:  2356, Duration: 1 m 3 s - RvtDevHarness.Tests.Unit.dll (net8.0)` |
| spec filter (four fixtures), run 1 | `Passed!  - Failed:     0, Passed:   286, Skipped:     1, Total:   287, Duration: 11 s` |
| run 2 | identical |
| run 3 (mutant-copy baseline) | `Passed!  - Failed:     0, Passed:   286, Skipped:     1, Total:   287, Duration: 12 s` |

- The total matches the implementer's claim (2356, 0 failed, 1 skipped).
- +13: the diff adds 7 `[TestCase]` + 3 `[Test]` in `PipeClientTests` and 3 `[Test]` in `HttpTransportTests`, and removes no test.
- Spec 7.5 greps:
  - `new NamedPipeClientStream\(` = 1
  - `PipeFactory\(` = 1
  - `internal static TokenLookup CallerLookup` = 1
  - `HttpTransport.cs` `Redact\(ex\.Message` = 2
  - `PipeClient.cs` `Redact\(ex\.Message` = 1

## Rail probes

| probe | result |
|---|---|
| P1 caller-token matrix (9 malformed plus 1 valid; env null and env = second fake hex) | malformed: `exit=10 sent=none restored=True` for every row, with no env fallback; valid: `exit=0 sent=token-member` |
| P2 escaped-echo matrix (12 shapes) | all clean except escaped key in `coreStatus` / nested `pendingChange` (LEAK, N1); split echo is residual (N6) |
| P3 hostile ping | in place; 200k list 19 ms clean; depth 64 clean; depth 72 refused by the codec; no throw |
| P4 factory | restored=True; a throwing factory and the invalid names `"anonymous"`/`""` propagate (pre-existing, N4) |
| Loopback / proxy | `CreateHandler` unchanged; HTTP URL host fixed to `127.0.0.1`; no new `HttpClient` |
| Gate / Protocol / shim | untouched by this WP; no protocol path added; `ExitCodes` not renumbered |

## H1 live checks for the human

- **H1-a (unchanged, still the only behavioural proof of the cross-user control).** An elevated pwsh hosts a pipe `rvtharness.<unused pid>` with the default owner. A non-elevated `rvtharness run --pipe rvtharness.<that pid>` with a fake `RVTHARNESS_TOKEN` must exit 3 `Could not connect to pipe ...`, and the elevated host must receive 0 bytes.
- **H1-b.** With the real shim, `rvtharness status` and `status --json` show the same gate, guard and core fields as before (the ping scrub is a no-op on a well-behaved shim, because nothing contains the token).

## Carry-forward

- N1: scrub keys in `RedactBag` (and in the preview `Elements` keys, which have the same pre-existing gap). Amend spec 5.1.4.
- N2: add the env-set caller-token row before Phase 1 closes.
- N3/N4: optional; H1-a stays the proof.
- N7: derive the escape from `hex[0]` in the shared helpers if another fixture reuses them.

## Spec quality notes

- 5.1.4 says keys are "covered by the raw-body scrub". That is true only for a literal key. The whole point of R2 is the \u-escaped form, and `status` prints `coreStatus` keys. The spec should have required key scrubbing, or listed escaped keys as an accepted residual in the threat-model table.
- Section 6 test 1 relies on the fixture's `EnvOverride = null`, so it cannot detect the "does not fall back" rule in 5.1.2. Each rule in section 5 should have a test that a plausible wrong implementation fails.
- The section 6 helpers hard-code `\u0061`. State that they require a token that starts with `a`, or specify a generic escape.
- The R3 factory test proves what `ExecuteRun` passes, not what the default factory does with it (A6). State that the default's body is protected only by review and H1-a.