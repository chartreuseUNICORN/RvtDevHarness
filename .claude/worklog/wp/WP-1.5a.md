# WP-1.5a - PythonBridge facade + PythonHostRegistry (Revit-free kernel seam, no wiring) [sec]

Split note: plan items 6 and 12 together need ~10 files (4 new src, KernelServices, ShimApp, unit csproj, 3 test files) and ~600 diff lines, over the 6-file / ~400-line cap. Split by dependency: WP-1.5a (this: bridge + registry, Revit-free, unit-tested), WP-1.5b (`PySandboxDecision` + `PySandbox`, no wiring), WP-1.5c (`KernelServices.InvokePython`/`PythonHost` + `ShimApp` liveness). Landing order: 1.5a -> 1.5b -> 1.5c. 1.5a/1.5b may land any time after WP-1.4e; 1.5c only after WP-1.7 and WP-1.8b. Until 1.5c lands nothing can set `IsLive`, so `RegisterPythonHost` always refuses: the seam is inert.

## 1. Objective
Add the only kernel type Python code may call (`PythonBridge`: register a host delegate, read-only rail visibility, no member that opens the gate or lifts the guard) and the registry that holds the delegate and its identity across core reloads.

## 2. Plan items covered
Phase 1 item 6 (plan lines 206-211, all sub-bullets) and the registry half of item 12 (line 233 "`PythonHostRegistry` holds the registered delegate and its identity. It outlives core reloads."), item 13 tests `PythonBridgeTests`, `PythonHostRegistryTests` (lines 255-256).

## 3. Analog
`src\RvtDevHarness.Shim\PendingChangeStore.cs` (`PendingChangeState` static holder at :567; the store is link-compiled into Tests.Unit at `Tests.Unit.csproj:176`): a Revit-free kernel-owned state object that outlives core reloads, held in a static, tested without Revit. Gate-visibility reads follow `KernelServices.GateOpen => TransactionGate.IsOpen` (`KernelServices.cs:52`). Tests follow `TransactionGateTests.cs` (static state, SetUp/TearDown reset).

## 4. Files (5). Construction sites: `new PythonHostRegistry(` appears ONLY in `PythonBridge.cs` (one static field) and the two test files; it takes no argument and resolves to no user location (in-memory only).
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\PythonHostRegistry.cs` | new | Revit-free registry + identity parsing + replacement log text |
| `src\RvtDevHarness.Shim\PythonBridge.cs` | new | `public static class PythonBridge` (5 public members) + internal live marker and registry accessor |
| `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` | modify | two `<Compile Include>` link entries (the shim csproj has no Compile list: default glob compiles new files) |
| `tests\RvtDevHarness.Tests.Unit\PythonHostRegistryTests.cs` | new | registry + identity tests |
| `tests\RvtDevHarness.Tests.Unit\PythonBridgeTests.cs` | new | surface, liveness, registration tests |
Not touched: `KernelServices.cs`, `ShimApp.cs` (1.5c), all Protocol (`PythonHostIdentity` already exists, `HarnessContract.cs:167`; `ErrorCodes.PyHostUnavailable` `Messages.cs:95`; `ExitCodes.PyHostUnavailable = 11`, `ExitCodes.cs:40`).

## 5. Prescribed changes

### 5.1 `PythonHostRegistry.cs` (namespace `RvtDevHarness.Shim`; `using RvtDevHarness.Protocol;`; no Revit, no ShimLog)
```
internal sealed class PythonHostRegistry
{
    internal sealed class Registration
    {
        internal Registration(Func<string,string,string,string> dispatch, PythonHostIdentity identity, long generation);
        internal Func<string,string,string,string> Dispatch { get; }   // (op, requestJson, runId) -> response JSON
        internal PythonHostIdentity Identity { get; }
        internal long Generation { get; }                               // 1,2,3... per accepted registration
    }
    internal readonly struct RegisterResult { bool Accepted; Registration? Previous; Registration? Current; bool SameIdentity; }
    internal PythonHostRegistry();                                      // empty, no argument
    internal Registration? Current { get; }                             // Volatile.Read of the single field
    internal RegisterResult Register(Func<string,string,string,string>? dispatch, string? identity, DateTime nowUtc);
    internal bool Clear();                                              // true when something was registered
    internal static bool TryParseIdentity(string? raw, DateTime nowUtc, out PythonHostIdentity identity);
    internal static string Sanitize(string? value, int maxLength);
    internal static string ReplacementLine(Registration previous, Registration next, bool sameIdentity);
}
```
Rules:
1. `Sanitize`: null -> ""; trim; truncate to `maxLength`; every char `< 0x20`, `0x7F`, U+0085, U+2028, U+2029 becomes `'_'` (ordinal comparisons, no culture, no regex). Idempotent.
2. `TryParseIdentity` (this is the ONE `identity` string convention; Phase 2 `pyhost.register()` must follow it): `raw` is `"<engine>|<extensionPath>"`, split at the FIRST `'|'`; no `'|'` -> engine `""`, extensionPath = whole string. Engine = `Sanitize(.., 64)`, ExtensionPath = `Sanitize(.., 260)`. Returns false when the sanitised whole is empty (null, empty, whitespace). `RegisteredAtUtc = nowUtc` (the CALLER's clock, so tests inject it and the host cannot choose its own time).
3. `Register`: `Accepted=false` and registry unchanged when `dispatch == null` or `TryParseIdentity` fails. Otherwise builds `new Registration(dispatch, identity, previousGeneration + 1)`, swaps it in with `Interlocked.Exchange`, returns `Previous` (null on first registration) and `SameIdentity` = previous != null and `Engine`/`ExtensionPath` ordinally equal. LAST REGISTRATION WINS (plan line 209); nothing is refused for being a replacement.
4. `Clear`: `Interlocked.Exchange(ref field, null) != null`.
5. `ReplacementLine`: returns exactly `"SECURITY: Python host REPLACED (generation " + prev.Generation + " -> " + next.Generation + "): was '" + prev.Identity.Engine + "|" + prev.Identity.ExtensionPath + "', now '" + next.Identity.Engine + "|" + next.Identity.ExtensionPath + "'; " + (sameIdentity ? "same identity (expected after a pyRevit Reload)." : "DIFFERENT identity - an extension other than the previous host registered itself.")`. Plan line 209 says every replacement is logged SECURITY; the wording distinguishes the benign case.
6. The registry stores a delegate that belongs to Python/pyRevit; it never invokes it and never exposes `identity` unsanitised.

### 5.2 `PythonBridge.cs` (Revit-free; uses `TransactionGate`, `SaveSyncGuardState`, `ShimLog`)
```
public static class PythonBridge
{
    public static bool RegisterPythonHost(Func<string,string,string,string>? dispatch, string? identity);
    public static bool IsLive { get; }
    public static bool GateIsOpen { get; }
    public static bool GuardIsArmed { get; }
    public static long GateEpoch { get; }

    internal static PythonHostRegistry Registry { get; }          // static readonly, the process-wide registry
    internal static void MarkLive();                              // called by ShimApp (WP-1.5c)
    internal static void MarkStopped();                           // live = false AND Registry.Clear(): a registration must not outlive its session
    internal static void ResetForTests();                         // same effect as MarkStopped
}
```
These FIVE are the complete public surface (plan line 206 "the only kernel type Python code calls"). Deviation from the plan text, flagged: `RegisterPythonHost` returns `bool` (the plan gives no return type) so Python can see a refusal; it never throws.
1. `IsLive`: `private static volatile bool _live`, false at type load, true only after `MarkLive()`. A second copy of the shim assembly (loaded by `clr.AddReference` from another path) has its own statics, so its `_live` stays false forever and it refuses everything (plan line 211).
2. `RegisterPythonHost`: whole body in try/catch returning false on any exception. (a) `!IsLive` -> `ShimLog.Error("SECURITY: RegisterPythonHost refused: this copy of the shim is not the live kernel (not started yet, or a second copy of the assembly is loaded).")`, return false. (b) `Registry.Register(dispatch, identity, DateTime.UtcNow)`; `!Accepted` -> `ShimLog.Error("RegisterPythonHost refused: a delegate and a non-empty identity are required.")`, return false. (c) `Previous != null` -> `ShimLog.Error(PythonHostRegistry.ReplacementLine(prev, current, SameIdentity))`; else `ShimLog.Info("Python host registered: '" + engine + "|" + path + "'.")`. Return true. Logging is wrapped in try/catch (a logging failure never changes the answer).
3. `GateIsOpen => IsLive && TransactionGate.IsOpen`; `GuardIsArmed => !IsLive || SaveSyncGuardState.IsActive`; `GateEpoch => IsLive ? TransactionGate.Epoch : 0` (safe defaults when not live: closed, armed). Read-only views, live on every call (like `KernelServices.cs:52-58`); no setter anywhere.
4. The class declares NO call to `TransactionGate.Open`/`Close`/permit methods, `SaveSyncGuard.Allow` or `SaveSyncGuardState.Set`. Registering a host does not run it.
5. Class doc must state: the Python engine shares this AppDomain, so this is a visibility facade, not a boundary; reflection reaches every member; the gate decision for Python is made by `PySandbox` from kernel state read BEFORE the host runs (WP-1.5b), never from anything the host reports and never from the epoch alone (WP-1.4a audit: the epoch detects opener calls only).

### 5.3 Unit csproj
Next to the `PendingChangeStore.cs` entry (:176) add two entries in the repo's existing form: `<Compile Include="..\..\src\RvtDevHarness.Shim\PythonHostRegistry.cs"><Link>Linked\PythonHostRegistry.cs</Link></Compile>` and the same for `PythonBridge.cs`. `TransactionGate.cs`, `SaveSyncGuardState.cs`, `ShimLog.cs` are already linked (:105,:112,:129). Nothing else in the csproj changes.

## 6. Tests
Red order (hard gate): add `PythonBridge`/`PythonHostRegistry` as stubs (`Register` returns default, `IsLive => true`, `TryParseIdentity => false`, extra public member), run, record the failing names, then implement. Fixtures call `PythonBridge.ResetForTests()` in SetUp and TearDown; gate/guard tests restore `TransactionGate.Close()` and `SaveSyncGuardState.Set(true)`.
`PythonHostRegistryTests` (instance per test; `now` injected):
- `Register_FirstRegistration_IsAccepted_GenerationOne_PreviousNull`; `Register_Replacement_LastWins_ReturnsPrevious_GenerationIncrements`.
- `Register_NullDelegate_Refused_RegistryUnchanged`; `Register_NullEmptyWhitespaceIdentity_Refused` (3 cases).
- `TryParseIdentity` `[TestCase]`: `"IronPython 3.4|C:\x\ext"` -> engine/path split; `"C:\x"` -> engine `""`, path `"C:\x"`; `"a|b|c"` -> engine `a`, path `b|c`; `"x\r\ny|p\0q"` -> no CR/LF/NUL in either field; 500-char path -> 260; 100-char engine -> 64; `RegisteredAtUtc == now`.
- `Sanitize_IsIdempotent_AndMapsU2028U0085U007F`; `SameIdentity_TrueOnlyWhenEngineAndPathEqual` (ordinal, case-sensitive).
- `ReplacementLine_Same_ContainsExpectedAfterReload`; `ReplacementLine_Different_ContainsDIFFERENT`; both start with `"SECURITY:"`.
- `Clear_ReturnsTrueOnlyWhenSomethingWasRegistered`; `Registry_NeverInvokesTheDelegate` (counter stays 0 across Register/Clear).
`PythonBridgeTests`:
- `PublicSurface_IsExactlyTheFiveMembers`: `typeof(PythonBridge).GetMembers(BindingFlags.Public|Static|Instance|DeclaredOnly)` names, as a set, equal `{RegisterPythonHost, IsLive, GateIsOpen, GuardIsArmed, GateEpoch, get_IsLive, get_GateIsOpen, get_GuardIsArmed, get_GateEpoch}`; type is `static` (`IsAbstract && IsSealed`); no public field.
- `NotLive_RegisterRefused_ReturnsFalse_RegistryEmpty`; `NotLive_ReadViewsAreSafeDefaults` (false / true / 0 even after `TransactionGate.Open()`).
- `Live_Register_ReturnsTrue_RegistryHoldsIt_IdentityParsed` (`MarkLive()` first); `Live_Register_NullDelegate_ReturnsFalse_NeverThrows`; `Live_Register_HostileMegabyteIdentity_BoundedAndNoThrow`.
- `Live_ReadViews_ReflectTransactionGate`: closed -> false; `TransactionGate.Open()` (internal, link-compiled) -> true and `GateEpoch` +1; `GuardIsArmed` equals `SaveSyncGuardState.IsActive` after `Set(false)`.
- `MarkStopped_RefusesAgain_AndClearsTheRegistry`.
- `Register_DoesNotChangeGateOrGuard`: gate flag, guard flag and `Epoch` identical before/after a successful registration.
Net new: >= 25 cases.

## 7. Verification (repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`; no `git stash/reset/checkout --/clean`; retry once on MSB3027/MSB3021)
1. Baseline `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1` -> `Failed: 0`; record N0. Red run per section 6, then green.
2. `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25" -p:SkipAddinDeploy=true` -> 0 Warning(s), 0 Error(s).
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` / `-c "Debug R25"`; `...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj` -> clean.
4. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`, `Passed: N0 + N`, N >= 25.
5. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean.
6. pwsh structural: `Select-String -Path ...\src\RvtDevHarness.Shim\PythonBridge.cs -Pattern 'TransactionGate\.(Open|Close|Issue|Revoke|TryConsume|Restore)|SaveSyncGuard\.Allow|SaveSyncGuardState\.Set'` -> no match; `Select-String -Path ...\PythonBridge.cs,...\PythonHostRegistry.cs -Pattern 'Autodesk\.Revit|TaskDialog|MessageBox|InternalsVisibleTo'` -> no match; `git status` limited to the Files table = exactly the 5 paths.

## 8. Boundaries
Do NOT change: any file outside section 4; Protocol/`ErrorCodes`/`ExitCodes`; Core; `TransactionGate`/`SaveSyncGuard`/`RailSnapshot` code; no PackageReference (shim zero-dependency), no `InternalsVisibleTo`, no dialog. CLAUDE.md rails in scope, verbatim: "There is no protocol path to open it." / "No protocol path issues a permit or opens the gate for a replay." / "the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code" / "It must stay **zero-dependency**" / "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code". Placement: `PythonBridge`/`PythonHostRegistry` are KERNEL (startup-bound facade plus state that outlives core reloads), plan line 250.

Threat model (entry -> variant -> rule):
| Entry | Variant | Rule |
|---|---|---|
| `RegisterPythonHost` (any in-process caller: pyRevit script, Python, C# via reflection) | before the kernel started | `IsLive` false -> refused + SECURITY log (5.2.2) |
| same | second copy of the shim assembly loaded | its own `_live` false -> refused; the live copy never sees the registration, so `status` shows no host (fail closed) |
| same | null delegate; empty or hostile identity (CR/LF, NUL, U+2028, 1 MB) | refused, or sanitised and bounded (5.1.1-3); no forged log line |
| same | re-registration (legit reload or rogue extension) | last wins, always SECURITY-logged, wording distinguishes same/different identity; NOT prevented (plan line 561) |
| same | registration while a run is in flight | takes effect for the NEXT run (`InvokePython` reads `Current` once, WP-1.5c) |
| read-only views | any caller | live reads, no setter; safe defaults when not live |
| a member that opens the gate / lifts the guard | none exists; the surface test pins the 5 names |
Residuals: Python/IronPython shares the AppDomain and can reflect to `TransactionGate`/`SaveSyncGuardState` NonPublic members (WP-1.4a F1, WP-1.4c F3); the bridge does not stop that and does not rely on the epoch; containment is the group plus start-state decision in 1.5b. Any extension can replace the host (identity is self-asserted). Concurrent siblings: none in these 5 files; the unit csproj is shared with every WP that links a source (land sequentially, edit by text anchor).

## 9. Done
1. `git status`/`git diff --stat` over the 5 Files-table paths is the whole change.
2. Builds clean (Shim R24/R25, Core R24/R25, Mcp, Cli, Tests.Revit R24); unit suite `Failed: 0`, count up by >= 25; red names recorded.
3. `PublicSurface_IsExactlyTheFiveMembers` passes; structural greps in 7.6 give no match.
4. Report lists the residuals and the `bool` return deviation.

## 10. Research gaps
none for this WP (only BCL `Interlocked`/`Volatile`/`DateTime` and repo members `TransactionGate.IsOpen/Epoch`, `SaveSyncGuardState.IsActive`, `ShimLog.Error/Info`). Note for Phase 2: `pyhost.register()` must pass `identity` as `"<engine>|<extensionPath>"` (5.1.2), and obtaining a `Func<string,string,string,string>` from IronPython/CPython is UNVERIFIED (Phase 2 spike 1).
