# RS-10: Reading an assembly's simple name without loading it, and the names this repo hot-loads

**Fact Sheet** | .NET Framework 4.8 / .NET 8 / RvtDevHarness loaders | **Date:** 2026-11-09

## Questions Addressed

- PART A (external API): 1. `AssemblyName.GetAssemblyName(string)` signature, exceptions, load-or-lock behaviour. 2. `AssemblyName.Name` vs `FullName`, nullability. 3. Name after a load; file name vs metadata name; friend-assembly matching. 4. Is `System.Reflection.Metadata` in-box on net48 and net8. 5. Getting the name from bytes before loading.
- PART B (this repo): 6. How each loader gets and loads an impl (path vs bytes, temp copy). 7. Name-based checks in the loaders. 8. Assembly names produced by `query` / `eval` snippets. 9. Assembly names of every hot-loadable project, plus `hotreload.json`. 10. How the unit tests exercise the loaders.

## Versions, branches and tags consulted

- dotnet-api-docs `main` (raw XML): `AssemblyName.xml`, `AssemblyLoadContext.xml`, `Assembly.xml`, `System.IO/Path.xml`.
- dotnet/docs `main`: `docs/standard/assembly/friend.md`.
- dotnet/runtime `main` (2026-11 snapshot, not the 8.0.x tag): CoreLib `AssemblyName.cs`; `System.Reflection.Metadata` `MetadataReader.netstandard.cs`.
- microsoft/referencesource `main`: `mscorlib/system/reflection/assemblyname.cs` (the .NET Framework 4.x source).
- Local: `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.33\` (and 8.0.32); `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\`.
- Repo: working tree on branch `feat/kernel-v3`. `src\RvtDevHarness.Shim\KernelServices.cs` has uncommitted edits. I quoted only lines 143 and 252 of that file, which the edits did not touch. Nothing was built or run, and no `rvtharness` command or Revit session was used.
- Process note: the first repo grep ran before `graphify query`. The graph exists (`graphify-out\graph.json`), but I did not use it.

---

## PART A: External API

### A1. `AssemblyName.GetAssemblyName(string)`

- Signature, quoted: `public static System.Reflection.AssemblyName GetAssemblyName (string assemblyFile);` — https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Reflection/AssemblyName.xml#L679
- Remark, quoted: "This will only work if the file contains an assembly manifest. This method causes the file to be opened and closed, but the assembly is not added to this domain." — same file#L722. This is the same remark in the net48 and net8 docs.
- Documented exceptions (same file#L734-L743): `ArgumentNullException` (null path); `ArgumentException` (invalid, e.g. invalid culture); `FileNotFoundException`; `SecurityException` (no path-discovery permission); `BadImageFormatException` (not a valid assembly); `FileLoadException` (loaded twice with different evidence).
- **net48 implementation** (referencesource, https://raw.githubusercontent.com/microsoft/referencesource/main/mscorlib/system/reflection/assemblyname.cs#L195-L213): the comment reads "This method causes the file to be opened and closed." It calls `Path.GetFullPathInternal`, demands `FileIOPermission(PathDiscovery)`, then `return nGetFileInformation(fullPath);`. `nGetFileInformation` is an `InternalCall` extern (same file#L545-L550), so this is native code. The source does not show the native body. The native side is not verified here.
- **net8 implementation** (dotnet/runtime, https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Private.CoreLib/src/System/Reflection/AssemblyName.cs#L174-L182): `GetAssemblyName` delegates through an `[UnsafeAccessor]` to a method whose first parameter is typed `System.Reflection.Metadata.MetadataReader, System.Reflection.Metadata`. So CoreLib forwards to code in `System.Reflection.Metadata.dll`.
- **net8 body** (https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Reflection.Metadata/src/System/Reflection/Metadata/MetadataReader.netstandard.cs#L67-L101): it opens `new FileStream(assemblyFile, FileMode.Open, FileAccess.Read, FileShare.Read, ...)` (#L84), creates a memory-mapped view, runs `new PEReader(...)` and `peReader.GetMetadataReader(...)`, then `mdReader.GetAssemblyDefinition().GetAssemblyName()` (#L97). The `finally` block disposes the reader, accessor, mapping and stream. **It reads metadata only, never calls `Assembly.Load*`, and releases the file handle before returning.** Note that `FileShare.Read` (not `None`) is used, so a concurrent writer is refused while the read runs.
- **Load-or-lock verdict:** on both TFMs the docs say the assembly is not added to the domain. On net8 the source confirms metadata-only reads with the handle closed on return. On net48 the source shows only `nGetFileInformation`; the docs remark is the evidence that it does not add the assembly to the domain.

### A2. `AssemblyName.Name` vs `FullName`; nullability

- `public string? Name { get; set; }` — dotnet-api-docs `AssemblyName.xml#L1005`. The net8 CoreLib field is `public string? Name { get => _name; set => _name = value; }` (asmname_corelib, `AssemblyName.cs#L64-L67`, same file as A1).
- `public string FullName { get; }` — `AssemblyName.xml#L607`. Full name carries version, culture and public-key token.
- net48: `public String Name` at referencesource `assemblyname.cs#L71`; `public String FullName` at `#L295`. The net48 source has no nullable annotations.
- Is `Name` ever null? The API annotates it `string?`, so the type allows null. For a valid manifest the ECMA-335 `Assembly` table requires a name, so a null from `GetAssemblyName` on a valid file is not expected. This is an inference from the annotation and the metadata format, not a quoted rule. The guard `string.IsNullOrEmpty` (as in `LoaderNet48.cs:270`) is still correct.
- Use `Name` (simple name) for prefix rules. `FullName` begins with the simple name followed by `,`, so do not prefix-match `FullName` without parsing it.

### A3. After a load: `Assembly.GetName().Name`; file name vs metadata name; friend matching

- `Assembly.GetName()` is documented only as "Gets an `AssemblyName` for this assembly." — dotnet-api-docs `xml/System.Reflection/Assembly.xml` (`MemberGroup MemberName="GetName"`, signature `public virtual System.Reflection.AssemblyName GetName ();`). The docs do not say whether it returns the manifest name or the file name.
- Identity: the runtime identifies a loaded assembly by its manifest (metadata) name. The file name is not part of identity. **Not quoted from a doc.** This is the standard CLR model, but I have no fetched source line for it, so it is Unverified (see below).
- Friend-assembly matching (`InternalsVisibleTo`): "The friend assembly name that is passed to the attribute must consist of the assembly name and the public key ..." (dotnet/docs `docs/standard/assembly/friend.md#L72-L74`). "If Assembly A is not strong named, the friend assembly name should consist of only the assembly name" (same file#L78). **The doc does not state whether the comparison is case-sensitive.** Unverified.
- Repo consequence: `ImplAlc.Load` resolves a dependency as `Path.Combine(_implDir, name + ".dll")` (`LoaderAlc.cs#L317`). So the ALC assumes the file name equals the simple name. A file whose name differs from its metadata name will not resolve through this path.

### A4. `System.Reflection.Metadata` in-box?

- **net8: yes.** `System.Reflection.Metadata.dll` is in the shared framework: `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.33\System.Reflection.Metadata.dll` (1,115,944 bytes; also present in 8.0.32, 9.0.21 and 10.0.13). CoreLib's `GetAssemblyName` depends on it (A1 citation).
- **net48: no.** The reference-assembly folder `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\` (263 files) has no `System.Reflection.Metadata.dll`. A search of `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\` also found none. So a net48 build cannot use `PEReader` / `MetadataReader` without shipping a NuGet package. That is forbidden for the shim.
- Conclusion: **`AssemblyName.GetAssemblyName(string)` is the only cross-TFM in-box option.** It exists on both (A1). The `PEReader` route is net8-only.

### A5. Name from bytes, before loading

- `GetAssemblyName` takes a file path only (`string assemblyFile`, A1). **There is no `byte[]` overload.** So: no, the name cannot be read from bytes with this API.
- `AssemblyLoadContext.LoadFromStream(System.IO.Stream)` is documented as "Loads the assembly with a common object file format (COFF)-based image containing a managed assembly." — dotnet-api-docs `xml/System.Runtime.Loader/AssemblyLoadContext.xml#L728-L729`. It loads, so it cannot be used to peek at a name.
- Options for the name before loading:
  - **net48 (in-box):** write the bytes to a temp file, then `GetAssemblyName(tempPath)`. The repo already does this: `LoaderNet48.cs:147-150` writes the copy before `Assembly.LoadFile` at `#L166`. Name from the copy, before the load.
  - **net8 (in-box):** `System.Reflection.Metadata` can read from memory (`PEReader` over a byte pointer or `ImmutableArray`), as the net8 body in A1 does with `new PEReader((byte*)..., length)`. This is net8-only (A4).
- The rule "refuse by name before loading" is therefore clean on both TFMs only through a temp file (net48) or `System.Reflection.Metadata` (net8). A simpler design is to read the name from the temp copy, as `LoaderNet48` already does for the file path.

---

## PART B: This repo

### B6. How each loader obtains and loads the impl

- Public facade: `public static LoadedImpl Load(string dllPath, Action<string, Exception?>? log)` — `src\RvtDevHarness.Shim\ImplLoader.cs#L105`. Net8 uses `new LoaderAlc(dllPath, log)` (approx `#L108`); net48 uses `new LoaderNet48(dllPath, log)` (approx `#L113`).
- `public static LoadedImpl LoadFromBytes(byte[] dllBytes, byte[]? pdbBytes, string originalDllPath, Action<string, Exception?>? log)` — `ImplLoader.cs#L132`. Its own doc (approx `#L121-L124`) says `originalDllPath` "is NOT read". Net8 `LoaderAlc(dllBytes, ...)` approx `#L135`; net48 `LoaderNet48(dllBytes, ...)` approx `#L138`.
- **net48 (`LoaderNet48`, path ctor):** `TempDir = NewTempDir();` (`LoaderNet48.cs#L82`). It copies with `ComputeCopyList` (`#L88`), then `copiedTarget = Path.Combine(TempDir, Path.GetFileName(targetDllPath))` (`#L103`), then `Assembly.LoadFile(copiedTarget)` (`#L114`). **File path in, temp copy out, `LoadFile` of the copy.**
- **net48 (bytes ctor):** `TempDir = NewTempDir();` (`#L144`), `copiedTarget = Path.Combine(TempDir, FileNameFor(originalDllPath))` (`#L147`), `File.WriteAllBytes(copiedTarget, dllBytes)` (`#L148`), then `Assembly.LoadFile(copiedTarget)` (`#L166`). The original path is used only for the file name.
- Temp folder: `NewTempDir()` returns `Path.Combine(Path.GetTempPath(), "RvtDevHarness", "run-" + Guid...8 hex)` (`LoaderNet48.cs#L175-L176`). It is a fresh folder per load, under `%TEMP%`.
- **net8 (`LoaderAlc`, path ctor):** `ImplDir = Path.GetDirectoryName(full)` (`LoaderAlc.cs#L81`) and a context named `"RvtDevHarness-" + <file stem> + "-" + 8 hex` (`#L83-L84`). `DllBytes = File.ReadAllBytes(full)` (approx `#L93`), then the context stream-loads the bytes. **No temp copy; no file lock; the impl directory is used for dependency fallback.**
- **net8 (`LoaderAlc`, bytes ctor):** `LoadFromBytesInto(...)` (`LoaderAlc.cs#L101`, `#L160`) calls `ctx.LoadFromStream(dllStream)` (`#L170-L179`). The file is not read.
- **Argument checks (net8 path ctor):** throws `ArgumentException` on an empty path and `FileNotFoundException` on a missing file (`LoaderAlc.cs#L75-L76`, approx).

**Call sites across `src\` (and tests), with what each loads:**

| Call site | Call | What is loaded |
|---|---|---|
| `KernelServices.cs#L143` | `ImplLoader.Load(assemblyPath, LogDelegate)` | Hot-loaded command impl (`InvokeHotLoaded`; the path comes from the request) |
| `KernelServices.cs#L252` | `ImplLoader.Load(assemblyPath, LogDelegate)` | Preview capture impl (`InvokePreview`, path from the request) |
| `PreviewDecisions.cs#L225` | `ImplLoader.LoadFromBytes(option.Bytes, option.PdbBytes, OriginalPathFor(option), LogDelegate)` | Accepted preview change-set, replayed from retained bytes |
| `CoreHost.cs#L396` | `ImplLoader.Load(dllPath, LogDelegate)` | The hot-loadable **Core** (`RvtDevHarness.Core.dll`) |
| `ReRunLastCommand.cs#L60` | `ImplLoader.Load(assemblyPath, ...)` | Last-run impl, re-run from `last-run.json` |
| `tests\RvtDevHarness.Tests.Revit\DogfoodTests.cs#L58`, `#L77`, `#L91`, `#L105` | `ImplLoader.Load(dll, null)` | The sample add-in DLL (`RequireSampleDll()`, `DogfoodTests.cs#L190`) |

- Snippets: `query` / `eval` / `preview` snippets are built into a scratch project. The compiled DLL path is `scratchDir\bin\<cfg>\<tfm>\RvtSnippet.dll` (`src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs#L60-L61`). The CLI sends that path, so the snippet reaches `KernelServices` through the path route. The eval/query "bytes" route is only the preview replay (`PreviewDecisions.cs#L225`).

### B7. Name-based checks in the loaders

- `ExclusionPrefixes` — `LoaderNet48.cs#L36-L44`:
  ```
  "RevitAPI", "AdWindows", "UIFramework", "Serilog", "RvtDevHarness.Shim", "RvtDevHarness.Protocol",
  ```
  The doc comment (`#L31-L35`): "NEVER copied to the temp folder and NEVER answered by the scoped resolve handler — they must unify against the default load context."
- `IsExcluded` — `LoaderNet48.cs#L213-L225`:
  ```
  public static bool IsExcluded(string fileNameOrSimpleName)
  {
      if (string.IsNullOrEmpty(fileNameOrSimpleName)) return false;
      var name = Path.GetFileNameWithoutExtension(fileNameOrSimpleName);
      foreach (var prefix in ExclusionPrefixes)
      {
          if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
      }
      return false;
  }
  ```
  - Comparison: `StringComparison.OrdinalIgnoreCase` (prefix match, case-insensitive, ordinal). Not culture.
  - **Defect (by reading; not run):** `IsExcluded` first calls `Path.GetFileNameWithoutExtension`. The docs define that as the name "minus the last period (.) and all characters following it" (dotnet-api-docs `xml/System.IO/Path.xml#L1287` for the span overload; the string overload's returns text is at `#L1343`). So a **bare simple name** that contains a dot is cut at its last dot. `IsExcluded("RvtDevHarness.Shim")` becomes `"RvtDevHarness"`, which does not start with `"RvtDevHarness.Shim"`, so it returns **false**. The same applies to `"RvtDevHarness.Protocol"`. Names with the file extension (`"RvtDevHarness.Shim.dll"`) work, and the unit test only checks those forms (`tests\RvtDevHarness.Tests.Unit\LoaderNet48Tests.cs#L233-L239`).
  - Who passes bare names: `ResolveFromTemp` passes `simpleName` (`LoaderNet48.cs#L269`, `#L288`), and `ImplAlc.Load` passes `assemblyName.Name` through `LoaderAlc.cs#L312`. So for the ALC path, `RvtDevHarness.Shim` is not deferred. The next step is `Path.Combine(_implDir, name + ".dll")` (`LoaderAlc.cs#L317-L321`), which **would `LoadFromDisk` a second copy of the shim** if the impl directory held `RvtDevHarness.Shim.dll`. The impl directories are repo bin folders, which normally do not hold it, so this is latent, not observed. Protocol is answered earlier by `ProtocolBinderLogic.Resolve` (`LoaderAlc.cs#L304`), so it is not affected.
  - Consequence for the new rule: any "starts with `RvtDevHarness.`" check must run on the bare simple name, not on `GetFileNameWithoutExtension` output. Use `name.StartsWith("RvtDevHarness.", StringComparison.OrdinalIgnoreCase)` directly, or fix `IsExcluded` to strip only a known `.dll` / `.exe` suffix.
- Net8 `ImplAlc.Load` (`LoaderAlc.cs#L292-L324`): returns null for a null/empty name (`#L295-L298`), answers Protocol explicitly (`#L304-L308`), defers on `LoaderNet48.IsExcluded(name)` (`#L312-L315`), and otherwise loads `_implDir\name.dll` (`#L317-L321`).
- Net48 `ResolveFromTemp` (`LoaderNet48.cs#L267-L308`): parses `new AssemblyName(args.Name).Name` (`#L269`), answers Protocol, defers on `IsExcluded(simpleName)` (`#L288`), then looks for `TempDir\simpleName.dll|.exe` (`#L293-L296`).
- `ComputeCopyList` (`LoaderNet48.cs#L232-L265`) skips excluded sibling DLLs with `IsExcluded(name)` where `name` is the file name with `.dll` (`#L251`, `#L256`), so this path works correctly.
- `ProtocolBinderLogic.cs#L71`: `new AssemblyName(trimmed).Name` is used when the input contains a comma; a bare name is returned as is.
- Net48 uses `AssemblyName` parsing only on `args.Name`; it never calls `GetAssemblyName` on impls. **No loader reads an impl's metadata name before loading.** The only name check happens on the name the runtime asks for, or on the file name.

### B8. Assembly names produced by `query` / `eval` snippets

- The CLI writes a scratch project from the constant `SnippetProject` in `src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs` (the same text as `templates\Snippet.csproj.template`). Key lines:
  - `<AssemblyName>RvtSnippet</AssemblyName>` — `DotnetBuildSnippetCompiler.cs#L122` (and `templates\Snippet.csproj.template#L23`).
  - `<RootNamespace>RvtDevHarness.Eval</RootNamespace>` — the same constant (the namespace, not the assembly name).
  - Output: `Path.Combine(scratchDir, "bin", configuration, TfmFor(revitVersion), "RvtSnippet.dll")` — `DotnetBuildSnippetCompiler.cs#L60-L61`.
  - Fixed file names: `ProjectFileName = "RvtSnippet.csproj"` (`#L45`), `SourceFileName = "Snippet.cs"` (`#L46`).
- The `Name = "snippet"` in `ResolvedEntry` (`#L68`) is a label, not the assembly name.
- **Do any generated names start with `RvtDevHarness.`?** No. The assembly is always `RvtSnippet`. Types inside it live in `RvtDevHarness.Eval` (namespace) and the wrapper class is `SnippetWrapper.FullClassName`. Types starting with `RvtDevHarness.` do not matter for an assembly-name rule.

### B9. Assembly names of hot-loadable projects, and `hotreload.json`

- `samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj#L15`: `<AssemblyName>RvtDevHarness.SampleAddin</AssemblyName>`. Net48 and net8 TFMs (`#L20`, `#L26`, `#L33`).
- `src\RvtDevHarness.Core\RvtDevHarness.Core.csproj#L27`: `<AssemblyName>RvtDevHarness.Core</AssemblyName>`.
- `tests\RvtDevHarness.Tests.HotLoadTarget\RvtDevHarness.Tests.HotLoadTarget.csproj`: **no `AssemblyName` element** (the whole file is `#L1-L20`). Its net8 DLL is named `RvtDevHarness.Tests.HotLoadTarget.dll` (the tests look for it: `tests\RvtDevHarness.Tests.Unit\LoaderAlcTests.cs#L22`, `LoaderNet48Tests.cs#L134`). That name implies the SDK default of project-file name; the default rule itself is not fetched or quoted here (Unverified, see below).
- `templates\`: `Snippet.csproj.template` produces `RvtSnippet` (`#L23`). `templates\hotreload.sample.json#L7` uses the placeholder `YourAddin.dll`. No template project carries an `RvtDevHarness.` name.
- `hotreload.json` (repo root): `commands` for `hello`, `throw`, `static-state`, `ui-app` all point at `samples/RvtDevHarness.SampleAddin/bin/{configuration}/{tfm}/RvtDevHarness.SampleAddin.dll` (`hotreload.json` lines 5-20). `core.assemblyPath` is `src/RvtDevHarness.Core/bin/{configuration}/{tfm}/RvtDevHarness.Core.dll` (line 22-ish).
- Not hot-loadable (for completeness): `RvtDevHarness.Shim` (kernel, `RvtDevHarness.Shim.csproj#L14`), `RvtDevHarness.Protocol` (contract library), `RvtDevHarness.Mcp` (`src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj#L6`), `rvtharness` (CLI, `src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj#L6`), and the test projects `RvtDevHarness.Tests.Unit` and `RvtDevHarness.Tests.Revit`.

### B10. How the unit tests exercise the loaders

- `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj`: `LoaderNet48.cs`, `LoaderAlc.cs`, `ImplLoader.cs` are link-compiled (`#L32-L41`). `ProjectReference` to `RvtDevHarness.Tests.HotLoadTarget` (`#L26`).
- `LoaderAlcTests.cs`: `HotTargetTypeName = "RvtDevHarness.Tests.HotLoadTarget.HotTarget"` (`#L21`), `HotTargetDllName = "RvtDevHarness.Tests.HotLoadTarget.dll"` (`#L22`). It copies that DLL into a scratch folder (`#L36-L39`) and calls `ImplLoader.Load(dll, null)` (`#L150`, `#L185`, `#L216`) and `ImplLoader.LoadFromBytes(dllBytes, null, originalDllPath, null)` (`#L138`). The core stub is `CoreStubTypeName = "RvtDevHarness.Tests.HotLoadTarget.CoreTargetStub"` (`#L24`).
- `LoaderNet48Tests.cs`: `srcDll = Path.Combine(binDir, "RvtDevHarness.Tests.HotLoadTarget.dll")` (`#L134`); `loader.LoadedAssembly.GetType("RvtDevHarness.Tests.HotLoadTarget.CoreTargetStub", ...)` (`#L163`); the bytes path (`#L190-L196`). It also checks `IsExcluded` on names with extensions (`#L233-L239`) — no test covers a bare dotted name, which is why the defect in B7 is not caught.
- `CoreHostLogicTests.cs#L210`: loads `RvtDevHarness.Tests.HotLoadTarget.dll` through `Assembly.LoadFile` as a hot-loaded core stand-in.
- Test assemblies themselves (`RvtDevHarness.Tests.Unit`) are never hot-loaded.

---

## Closing table: hot-loadable assemblies vs the `RvtDevHarness.` prefix rule

Rule under test: "refuse any hot-loaded impl whose assembly simple name starts with `RvtDevHarness.`" (case-insensitive, literal).

| assembly | simple name | load path / call site | refused by a literal prefix rule? |
|---|---|---|---|
| SampleAddin (commands `hello`, `throw`, `static-state`, `ui-app`) | `RvtDevHarness.SampleAddin` | `hotreload.json` → `KernelServices.cs#L143` / `ReRunLastCommand.cs#L60`; `DogfoodTests.cs#L58` | **YES** |
| Core (the hot-loadable core) | `RvtDevHarness.Core` | `hotreload.json` `core.assemblyPath` → `CoreHost.cs#L396` | **YES** |
| HotLoadTarget (test-only target and `CoreTargetStub`) | `RvtDevHarness.Tests.HotLoadTarget` | unit tests only: `LoaderAlcTests.cs#L150`, `LoaderNet48Tests.cs#L134`, `CoreHostLogicTests.cs#L210` | **YES** (only in tests) |
| Snippets (`query` / `eval` / `preview`) | `RvtSnippet` | `DotnetBuildSnippetCompiler.cs#L61`, `#L122` → `KernelServices.cs#L143` / `#L252`; replay `PreviewDecisions.cs#L225` | NO |
| Template user add-in (placeholder `YourAddin.dll`) | `YourAddin` (placeholder) | `templates\hotreload.sample.json#L7` | NO |

Not hot-loaded, listed for the rule's scope: `RvtDevHarness.Shim`, `RvtDevHarness.Protocol` (both already excluded), `RvtDevHarness.Mcp`, `rvtharness`, `RvtDevHarness.Tests.Unit`, `RvtDevHarness.Tests.Revit`.

**Read of the table:** a literal prefix rule refuses the sample add-in, the Core, and the test target. It would break the product: `hotreload.json` and the Core load path. So the rule needs an **exemption** or a **rename**. Renaming the Core and sample add-in would change the `hotreload.json` paths and the tests' name strings. An exemption set by name (for example, allow exactly `RvtDevHarness.Core` and `RvtDevHarness.SampleAddin`, or exempt by a marker attribute) is the smaller change. This is a design choice for the engineer or PM, not for this sheet.

---

## Unverified / could not find

- **Case sensitivity of assembly name matching** (CLR binder, and whether `InternalsVisibleTo` names compare case-sensitively). The friend doc (`dotnet/docs docs/standard/assembly/friend.md#L72-L78`) does not say. `loading-managed.md` (dotnet/docs `docs/core/dependency-loading/loading-managed.md`) does not state it either (checked; the only "case" hit is unrelated). Not settled.
- **Identity by manifest name vs file name at runtime.** The repo's own design relies on file name = simple name (`LoaderAlc.cs#L317`). No fetched doc or source line proves the CLR rule; the `Assembly.GetName` doc is silent on it. Not settled from source.
- **Native body of `nGetFileInformation` (net48).** Only the managed call site (referencesource `assemblyname.cs#L203-L213`, `#L550`) was read. The native implementation was not fetched.
- **`AssemblyName.Name` null in practice.** Typed `string?` (docs `AssemblyName.xml#L1005`); non-null for valid manifests is an inference, not quoted.
- **Default `AssemblyName` for `RvtDevHarness.Tests.HotLoadTarget`.** No `AssemblyName` element (csproj read in full); the SDK default rule was not fetched. The DLL name the tests expect is quoted (`LoaderAlcTests.cs#L22`).
- **`IsExcluded` on bare dotted names (B7 defect).** Established by reading the code and the `Path.GetFileNameWithoutExtension` doc (`Path.xml#L1287`, `#L1343`). **Not run.** A scratch test would confirm it, but this sheet did not build or run code (boundaries).
- **Net8 `System.Reflection.Metadata` source line for the `MetadataReader` class name.** The method is at `MetadataReader.netstandard.cs#L67`; the enclosing class declaration was not checked. The net8 version was checked against the `main` branch, not the 8.0.x tag; drift not checked.
- **`RequireSampleDll()` path** (`DogfoodTests.cs#L190`). The method body was only partly read; the exact DLL path was not traced.
- **`KernelServices.cs`** has uncommitted edits in the working tree. Only lines 143 and 252 were quoted; the surrounding context may change.
- **Revit 2024 / 2025 / 2026 differences** for any of the above: not applicable here. The shim's TFMs (net48 / net8.0-windows) are the only split; no Revit-version-specific naming was found.
