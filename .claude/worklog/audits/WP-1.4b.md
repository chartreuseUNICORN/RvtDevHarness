# Audit WP-1.4b - loader exclusion on every name form, harness-reserved assembly names, ImplLoader.LoadCore [sec]

VERDICT: PASS

No blocker and no major. There are 4 minor findings and 5 notes. Every item in spec 5.1-5.3 is present, with Amendment A1 applied (directory strip before comma cut). The staged diff is exactly the 5 table files. It adds no `InternalsVisibleTo`, no PackageReference, no dialog and no new `ErrorCodes`/`ExitCodes` member. Builds are clean and the unit suite is green at 1106 (1074 + 32). A real net8 probe confirms the defect and the fix. On HEAD, a hot-loaded impl with a sibling `RvtDevHarness.Shim.dll` got that file loaded into its ALC and its code ran. On the snapshot it gets `FileNotFoundException`. net48 was never exposed this way.

The rule is a provenance check, not a hard control. A requester that swaps its own DLL between the name check and the loader's read wins about a third of the time (F2). The spec accepted this as residual 1, but its wording understates who can win the race. It is minor because the gate, QuerySandbox and RailSnapshot rails still apply to whatever loads.

## Findings

| id | sev | file:line | what | evidence / failure scenario | suggested fix |
|---|---|---|---|---|---|
| F1 | minor | src/RvtDevHarness.Shim/LoaderNet48.cs:225-226 | `IsExcluded` is not a strict superset of the old predicate. The old `Path.GetFileNameWithoutExtension` treated `X:` as a volume separator. The new code strips only `\` and `/`. Every input that old code excluded and new code does not has the form `<drive-letter>:<prefix>...`. | Fuzz of old vs new over 170,978 distinct inputs: net8 2411 regressions, net48 3527, and 0 of them without a colon (`regressions WITHOUT a colon: 0` on both runtimes). Examples: `x:RvtDevHarness.Shim.dll` (old T, new F) and `C:RevitAPI.dll` (old T, new F). It is unreachable for any real excluded identity. `ComputeCopyList` passes `Path.GetFileName` of `Directory.GetFiles` results, which cannot contain `:`. No excluded assembly's simple name contains `:`. The runtime rejects `Assembly.Load("x:RvtDevHarness.Shim")` on both TFMs (`FileLoadException: The given assembly name was invalid.` / `...(0x80131047)`). | Add `':'` to the separator set at :225 (`LastIndexOfAny(new[] { '\\', '/', ':' })`) so the predicate stays a strict superset. Add `x:RvtDevHarness.Shim.dll` to test 2. |
| F2 | minor | src/RvtDevHarness.Shim/ImplLoader.cs:151-153, :200 (check) vs LoaderAlc.cs:94 / LoaderNet48.cs:89 (load); spec section 8 residual 1 | The check-to-load TOCTOU on the path entry can be won by the requester itself, not only by a third-party writer. The spec says "a writer racing the two reads could swap the file". In practice the LLM or CLI side owns the impl file and can swap it freely. | Probe S8 (snapshot code): a thread alternates the target between a benign impl and a metadata-`RvtDevHarness.Shim` assembly. Result: `S8 path check->load race: reserved-name loaded 101/300, refused 74, other errors 9` (net8) and `42/300, refused 61, other errors 164` (net48). The harm assessment in the spec still holds. A spoofed name gets no binding privilege: `ProtocolBinderLogic.Resolve` returns `typeof(ProtocolConstants).Assembly` (ProtocolBinderLogic.cs:47), never a name lookup. The ALC still defers Shim (LoaderAlc.cs:312), and the gate, QuerySandbox and RailSnapshot apply. The effect is log and provenance spoofing only. | No change in this WP. In a later loader WP, read the file once and run the name check on those bytes, then load from the same buffer. That needs a bytes-taking path ctor in LoaderAlc/LoaderNet48, or routing `Load` through `LoadFromBytes` after reading. Correct the spec residual wording to "winnable by the requester (measured ~1/3 on net8)". |
| F3 | minor | src/RvtDevHarness.Shim/ImplLoader.cs:216-218 | This is a new availability dependency on the net8 human Accept path. If `%TEMP%\RvtDevHarness` cannot be created or written, the R25+ replay now fails with `load-failed`. Before the change, `LoaderAlc`'s bytes ctor never touched disk. On net48 the loader already needed that directory (LoaderNet48.cs:144-145), so nothing new there. | Probe S7 (TMP pointed at a dir where `RvtDevHarness` is a FILE). HEAD net8: `pristine LoadFromBytes: LOADED name=ProbeImpl`. Snapshot net8: `THREW IOException: Cannot create '...\blockedtmp\RvtDevHarness' because a file or directory with the same name already exists.` net48 fails on both versions. It fails closed: no wrong code runs, and the human sees the failure on Accept. | Accept as stated, or fall back to a per-call `Path.GetTempFileName()`-style location when the shared dir fails. Add it to the H1 checklist so a failure is recognised. |
| F4 | minor | tests/RvtDevHarness.Tests.Unit (no file) | No test reproduces the actual exploit: a net8 impl whose dependency `RvtDevHarness.Shim` sits next to it. The only guard is the predicate test (test 1). If someone later changes `ImplAlc.Load` (LoaderAlc.cs:292-324) to stop consulting `IsExcluded`, or to run it after the disk probe, the suite stays green. | The auditor's probe S1/S2 is that test (HEAD: `Load("RvtDevHarness.Shim") -> LOADED name=RvtDevHarness.Shim ... marker=True`, `static ref FakeShim.Marker -> STATIC-REF FAKE-SHIM-CODE-RAN`; snapshot: `REFUSED FileNotFoundException`). It needs a second fixture assembly that references a `RvtDevHarness.Shim`-named library. | Follow-up (WP-1.4c or a test-only WP): add a HotLoadTarget variant that references a stub named `RvtDevHarness.Shim`, put the stub beside it in the scratch dir, and assert the reference does NOT bind from disk on `ImplLoader.Load` and `LoadFromBytes`. |
| F5 | note | src/RvtDevHarness.Shim/ImplLoader.cs:216-228; spec 5.2 "no check/load race on this path" | The spec claim is not exact. The CHECK reads the temp FILE, not the in-memory `dllBytes`, and `%TEMP%\RvtDevHarness` is writable by the same user. Another same-user process that rewrites `namecheck-*.dll` between `WriteAllBytes` and `GetAssemblyName` makes the check see different bytes from the ones `LoaderAlc`/`LoaderNet48` then load. The name is 32 random bits, but a directory watcher does not need to guess it. | Probe S9: a FileSystemWatcher rewrites the file on Created/Changed. Result: `0/40` wins on both TFMs, so it was not demonstrated; the watcher latency exceeds the window. Exploitation needs a same-user process that is already outside every harness boundary, and the bytes are the ones the human accepted, which already passed `CheckPath` at preview time (KernelServices.cs:252). | Optional hardening: after `WriteAllBytes`, reopen the file with `FileShare.Read` (this denies writers and delete), call `GetAssemblyName`, and compare a re-read through that handle with `dllBytes`. Or write into a fresh per-call `run-*` subdir. Correct the spec sentence. |
| F6 | note | src/RvtDevHarness.Shim/ImplLoader.cs:218-228 | If `File.WriteAllBytes` throws partway (disk full or AV), the partial `namecheck-*.dll` is left behind because the `try/finally` starts after the write. | Reasoned from code. In normal runs nothing leaks: the full unit run left `namecheck after: 0`, and the new tests alone left `namecheck before=0 after=0 scratch=0`. | Move `WriteAllBytes` inside the `try`. |
| F7 | note | src/RvtDevHarness.Shim/ImplLoader.cs:233-247 | `RefuseIfReserved` is an extra private helper the spec did not name. It is behaviour-identical to spec 5.2 CheckPath rules 3-4 and is shared by both checks. | Diff review; message and log text are exactly as prescribed. | None. |
| F8 | note (pre-existing, carry-forward) | src/RvtDevHarness.Shim/CoreHost.cs:24, :243; ShimApp.cs:587-622 | `CoreHost.cs:24` says "A core is only ever loaded from a path a human's `reload-core` named". In fact any protocol client that can reach `/core/reload` loads an arbitrary DLL as the CORE, which runs inside the trust boundary and unbracketed on transport threads. This WP's Core-entry name check refuses only the Shim/Protocol names, so it does not mitigate that. | Reasoned from code (`RouteCoreReload` -> `coreHost.Reload(assemblyPath, app)`; only autoload is hash-verified, CoreHost.cs:262-266). | Belongs to WP-1.2 (session secret) / the plan threat model. Make sure `/core/reload` is token-gated, and correct the CoreHost.cs:24 comment. |
| F9 | note | src/RvtDevHarness.Shim/LoaderNet48.cs:239-245 (newly excluded names) | Newly excluded inputs are bare dotted names that begin with `RvtDevHarness.Shim`/`RvtDevHarness.Protocol` (e.g. `RvtDevHarness.ShimHelpers`) and path or display forms. A legitimate net8 dependency named `RvtDevHarness.Shim<anything>` would now fail to resolve from the impl dir. On net48 it was never copied, because `ComputeCopyList` already excluded its `.dll` file name. No such assembly exists in src, samples, templates or tests (grep of `<AssemblyName>`). | Fuzz "newly excluded" sample, e.g. `' /RvtDevHarness.Shim' old=F`, `RvtDevHarness.Shim old=F new=T`. | None; intended stricter behaviour. |

## Conformance

- Snapshot identity: `git rev-parse :<path>` vs `git hash-object --path=<path>` (applies the repo's `core.autocrlf=true` clean filter) gives `ok=True` for all 5 files. The raw `--no-filters` hashes differ only by CRLF, and the real worktree raw bytes equal the snapshot raw bytes. Snapshot src/ + tests/ (201 files) vs `git archive HEAD src tests` (200 files): the only extra file is `tests/RvtDevHarness.Tests.Unit/ImplLoaderReservedNameTests.cs`. The only content diffs are CoreHost.cs, ImplLoader.cs, LoaderNet48.cs and LoaderNet48Tests.cs. samples/, scripts/, templates/ and Directory.Build.props are byte-identical to HEAD (0 diffs).
- `git diff --cached --numstat`: `1 1 CoreHost.cs`, `118 0 ImplLoader.cs`, `24 2 LoaderNet48.cs`, `299 0 ImplLoaderReservedNameTests.cs`, `36 0 LoaderNet48Tests.cs`. That is exactly the Files table. LoaderAlc.cs, the unit csproj, Messages and KernelServices are untouched.
- CoreHost.cs: exactly one line changed (`-impl = ImplLoader.Load(dllPath, LogDelegate);` / `+impl = ImplLoader.LoadCore(dllPath, LogDelegate);`, :396).
- LoaderNet48Tests.cs: 36 additions, 0 deletions, so the existing tests are untouched.
- Staged diff grep for `InternalsVisibleTo|PackageReference|TaskDialog|MessageBox|ErrorCodes\.|ExitCodes\.` returns nothing. `InternalsVisibleTo` over the shim's `*.cs` returns a count of 0.
- Public signatures are unchanged: `public static LoadedImpl Load(string dllPath, Action<string, Exception?>? log)` and `public static LoadedImpl LoadFromBytes(byte[] dllBytes, byte[]? pdbBytes, string originalDllPath, Action<string, Exception?>? log)` appear as context lines in the diff, and neither loader file's ctors changed. `LoadCore` and `ReservedNameViolation` are `internal`. `ReservedAssemblyNameException` is public sealed : InvalidOperationException with the prescribed message.
- The reserved sets are exactly `{Shim, Protocol, Core}` (impl) and `{Shim, Protocol}` (Core entry), compared with `string.Equals(..., OrdinalIgnoreCase)` after `TrimEnd(' ', '.')`. There is no prefix rule (mutant M2 below proves a test pins this).
- 5.1 order with A1: directory strip (:225-226) comes before the comma cut (:228-229), then trim, then one `.dll`/`.exe` suffix, then trim and the prefix match. `GetFileNameWithoutExtension` no longer appears in `IsExcluded`.

## Reproduced verification (all in `%TEMP%\wp14b-audit-tree`, sequential, `--no-incremental`)

Output DLL timestamps were checked after the builds (22:29-22:30, freshly written).

```
dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R24" -p:SkipAddinDeploy=true --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.27
dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R25" -p:SkipAddinDeploy=true --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.21
dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R24" --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.05
dotnet build src\RvtDevHarness.Core\RvtDevHarness.Core.csproj -c "Debug R25" --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.12
dotnet build src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj -c Debug --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.87
dotnet build src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj -c Debug --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.12
dotnet build tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj -c "Debug R24" --no-incremental
Build succeeded.    0 Warning(s)    0 Error(s)    Time Elapsed 00:00:02.04
pwsh -NoProfile -File scripts\run-unit-tests.ps1   (script resolves the repo root from $PSScriptRoot, so it ran against the snapshot)
Passed!  - Failed:     0, Passed:  1106, Skipped:     0, Total:  1106, Duration: 58 s - RvtDevHarness.Tests.Unit.dll (net8.0)
```

Spec 7 step 6: the only src caller of `ImplLoader.LoadCore` is `src\RvtDevHarness.Shim\CoreHost.cs:396`.

## Probes

**P-1 Fuzz of `IsExcluded`, old (HEAD body verbatim) vs new (snapshot LoaderNet48.cs link-compiled).** Run on .NET 8.0.33 and .NET Framework 4.8.9363. Inputs: every `ExclusionPrefixes` entry in as-is, upper and lower case and the `.Sinks.File`/`X` forms. Each was combined with 14 prefixes (bare, `C:\x\y\`, `C:/x/`, UNC, `\\?\C:\x\`, `x:`, `C:`, `C:\a,b\`, leading space, `file:///`...) and 31 suffixes (`.dll`, `.exe`, `.DLL.dll`, trailing dot/space, ADS `:Zone.Identifier`/`::$DATA`, display-name tails, NUL, TAB, CRLF, `.resources`...). Also tested: full-width dot, Cyrillic look-alike, BOM, ZWSP, Turkish dotted/dotless I, 8.3 `RVTDEV~1.DLL`, and 300k random token strings.
- net8: `distinct=170978 regressions(oldT,newNotT)=2411 newlyExcluded=6109 oldThrows=0 newThrows=0`, with `regressions WITHOUT a colon: 0`.
- net48: `regressions=3527 newlyExcluded=18330 oldThrows=65322 newThrows=0`, with `regressions WITHOUT a colon: 0`. On net48 the old code threw `ArgumentException` on NUL, TAB, `<`, `|` and `"`; the new code never throws.
- Spot checks (old/new): `RvtDevHarness.Shim` F/T; `RvtDevHarness.Shim.dll` T/T; `C:\a,b\RvtDevHarness.Shim.dll` T/T; `Serilog.Sinks.File` T/T; `RvtDevHarness.Shim.DLL.dll` T/T; `RvtDevHarness.Shim.dll.` T/T; `" RvtDevHarness.Shim.dll"` (leading space) F/F; `RvtDevHarness．Shim.dll` (full-width dot) F/F; `RVTDEV~1.DLL` F/F.
- Residuals: leading-space, look-alike, full-width and 8.3 forms are excluded by neither version. They cannot name the real identity, because the binder requires the simple name, and 8.3 names never reach `IsExcluded` (`GetFiles` returns long names).

**P-2 Resolver trace and a real net8/net48 load probe.** Fixtures: `FakeShim` (assembly name `RvtDevHarness.Shim`, marker type) and `ProbeImpl` (statically references `FakeShim`, and also calls `Assembly.Load(name)` from inside its own context). Both sit in one directory, with the fake as `RvtDevHarness.Shim.dll`. Hosts link-compile ImplLoader/LoaderAlc/LoaderNet48/ProtocolBinderLogic from HEAD (old) or from the snapshot (new).

The resolvers pass a bare simple name: LoaderNet48.cs:291 `var simpleName = new AssemblyName(args.Name).Name;` then :310 `if (IsExcluded(simpleName))`, and LoaderAlc.cs:294 `var name = assemblyName.Name;` then :312 `if (LoaderNet48.IsExcluded(name))`, :317 `Path.Combine(_implDir, name + ".dll")`. They pass file names at LoaderNet48.cs:273/278.

| scenario | OLD net8 | NEW net8 | OLD net48 | NEW net48 |
|---|---|---|---|---|
| path load, `Assembly.Load("RvtDevHarness.Shim")` from impl | LOADED name=RvtDevHarness.Shim marker=True | REFUSED FileNotFoundException | REFUSED FileNotFound | REFUSED FileNotFound |
| same, lower-case / full display name | LOADED (both) | REFUSED (both) | REFUSED | REFUSED |
| static reference to `FakeShim.Marker` | `FAKE-SHIM-CODE-RAN` | REFUSED FileNotFoundException | REFUSED | REFUSED |
| bytes load (originalDllPath in that dir), all four above | LOADED / code ran | REFUSED | REFUSED | REFUSED |
| `Assembly.Load("x:RvtDevHarness.Shim")` | FileLoadException invalid name | same | FileLoadException 0x80131047 | same |

So the net8 sibling-shim load was real and is now closed. net48 was not exposed, because `ComputeCopyList` never copied `RvtDevHarness.Shim.dll` (the `.dll` form was already excluded) and the bytes path copies no siblings. In Revit, the deferred name goes to Revit's own default-context resolution. Whether that resolves to the REAL loaded shim is pre-existing, untested here, and goes to H1 (see carry-forward).

**P-3 Reserved-name check (snapshot hosts, both TFMs).**
- S5a impl whose metadata name is `RvtDevHarness.Shim`: `THREW ReservedAssemblyNameException` (HEAD: LOADED).
- S5b the same bytes saved as `Benign.dll`: refused (HEAD: LOADED).
- S5c the same via `LoadFromBytes`: refused, source `<bytes of ...Benign.dll>` (HEAD: LOADED).
- S4 the REAL snapshot-built `RvtDevHarness.Core.dll` via `LoadCore`: `LOADED name=RvtDevHarness.Core` on net8 (R25 build) and on net48 (R24 build).
- S4b the real Core via impl `Load`: refused (intended).
- S4c the fake Shim via `LoadCore`: refused.
- S6 pristine `LoadFromBytes` on net48: LOADED. The temp-file `GetAssemblyName` followed by the `LoadFile` of a copy raises no "different evidence" `FileLoadException` on the .NET Framework 4.8 CLR. This is outside Revit, so H1 still confirms it in Revit.
- net48 `GetAssemblyName` on dirs named `a#b`, `a%20b`, `a b`, `ünï`, `a;b`, `a'b`, `a&b`, `a{x}b`: all returned `ProbeImpl`, so these path characters cause no new failure.

Name variants:
- Culture, version and public key variants cannot evade the check, because only `.Name` is compared.
- Case and trailing dot/space are covered by tests 1/2 and the policy tests.
- Multi-module/netmodule: `GetAssemblyName` reads the manifest module (the identity the loader binds). A netmodule has no manifest, so it throws `BadImageFormatException` and becomes load-failed. This is reasoned.
- Hardlink, symlink, junction and trailing-dot paths: `GetAssemblyName` and the loader follow the same normalisation and links. The only gap is the race (F2). ADS paths on net48: `File.Exists` returns false, so the check is skipped and the loader throws FileNotFound.

**P-4 Path TOCTOU** (F2): net8 `101/300` reserved-name loads, net48 `42/300`.

**P-5 namecheck temp-file swap** (F5): `0/40` on both TFMs; not demonstrated.

**P-6 Temp dir uncreatable** (F3): net8 regression shown; net48 unchanged (it failed before too).

**P-7 Callers** (grep `ImplLoader\.(Load|LoadFromBytes|LoadCore)\(|new LoaderNet48\(|new LoaderAlc\(` over the snapshot `*.cs`):
- src:
  - KernelServices.cs:143 (run/query/eval, `Load`)
  - KernelServices.cs:252 (preview, `Load`)
  - PreviewDecisions.cs:225 (Accept, `LoadFromBytes`)
  - ReRunLastCommand.cs:60 (ribbon, `Load`)
  - CoreHost.cs:396 (`LoadCore`)
  - The loader ctors are called only at ImplLoader.cs:153,158,181,184.
- tests:
  - LoaderNet48Tests.cs:101,162,202,226,227,295,329 (direct ctors, test-only)
  - LoaderAlcTests.cs:138,150,185,216
  - ImplLoaderReservedNameTests.cs
  - DogfoodTests.cs:58,77,91,105, which load `RvtDevHarness.SampleAddin` (not reserved)
- No protocol path reaches the loader ctors outside the facade.
- `LoadCore` is reached only through `CoreHost.LoadCore`, which is called from `Reload` (`/core/reload` request path, CoreHost.cs:243) and `AutoLoad` (hash-verified record, or the installed default path).
- Nothing in src, samples, templates or tests loads `RvtDevHarness.Core` through the impl entry. `<AssemblyName>` grep finds only SampleAddin, Core, Shim, RvtSnippet, rvtharness and Mcp.

**P-8 Logging.** The SECURITY line is emitted with a non-null exception (ImplLoader.cs:244), so each caller logs it at Error level:
- KernelServices.cs:590-592 `if (ex != null) { ShimLog.Error(message, ex);`
- CoreHost.cs:665-667 `if (ex != null) { SafeError(message, ex);`
- PreviewDecisions.cs:511-513 `PreviewRibbon.SafeError(m, ex)`
- ReRunLastCommand.cs:60 `(m, ex) => ShimLog.Error(m, ex)`

Injection is not possible:
- CLEF goes through `JsonCodec.Serialize` (ShimLog.cs:158).
- The plain-text line (ShimLog.cs:108) embeds the raw message. However, the path in it must pass `File.Exists`, and NTFS file names cannot contain CR or LF.
- The metadata name is logged only when it equals a reserved name apart from trailing spaces and dots, so it cannot carry control characters.
- The bytes source is the preview's original path, which had already passed `Load`.

Nothing sensitive is logged; the path and name were supplied by the requester. A cosmetic, pre-existing quirk: a path containing `{x}` is a message-template hole in `@mt`.

## Test quality

- `PatchName` / `PatchedBytes` / `WritePatched`. The precondition is real. `GetAssemblyName(probe).Name == newName` is asserted on a scratch file, then again on the written fixture. Patching the wrong occurrence cannot pass silently. The first `RvtDevHarness.Tests.HotLoadTarget\0` is in `#Strings`, which Roslyn emits before `#Blob`; the custom-attribute blobs that are followed by `00 00` come later. If it ever patched a blob, the name assert would fail loudly. The shared heap entry also renames the namespace, which is harmless because patched fixtures are only named or refused and never have their types used.
- Leaks. A full suite run left `namecheck after: 0` and `reserved scratch subdirs: 0`. A filtered run of the 29 new cases left `run- before=599 after=599 namecheck before=0 after=0 scratch=0`; `run-*` growth comes from pre-existing LoaderNet48 tests. `Dispose_UnloadsCollectibleContext_NoLiveContextsAfterGc` passes in the full run.
- Mutants (copy at `%TEMP%\wp14b-auditor\mut`, filter `ImplLoaderReservedNameTests|LoaderNet48Tests`, 41 cases, unmutated baseline `Passed: 41`):
  - **M1** (remove the `CheckPath` and `CheckBytes` calls) gives `Failed: 8`: `Load_Path_RefusesReservedMetadataName` x3, `Load_Path_RenamedFile_StillRefused`, `LoadCore_RefusesShimAndProtocol` x2, `LoadFromBytes_RefusesReservedMetadataName` x2. This matches the engineer's claim of 8.
  - **M2** (`ReservedNameViolation` as `StartsWith`) gives `Failed: 1`: `ReservedNameViolation_ImplEntry_Accepts("RvtDevHarness.ShimX")`. The exact-match rule is pinned by one case.
  - **M3** (comma cut before directory strip) gives `Failed: 1`: `IsExcluded_EveryResolverForm_IsExcluded` (the A1 input).
  - **M4** (`IsExcluded` reverted to the HEAD body) gives `Failed: 1`: `IsExcluded_BareDottedHarnessNames_AreExcluded` (`Expected: True But was: False`). This confirms the engineer's red-gate report. Test 2 (`EveryResolverForm`) is GREEN on old code, because `GetFileNameWithoutExtension` keeps the prefix for every one of its spec inputs. Its value is pinning A1's order (M3), not reproducing the defect.
- `Load_Path_NotAnAssembly_ThrowsBadImageFormat_NothingLoaded` stays green under M1, because the loader throws BIF too. It pins the documented exception type, not the new check.
- Gap: F4 (no end-to-end dependency-resolution test).

## Carry-forward

- **WP-1.4c**:
  - Add the F4 dependency-resolution test.
  - Consider the F1 one-character fix.
  - If any loader file is opened, close F2 by checking the same bytes that are loaded.
- **WP-1.5 (Python bridge/sandbox)**:
  - Any new load entry must go through `ImplLoader` (never the loader ctors), so it gets `CheckPath`/`CheckBytes`.
  - A bridge that stages bytes on disk inherits F5/F3 (same-user temp dir). Use a per-call directory, and keep the check and the load on one buffer.
  - Residual 2 still stands: hot code can reach the loaded shim via `AppDomain.CurrentDomain.GetAssemblies()` without any resolver, so a Python-side sandbox must not rely on name unresolvability.
- **WP-1.2 / threat model**: F8. `/core/reload` loads any path as the core; ensure it is token-gated, and fix the CoreHost.cs:24 comment.
- **H1 live checks (human)**:
  1. R24 and R25: the sample add-in hot-loads and runs (run, query, preview, Accept).
  2. `reload-core` loads the real Core on both.
  3. A reserved-name impl (patched HotLoadTarget or a project with `<AssemblyName>RvtDevHarness.Shim</AssemblyName>`) is refused with `load-failed` and one `[ERR] SECURITY: refused to hot-load ...` line.
  4. R24 Accept replay works. This is the net48 `CheckBytes` temp-file path, confirmed outside Revit here.
  5. On R25, an impl whose sibling folder holds a copy of `RvtDevHarness.Shim.dll` and that calls `Assembly.Load("RvtDevHarness.Shim")` gets what? Record whether Revit's default-context resolution hands back the REAL loaded kernel. This was not testable here; it is the remaining half of the "Shim stays unresolvable" rail.
  6. Check `%TEMP%\RvtDevHarness\namecheck-*.dll` is empty after a session.

## Spec quality notes

1. Section 6 test 2 was specified as RED before the change. It is green on HEAD (mutant M4), because `GetFileNameWithoutExtension` cuts the display name at its LAST dot and keeps the prefix. Only test 1 reproduces the defect. Section 7 step 1's stop condition ("If tests 1 and 2 PASS") handled this correctly, since test 1 failed.
2. Section 5.2 says "The check reads the same `dllBytes` the loader then loads ... so there is no check/load race on this path". The check reads a temp FILE in a same-user-writable directory (F5).
3. Section 8 residual 1 frames the path race as a third-party writer. The requester controls the file and wins about 1/3 of the time on net8 (F2). The harm analysis (provenance only) still holds.
4. Section 5.1 does not mention that the old predicate also split on the volume separator. That makes "the new body is stricter" false for `X:`-prefixed inputs (F1), although no real identity is affected.
5. Section 5.2 does not state the new net8 dependency on `%TEMP%\RvtDevHarness` for Accept replay (F3).
6. Section 5 line refs (LoaderNet48.cs:269,288, :251,256) are correct against HEAD. In the snapshot they moved by +22 (to :291,:310 and :273,:278) because of the rewrite. Later specs should cite them at the new lines.
