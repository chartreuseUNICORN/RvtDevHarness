# WP-1.4b - loader hardening: exclusion check on every name form + harness-reserved assembly names [sec]

Ruling (orchestrator, 2026-11-09, not reopened): WP-1.4a adds no `InternalsVisibleTo`, and RS-10 shows a literal `RvtDevHarness.` prefix rule would refuse `RvtDevHarness.SampleAddin`, `RvtDevHarness.Core`, `RvtDevHarness.Tests.HotLoadTarget`. So this WP is an EXACT-name reserved set, not a prefix rule. No file outside section 4 may change. Section 7 step 1 is a hard gate (red test first).

> **Amendment A1 (orchestrator, 2026-11-09) - overrides the text below wherever they differ.**
> In section 5.1 the directory strip (step 3) runs BEFORE the comma cut (step 2): a full path whose directory contains a comma (`C:\a,b\RvtDevHarness.Shim.dll`) must still be excluded. Order is therefore: 1 null/empty, 3 strip directory, 2 cut at first comma, 4 trim/suffix, 5 prefix match. Add `C:\a,b\RvtDevHarness.Shim.dll` to test 2's inputs (still one test; the count stays 32).
> Baseline for the unit total is 1074 (after WP-1.4a); expected total 1106. If the step-1 baseline run reports another number, report it and use baseline + 32.

## 1. Objective
Make the loaders' exclusion check recognise harness names in every form the resolvers pass, and refuse at load time any hot-loaded impl whose metadata simple name equals a harness-reserved name, while the Core load path alone keeps loading `RvtDevHarness.Core`.

## 2. Plan items covered
Phase 1 item 7, second half (loader rule), re-scoped as above. Sibling: WP-1.4a (gate/guard/epoch) lands first and is disjoint.

## 3. Analog
`src\RvtDevHarness.Shim\ImplLoader.cs` itself (the one facade every call site goes through, Revit-free, link-compiled into Tests.Unit and Tests.Revit) for structure; tests follow `tests\RvtDevHarness.Tests.Unit\LoaderAlcTests.cs` (scratch dir in SetUp, copy `RvtDevHarness.Tests.HotLoadTarget.dll` from `AppContext.BaseDirectory`, every load inside a `[MethodImpl(NoInlining)]` helper returning a plain string, `LoaderAlcTests.cs:182-186,213-221`).

## 4. Files
| Path | New/modify | What changes |
|---|---|---|
| `src\RvtDevHarness.Shim\LoaderNet48.cs` | modify | `IsExcluded` (`:213-225`) rewritten to compare the simple name, not `GetFileNameWithoutExtension` output |
| `src\RvtDevHarness.Shim\ImplLoader.cs` | modify | reserved sets, `ReservedNameViolation`, `ReservedAssemblyNameException`, pre-load metadata-name check in `Load`/`LoadFromBytes`, new `internal LoadCore` |
| `src\RvtDevHarness.Shim\CoreHost.cs` | modify | ONE line: `:396` calls `ImplLoader.LoadCore` |
| `tests\RvtDevHarness.Tests.Unit\LoaderNet48Tests.cs` | modify | 3 new `IsExcluded` tests (red first); existing tests untouched |
| `tests\RvtDevHarness.Tests.Unit\ImplLoaderReservedNameTests.cs` | new | 29 test cases (policy, path, bytes, Core entry) |

5 files. `LoaderAlc.cs` is NOT edited: its resolve path calls the same predicate (`LoaderAlc.cs:312`), and its constructors stay unchanged. `RvtDevHarness.Tests.Unit.csproj` is NOT edited (SDK default globbing includes the new test file; the csproj has no `EnableDefaultCompileItems`), so no collision with WP-1.2. Construction sites of the changed types (grep `new LoaderNet48(|new LoaderAlc(|ImplLoader\.(Load|LoadFromBytes)\(`): src - `ImplLoader.cs:108,113,135,138` (unchanged), `KernelServices.cs:143,252`, `PreviewDecisions.cs:225`, `ReRunLastCommand.cs:60`, `CoreHost.cs:396`; tests - `LoaderNet48Tests.cs:101,162,202,226,227,259,293`, `LoaderAlcTests.cs:138,150,185,216`, `DogfoodTests.cs:58,77,91,105`. Signatures of `Load`/`LoadFromBytes`/both loader ctors do not change, so only `CoreHost.cs:396` is edited. No default resolves to a user location (the bytes-check temp file is under `Path.GetTempPath()`, the same root as `LoaderNet48.cs:175-176`).

## 5. Prescribed changes

Existing behaviour hooked into (read, not assumed):
- `LoaderNet48.cs:216` `var name = Path.GetFileNameWithoutExtension(fileNameOrSimpleName);` truncates a bare `RvtDevHarness.Shim` to `RvtDevHarness`, which does not start with `RvtDevHarness.Shim` (`:42`) -> `false`. Callers pass a BARE simple name: `LoaderNet48.cs:269,288` (`new AssemblyName(args.Name).Name`) and `LoaderAlc.cs:294,312` (`assemblyName.Name`); they pass FILE names at `LoaderNet48.cs:251,256`. Both resolvers answer `RvtDevHarness.Protocol` BEFORE `IsExcluded` (`LoaderNet48.cs:280`, `LoaderAlc.cs:304` via `ProtocolBinderLogic.Resolve`, exact name, OrdinalIgnoreCase, `ProtocolBinderLogic.cs:46`), so Shim is the name that falls through to `LoaderAlc.cs:317` `Path.Combine(_implDir, name + ".dll")` and `LoadFromDisk`.
- The existing unit tests only use `.dll` forms (`LoaderNet48Tests.cs:233-239`) and load the Protocol assembly itself through `new LoaderNet48(target)` (`:101,259,293`), so the new name check MUST live in the `ImplLoader` facade, not in the loader constructors.
- Callers map ANY exception from `ImplLoader.*` to `ErrorCodes.LoadFailed` (`Messages.cs:66` `public const string LoadFailed = "load-failed";`): `KernelServices.cs:145-147,254-256`, `PreviewDecisions.cs:227-229`, `CoreHost.cs:398-407`; `ReRunLastCommand.cs:74-78` returns `Result.Failed`. No new error or exit code.

### 5.1 `LoaderNet48.cs` - `IsExcluded` (part A)
Signature unchanged: `public static bool IsExcluded(string fileNameOrSimpleName)`. New body, in order:
1. `if (string.IsNullOrEmpty(fileNameOrSimpleName)) return false;`
2. `var comma = s.IndexOf(','); if (comma >= 0) s = s.Substring(0, comma);` (a display name such as `RvtDevHarness.Shim, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` is judged by its simple name).
3. `var sep = s.LastIndexOfAny(new[] { '\\', '/' }); if (sep >= 0) s = s.Substring(sep + 1);` (full paths; manual so it never throws on invalid path chars the way `Path.GetFileName` can on net48).
4. `s = s.TrimEnd(' ', '.')`; then if `s` ends with `.dll` or `.exe` (OrdinalIgnoreCase) remove that ONE suffix; then `s = s.TrimEnd(' ', '.')` again. Never use `Path.GetFileNameWithoutExtension`/`GetExtension` (they cut at the last dot of a dotted simple name).
5. Return true iff `s` `StartsWith` any `ExclusionPrefixes` entry, `StringComparison.OrdinalIgnoreCase` (prefix semantics and the prefix list are unchanged; `ComputeCopyList` callers `:251,256` keep working because their inputs end in `.dll`).
Error path: none; the method never throws.

### 5.2 `ImplLoader.cs` (parts B and C)
Add `using System.IO;`. Add, inside `ImplLoader` (all `private`/`internal` as stated):
```
private static readonly string[] ImplReserved      = { "RvtDevHarness.Shim", "RvtDevHarness.Protocol", "RvtDevHarness.Core" };
private static readonly string[] CoreEntryReserved = { "RvtDevHarness.Shim", "RvtDevHarness.Protocol" };
internal static string? ReservedNameViolation(string? simpleName, bool coreEntry)
internal static LoadedImpl LoadCore(string dllPath, Action<string, Exception?>? log)
```
Add in the same file: `public sealed class ReservedAssemblyNameException : InvalidOperationException { public ReservedAssemblyNameException(string reservedName, string actualName, string source) : base("Refused to load '" + source + "': its assembly simple name '" + actualName + "' is reserved by the harness (" + reservedName + ").") { } }` (nested in no class; namespace `RvtDevHarness.Shim`).

Reserved set and the harm of each name (pinned; every name is one that IS loaded in the Revit process or is the core identity):
- `RvtDevHarness.Shim`: the kernel. CLAUDE.md "the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code"; an impl carrying the name would read as the kernel in logs and in any name-keyed lookup, and (net8) `Assembly` identity comparisons by name would confuse it with the kernel.
- `RvtDevHarness.Protocol`: the contract assembly; the loaders hand impls the shim's single already-loaded copy (`LoaderNet48.cs:275-284`: "never a second LoadFile, which would mint a second identity"). An impl named Protocol is a second identity by definition.
- `RvtDevHarness.Core`: the core identity. No code keys off the string (grep `"RvtDevHarness.Core"` over src finds none), but `CoreHostLogic.cs:506` names assemblies in operator-facing messages and SECURITY lines; an impl wearing the Core name makes those lines and the live-verification checks (H1) unattributable. Harm is provenance/spoofing, not a technical privilege.
- NOT reserved, with reason: `RvtDevHarness.Mcp`, `rvtharness`, `RvtDevHarness.Cli`, `RvtDevHarness.Tests.Revit`, `RvtDevHarness.Tests.Unit` are never loaded into Revit (RS-10 B9), so an impl carrying them collides with nothing; reserving them only adds false refusals. `RvtDevHarness.SampleAddin` (`SampleAddin.csproj:15`), `RvtDevHarness.Tests.HotLoadTarget`, `RvtSnippet` (`DotnetBuildSnippetCompiler.cs:122`), `YourAddin` must load.

`ReservedNameViolation` rules: (1) null/empty -> `null`; (2) `n = simpleName.TrimEnd(' ', '.')`; (3) iterate `coreEntry ? CoreEntryReserved : ImplReserved`, `string.Equals(n, r, StringComparison.OrdinalIgnoreCase)` -> return `r`; (4) else `null`. Exact comparison only: `RvtDevHarness.ShimX` is NOT reserved. (Why Core entry also refuses Shim/Protocol - the one gap found: `/core/reload` reaches `CoreHost.Reload` with a request-supplied path and no hash check (`CoreHost.cs:243`; only autoload is hash-verified, `:262-266`), and a Core named Shim/Protocol would be a second kernel/contract identity. `RvtDevHarness.Core`, `...HotLoadTarget` and any other name remain loadable on the Core entry; no other new restriction there.)

`Load` (`:105`): keep signature; body becomes `return LoadChecked(dllPath, log, coreEntry: false);`. `LoadCore` is `internal` (`CoreHost` is the same assembly; the unit tests link-compile `ImplLoader.cs` into their own assembly, where it is visible as source), body `return LoadChecked(dllPath, log, coreEntry: true);`. `LoadChecked` is the old `Load` body (`#if NET` LoaderAlc / else LoaderNet48, unchanged text) preceded by `CheckPath(dllPath, coreEntry, log)`.

`CheckPath(string dllPath, bool coreEntry, Action<string, Exception?>? log)`:
1. If `string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath)` return (the loaders throw their own `ArgumentException`/`FileNotFoundException` at `LoaderAlc.cs:75-76`, `LoaderNet48.cs:77-78`, mapped to `load-failed` as today).
2. `var name = AssemblyName.GetAssemblyName(dllPath).Name;` (RS-10 A1: opens and closes the file, "the assembly is not added to this domain"; reads the manifest name, never the file name; same call on net48 and net8; documented `BadImageFormatException`/`FileLoadException`/`SecurityException` propagate and become `load-failed`).
3. If `string.IsNullOrEmpty(name)` -> `throw new BadImageFormatException("Refused to load '" + dllPath + "': the assembly has no simple name.")`.
4. `var reserved = ReservedNameViolation(name, coreEntry); if (reserved != null) { var ex = new ReservedAssemblyNameException(reserved, name, dllPath); log?.Invoke("SECURITY: refused to hot-load '" + dllPath + "': metadata name '" + name + "' is harness-reserved (" + reserved + ").", ex); throw ex; }` (`ex` non-null makes the callers' `LogDelegate` take the Error branch, `KernelServices.cs:590-592`, `CoreHost.cs:665-667`; a null `ex` would log at Info).
Nothing is copied or loaded before this returns (net48 copy starts in the loader ctor `LoaderNet48.cs:82-90`; net8 reads bytes at `LoaderAlc.cs:94`).

`LoadFromBytes` (`:132`): signature unchanged; before the `#if`, call `CheckBytes(dllBytes, originalDllPath, log)` (impl entry only; replay bytes are never Core):
1. If `dllBytes == null || dllBytes.Length == 0` return (loaders throw `ArgumentException`, `LoaderAlc.cs:122`, `LoaderNet48.cs:137`).
2. Decision: temp file on BOTH TFMs, because `GetAssemblyName` takes a path only (RS-10 A5) and `System.Reflection.Metadata` does not exist on net48 (RS-10 A4; the shim is zero-dependency). Path: `Path.Combine(Path.GetTempPath(), "RvtDevHarness", "namecheck-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".dll")`; `Directory.CreateDirectory` its parent; `File.WriteAllBytes(tmp, dllBytes)`; `try { name = AssemblyName.GetAssemblyName(tmp).Name; } finally { try { File.Delete(tmp); } catch { } }`. `originalDllPath` is never used for the name (it is documented as "NOT read", `ImplLoader.cs:125`).
3. Then rules 3-4 of `CheckPath` with `source = "<bytes of " + (originalDllPath ?? "") + ">"` and `coreEntry: false`.
The check reads the same `dllBytes` the loader then loads (no second read of disk), so there is no check/load race on this path.

### 5.3 `CoreHost.cs`
`:396` `impl = ImplLoader.Load(dllPath, LogDelegate);` -> `impl = ImplLoader.LoadCore(dllPath, LogDelegate);`. Nothing else in the file changes; the catch at `:398-408` already returns `ErrorCodes.LoadFailed` with `Message = "Failed to load core '" + dllPath + "': " + ex.Message`.

## 6. Tests
`LoaderNet48Tests.cs` (add after `IsExcluded_MatchesPrefixesCaseInsensitively`, `:240`):
1. `IsExcluded_BareDottedHarnessNames_AreExcluded` (RED before the change): `IsExcluded` is true for `RvtDevHarness.Shim`, `RvtDevHarness.Protocol`, `rvtdevharness.shim`, `RVTDEVHARNESS.PROTOCOL`.
2. `IsExcluded_EveryResolverForm_IsExcluded` (RED): true for `RvtDevHarness.Shim.exe`, `C:\x\y\RvtDevHarness.Shim.dll`, `C:/x/RvtDevHarness.Protocol.dll`, `RvtDevHarness.Shim, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`, `RvtDevHarness.Shim.` , `RvtDevHarness.Shim .dll` (trailing dot/space), `RvtDevHarness.Protocol, Version=1.0.0.0`.
3. `IsExcluded_OtherBareNames_AreNotExcluded` (regression guard, green before and after): false for `RvtDevHarness.SampleAddin`, `RvtDevHarness.Tests.HotLoadTarget`, `RvtSnippet`, `YourAddin`, `Foo.Bar`, `""`; true for `Serilog.Sinks.File`, `RevitAPI`, `AdWindows`.

`ImplLoaderReservedNameTests.cs` (new, namespace `RvtDevHarness.Tests.Unit`). Fixture mechanism (no emitter exists in the suite; `AssemblyBuilder.Save` is unavailable on the net8 host): private `PatchName(byte[] src, string newName)` copies the bytes of `RvtDevHarness.Tests.HotLoadTarget.dll` (from `AppContext.BaseDirectory`, as `LoaderAlcTests.cs:35-40`), finds the FIRST occurrence of the UTF-8 bytes `RvtDevHarness.Tests.HotLoadTarget` immediately followed by `0x00` (the metadata string heap entry the Assembly row points at; `...HotLoadTarget.dll` is followed by `.`, so it is skipped), overwrites it with `newName` UTF-8 + `0x00` (every reserved name is shorter than 33 chars). The helper then writes the file and ASSERTS `AssemblyName.GetAssemblyName(file).Name == newName`; if the pattern is missing/ambiguous or that assertion fails the test fails loudly (engineer: report, do not weaken). The patched DLL's types are never used, so the renamed namespace is irrelevant. A copied-and-renamed DLL (file name changed, metadata unchanged) does NOT change the metadata name; the bypass test therefore writes a PATCHED reserved-name assembly into a file called `Benign.dll`.
Every load happens in a `[MethodImpl(MethodImplOptions.NoInlining)]` helper returning a string (else `Dispose_UnloadsCollectibleContext_NoLiveContextsAfterGc`, `LoaderAlcTests.cs:90`, can fail from a leaked ALC).
1. `ReservedNameViolation_ImplEntry_Refuses` (7 cases): `RvtDevHarness.Shim`, `RvtDevHarness.Protocol`, `RvtDevHarness.Core`, `rvtdevharness.protocol`, `RVTDEVHARNESS.SHIM`, `"RvtDevHarness.Shim "`, `RvtDevHarness.Core.` -> returns the canonical reserved name (non-null).
2. `ReservedNameViolation_ImplEntry_Accepts` (7 cases): `RvtDevHarness.SampleAddin`, `RvtDevHarness.Tests.HotLoadTarget`, `RvtSnippet`, `YourAddin`, `RvtDevHarness.Mcp`, `RvtDevHarness.ShimX`, `rvtharness` -> `null`.
3. `ReservedNameViolation_CoreEntry`: `Core` and `RvtDevHarness.Core` -> null; `RvtDevHarness.Shim`, `rvtdevharness.protocol` -> non-null. (1 test)
4. `Load_Path_RefusesReservedMetadataName` (3 cases: `RvtDevHarness.Shim`, `rvtdevharness.protocol`, `RvtDevHarness.Core`): `Assert.Throws<ReservedAssemblyNameException>(() => ImplLoader.Load(patchedPath, log))`; message contains the name and "reserved"; the captured `log` got one string starting `SECURITY:` with a non-null exception; `HOTRELOAD_IMPL_DIR` equals its pre-call value (nothing was loaded or scoped). RED before the change: `Load` succeeds.
5. `Load_Path_RenamedFile_StillRefused` (1): patched `RvtDevHarness.Shim` saved as `Benign.dll` -> throws `ReservedAssemblyNameException`.
6. `Load_Path_AcceptsNonReservedNames` (2 cases): pristine `RvtDevHarness.Tests.HotLoadTarget.dll`; patched `RvtDevHarness.SampleAddin` -> loads, returned string reports `GetName().Name` equal to the expected name.
7. `LoadFromBytes_RefusesReservedMetadataName` (2 cases: `RvtDevHarness.Shim`, `rvtdevharness.protocol`): throws `ReservedAssemblyNameException`; count of `namecheck-*.dll` in `Path.Combine(Path.GetTempPath(), "RvtDevHarness")` is unchanged (temp file deleted); `originalDllPath` set to a benign non-existent `x.dll`.
8. `LoadFromBytes_AcceptsPristineHotLoadTarget` (1): loads, `Ping` returns `counter=1` (as `LoaderAlcTests.cs:136-144`).
9. `LoadCore_LoadsCoreNamedAssembly` (1): patched `RvtDevHarness.Core` through `ImplLoader.LoadCore` loads; loaded name is `RvtDevHarness.Core`.
10. `LoadCore_LoadsCoreStub` (1): pristine HotLoadTarget through `LoadCore`; `CoreTargetStub` (`LoaderAlcTests.cs:24`) is castable to `IHarnessCore` (reuse the probe pattern of `LoaderAlcTests.cs:182-207`).
11. `LoadCore_RefusesShimAndProtocol` (2 cases): patched names -> `ReservedAssemblyNameException`.
12. `Load_Path_NotAnAssembly_ThrowsBadImageFormat_NothingLoaded` (1): a file containing `x` -> `BadImageFormatException` (documented, RS-10 A1).
Total new cases: 3 + 29 = 32 (`7+7+1+3+1+2+2+1+1+1+2+1`). Existing tests in `LoaderNet48Tests.cs`/`LoaderAlcTests.cs`/`CoreHostLogicTests.cs` are not edited and stay green.

## 7. Verification
Run in order; all paths absolute, repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`.
1. RED GATE (before any source edit): add only tests 1-3 of `LoaderNet48Tests.cs`; run `pwsh -File C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\scripts\run-unit-tests.ps1`. Expect tests 1 and 2 FAIL and test 3 pass. If tests 1 and 2 PASS, the suspected defect does not reproduce: STOP changing `IsExcluded` (leave `LoaderNet48.cs` untouched), still do parts B/C, and report it verbatim.
2. After the change: `dotnet build C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true` and `-c "Debug R25"` -> 0 errors, 0 warnings added.
3. `dotnet build ...\src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24"` and `-c "Debug R25"`; `dotnet build ...\src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug`; `dotnet build ...\src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug` -> clean.
4. `pwsh -File ...\scripts\run-unit-tests.ps1` -> `Failed: 0`; total = (baseline total recorded at step 1 before edits) + 32.
5. `dotnet build ...\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24"` -> clean (it link-compiles `ImplLoader.cs`, `LoaderNet48.cs`, `LoaderAlc.cs`, `Tests.Revit.csproj:53-55`).
6. `Select-String -Path C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness\src\RvtDevHarness.Shim\*.cs -Pattern 'ImplLoader\.LoadCore'` -> exactly one hit, `CoreHost.cs`.
Deferred to live check H1 (human, after the restart): the real sample add-in (`RvtDevHarness.SampleAddin`) still hot-loads and runs; `reload-core` still loads the real `RvtDevHarness.Core`; a reserved-name impl is refused with `load-failed` and a `SECURITY:` line in the shim log; net48 (R24) behaviour of the bytes-check (the net48 branch is not exercised by the unit suite, which runs the net8 `LoaderAlc` branch).

## 8. Boundaries
Do not change: `LoaderAlc.cs`, `Messages.cs`/`ErrorCodes`/`ExitCodes`, `KernelServices.cs` (WP-1.5 will touch it later), `PreviewDecisions.cs`, `ReRunLastCommand.cs`, `ProtocolBinder*`, `CoreHostLogic.cs`, `CommandInvoker.cs`, the unit csproj. No `InternalsVisibleTo`. No PackageReference, no dialogs. No git stash/reset/checkout/clean in the shared tree; retry once on MSB3027/MSB3021.
CLAUDE.md rails in scope (verbatim): "**Trust boundary (design §19.4):** the core is harness code INSIDE the trust boundary ... the `RvtDevHarness.Shim` assembly stays unresolvable from hot-loaded code." / "no protocol path opens the gate or lifts the guard; impls the core invokes still go through `CommandInvoker` (gate + `QuerySandbox` + `RailSnapshot`)". / "The decision is made on the loaded TYPE in `CommandInvoker.Invoke`, never on the request's op string." (the name rule is an additional pre-load refusal, it does not touch that decision). / "It must stay **zero-dependency** (Revit API + `RvtDevHarness.Protocol` only)" and "No dialogs (`TaskDialog`/`MessageBox`) anywhere in shim code". This WP adds no member or path that opens the gate or lifts the guard and does not make the shim resolvable (it makes the exclusion stricter).
Concurrent siblings (disjoint): WP-1.2a/1.2b own `SessionSecret.cs`, `HttpRouting.cs`, `HttpServer.cs`, `PipeServer.cs`, `ShimApp.cs`, `HttpRoutingTests`, `SessionSecretTests`; WP-1.4a owns `TransactionGate.cs`, `SaveSyncGuard.cs`, `RailSnapshot.cs`, `RailSnapshotTests.cs`, `TransactionGateTests.cs`. Uncommitted WP-1.1 edits (`KernelServices.cs`, Protocol, Core `HarnessCore.cs`) are baseline, not this WP's.

Threat model - every load path x entry x name form (rule in last column):
| Call site | Path / bytes | Entry | Rule |
|---|---|---|---|
| `KernelServices.cs:143` (`InvokeHotLoaded`, path from request) | path | impl `Load` | CheckPath: metadata name vs `ImplReserved` |
| `KernelServices.cs:252` (`InvokePreview`, path from request) | path | impl `Load` | same |
| `PreviewDecisions.cs:225` (Accept replay) | bytes (`option.Bytes`) | impl `LoadFromBytes` | CheckBytes via temp file, same bytes then loaded |
| `ReRunLastCommand.cs:60` (ribbon, path from `last-run.json`) | path | impl `Load` | CheckPath; refusal -> outer catch `:74` -> `Result.Failed` |
| `CoreHost.cs:396` (`Reload` request path, `AutoLoad` hash-verified / installed path) | path | **Core `LoadCore`** | CheckPath with `CoreEntryReserved` (Shim/Protocol refused; Core allowed) |
| `DogfoodTests.cs:58,77,91,105` (in-Revit tests) | path | impl `Load` | CheckPath; sample name is not reserved |
| `LoaderNet48`/`LoaderAlc` ctors called directly | path/bytes | none | tests only; no src caller outside `ImplLoader.cs` (grep above) |
Core vs impl: chosen ONLY by which static method the kernel source calls (`LoadCore` vs `Load`/`LoadFromBytes`); `LoadCore` is `internal` and has exactly one src caller (`CoreHost.cs:396`); the choice is never derived from the request, the path string, or the assembly's own claims. `LoadFromBytes` has no Core variant, so replay can never use the Core entry. A request can only reach `CoreHost` through `reload-core`, whose purpose is to load a core; on that entry the metadata name only has to avoid Shim/Protocol.
Name forms: (a) file name vs metadata name - metadata wins, file name ignored (renamed-file test). (b) case - OrdinalIgnoreCase everywhere. (c) trailing dot/space - trimmed before the exact compare and in `IsExcluded`. (d) bare simple name, `x.dll`, `x.exe`, full path with `\` or `/`, display name with `, Version=..., Culture=..., PublicKeyToken=...` (what `AssemblyName.FullName` produces) - all reduced to the simple name by `IsExcluded` steps 2-4; resolvers themselves pass `.Name` already (`LoaderNet48.cs:269`, `LoaderAlc.cs:294`) or file names (`:251,256`). (e) prefix near-misses (`RvtDevHarness.ShimX`) - intentionally not reserved for the impl check; `IsExcluded` stays a prefix check for dependency exclusion. (f) null/empty name - impl refused (`BadImageFormatException`).
Residual (stated, not closed): (1) the path-load check reads the manifest, then the loader reads the file again (`LoaderAlc.cs:94` / `LoaderNet48.cs:88`), so a writer racing the two reads could swap the file; accepted because the harm of a reserved-name impl is provenance, not privilege, and the later gate/`QuerySandbox`/`RailSnapshot` rails still apply to whatever loads. (2) An impl can still reference/reflect over already-loaded harness assemblies (`RvtDevHarness.Protocol` is handed to it by design, `LoaderNet48.cs:275-284`); this rule governs only what the LOADER brings in. (3) An impl whose dependency is a sibling `RvtDevHarness.Core.dll` still loads a second Core copy through `LoaderAlc.cs:317` (Core is not in `ExclusionPrefixes`); out of scope here. (4) Names outside the reserved set (e.g. `RvtDevHarness.Mcp`) are accepted by design.

## 9. Done
1. Section 7 steps 2-6 observed clean and unit total = baseline + 32 with `Failed: 0`; the engineer reports the step-1 red output verbatim.
2. Within the Files table only: `Select-String` shows `LoaderNet48.cs` no longer calls `Path.GetFileNameWithoutExtension` inside `IsExcluded`; `ImplLoader.cs` contains `ReservedAssemblyNameException`, `ReservedNameViolation`, `LoadCore`, `CheckPath`, `CheckBytes`; `CoreHost.cs:396` calls `LoadCore` and no other line of `CoreHost.cs` differs from baseline.
3. `ImplLoader.Load`/`LoadFromBytes`/`LoaderNet48`/`LoaderAlc` public signatures are unchanged; no new `ErrorCodes`/`ExitCodes` member; `Select-String` for `InternalsVisibleTo` over `src\RvtDevHarness.Shim\*.cs` returns nothing.
4. Existing tests in `LoaderNet48Tests.cs` (other than the 3 added) and `LoaderAlcTests.cs` are byte-identical to baseline and green.
5. The reserved set is exactly `RvtDevHarness.Shim`, `RvtDevHarness.Protocol`, `RvtDevHarness.Core` (impl) and the first two (Core entry); no prefix rule.

## 10. Research gaps
none blocking. Noted, resolved by the tests themselves: (a) the metadata-heap byte patch fixture is a test technique, not an external API; its precondition assert (`GetAssemblyName(...).Name == newName`) proves it at run time, and a failure there must be reported, not worked around. (b) RS-10 "Unverified" items (CLR case-sensitivity of binding, `AssemblyName.Name` null for valid manifests, native body of net48 `nGetFileInformation`) do not affect the design: matching is our own OrdinalIgnoreCase compare, null is refused, and the net48 `GetAssemblyName` behaviour is covered by the H1 live check. UNVERIFIED: that `AssemblyName.GetAssemblyName` accepts the `.dll`-named temp file in `%TEMP%` on net48 without `FileLoadException` ("loaded twice with different evidence", RS-10 A1) - the temp name is unique per call, so it is not expected; confirm at H1 on Debug R24.
