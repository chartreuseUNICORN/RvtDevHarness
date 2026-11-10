# Audit WP-1.8a - `core.*` handler registry + `CoreResultResponse.Encode` hardening [sec]

VERDICT: PASS

No blocker or major. 1 minor, 8 notes. Every prescribed change in spec 5.1 and 5.2 is present, verbatim in shape: the four-step try, the `when (FormatException || OverflowException)` filter, `DepthOf` with `string` tested before `IEnumerable`, the ordinal `Dictionary` with the one `status` entry, `CoreOpNames`, `StatusOp`, and the `core.` branch placed after preview and before the unknown-op return. Nothing else in `Messages.cs` changed: one 44-line hunk pair inside `CoreResultResponse`. `Version = 2` and `ContractVersion = 3` are unmoved. All 8 builds are clean (0 warnings, 0 errors). The filtered fixtures go 82 -> 97 and the full suite reproduces at `Failed: 0, Total: 1674, Skipped: 1`. I ran a 20090-case hostile-`Data` fuzz against the staged AND the HEAD `Messages.cs`, on net8 AND net48 (scratch consoles compiling the snapshot's Protocol sources). Staged code: 0 throws, 0 frames the peer's `PipeResponse.Parse` rejects, 0 raw newlines, 0 `ok:true` on invalid input, 0 errors from 16 concurrent threads, on both TFMs. HEAD: 9 throws (net8, `FormatException`) and 20 throws (net48, `OverflowException`), plus 4 peer-unreadable depth-64 frames on each TFM. So the probe really reaches F1/F5, and the net48 `OverflowException` arm is now RUNTIME-verified, not only compile-verified. Byte-for-byte: across all 20090 cases, the only lines that differ between HEAD and staged are the 13 (net8) / 24 (net48) cases where HEAD threw or emitted an unreadable frame. Every valid input encodes identically. The minor finding (F1) is a test gap: the unit suite runs only on net8, so narrowing the catch back to `FormatException` survives (97/97 green), and only my net48 probe catches it.

## Snapshot identity

Snapshot `$env:TEMP\wp18a-audit-tree` vs the real index (`git show :<path>`, LF-normalised, and `git hash-object` vs `git rev-parse :<path>`). All 4 WP-1.8a files match: Messages.cs 4a0043bc8f, CoreRouter.cs f18e65881f, MessagesTests.cs e84c3e2ee2, CoreRouterTests.cs ff64583013 (blob == snapshot hash for each). Every other Protocol source in the snapshot equals HEAD (`headEq=True` for all 9 other `.cs` files), so the HEAD-vs-staged comparison isolates `Messages.cs`. All builds, tests, fuzz, probes and mutants ran in the snapshot or in further copies (`$env:TEMP\wp18a-fuzz`, `$env:TEMP\wp18a-probe`). The only write to the real repo is this file and the WP-1.3b audit.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Protocol/Messages.cs:457; tests/RvtDevHarness.Tests.Unit/MessagesTests.cs (test 12) | The `OverflowException` arm, which is the actual F1 fix on the live R24 (net48) shim, has no test that fails without it. The unit suite is net8-only, and on net8 `1e999` surfaces as a `FormatException` from the `Serialize` probe. | Mutant M1 (`catch (FormatException)`): filtered run `Passed! - Failed: 0, Passed: 97, Total: 97`. The same catch on net48 (HEAD probe) throws `OverflowException: Value was either too large or too small for a Double.` from `Encode` for `1e999`, `-1e999`, `1E+999`, `1.7976931348623159e308`, 400 nines, `1`+400 zeros, and 11 random inputs. That is an exception on the kernel's transport thread when it encodes a Core result. | Make the filter testable independent of the TFM. Extract `internal static bool IsBadPayload(Exception ex) => ex is FormatException \|\| ex is OverflowException;` and unit-test it with `new OverflowException()`. Alternatively, add a net48 leg for the Protocol tests. WP-1.8b or any later Protocol touch can carry it. |
| F2 | note | Messages.cs:471-474 (`DepthOf` string check) | The rule "test `string` BEFORE `IEnumerable`" (spec 5.1) is correct in code but no test pins it. Mutant M7 (delete the `string` check, so a string counts as depth 1) survives 97/97. If it regressed, a valid payload with a string leaf at depth 63 would be refused as `ok:false`. That is a functional regression, not a security one. | M7 `Passed! - Failed: 0, Passed: 97`. | Add `Data = new string('[',63) + "\"x\"" + new string(']',63)` -> `ok:true` to the depth-63 test. |
| F3 | note | src/RvtDevHarness.Core/CoreRouter.cs:98-102 | The null-handler guard (spec 5.2.3) is untested. With only the built-in `status` registered there is no seam to register a null-returning handler. Mutant M8 (drop the `?? new ErrorResponse`) survives 97/97. | M8 `Passed! - Failed: 0, Passed: 97`. Without the guard, a null response would reach the kernel. | When the first real feature handler lands (or in 1.8b), add an internal ctor or registration seam and a test for "handler returns null -> `ErrorResponse`" and "handler throws -> `ErrorResponse`, never throws". |
| F4 | note (pre-existing) | CoreRouter.cs:106-110 | The unknown-op answer echoes the op unbounded. A 1,000,005-char `core.aaaa...` op gives a 1,000,087-char response. Escaping is safe: `\u0000`, `\n`, `\t` and `\u200b` all come back JSON-escaped, with no raw newline in the frame. Logged? No: the unknown-op path does not log the op (logs=1 per probe, which is the Start line). | Probe `OP [core.aaaa..(1000005)] -> ErrorResponse encLen=1000087 dispatch=0 invoke=0 preview=0`. | After WP-1.8b, `/core/{name}` is limited to `IsValidCoreName` (<= 64 chars) and the pipe gets the `ShimApp` shape check, so the echo is bounded there. Other unknown pipe ops are still bounded only by the frame size. Optional: truncate the echoed op to 80 chars. |
| F5 | note (pre-existing) | JsonCodec.cs:420-433 / Messages.cs:443 | A lone surrogate (`"\ud800"` escaped or raw) passes as `ok:true` and is emitted raw in the frame. The non-throwing `UTF8Encoding` writers (`PipeServer.cs:366`, `HttpServer.cs:45`) then turn it into U+FFFD. So the payload is altered silently, but the frame is not broken and nothing throws. | Fuzz rows `lone hi esc` / `lone lo esc` / `lone hi raw` -> `ok=True`, on both TFMs, staged and HEAD identical. | None now. If Core features ever carry binary-ish strings, document "Data must be valid UTF-16". |
| F6 | note | Messages.cs:457-463 | `ok:false,data:null` carries no reason. The exception is swallowed and nothing is logged, so a future Core handler that emits bad `Data` will be hard to diagnose. Pre-existing semantics: whitespace or empty `Data` keeps `ok:true` with `data:null`. Spec-conformant. | Fuzz rows `empty`/`ws`/`null` -> `ok=True dataNull=True`. Every invalid input -> constant 64-char line `{"type":"result","id":"id","op":"core.x","ok":false,"data":null}`, which echoes no attacker data. | Optional, later: the handler side (CoreRouter) could pre-validate its own `Data` and log once. Do not add a message field in Protocol without a contract decision. |
| F7 | note | CoreStatus.cs:47-59; CoreRouter.cs:57 (`StatusOp`) | Disclosure review of `core.status`. Its five keys are `coreVersion` "0.2.0", `startedUtc`, `requestsHandled`, `lastOp`, `contractVersion` 3. There is no path, token, pid, user name or document name. `lastOp` is recorded before routing, so it is normally `"core.status"` itself. Under concurrency it can show another client's op (any token holder after 1.8b). The same bag already rides the authenticated full ping as `coreStatus`, so nothing new is disclosed. No Revit API, kernel call, gate, guard, transaction or file-system access: probe counters `dispatch=0 invoke=0 preview=0 clear=0` for every op. | Probe `STATUS LINE {"type":"result","id":"","op":"core.status","ok":true,"data":{"coreVersion":"0.2.0","startedUtc":"...Z","requestsHandled":1,"lastOp":"core.status","contractVersion":3}}`. | None. |
| F8 | note | tests | Test deviations from spec section 6, all harmless. Test 3 (F2 preview case) is a NEW test, `PipeRequest_PreviewRequest_RunIdAndToken_RoundTrip`, instead of an extension of the existing one. An extra test, `CoreResultResponse_HundredThousandOpenBrackets_...`, covers the Done bullet "100000 `[`". The spec's N arithmetic ("3 + 1 + 9 + 1 + 1") counted test 1 as a new case, though it only extends an existing loop. The extra test makes the real count +15 anyway. | Attribute count HEAD -> staged: MessagesTests 60 -> 63, CoreRouterTests 22 -> 34; filtered 97. | None. |
| F9 | note | Messages.cs:443-455 | Cost of the double pass. Encode now does Parse + DepthOf + a discarded Serialize, then the envelope Serialize. Measured whole-`Encode` times: 10 MB array 352 ms (net8) / 550 ms (net48), 5 MB string 55 / 73 ms, 1M empty arrays 289 / 316 ms. `Data` is produced by Core code inside the trust boundary, not by a remote party, so this is not a DoS lever. | Fuzz timings above. | None. |

## Conformance (spec sections 4, 5, 9)

- Diff scope: the WP-1.8a part of the index is exactly the 4 section 4 files (`git diff --cached --stat`: Messages.cs 45, CoreRouter.cs 42, MessagesTests.cs 69, CoreRouterTests.cs 81). The other staged files are WP-1.3a / WP-1.3b / WP-1.4d. No shim file, no `HarnessCore.cs`/`RunHandler.cs`/`PreviewHandler.cs`, no unit csproj, no `PackageReference`.
- 5.1: matches in order (Parse -> `DepthOf > MaxDepth - 1` throw FormatException -> discarded `Serialize` -> `catch (Exception ex) when (ex is FormatException || ex is OverflowException)`, not widened). `DepthOf` is private static: string 0, `IDictionary<string, object?>` 1+max, other `IEnumerable` 1+max, other scalars 0. Recursion is bounded by Parse's 64. `Select-String 'catch \(FormatException\)'` on Messages.cs: no hit. `'Version = 2'` -> line 9, `'ContractVersion = 3'` -> line 17.
- 5.2: field and comment (threading, name rule), ctor entry `["status"] = (op, requestJson) => StatusOp(op)` with `StringComparer.Ordinal`, `CoreOpNames`, `StatusOp` (`Id` empty), the branch text verbatim, and the class summary added. `Route` still has one try/catch and never throws (probe: 34 op shapes, `DoesNotThrow`).
- Done: `Encode` returns for `1e999`, `-1e999`, 400 nines, depth 64 and 100000 `[` on BOTH TFMs. Depth 63 encodes `ok:true` and re-parses through `PipeResponse.Parse` (arr63/obj63/mixed63/objEmpty63, plus 50-wide arr63). `core.status` answers a `CoreResultResponse`, and all 9 spec names answer `unknown op '<op>'`.

## Reproduced verification (snapshot, sequential, `--no-incremental`)

| command | tail |
|---|---|
| `dotnet build src\RvtDevHarness.Protocol\RvtDevHarness.Protocol.csproj --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24" --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| same `-c "Debug R25"` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| same `-c "Debug R25"` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24" --no-incremental` | `Build succeeded. 0 Warning(s) 0 Error(s)` |
| `scripts\run-unit-tests.ps1 -filter "FullyQualifiedName~MessagesTests\|FullyQualifiedName~CoreRouterTests"` | `Passed!  - Failed:     0, Passed:    97, Skipped:     0, Total:    97` (HEAD attribute count 60+22 = 82; +15) |
| `scripts\run-unit-tests.ps1` (full) | `Passed!  - Failed:     0, Passed:  1673, Skipped:     1, Total:  1674, Duration: 1 m 2 s - RvtDevHarness.Tests.Unit.dll (net8.0)` (skipped: `Resolve_LinkedTokenFile_IsRefused`, WP-1.3a) |

## Probes

- **Encode fuzz (item 1)**: 20090 cases per run. Depth 1/2/62/63/64/65 as arrays, objects and alternating object/array. Empty object at 63/64. 100000 `[`, 100000 `{"a":`, 100000 closed `[...]`, 100000 `]`. Numbers: `1e999`, `-1e999`, `1E+999`, `1e-999`, `-0`, `-0.0`, `00`, `01`, `1.`, `.5`, `+1`, `1e`, NaN/Infinity literals, `1.7976931348623159e308`, `4.9e-324`, long min-1/max+1, 30 digits, 400 nines (int/frac/negative), `1`+400 zeros. Strings: lone surrogates, bad escapes, `\u0000`, raw control chars and newline, U+2028. Duplicate keys, trailing garbage and commas, BOM, NBSP, empty/whitespace/null, non-JSON, a 5 MB string, a 10 MB array, 1M empty arrays, and 20000 random strings over a JSON alphabet. Then 16 threads x 2000 encode+parse.
  - staged net8: `SUMMARY total=20090 threw=0 peerReject=0 rawNewline=0 okTrueOnInvalid=0 okFalse=19632 concurrentErrors=0 runtime=.NET 8.0.33`
  - staged net48: `SUMMARY total=20090 threw=0 peerReject=0 rawNewline=0 okTrueOnInvalid=0 okFalse=19632 concurrentErrors=0 runtime=.NET Framework 4.8.9363.0`
  - HEAD net8: `threw=9 peerReject=4 ... concurrentErrors=16000`; HEAD net48: `threw=20 peerReject=4 ... concurrentErrors=16000`
  - No exception type other than FormatException/OverflowException was observed. No StackOverflow: Parse refuses at depth 65 before `DepthOf` runs, and `DepthOf` only sees trees of depth 64 or less. Every failure line is the constant `{"type":"result","id":"id","op":"core.x","ok":false,"data":null}` (64 chars), with no attacker data echoed.
- **Byte-for-byte (item 2)**: per TFM, the HEAD and staged output files (one line per case) are compared line by line. net8: 13 differ, all HEAD-THREW or HEAD-depth-64 (`arr64, obj64, mixed64, objEmpty64, 1e999, -1e999, 1E+999, 1.7976931348623159e308, [1e999], {"a":-1e999}, 400 nines, 1 then 400 zeros, -400 nines`). net48: 24 differ, the same 13 plus 11 random inputs that HEAD threw `OverflowException` on. Zero differences on any input that HEAD encoded readably.
- **Routing (item 3)**, through `HarnessCore.HandleRequest` with a run-shaped body: `core.status` is the only op that resolves. All of these are `ErrorResponse unknown op` with dispatch/invoke/preview/clear = 0: `core.status\0`, `core.status\n`, ` core.status`, `core.\u0455tatus` (Cyrillic), `core\u2024status`, `core\uff0estatus`, `\uff43ore.status`, `core.status.x`, `core..status`, `core.`, `core.Status`, `CORE.STATUS`, `core.STATUS`, `core.reload`, `core-reload`, `core-status`, `core_status`, `core.ping`, `ping`, `core.run|query|eval|preview`, `corestatus`, `core`, `""`, `null`, `core.status\t`, `core./status`, `core.status\u200b`, `core.\0`, `core.status#`, and a 1 MB name. The request body claiming `op:"run"` is ignored.
- **Concurrency**: 16 threads x 5000 mixed `core.status`/`core.nope`, each encoded and re-parsed: `CONCURRENCY errors=0 requestsHandled=80002 expected=80002`.

## Mutants (item 4; filtered MessagesTests|CoreRouterTests, 97 cases)

| id | mutation | result |
|---|---|---|
| M1 | catch narrowed back to `catch (FormatException)` | **survives** 97/97 (net8-only suite; caught by the net48 fuzz -> F1) |
| M2 | discarded `Serialize` probe removed | red: `CoreResultResponse_InvalidDataJson_...` |
| M3a | depth guard `> MaxDepth` (lenient) | red: `CoreResultResponse_InvalidDataJson_...` |
| M3b | depth guard `> MaxDepth - 2` (strict) | red: `CoreResultResponse_Depth63_...` |
| M4 | prefix check `OrdinalIgnoreCase` | red: `Route_UnknownCoreNames_AreUnknownOp("Core.status")` |
| M5 | registry lookup by `name.StartsWith(key)` | red: `("core.status ")`, `("core.status/x")` |
| M6 | registry comparer `OrdinalIgnoreCase` | red: `("core.Status")` |
| M7 | `DepthOf` string check removed | **survives** 97/97 (F2) |
| M8 | null-handler guard removed | **survives** 97/97 (F3) |
| M9 | `Messages.cs:155-156` preview RunId/Token parse removed | red: `PipeRequest_PreviewRequest_RunIdAndToken_RoundTrip` |
| M10 | `status` registry entry removed | red: 3 tests (`CoreOpNames_...`, `CoreStatus_CountsItself`, `CoreStatus_ReturnsOk...`) |
| M11 | lookup on `name.TrimEnd()` | red: `("core.status ")` |

After each mutant, the probe copy's files were restored and hash-checked against the snapshot (`restored=True`).

## Rails

Protocol stays netstandard2.0 with zero dependencies, and the edit is behaviour-only on invalid input (no field, key, `ExitCodes`, `ErrorCodes` or version change). The Core registry has no protocol path to the gate, the guard, a permit, `CommandInvoker`/`InvokeHotLoaded` or `core-reload` (probe counters 0). Handlers run unbracketed on transport threads, as CLAUDE.md allows for Core code; `StatusOp` reads only interlocked/volatile fields. No shim file, no PackageReference, no dialog.

## Carry-forward

- WP-1.8b: the base is sound. The ordinal registry plus the documented name rule match 1.8b's `IsValidCoreName`, and `StatusOp` uses the router's `op` argument, not the body (so 1.8b's `WithOp` body rewrite is belt-and-braces). Add the F1 TFM-independent filter test and the F3 null/throw-handler seam test while touching this area. With `IsValidCoreName` in place, the echoed op in "unknown op" is bounded to 69 chars on the HTTP path.
- H1 (live, after 1.8b): `core.status` over HTTP with the token returns the five keys and `ok:true`. Without the token: 401. `core.Status` / `core.reload` over the pipe: `unknown op` / shim shape refusal. The net48 overflow arm no longer needs a live check: it was runtime-proved here on .NET Framework 4.8.9363.0.

## Spec quality notes

- Section 6 N arithmetic counts test 1 (an extension of an existing loop) as a new case. The engineer's extra 100k-bracket test happens to restore N = 15.
- Section 9 says the net48 `OverflowException` arm is compile-verified only. A 40-line net48 console compiling the Protocol sources proves it at runtime in seconds. Future Protocol WPs should prescribe it, or a TFM-independent seam (F1).
- Section 6 test 3 says "extend" the audit-F2 test; a separate test is equivalent. Say "add" to avoid a false conformance finding.
