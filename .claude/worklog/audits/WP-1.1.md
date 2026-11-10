# Audit WP-1.1 - Protocol v3 / contract 3 lockstep stub [mech]

VERDICT: PASS

No blocker or major. 3 minor, 7 notes. Every prescribed rule in spec 5.1-5.6 is present as written, wire compatibility with the base commit is proven by running both codecs, all builds are clean, and the unit suite is green at 1061. The most important finding is F1: `CoreResultResponse.Encode` throws on an out-of-range number in `Data`, so the spec's "Encode never throws on bad Data" promise is false. Nothing produces a `CoreResultResponse` yet, so no wire request can reach it today. It must be fixed before WP-1.8 adds a producer.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor (fix before WP-1.8) | src/RvtDevHarness.Protocol/Messages.cs:433-450 | `CoreResultResponse.WriteFields` catches only `FormatException`, as the spec says. An out-of-range number still makes `Encode` throw, which breaks the spec 5.1 rule 6 promise and the in-code comment "Encode must never throw". On net48, `JsonCodec.Parse` throws `OverflowException` (`double.Parse`, JsonCodec.cs:497/505), which the catch misses. On net8, `Parse` returns +/-Infinity, and the outer `JsonCodec.Serialize` then throws `FormatException` ("Cannot serialize NaN or Infinity"). That throw happens outside the try. | Probe: `Data="1e999"`, `"-1e999"` or 400 nines. net8 -> `THROW System.FormatException: Cannot serialize NaN or Infinity as JSON.` net48 (the shim/Revit 2024 runtime) -> `THROW System.OverflowException: Value was either too large or too small for a Double.` Not reachable from the wire today: no route, Core or kernel code constructs a `CoreResultResponse` (grep). Once WP-1.8 lets a Core handler echo caller data into `Data`, a request carrying `1e999` would throw out of `Encode` on the transport thread. | Widen the catch to `catch (Exception ex) when (ex is FormatException \|\| ex is OverflowException)`. Validate after parsing (walk the tree, or `JsonCodec.Serialize(data)` inside the try) so that a non-finite double also takes the `ok=false, data=null` path. Add `"1e999"` and `new string('9',400)` to test 12's inputs. |
| F2 | minor | tests/RvtDevHarness.Tests.Unit/MessagesTests.cs:640-654 | No test covers the Preview branch of `PipeRequest.Parse` setting RunId/Token. That is threat-model item (d), "no variant drops them". Test 2 covers bare and RunRequest only, and test 1's preview case asserts null, which also holds if the assignment is missing. | Reasoned: deleting Messages.cs:155-156 leaves all 20 new tests green. The probe confirms the current code is correct for all 3 exits (see Probes). | Add `[TestCase]` "preview" to test 2, building a `PreviewRequest { RunId, Token }`. |
| F3 | minor | tests/RvtDevHarness.Tests.Unit/MessagesTests.cs:776-788 (test 12), :757-772 (test 11) | The loops do not always name the failing input. Test 12 has no message on `DoesNotThrow` or on either assert. Test 11 labels 2 of its 4 asserts. | A failure in the depth-cap input would report only "Expected: False But was: True" with no input named. | Pass `"input [" + label + "]"` to every assert, or turn the inputs into `[TestCase]`/`[TestCaseSource]`. |
| F4 | note (carry-forward WP-1.2) | src/RvtDevHarness.Shim/PipeServer.cs:156; src/RvtDevHarness.Shim/HttpServer.cs:269 | Existing logging writes the whole raw request to shim.log and the CLEF: `ShimLog.Debug($"PipeServer request: {requestLine}")` and `ShimLog.Debug("HttpServer request: " + method + " " + path + " " + body)`. `ShimLog.Debug` is unconditional (ShimLog.cs:82, 96-115: no level filter, "Always on"). | Once any client sends `"token"`, it lands in plain text in `%LOCALAPPDATA%\RvtDevHarness` logs. This WP sends no token, so nothing leaks today. Response logging (HttpServer.cs:321) is clean because no response type carries Token. The `malformed request: ex.Message` path does not echo the token (probe). | WP-1.2: before logging, redact the `token` value from the raw line or body (or log only op/id/runId). Do it in both transports, alongside token enforcement. |
| F5 | note | Messages.cs:433-450 + JsonCodec.cs:26 | Data nested exactly 64 levels deep encodes `ok=true`, but the frame is then 65 deep and the receiver's `PipeResponse.Parse` refuses it. | Probe: `"["x64+"]"x64` -> enc ok=true -> `PARSE-THROW FormatException: JSON nesting deeper than 64`. The CLI catches it as "Malformed response" (exit 5). Depth 65 and above correctly gives `ok=false`. | Optional: in WriteFields, refuse Data deeper than `MaxDepth-1`. |
| F6 | note | Messages.cs:333 | New wire behaviour on net8: a `core.*` result whose `data` holds `1e999` now throws `FormatException` in `PipeResponse.Parse`, from `FromRaw` -> `Serialize(Infinity)`. Before this WP the same frame parsed as a RunResultResponse that ignored `data`. | It stays inside the documented `FormatException` contract, and PipeClient.cs:112 and HttpTransport.cs:56/99 catch it (exit 5). On net48, both base and new throw `OverflowException` for any huge number in any frame. That is pre-existing JsonCodec behaviour, and CoreHost/PipeServer catch `Exception`. | None for this WP. JsonCodec hardening is out of scope (spec 8). |
| F7 | note | Messages.cs:162 | A request with no `"v"` now decodes as V=2 (it was 1), because the default follows the constant. | Probe: `{"op":"ping","id":"nov"}` -> V=2 (base: V=1). It is still served (`2 > 2` is false). | None. Matches spec 8 ("a missing `v` defaults to `Version`"). |
| F8 | note | Messages.cs:146,155,166 | A duplicate `runId` key: last wins. A lone-surrogate token is carried through unchanged. Non-string runId/token (number, object, array, bool, null) decode to null and never throw. | Probes ODD 1-3 and 9 on net8 and net48. | None. |
| F9 | note (carry-forward WP-1.2) | src/RvtDevHarness.Shim/ShimLog.cs:15,156 | The CLEF already has a `RunId` property that holds the shim's per-session id. The protocol `runId` (per agent run) shares the name. | Ambiguous once WP-1.2 logs the request runId. | Log the protocol field under a different CLEF key, e.g. `AgentRunId`. |
| F10 | note | git status | During the audit another agent added an untracked file, `.claude/worklog/research/RS-10-assembly-name-and-loader-facts.md`. Tracked-file state is unchanged from the start of the audit. | Compare of status before and after: only that `??` line differs. | None. |

## Conformance (checks 1, 4)

- `git diff --stat d779eb9`: exactly the 7 table files, `7 files changed, 460 insertions(+), 6 deletions(-)`. That matches the engineer. `git status --short` shows exactly those 7 tracked files as ` M`. The read of the full diff found nothing outside spec 5.1-5.6.
- 5.1 rule 1: `Version = 2`, `ContractVersion = 3`, doc para added verbatim (Messages.cs:9,15,17). Rule 2: `CorePrefix = "core."` with a not-a-permission-input summary (:47-49). Rule 3: both error codes added (:92,:95). Rule 4: `RunId`/`Token` properties; `ToJsonObject` writes them only when non-null (:124-131); Parse sets both in all 3 exits via locals (:145-147 run/query/eval/core-reload, :154-156 preview, :160-167 bare ping/preview-clear/core.*/unknown). `FromRaw`/`FromPreviewRaw` signatures untouched. Rule 5: RunResultResponse (:379,:391-394,:410) and ErrorResponse (:711,:718-721,:732). Rule 6: `CoreResultResponse` matches the prescribed shape; FromRaw reads Id/Op/Ok/Data as specified. Rule 7: branch at :333, after Preview and before RunResult, ordinal. Rules 8/9: no other Parse change; JsonCodec.cs is not in the diff.
- 5.2: ExitCodes.cs diff is append-only after line 34; lines 7-34 are byte-identical (no `-` lines in the hunk).
- 5.3: `PythonHostIdentity` and `IHarnessAppEventSink` added before `IHarnessKernel` with all-`object` params and the required doc rules. The 3 members are added after `Log`, with signatures exactly as specified. `IHarnessCore` has no hunk.
- 5.4: `internal IHarnessAppEventSink AppEventSink { get; } = new NoOpAppEventSink();` plus a private sealed no-op (`WantsIdle => false`). Start/Stop untouched.
- 5.5: `SubscribeAppEvents` returns the static `NoOpRegistration.Instance` and holds no sink reference; a null sink is fine. `InvokePython` is a pure expression returning the PyHostUnavailable ErrorResponse JSON with `RunId = runId`. It logs nothing and does not read `requestJson`. `PythonHost => null`.
- 5.6: FakeHarnessKernel section matches (Subscribed list, InvokePythonResult default, LastPythonOp/RunId, settable PythonHost).
- Rails: grep finds no caller of `SubscribeAppEvents`/`InvokePython`/`PythonHost`/`AppEventSink`/`CoreResultResponse` in src apart from the declarations. No route, op or transport reaches them. No gate or guard member was touched. `CoreRouter.Route` (CoreRouter.cs:45-68) uses exact ordinal matches, so a `core.*` request op gets "unknown op". The Shim and Protocol csproj diffs are empty: no PackageReference, and Protocol stays netstandard2.0 with zero dependencies. The diff contains no `TaskDialog` or `MessageBox`. Token: no response type carries it; no ToString override (probe: `ToString` = type name); the only exposure is the existing raw-line logging in F4.
- `core.` collision check: Ops literals are ping, run, query, eval, core-reload, preview, preview-clear. None starts with `core.` (`core-reload` uses a hyphen; probe: a `core-reload` result is still a RunResultResponse). Ops the Core and kernel emit in result responses: RunHandler.cs:106 (op = run/query/eval only, gated by CoreRouter's exact matches), PreviewHandler.cs:102 (`preview-clear`), CoreHost.cs:549 (`core-reload`). No collision. A grep for `"core.`/`"Core.` in *.cs finds only test literals.

## Reproduced verification (check 6; run sequentially by the auditor)

```
=== shimR24 ===  (Debug R24, -p:SkipAddinDeploy=true)
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== shimR25 ===  (Debug R25, -p:SkipAddinDeploy=true)
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== coreR24 ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== coreR25 ===
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== mcp === (Debug)
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== cli === (Debug)
Build succeeded.
    0 Warning(s)
    0 Error(s)
=== unit === scripts\run-unit-tests.ps1
Passed!  - Failed:     0, Passed:  1061, Skipped:     0, Total:  1061, Duration: 56 s - RvtDevHarness.Tests.Unit.dll (net8.0)
=== unitMsg === -filter "FullyQualifiedName~MessagesTests"
Passed!  - Failed:     0, Passed:    60, Skipped:     0, Total:    60, Duration: 45 ms - RvtDevHarness.Tests.Unit.dll (net8.0)
=== revit === Tests.Revit Debug R24 (build only)
Build succeeded.
    0 Warning(s)
    0 Error(s)
```
Every step exited 0, with no MSB3027/MSB3021. The unit run also printed the pre-existing console noise `McpAuditLog: failed to write a line.` and `"harness_status" completed. IsError = True.` (from existing MCP tests, not this WP).

## Probes (check 2, 3)

Scratch console `%TEMP%\wp11audit\probe-{base,new}`, multi-targeted net8.0 and net48, compiling the Protocol sources directly. The base sources come from `git archive d779eb9 src/RvtDevHarness.Protocol | tar -x`; the new sources are the working tree. No repo file was edited and no repo project was built for probes.

**Wire compatibility (base vs new, both TFMs, identical results on net8 and net48):**
- v1-shaped requests without runId/token for ping, run (with unknown nested `extra` key), query, eval, preview (label/append), preview-clear, core-reload, and run with `unknownKey`/`runIdX`. Each decodes to the same type and the same field values. The only difference is the two new properties, both `<null>`. The re-encoded JSON is byte-identical to base, e.g. `{"v":1,"op":"preview-clear","id":"f"}`. Unknown keys are still ignored.
- New objects built without runId/token encode differently only in `"v":2`. Example: `{"v":2,"op":"run","id":"n2","assemblyPath":"a.dll","fullClassName":"T","timeoutMs":120000}` vs base `{"v":1,...}` with the same remainder. Same for PipeRequest and PreviewRequest. RunResult and Error encodings are byte-identical to base.
- Response parse for run, core-reload, op absent, op null and error is identical to base, apart from `RunId=<null>`. `op:"core.x"` now gives a CoreResultResponse (intended).

**Parse exits set RunId/Token** (`runId:"R", token:"T"`): run, query, eval, core-reload -> RunRequest R/T; preview -> PreviewRequest R/T; ping-shaped bare, preview-clear, core.x -> PipeRequest R/T. Re-encode puts `runId`,`token` after `id`.

**Non-string runId/token:** number/object, null/array and bool/double all give null/null, no throw, and the keys are omitted on re-encode. In responses, `runId:7` and `runId:{...}` give null.

**CoreResultResponse.Encode, Data hostile inputs (same on both TFMs unless noted):**
- null, "", "   ", "\t\n", "null" -> `"data":null`, ok stays true. Back-parse Data == `"null"`.
- `1`, `"s"`, `[1,2]`, `true`, `0.1` -> round-trip. `-0` -> `0`. `123456789012345678901234567890` -> `1.2345678901234568E+29`. `1e308` -> `1E+308`.
- `{not json`, `{"a":1} x`, `"\uZZZZ"`, depth 65, 100000 `[` -> `ok:false,"data":null`, no throw.
- Depth exactly 64 -> encodes ok=true; back-parse throws FormatException (F5).
- Duplicate keys `{"a":1,"a":2}` -> `{"a":2}`. Lone surrogates `"\ud800"` -> carried as a raw lone char, no throw. `\u0000` -> round-trips.
- **`1e999`, `-1e999`, 400 nines -> THROW** (net8 FormatException from Serialize; net48 OverflowException from Parse). See F1.

**PipeResponse.Parse:** `data` absent -> "null"; null -> "null"; `42` -> "42"; `[1,{"a":"b"}]` round-trips; `ok:"yes"` -> Ok=false; `op:"core."` -> Core; `op:"CORE.x"`/`"Core.status"` -> RunResult (case-sensitive ordinal); `op:5` -> RunResult with Op=run; `core.x` with `data:1e999` -> throws (F6).

**Token in error text:** a truncated request containing `"token":"SECRETTOK"` gives the message `Unexpected end of input at position 43.` (token not echoed).

## Test quality (check 5)

- Count matches spec 6: 4+2+1+1+2+1+2+1+1+1+1+1+1+1 = 20. MessagesTests now runs 60 (base 40).
- Red by reasoning against the diff:
  - Test 3 fails on base (V==1, contract 2).
  - Test 4 fails if ToJsonObject writes runId/token unconditionally (`"runId":null` would appear).
  - Test 5 (null case) fails the same way for RunResultResponse.
  - Test 13 fails without the :333 branch (`core.status` -> RunResultResponse). Its `Core.status` line pins ordinal case-sensitivity.
  - Test 12 fails if the catch is removed (the `{not json` input throws).
  - Test 9 fails if Data were written as a string instead of parsed (it would come back quoted).
  - Test 2 fails if the run or bare branch drops the assignment. The preview branch is not covered (F2).
  - Test 1 cannot detect a missing assignment (null either way). It does pin v1 decode.
- No test writes files or touches `%LOCALAPPDATA%\RvtDevHarness`. The tests are pure in-memory codec calls plus `new HarnessCore()`.
- Declared deviations (bool pair in test 2, loops in 11/12, extra asserts in 1/13, `new HarnessCore()` in 3) are harmless. The loops lack per-input labels (F3).

## Version-bump consequences (check 7), quoted from code

- v1 client -> new shim, served: PipeServer.cs:169 `if (request.V > ProtocolConstants.Version)` and HttpServer.cs:304 `if (parsed.V > ProtocolConstants.Version)` are false for 1. `ShimConstants.PipeProtocolVersion = ProtocolConstants.Version` (ShimConstants.cs:30) follows.
- v>2 -> new shim: the same check is true -> `ErrorCodes.Version`, `"server v" + ProtocolConstants.Version`. PipeClient.cs `case ErrorCodes.Version: return ExitCodes.UsageOrConfig;` (exit 7).
- Contract mismatch: CoreHostLogic.cs:306-316 `if (coreContractVersion == ProtocolConstants.ContractVersion) return null; return "core built against contract v" + ... + " — reinstall shim";` is called at CoreHost.cs:456. PipeClient `case ErrorCodes.ContractMismatch: return ExitCodes.CoreContractMismatch;` (exit 9).
- Not listed by the spec, but harmless or already covered:
  - HTTP `GET /ping` carries no body and bypasses the `v` check (HttpTransport.cs:42), so a new CLI can still ping an old shim over HTTP. A pipe ping from a new CLI to an old shim is refused with `version` before the ping branch (PipeServer.cs:169 precedes :180).
  - `install-mcp` from this branch deploys an MCP exe whose every POST verb returns exit 7 against the installed v1 shim. That is covered by the spec's "nobody runs install-mcp until H1".
  - `ProtocolBinderLogic` is unaffected: the assembly version stays pinned at 1.0.0.0 (csproj unchanged).
  - No consumers in `templates\` or `samples\` (grep for ContractVersion/ProtocolConstants/IHarnessKernel/`"v":1` finds none there).
  - `CoreTargetStub` follows the constant.

## Carry-forward

- **WP-1.2 (token handling/logging):**
  - Redact `token` before PipeServer.cs:156 and HttpServer.cs:269 log the raw line or body (F4).
  - Never put Token in any response or ErrorResponse message.
  - Disambiguate the CLEF `RunId` vs the protocol runId (F9).
  - Compare tokens in constant time.
  - `Token` is currently set on every request type, including ping. Decide whether ping is token-exempt.
- **WP-1.3 (CLI mapping):**
  - `PipeClient.MapErrorExitCode` sends `unauthorized`/`py-host-unavailable` to `default` -> 1. Map them to 10/11.
  - `HarnessToolResult.ExitNameFor` returns "Unknown" for 10/11.
  - Update the MCP server instructions' exit-code list.
  - The CLI must start sending runId/token. Because of F4, do this only after WP-1.2's redaction lands.
- **WP-1.8 (`POST /core/{name}` route):**
  - Fix F1 before any Core handler fills `CoreResultResponse.Data` from caller data.
  - Bound Data depth to MaxDepth-1 (F5).
  - Keep `core.` routing ordinal and case-sensitive.
  - The URL-derived op must be the one that is checked for the `core.` prefix, never the body's (HttpServer.cs:302 precedent).
- **WP-1.5/1.6 (KernelServices again):** the real `SubscribeAppEvents` must return an idempotent Dispose and must not keep the sink reachable after Dispose. `InvokePython` must keep the "no logging of requestJson" rule and the never-throws contract (catch everything, return ErrorResponse JSON).

## Spec quality notes

- SQ1: rule 6 prescribes `catch FormatException` and also promises "Encode never throws on bad Data". Those two statements contradict each other for out-of-range numbers on both runtimes (net48 OverflowException in Parse; net8 Infinity -> FormatException in Serialize, outside the try). The spec's own research claim in rule 9 ("numbers `long` or `double` 'R'") missed this. The engineer followed the mechanism as written, so this is recorded as minor F1 against the spec, not the engineer.
- SQ2: test 2 prescribes x2 (bare, RunRequest) while threat-model (d) asserts that all three Parse exits set the fields. A preview case was needed (F2).
- SQ3: spec 8 says a v2 client against an old shim gets exit 7. True for POST verbs. HTTP GET /ping is not version-checked, so `status` over HTTP still works across versions. Worth stating, so H1 does not misread a successful ping as a compatible shim.
