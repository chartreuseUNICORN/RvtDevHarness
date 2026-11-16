# WP-1.8a - Core-routed `core.*` handler registry + `CoreResultResponse.Encode` hardening [sec]

Split note: plan item 1 / WP-1.8 needs 9 files, over the 6-file cap, so it is WP-1.8a (Protocol hardening + Core registry, NO shim file) and WP-1.8b (`WP-1.8b.md`: HTTP route, shim router check, pipe forwarding test). 1.8a lands FIRST; it changes nothing reachable from the wire until 1.8b routes `core.*` to the Core.

## 1. Objective
Give the Core a `core.<name>` handler registry (one built-in, `core.status`) and make `CoreResultResponse.Encode` unable to throw or emit a frame the receiver cannot parse, so future Core features need no shim change.

## 2. Plan items covered
Phase 1 item 1, third bullet group ("A new generic Core-routed op namespace ... After this, future Core features need no shim change"), Core half; WP-1.1 audit F1 ("fix before WP-1.8"), F5, and the F2/F3 test gaps; WP-1.1 audit carry-forward: "Keep `core.` routing ordinal and case-sensitive". `Ops.CorePrefix = "core."` and `CoreResultResponse` already exist (WP-1.1, `Messages.cs:49`, `:421`).

## 3. Analog
`src\RvtDevHarness.Core\CoreRouter.cs` for the routing branch (ordinal `string.Equals`, whole of `Route` in one try/catch returning `ErrorResponse`); `RunHandler.Handle` (`CoreRouter.cs:49`) for the handler-returns-`PipeResponse` convention; tests follow `tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs` (`StartedCore(new FakeHarnessKernel())`, `core.HandleRequest(op, body, null)`).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Protocol\Messages.cs` | modify | `CoreResultResponse.WriteFields` hardened (the ONE permitted Protocol edit) |
| `src\RvtDevHarness.Core\CoreRouter.cs` | modify | `core.*` branch + handler registry + built-in `status` |
| `tests\RvtDevHarness.Tests.Unit\MessagesTests.cs` | modify | test 12 inputs + labels; F2 preview case; depth-63 round-trip |
| `tests\RvtDevHarness.Tests.Unit\CoreRouterTests.cs` | modify | registry / `core.status` / unknown-name tests |

Construction sites: `new CoreRouter(` only `HarnessCore.cs:55` (src); none in tests (tests go through `HarnessCore`). The ctor signature `CoreRouter(IHarnessKernel kernel, CoreStatus status)` is unchanged, so no site changes. `new CoreStatus()` exists at `HarnessCore.cs:23` (default ctor). `CoreRouter.cs` is already link-compiled (`RvtDevHarness.Tests.Unit.csproj`, `Linked\CoreRouter.cs`), so its `internal` members are test-visible; no csproj edit.

## 5. Prescribed changes

### 5.1 `Messages.cs` - `CoreResultResponse.WriteFields` (`Messages.cs:433-453`)
Current: `try { data = JsonCodec.Parse(Data); } catch (FormatException) { obj["ok"] = false; data = null; }`. Audit F1: net48 `Parse` throws `OverflowException` for `1e999`/400 nines (`double.Parse`); net8 returns +/-Infinity and the later `JsonCodec.Serialize` throws `FormatException` OUTSIDE this try (`JsonCodec.cs:90`). Audit F5: Data nested exactly 64 deep encodes ok=true, but inside the envelope it is 65 deep and the receiver's `PipeResponse.Parse` refuses it (`JsonCodec.MaxDepth = 64`, `JsonCodec.cs:26`).
Replace the try body/catch with, in this order:
1. `data = JsonCodec.Parse(Data);`
2. `if (DepthOf(data) > JsonCodec.MaxDepth - 1) throw new FormatException("data nested too deeply");`
3. `JsonCodec.Serialize(data);` (result discarded; surfaces non-finite numbers on net8 here, inside the try).
4. `catch (Exception ex) when (ex is FormatException || ex is OverflowException) { obj["ok"] = false; data = null; }` - other exception types are NOT swallowed; do not widen to `catch (Exception)`.
Add `private static int DepthOf(object? v)`: `string` and other scalars -> 0 (test `string` BEFORE `IEnumerable`); `IDictionary<string, object?>` -> `1 + max(DepthOf(child))` (no children -> 1); any other `System.Collections.IEnumerable` -> `1 + max(DepthOf(item))`. Recursion is bounded because `Parse` already refused nesting > `MaxDepth` (64).
Behaviour: valid Data (depth <= 63, finite numbers) encodes exactly as before - no wire change; depth >= 64, `1e999`, `-1e999`, 400 nines, `{not json`, trailing garbage -> `"ok":false,"data":null`; `Encode` never throws for any `Data` string. `ProtocolConstants.Version` (2) and `ContractVersion` (3) are NOT bumped: no field, key or valid-input behaviour changes (behaviour-only fix on invalid input), so a Core built against contract 3 and the shim interoperate unchanged. No `ExitCodes`/`ErrorCodes` edit.

### 5.2 `CoreRouter.cs`
1. Add `private readonly Dictionary<string, Func<string, string, PipeResponse>> _coreOps;` (`using System.Collections.Generic;`), built in the existing ctor with `StringComparer.Ordinal` and exactly one entry: `["status"] = (op, requestJson) => StatusOp(op)`. Delegate = `(fullOp, requestJson) -> PipeResponse`. Add `internal IReadOnlyCollection<string> CoreOpNames => _coreOps.Keys;` (test seam).
2. `private PipeResponse StatusOp(string op)`: `return new CoreResultResponse { Op = op, Ok = true, Data = JsonCodec.Serialize(_status.Describe()) };`. `CoreStatus.Describe()` (`CoreStatus.cs:47`) returns a `Dictionary<string, object?>` of `coreVersion, startedUtc, requestsHandled, lastOp, contractVersion`; `JsonCodec.Serialize` accepts `IDictionary<string, object?>` (`JsonCodec.cs:75`). Read-only, no Revit API, no kernel call. `Id` stays empty: both transports stamp it (`HttpServer.cs` `response.Id = parsed.Id`; `PipeServer.HandleRouted` `response.Id = request.Id`).
3. In `Route`, add after the `Ops.Preview`/`Ops.PreviewClear` branch (`CoreRouter.cs:58-62`) and BEFORE the final unknown-op return (`:64`):
```
if (opLabel.StartsWith(Ops.CorePrefix, StringComparison.Ordinal))
{
    var name = opLabel.Substring(Ops.CorePrefix.Length);
    if (_coreOps.TryGetValue(name, out var handler))
    {
        return handler(opLabel, requestJson) ?? new ErrorResponse { Code = ErrorCodes.Exception, Message = "core op '" + name + "' produced no response" };
    }
}
```
   An unknown name (empty, upper-case, `reload`, anything unregistered) FALLS THROUGH to the existing `ErrorResponse { Code = ErrorCodes.Exception, Message = "unknown op '" + opLabel + "'" }` (`:64-68`): an existing code and message shape, no new `ErrorCodes`. `Ordinal`: `Core.status` and `CORE.STATUS` are unknown. `Ops.CoreReload` is `"core-reload"` (hyphen), does not start with `"core."`, and still hits the existing unknown-op answer (`CoreRouterTests.cs:184`, stays green).
4. A handler exception is caught by `Route`'s existing `catch (Exception ex)` (`:70-79`) -> `ErrorResponse{exception}`; `Route` still never throws.
5. Update the class summary: `core.*` ops are looked up in a Core-owned registry by exact ordinal name; the op remains a label, not a permission; a registered handler is Core code compiled into this assembly and none takes a type name or assembly path from the request.
6. Threading (comment on the field): handlers run on the TRANSPORT thread, unbracketed, like `HandleRequest`/`DescribeStatus` (CLAUDE.md: "core code runs **unbracketed** on transport threads"). A handler needing the Revit API must go through `_kernel.Dispatch` (as `RunHandler` does): out of scope; none here does. A registered name must satisfy `^[a-z0-9.-]{1,64}$`, not start with `.`, contain no `..`, and not be `reload` (WP-1.8b makes the shim reject every other shape before the Core sees it).

## 6. Tests
`MessagesTests.cs`:
1. Test 12 (`CoreResultResponse_InvalidDataJson_EncodesOkFalseAndNullData_DoesNotThrow`, `MessagesTests.cs:775-789`): add loop inputs `"1e999"`, `"-1e999"`, `new string('9', 400)`, `new string('[', 64) + new string(']', 64)` (depth 64), and give the `DoesNotThrow` and both asserts the message `"input [" + data.Substring(0, Math.Min(40, data.Length)) + "]"` (audit F3). Red: before the change `1e999`/400 nines throw on net8 (`FormatException` from `Serialize`) and depth 64 yields ok=true.
2. `CoreResultResponse_Depth63_Data_EncodesOkTrue_AndRoundTripsThroughParse`: `new string('[',63)+new string(']',63)` -> `Encode` has `ok:true` and `PipeResponse.Parse(json)` does not throw (F5); also `Data = "1.5e300"` stays ok=true.
3. Extend the audit-F2 test at `MessagesTests.cs:640-654` (Parse sets `RunId`/`Token`; "test 2" of the audit) with a `PreviewRequest { RunId, Token }` case asserting both survive `Parse(Encode())`. Red: deleting `Messages.cs:155-156` must now fail it.
`CoreRouterTests.cs` (use `StartedCore(kernel)`, any request body string):
4. `CoreStatus_ReturnsOkCoreResultWithDescribeKeys`: `core.HandleRequest("core.status", "{}", null)` is a `CoreResultResponse` with `Op == "core.status"`, `Ok == true`; `JsonCodec.Parse(Data)` has keys `coreVersion, startedUtc, requestsHandled, lastOp, contractVersion`; `kernel.DispatchCalls == 0`.
5. `[TestCase]` unknown names -> `ErrorResponse`, `Code == ErrorCodes.Exception`, `Message == "unknown op '<op>'"`, `DispatchCalls == 0`: `core.nope`, `core.`, `core.Status`, `Core.status`, `CORE.STATUS`, `core.reload`, `core.status ` (trailing space), `core.status/x`, `core..` (9 cases; `core-reload` stays covered by `:184`).
6. `CoreOpNames_AreExactlyStatus_AndSatisfyTheNameRule`: `new CoreRouter(new FakeHarnessKernel(), new CoreStatus())` -> `CoreOpNames` equals `{"status"}`; each name passes a hand-written char loop for the rule in 5.2.6.
7. `CoreStatus_CountsItself`: two consecutive `core.status` calls -> second `requestsHandled` is first + 1 (`Route` records every op, `CoreRouter.cs:37`).
Net new: 3 + 1 + 9 + 1 + 1 = 15 cases (N >= 15).

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"` -> 0 errors.
2. `dotnet build ...\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` (compiles Protocol for net48 incl. the `OverflowException` filter) -> 0 errors.
3. `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
4. `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; total = (engineer's pre-edit run, reported) + N, N >= 15 (report `after - before` verbatim).
5. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> builds.
6. Red proof without git: a scratch copy of `MessagesTests.cs` with the `1e999` expectation inverted (`ok == true`) fails; discard. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Protocol\Messages.cs -Pattern 'ContractVersion = 3'` and `'Version = 2'` -> still present; `-Pattern 'catch \(FormatException\)'` -> no hit inside `CoreResultResponse`.

## 8. Boundaries
Do not touch: any other Protocol file or member (`Ops`, `ErrorCodes`, `ExitCodes`, `JsonCodec`, `IHarness*`), any shim file, `HarnessCore.cs`, `RunHandler.cs`, `PreviewHandler.cs`, the unit csproj. Rails (CLAUDE.md, verbatim): "Put new request handling and features in Core, not the shim; a shim change needs a human restart cycle, a core change needs `reload-core`." "`RvtDevHarness.Protocol` ... Additive changes only (new ops/fields with defaults); never renumber `ExitCodes`." "Trust boundary (design §19.4): the core is harness code INSIDE the trust boundary ... no protocol path opens the gate or lifts the guard; impls the core invokes still go through `CommandInvoker`". Nothing in `core.status` or the registry opens the gate, lifts the guard, issues a permit, or reaches `CommandInvoker`/`InvokeHotLoaded`/`core-reload`.

Threat model (Core entry = `CoreRouter.Route`; the op string arrives from the shim):
| Variant | Rule |
|---|---|
| `core.status` | registered, read-only, transport thread (5.2.2) |
| unregistered / empty / upper-case / `Core.` / trailing space / `core..` names | exact ordinal dictionary miss -> `unknown op` (test 5) |
| `core.reload` aliasing `core-reload` | different strings; `core.reload` unregistered; `core-reload` does not start with `core.` (test 5, `CoreRouterTests.cs:184`) |
| request body claiming another op (`run`) | `Route` uses only its `op` argument; `StatusOp` never reads the body |
| hostile `Data` from a future handler (huge number, deep nesting, invalid JSON) | `Encode` degrades to `ok:false,data:null`, never throws (5.1, tests 1-2) |
| handler returns null / throws | 5.2.3 / 5.2.4 |
| request carrying type names / assembly paths | no registered handler reads them |
Siblings: none concurrent with 1.8a. WP-1.8b (shim HTTP/pipe) starts after 1.8a is committed; a diff in `HttpRouting.cs`, `HttpServer.cs`, `ShimApp.cs`, `HttpRoutingTests.cs`, `PipeServerAuthTests.cs` is not yours.

## 9. Done
- `git diff --stat` over the four section 4 paths is the whole change; the `Messages.cs` diff is confined to `CoreResultResponse.WriteFields` plus one private helper.
- Verification 1-5 green, `Failed: 0`, count rises by N >= 15; greps in 6 as stated.
- `Encode` returns (never throws) for `1e999`, `-1e999`, 400 nines, depth 64 and 100000 `[`; depth 63 encodes ok=true and re-parses.
- `core.status` answers a `CoreResultResponse`; every name in test 5 answers `unknown op`; existing run/query/eval/preview Core tests unchanged and green.
- No `PackageReference`, `ErrorCodes`, `ExitCodes`, `ContractVersion` or `Version` change.
- H1: the net48 `OverflowException` arm is compile-verified only (unit suite is net8); live check after 1.8b: `core.status` over HTTP returns the five keys.

## 10. Research gaps
none (`double.Parse` overflow per TFM comes from the WP-1.1 audit F1 probes, run on both net8 and net48; exception filters need no new API).
