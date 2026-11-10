# WP-1.1 - Protocol v3 / contract 3 lockstep stub [mech]

## 1. Objective

Bump `ProtocolConstants.ContractVersion` 2 -> 3 and wire `Version` 1 -> 2, and add the additive Protocol v3 surface (envelope fields, `core.` op prefix, `CoreResultResponse`, two error/exit codes, `IHarnessAppEventSink`, `SubscribeAppEvents`, `InvokePython`, `PythonHostIdentity`) with stub-only kernel and no-op Core implementations, so the whole tree builds and the unit suite stays green with no behaviour change beyond the version numbers.

## 2. Plan items covered

Phase 1 item 1 (Protocol v3), the contract-3 lockstep part of item 10, and the Protocol/Core tests of item 13. Group solo. Token checking, `POST /core/{name}`, `PythonBridge`, `AppEventRelay` are NOT here (WP-1.2/1.5/1.6/1.8).

## 3. Analog

`src\RvtDevHarness.Protocol\Messages.cs` itself, via the contract-2 preview precedent (`Ops.Preview`, `PreviewRequest.FromPreviewRaw`, `PreviewResultResponse` with `FromRaw`/`WriteFields`, optional keys omitted when null as `PingResultResponse` does for `coreStatus`, `Messages.cs:565-575`), and `FakeHarnessKernel`'s "Preview (contract v2)" section in `TestFakes.cs:235` for how a new kernel member is faked.

## 4. Files

| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Protocol\Messages.cs` | modify | `Version`=2, `ContractVersion`=3, `Ops.CorePrefix`, `ErrorCodes.Unauthorized`/`PyHostUnavailable`, `PipeRequest.RunId`/`Token`, `RunId` on `RunResultResponse`/`ErrorResponse`, new `CoreResultResponse`, `PipeResponse.Parse` branch |
| `src\RvtDevHarness.Protocol\ExitCodes.cs` | modify | append `Unauthorized = 10`, `PyHostUnavailable = 11` |
| `src\RvtDevHarness.Protocol\HarnessContract.cs` | modify | add `IHarnessAppEventSink`, `PythonHostIdentity`; add 3 members to `IHarnessKernel` |
| `src\RvtDevHarness.Core\HarnessCore.cs` | modify | internal `AppEventSink` property returning a private no-op sink |
| `src\RvtDevHarness.Shim\KernelServices.cs` | modify | stub `SubscribeAppEvents`, `InvokePython`, `PythonHost` |
| `tests\RvtDevHarness.Tests.Unit\TestFakes.cs` | modify | `FakeHarnessKernel` implements the 3 new members (compile-forced: it is the only other `IHarnessKernel` implementer) |
| `tests\RvtDevHarness.Tests.Unit\MessagesTests.cs` | modify | all new tests (20 counted tests) |

7 files, one over the 6-file cap: `TestFakes.cs` is forced by the interface change and cannot be split off. `JsonCodec.cs` and `JsonCodecTests.cs` are NOT changed (see 5.1 rule 9). The unit csproj needs no change: `HarnessCore.cs` is already link-compiled (`Tests.Unit.csproj:70`) and no new source file is added.

Implementer / reader sweep (grep `: IHarnessKernel`, `: IHarnessCore`, `ContractVersion`, `ProtocolConstants.Version`, `"v"`; src, tests, samples, templates):
- `IHarnessKernel` implementers: `KernelServices` (table) and `FakeHarnessKernel` (table). No others in `tests\RvtDevHarness.Tests.Revit`, `samples\`, `templates\`.
- `IHarnessCore` implementers: `HarnessCore` (table) and `CoreTargetStub` (`tests\RvtDevHarness.Tests.HotLoadTarget\CoreTargetStub.cs:17`) - UNAFFECTED: this WP adds no member to `IHarnessCore`, and the stub reads `ProtocolConstants.ContractVersion` so it follows the bump.
- Readers of `ContractVersion`, all follow the constant and need no edit: `CoreHostLogic.CheckContract` (`CoreHostLogic.cs:307-316`), `CoreStatus.cs:57`, `HarnessCore.cs:34,54`, `CoreHost.cs:457`, tests `CoreHostLogicTests.cs:248-260`, `CoreRouterTests.cs:37,298`, `LoaderAlcTests.cs:173`, `LoaderNet48Tests.cs:146`, `MessagesTests.cs:350,367`.
- Readers of wire `Version`/`v`: `PipeServer.cs:169`, `HttpServer.cs:304`, `ShimConstants.cs:30` (all `> ProtocolConstants.Version`, follow the constant), `Messages.cs:93,131,209,249`, `MessagesTests.cs:13,18` (constant-based). No test asserts a literal `v`==1.

## 5. Prescribed changes

### 5.1 `Messages.cs`

1. `ProtocolConstants.Version`: `1` -> `2` (`Messages.cs:9`). `ContractVersion`: `2` -> `3` (`:16`); append to its doc list: `<para>3 = Protocol v3: core.* ops, runId/token envelope, IHarnessAppEventSink, InvokePython (agent-loop hardening, 2026-11).</para>`.
2. `Ops`: add `public const string CorePrefix = "core.";` with a summary saying ops starting with it are routed to the Core generically and are not permission inputs.
3. `ErrorCodes`: add `public const string Unauthorized = "unauthorized";` and `public const string PyHostUnavailable = "py-host-unavailable";`.
4. `PipeRequest` (`:91`): add `public string? RunId { get; set; }` and `public string? Token { get; set; }` (both default null). `ToJsonObject()` (`:99-107`) writes `obj["runId"] = RunId;` only `if (RunId != null)` and `obj["token"] = Token;` only `if (Token != null)`, so a request with neither encodes exactly like v1 plus `"v":2`; subclasses inherit this through `base.ToJsonObject()`. `Parse` (`:110-135`): in all three exits (RunRequest branch `:119`, Preview branch `:125`, bare `:129`) assign `RunId = GetString(raw, "runId")` and `Token = GetString(raw, "token")` on the result. Implement by capturing each branch's request in a local, setting the two properties, then returning it (do not touch `FromRaw`/`FromPreviewRaw` signatures). `GetString` already returns null for an absent or non-string key, so an old request decodes unchanged.
5. `RunResultResponse` (`:328`) and `ErrorResponse` (`:608`): add `public string? RunId { get; set; }`. `WriteFields` adds `obj["runId"] = RunId;` only when non-null; `FromRaw` reads `RunId = PipeRequest.GetString(raw, "runId")`.
6. New class in `Messages.cs`, after `RunResultResponse`:
```csharp
public class CoreResultResponse : PipeResponse
{
    public override string Type => ResponseTypes.Result;
    public string Op { get; set; } = string.Empty;   // full op, starts with Ops.CorePrefix
    public bool Ok { get; set; }
    public string Data { get; set; } = "null";       // raw JSON text of the payload
    protected override void WriteFields(Dictionary<string, object?> obj);
    internal static CoreResultResponse FromRaw(Dictionary<string, object?> raw);
}
```
   `WriteFields`: `obj["op"] = Op; obj["ok"] = Ok; obj["data"] = <Data parsed with JsonCodec.Parse(Data)>`. If `Data` is null/empty/whitespace write JSON null. If `JsonCodec.Parse` throws `FormatException` (including the depth cap, `JsonCodec.cs:26`), catch it, write `obj["ok"] = false; obj["data"] = null` - Encode never throws on bad Data. `FromRaw`: `Id`, `Op = GetString(raw,"op") ?? string.Empty`, `Ok = GetBool(raw,"ok",false)`, `Data = raw.TryGetValue("data", out var d) ? JsonCodec.Serialize(d) : "null"`.
7. `PipeResponse.Parse` result branch (`:296-299`): after the `Ops.Preview` line and before `return RunResultResponse.FromRaw(raw)`, insert `if (op != null && op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal)) return CoreResultResponse.FromRaw(raw);`. `System` is already imported.
8. Nothing in `PipeRequest.Parse` changes for `core.` ops beyond rule 4: they take the bare-request branch (the raw body reaches Core as `requestJson`).
9. Raw-JSON capability (checked in `JsonCodec.cs`): `Parse`/`Serialize` give a compact, order-preserving tree round trip (`Dictionary` insertion order; numbers `long` or `double` "R"; arrays `List<object?>`); there is no raw-passthrough. So `Data` round-trips byte-for-byte ONLY for compact, canonical input (no whitespace, integers without exponent, keys unique); otherwise it round-trips semantically. This is the specified behaviour; do not change `JsonCodec`.

### 5.2 `ExitCodes.cs`

Append after `CoreContractMismatch = 9` (`:34`), with doc summaries:
`public const int Unauthorized = 10;` (token missing or wrong) and `public const int PyHostUnavailable = 11;` (no Python host registered). Do not edit lines 7-34.

### 5.3 `HarnessContract.cs`

Add before `IHarnessKernel` (`:164`):
```csharp
public sealed class PythonHostIdentity
{
    public string ExtensionPath { get; set; } = string.Empty;
    public string Engine { get; set; } = string.Empty;          // e.g. "IronPython 3.4"
    public DateTime RegisteredAtUtc { get; set; }
}

public interface IHarnessAppEventSink
{
    void OnDocumentOpened(object document);
    void OnDocumentClosing(object document);
    void OnDocumentChanged(object document, object eventArgs);
    bool WantsIdle { get; }
    void OnIdle(int budgetMs);
}
```
All parameters are `object` (Protocol stays Revit-free; the receiver casts). Doc comments: sink methods run on the Revit UI thread, must not throw out, and must not retain the arguments. Add to `IHarnessKernel` after `Log` (`:229`):
```csharp
IDisposable SubscribeAppEvents(IHarnessAppEventSink sink);
string InvokePython(string op, string requestJson, string? runId, long timeoutMs);
PythonHostIdentity? PythonHost { get; }
```
Evidence for the shapes: kernel methods return typed results or wire objects (`InvokeHotLoaded` -> `HotLoadOutcome`, `Dispatch` -> `PipeResponse`, `FormatResult` -> `string`); `InvokePython` returns the host's RESPONSE JSON string (plan item 6: the registered delegate "takes op, request JSON and runId, and returns response JSON"), so the kernel does not re-parse it. `PythonHost` is the "identity surfaced for status" (null = no host). Doc: `InvokePython` never throws and returns an `ErrorResponse` JSON on any failure; `SubscribeAppEvents` returns a registration whose `Dispose` is idempotent and unsubscribes. `IHarnessCore` is NOT changed.

### 5.4 `HarnessCore.cs`

`ContractVersion` already returns the constant (`:34`), so it declares 3 with no edit. Add after the `_kernel` field (`:31`): `internal IHarnessAppEventSink AppEventSink { get; } = new NoOpAppEventSink();` and, at the end of the class, `private sealed class NoOpAppEventSink : IHarnessAppEventSink` with empty bodies, `WantsIdle => false`. `Start` and `Stop` are untouched (no subscription yet; WP-1.6 wires it). No new Core file.

### 5.5 `KernelServices.cs`

Add three members after `Log` (`:505-541`), `using System;` already present:
1. `public IDisposable SubscribeAppEvents(IHarnessAppEventSink sink) => NoOpRegistration.Instance;` with a private nested `sealed class NoOpRegistration : IDisposable` (static `Instance`, empty `Dispose`). A null `sink` is accepted (returns the same no-op); never throws.
2. `public string InvokePython(string op, string requestJson, string? runId, long timeoutMs)` returns `new ErrorResponse { Code = ErrorCodes.PyHostUnavailable, Message = "no Python host is registered", RunId = runId }.Encode();`. No logging of `requestJson`.
3. `public PythonHostIdentity? PythonHost => null;`.
No other `KernelServices` line changes; no protocol path, `ShimApp` line or transport calls these.

### 5.6 `TestFakes.cs`

In `FakeHarnessKernel` add a "Protocol v3 (contract v3)" section: `public List<IHarnessAppEventSink> Subscribed { get; } = new List<IHarnessAppEventSink>();` and `SubscribeAppEvents(...)` records the sink and returns a no-op disposable; `public string InvokePythonResult { get; set; }` defaulting to the same `PyHostUnavailable` `ErrorResponse` JSON, `InvokePython` records `LastPythonOp`/`LastPythonRunId` and returns it; `public PythonHostIdentity? PythonHost { get; set; }`. Match the surrounding style (`TestFakes.cs:235` onward).

## 6. Tests (all in `MessagesTests.cs`; N = 20 new counted tests; NUnit as in the file)

Red rule: with tests written first against the unmodified tree they fail to compile (missing members); the behaviour reds are named per test.
1. `PipeRequest_V1ShapedJson_WithoutRunIdOrToken_StillDecodes` `[TestCase]` x4 (ping, run, query, preview bodies with `"v":1`, no runId/token): `Parse` succeeds, `V == 1`, `RunId` and `Token` null, other fields as before. Red: `RunId` does not exist.
2. `PipeRequest_RunIdAndToken_RoundTrip` `[TestCase]` x2 (bare `PipeRequest`, `RunRequest`): encode then `Parse` returns the same `RunId`/`Token`.
3. `PipeRequest_Defaults_VIsTwo_ContractIsThree` (x1): `new PipeRequest().V == 2`, `ProtocolConstants.Version == 2`, `ContractVersion == 3`, `new HarnessCore().ContractVersion == 3`. Red: 1/2/2.
4. `PipeRequest_WithNoRunIdOrToken_EncodeOmitsBothKeys` (x1): encoded JSON contains neither `"runId"` nor `"token"`.
5. `RunResultResponse_RunId_RoundTripsAndIsOmittedWhenNull` `[TestCase]` x2 (`"r-1"`, null): non-null parses back; null leaves no `runId` key and parses to null.
6. `ErrorResponse_RunId_RoundTrips` (x1).
7. Extend the existing `ErrorResponse_RoundTrips_ForEveryCode` cases (`:151-158`) with `ErrorCodes.Unauthorized` and `ErrorCodes.PyHostUnavailable` (+2 counted tests).
8. `ExitCodes_ZeroToNine_AreUnchanged_AndTenElevenArePresent` (x1): Ok=0, Failure=1, NoRevit=2, NoShimPipe=3, ShimStale=4, BusyOrTimeout=5, StaleImplLoad=6, UsageOrConfig=7, GateClosed=8, CoreContractMismatch=9, Unauthorized=10, PyHostUnavailable=11; `Ops.CorePrefix == "core."`; the literals `"unauthorized"` and `"py-host-unavailable"`.
9. `CoreResultResponse_CompactData_RoundTripsByteForByte`: `Data = {"a":1,"b":[true,null,"x"],"c":{"d":2.5}}`; encode, `PipeResponse.Parse` returns `CoreResultResponse`, `Op`/`Ok`/`Id` equal, `Data` string-equals the input.
10. `CoreResultResponse_PrettyData_RoundTripsSemanticallyNotByteForByte`: input with whitespace parses back to the compact form (documents rule 9).
11. `CoreResultResponse_NullOrEmptyData_EncodesJsonNull`.
12. `CoreResultResponse_InvalidDataJson_EncodesOkFalseAndNullData_DoesNotThrow`.
13. `PipeResponseParse_ResultWithNonCoreOp_StillRunResultResponse`: `op:"run"` and `op:"query"` parse to `RunResultResponse`; `op:"core.status"` to `CoreResultResponse`.
14. `HarnessCore_AppEventSink_IsNoOp`: `new HarnessCore().AppEventSink` has `WantsIdle == false`; all four callbacks with `new object()` do not throw.
Count: 4+2+1+1+2+1+2+1+1+1+1+1+1+1 = 20 (corrected 2026-11-09: the original line said 21).

## 7. Verification

Run in order from `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; pwsh, `$env:` for variables.
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and again with `-c "Debug R25"` -> each `0 Warning(s)`, `0 Error(s)`.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> 0 errors.
3. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug` and `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` -> 0 errors (neither is edited; they consume Protocol).
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`, total `1061` (baseline 1041 + 20). Filtered: `-filter "FullyQualifiedName~MessagesTests"` -> `Failed: 0`.
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds.
6. `git diff --stat -- <the 7 table paths>` lists exactly those paths.

NOTE for the orchestrator/engineer: after this WP a Core built from this branch reports contract 3 and fails `reload-core` against the INSTALLED shim (contract 2) with exit 9 (`CoreHostLogic.CheckContract`, `CoreHostLogic.cs:307-316`), and a CLI built from it sends `v:2`, which the installed shim refuses (`PipeServer.cs:169-176`, `HttpServer.cs:304-310`: `ErrorCodes.Version`, mapped to exit 7 by `PipeClient.cs:157-158`). Nobody runs `reload-core`, `install-shim`, `install-mcp` or deploys the CLI until the H1 restart checkpoint.

## 8. Boundaries

- Do not change: `JsonCodec.cs`, any `IHarnessCore` member, `CoreHostLogic.cs`, `PipeServer.cs`, `HttpServer.cs`, `ShimConstants.cs`, `PipeClient.cs`, `HarnessToolResult.cs`, any CLI/Mcp file, `Tests.HotLoadTarget`, csproj files. Do not renumber or edit `ExitCodes` 0-9. No new `PackageReference`; Protocol stays netstandard2.0, zero-dependency, hand-rolled codec; Shim stays zero-dependency; no dialogs in shim code.
- Version-bump behaviour (no new handling is added; each existing check is quoted):
  - Old client (wire `v:1`) -> new shim (`Version` 2): `if (request.V > ProtocolConstants.Version)` (`PipeServer.cs:169`, `HttpServer.cs:304`) is false for 1, so it is served; a missing `v` defaults to `Version` (`Messages.cs:131`).
  - New client (`v:2`) -> old shim (`Version` 1): refused with `ErrorCodes.Version`, message `"server v1"`, CLI exit 7.
  - Any `v` > 2 -> new shim: same `version` refusal.
  - Core with contract 2 -> new shim, or contract 3 -> old shim: `CheckContract` returns `core built against contract vN, shim has vM...`; `ErrorCodes.ContractMismatch`; exit 9 (`PipeClient.cs:161-164`). Applies to `reload-core` and to `last-core.json` autoload (hash-verified first, then contract-checked at `CoreHost.cs:457`).
  - CLI/Mcp consumers of the new codes are NOT updated: `PipeClient.MapErrorExitCode` (`:149-172`) sends `unauthorized`/`py-host-unavailable` to the `default` -> `ExitCodes.Failure`, and `HarnessToolResult.ExitNameFor` returns `"Unknown"` for 10/11. Both are carry-forwards for WP-1.3 (CLI/Mcp), recorded here so the auditor does not fail this WP for them.
- CLAUDE.md rails touching this WP, quoted: "`src\RvtDevHarness.Protocol` - netstandard2.0, zero dependencies, hand-rolled `JsonCodec` ... Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`." / "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)" / "a **Protocol** change also needs a shim reinstall (the contract-version rule: shim and core must agree on `ProtocolConstants.ContractVersion`, checked at `reload-core` time, exit 9 on mismatch)" / "no protocol path opens the gate or lifts the guard".
- Threat model for this change: (a) `token` is parsed and carried only; nothing reads, logs or enforces it here (WP-1.2), so no auth claim may be made; the stub must not log `requestJson` (it may later hold a token). (b) `InvokePython` and `SubscribeAppEvents` are kernel interface members only: no op string, route, pipe or HTTP path reaches them, and the stubs open nothing. (c) `core.` prefix: parsing is case-sensitive ordinal; `Core.x`/`CORE.x` are NOT core ops and fall to the `RunResultResponse` branch on parse; no route exists yet so no request can use it. (d) Every `PipeRequest.Parse` exit (run/query/eval/core-reload, preview, bare ping/preview-clear/`core.*`) sets `RunId`/`Token` via the same assignment, so no variant drops them. (e) Both transports (pipe, HTTP) share the unchanged `V` check, so both treat the bump identically.
- Sibling WPs: none concurrent. Later: WP-1.2 (`PipeServer`, `HttpServer`, `HttpRouting`, `ShimApp`), 1.4, 1.7, 1.5/1.6 (`KernelServices` again), 1.8 (`CoreRouter`). Do not use `git stash`, `git reset`, `git checkout --`, `git clean`; on MSB3027/MSB3021 retry once; use `--no-build` for repeat test runs.

## 9. Done

- `git diff --name-only -- <7 table paths>` shows all 7 and the diff touches nothing else in those paths beyond 5.1-5.6.
- Constants: `ProtocolConstants.Version == 2`, `ContractVersion == 3`, `Ops.CorePrefix == "core."`, error codes `"unauthorized"`/`"py-host-unavailable"`, exit codes 10/11 appended with 0-9 byte-identical (tests 3, 8).
- A v1-shaped request without `runId`/`token` decodes; new fields round-trip; null fields are omitted from the wire (tests 1, 2, 4, 5, 6).
- `CoreResultResponse` behaves per 5.1 rules 6-9 (tests 9-13).
- `IHarnessKernel` has exactly the three new members with the 5.3 signatures; `IHarnessCore` unchanged; `KernelServices` stubs return `PyHostUnavailable` JSON / no-op disposable / null; `HarnessCore.AppEventSink` is a no-op.
- All 7.1-7.5 commands pass with the stated observations (unit total 1061, `Failed: 0`).
- Live behaviour (reload-core exit 9 against the installed shim, v2 client refused by the old shim) is NOT verified live; it is deferred to H1.

## 10. Research gaps

none
