# RS-17 — Shim install manifest and bin selection for Revit 2023 / 2026 / 2027

Date: 2026-11-19. Researcher role, read-only. The only file written is this sheet.

## Questions asked

1. Does Revit 2027 still load per-user manifests from `%APPDATA%\Autodesk\Revit\Addins\2027\`?
2. Is the current `RvtDevHarness.Shim.addin` valid for the 2023, 2026 and 2027 manifest schemas? What is required or new, what happens by default, and does the default context affect the shim's ALC hot loader?
3. Does any code under `src\` use BinaryFormatter, SoapFormatter or another API that throws or is removed on .NET 9/10?
4. Trace `InstallShimCommand`'s bin-folder selection for 2023, 2026 and 2027: directories searched, what `allowLegacyLayout` does for 2023, and whether anything other than `TfmFor` hardcodes net8.

## Sources, versions, branches

- Repo root `C:\Users\mattycakes\source\repos\vibe-coding\RvtDevHarness`, branch `docs/snippet-usage-notes` (read-only; no git writes, no build, no Revit launch). Repo paths below are relative to that root.
- Graphify: `graphify-out/graph.json` exists. `graphify query` was run before the first codebase grep.
- Prior sheet: `.claude\worklog\research\RS-16-revit-versions-23-26-27.md` (TFMs, ElementId, 2026/2027 manifest types). Not duplicated here.
- Local installs, read-only: `C:\Program Files\Autodesk\Revit 2023\` and `Revit 2026\` (`RevitAPI.xml`, `RevitAddInUtility.xml`, `AddIns\**\*.addin`). No 2027 install.
- Autodesk Revit 2027 blog, pulled raw with curl: `https://blog.autodesk.io/revit-2027-sdk-net-10-api-changes-and-additions/` (saved to the job scratchpad as `rs17-blog.html`; the line numbers below refer to a tag-stripped copy `rs17-blog.txt` in the same folder, so they are approximate).
- .NET 9 and .NET 10 compatibility indexes, raw: `https://raw.githubusercontent.com/dotnet/docs/main/docs/core/compatibility/9.0.md`, `.../10.md`, `.../serialization/9.0/binaryformatter-removal.md`.
- dotnet/runtime `release/10.0`, raw: `https://raw.githubusercontent.com/dotnet/runtime/release/10.0/src/libraries/System.Net.Requests/src/System/Net/WebRequest.cs`.
- .NET SDK 10.0.402 targets, local: `C:\Program Files\dotnet\sdk\10.0.402\Sdks\Microsoft.NET.Sdk\targets\Microsoft.NET.DefaultOutputPaths.targets`.

---

## Q1. Per-user manifests in Revit 2027

- [verified] Autodesk's 2027 blog says per-user add-in locations are still supported: "Per-user add-in locations are still supported, but this change affects how Revit discovers add-ins installed for all users. It also changes the value returned by Application.AllUsersAddinsLocation". Source: `https://blog.autodesk.io/revit-2027-sdk-net-10-api-changes-and-additions/#add-in-installation-folder-changes`, scratch copy `rs17-blog.txt#L1263` (approx).
- [verified] The only folder move the blog describes is the all-user one: "Revit no longer looks for machine-wide add-ins under ProgramData. Instead, the all-user locations now move under Program Files", with `C:\ProgramData\Autodesk\Revit\Addins\20XX` becoming `C:\Program Files\Autodesk\Revit\Addins\20XX`. Same source, `rs17-blog.txt#L1263-L1271` (approx).
- [verified] The per-user `.addin` folder is exposed as an API property in 2023 and 2026: `P:Autodesk.Revit.ApplicationServices.Application.CurrentUserAddinsLocation`, summary "The folder location for .addin files for the current user." Sources: `C:\Program Files\Autodesk\Revit 2023\RevitAPI.xml#L247761-L247764`; `C:\Program Files\Autodesk\Revit 2026\RevitAPI.xml#L270781-L270784`.
- [unverified] The literal string `%APPDATA%\Autodesk\Revit\Addins\2027\` is not stated in any source read. The repo uses it at `src/RvtDevHarness.Cli/Commands/InstallShimCommand.cs#L77` (`Path.Combine(env.AppDataRoot, "Autodesk", "Revit", "Addins", revitVersion)`), and `AppDataRoot` is `Environment.SpecialFolder.ApplicationData` (`src/RvtDevHarness.Cli/CliEnvironment.cs#L251`). The XML remarks that show `C:\Users\[UserName]\AppData\Roaming\Autodesk\[ProductType]\[ReleaseName]` describe `CurrentUsersDataFolderPath` and `CurrentUsersAddinsDataFolderPath` (AddinsData), not the `.addin` folder: `Revit 2023/RevitAPI.xml#L247736-L247747`.

**Answer Q1:** Autodesk says the per-user location still works in 2027. The exact per-user path string is not confirmed for 2027 (unverified). The 2027 change is only the all-user location.

**Version notes (Q1):** 2023 and 2026: per-user `.addin` folder exposed via `CurrentUserAddinsLocation` (verified; string unverified). 2027: per-user still supported (blog, verified); all-user moved to Program Files (blog, verified); string unverified.

---

## Q2. Manifest validity for 2023, 2026, 2027

### The current manifest (quoted)

- [verified] The template, quoted exactly (the installer replaces only `{SHIM_DLL_PATH}`): `<RevitAddIns>` / `<AddIn Type="Application">` / `<Name>RvtDevHarness Shim</Name>` / `<Assembly>{SHIM_DLL_PATH}</Assembly>` / `<FullClassName>RvtDevHarness.Shim.ShimApp</FullClassName>` / `<AddInId>09958eed-04f3-4ac0-b6fd-c938f818a1ba</AddInId>` / `<VendorId>RVTH</VendorId>` / `<VendorDescription>RvtDevHarness developer hot-reload harness</VendorDescription>`. There is no `<ManifestSettings>`, no `<ClientId>`, and no `<ContextName>`. Source: `src/RvtDevHarness.Shim/RvtDevHarness.Shim.addin#L6-L15`.
- [verified] The installer's token substitution: `var manifest = template.Replace(ShimDllPathToken, deployedDll);` (`src/RvtDevHarness.Cli/Commands/InstallShimCommand.cs#L121-L125`).

### Required and optional elements (2023 and 2026 schema, from the local utility XML)

- [verified] Required-value warnings in 2023 and 2026 (`RevitAddInUtility.xml`): `NoApplicationName` ("Missing the required value of the Name node for application add-in"), `NoAssembly`, `NoFullClassName`, `NoClientId` ("Missing the required value of the ClientId node"), `NoVendorId` ("Missing the required value of the VendorId node"). Sources: `C:\Program Files\Autodesk\Revit 2023\RevitAddInUtility.xml#L95-L123` (approx; the `F:WarningType.*` members), and the same members in `Revit 2026\RevitAddInUtility.xml#L77-L124` (approx). The shim's template supplies Name, Assembly, FullClassName and VendorId, so it covers all four of these.
- [verified] Both element spellings are accepted by Autodesk's own shipped manifests in the same install. Over `C:\Program Files\Autodesk\Revit 2026\AddIns\` a recursive grep found `<AddInId>` in 64 files and `<ClientId>` in 60 files. Examples: `Revit 2026\AddIns\AutoLoader\Autodesk.AutoLoader.Application.addin#L6` (`<AddInId>896a245b-94a3-45cf-9ead-64e0e2c6451d</AddInId>`) and `Revit 2026\AddIns\AddInsManager\Autodesk.AddInsManager.addin#L6` (`<ClientId>19B8B66A-E435-44DA-8B98-4A6EC6E517E1</ClientId>`). In 2023: `Revit 2023\AddIns\AutoLoader\AutoLoader.addin` uses `<AddInId>`, and `Revit 2023\AddIns\CivilAlignments\Autodesk.CivilAlignments.Application.addin` uses `<ClientId>` (grep match; no line). So `AddInId` is accepted in 2023 and 2026 (verified by shipped files).
- [verified] `VendorDescription` is optional here: the 2026 `RevitAddInItem.VendorDescription` property exists (`Revit 2026\RevitAddInUtility.xml#L426-L430`, approx), and the shipped 2026 AddInsManager manifest carries it.

### 2026 manifest settings

- [verified] 2026 defines `RevitAddInManifestSettings` with `UseRevitContext`, `ContextName` and `UnifyInAddInManager`. Quoted: `UseRevitContext`: "If the this option is not specified in the manifest, the Add-In will be loaded to the default Revit context." `ContextName`: "If not set, the Add-in will load in a separate context created for its folder." `UnifyInAddInManager` (`<since>2026.2</since>`): "This property is optional, with the default value set to false." Source: `C:\Program Files\Autodesk\Revit 2026\RevitAddInUtility.xml#L645-L666`.
- [verified] The shipped 2026 AutoLoader manifest puts `ManifestSettings` as a sibling of `AddIn`, not nested in it: `<AddIn Type="Application">...</AddIn>` then `<ManifestSettings><UseRevitContext>False</UseRevitContext></ManifestSettings>` inside `<RevitAddIns>`. Source: `C:\Program Files\Autodesk\Revit 2026\AddIns\AutoLoader\Autodesk.AutoLoader.Application.addin#L10-L12`.
- [verified] 2023 has no manifest-settings type: 0 hits for `ManifestSettings` in `C:\Program Files\Autodesk\Revit 2023\RevitAddInUtility.xml`.

### 2027 manifest schema (Autodesk blog sample)

- [verified] The 2027 sample, quoted from the tag-stripped copy (tags shown lowercase in the blog): `<revitaddins>` / `<addin type="Application">` / `<clientid>00000000-0000-0000-0000-000000000000</clientid>` / `<fullclassname>Plugin.App</fullclassname>` / `<name>Test Plugin</name>` / `<manifestsettings>` with `<userevitcontext>False</userevitcontext>`, `<contextname>`, `<useallcontextsfordependencyresolution>True</useallcontextsfordependencyresolution>`, `<publicassemblies>` (`<assembly>` entries) and `<dependencies>` (`<dependsonclientid clientid="...">`, `<dependsoncontext contextname="Default">`). Source: `https://blog.autodesk.io/revit-2027-sdk-net-10-api-changes-and-additions/#add-in-isolation-and-dependency-management`, scratch copy `rs17-blog.txt#L1171` and `#L1228-L1245` (approx).
- [verified] New 2027 types named by the blog: `AddInDependencyBase`, `ClientIdDependency`, `ContextNameDependency`. Same source, `rs17-blog.txt#L1171-L1181` (approx).
- [verified] The 2027 sample uses `ClientId`, and it has no `VendorId`, `VendorDescription` or `AddInId` element. The blog does not say which elements are required.
- [unverified] Whether 2027 still accepts `<AddInId>` (the shim's spelling). The shipped 2026 files accept both, but no 2027 install exists to test.
- [unverified] Whether 2027 still requires `<VendorId>` (2023 and 2026 warn when it is missing; the 2027 blog sample omits it).

### Default behaviour without the new elements

- [verified, 2026] Per `RevitAddInUtility.xml#L645-L666`, when `UseRevitContext` is absent the add-in "will be loaded to the default Revit context". The `ContextName` remark says "If not set, the Add-in will load in a separate context created for its folder." These two remarks do not say how they combine when neither is set. The shim sets neither.
- [verified, 2023] No isolation element exists in 2023 (see above). The default load context for 2023 is not documented in the sources read.
- [unverified, 2027] The blog gives no default for an absent `userevitcontext`. Its sample sets it to `False` explicitly, which does not show the default.

### Does the default context affect the ALC hot loader?

- [verified, code] The impl loader is a collectible `AssemblyLoadContext` (`src/RvtDevHarness.Shim/LoaderAlc.cs#L308-L317`, class `ImplAlc`, `base(name, isCollectible: true)`). Its `Load` override answers `RvtDevHarness.Protocol` explicitly through `ProtocolBinderLogic.Resolve` (`LoaderAlc.cs#L325-L331`). It returns `null` for excluded names so they "defer to the default context and unify across the boundary" (`LoaderAlc.cs#L336-L339` and the summary at `LoaderAlc.cs#L14-L18`). Excluded names include RevitAPI*, Serilog, the shim and the protocol.
- [verified, code] So the hot loader's unification assumes `RevitAPI` and the shim/Protocol identity are resolvable from the default context. If the shim ran in its own context (2026 `UseRevitContext=False` or a `ContextName`, or the 2027 equivalent), that assumption would change. The code has no path that tests it.
- [unverified] Whether an isolated shim still unifies `IHarnessCore` with the core, and whether `RevitAPI` resolves from the default context under a 2026 or 2027 isolated manifest. No live test was run and no Autodesk statement on loader behaviour was found.

**Answer Q2:** The current template has the core elements (`Name`, `Assembly`, `FullClassName`, `AddInId`, `VendorId`, `VendorDescription`). It has no `ManifestSettings` or 2027 dependency elements, and none are required by any source read. For 2023 and 2026 it matches the shipped schema; for 2027 it is valid in the sense that no 2027 requirement is documented, but `AddInId` and `VendorId` acceptance in 2027 is unverified. Per the 2026 docs, the default context when `UseRevitContext` is absent is the default Revit context, not the add-in's own context. Changing that would affect the ImplAlc unification (unverified in live Revit).

**Version notes (Q2):**
- 2023: schema has no `ManifestSettings`; `AddInId` and `ClientId` both accepted (shipped files); required warnings include VendorId.
- 2026: `ManifestSettings` (sibling of `AddIn`) with `UseRevitContext`, `ContextName`, `UnifyInAddInManager` (since 2026.2); default context per the XML remark.
- 2027: `ManifestSettings` with `userevitcontext`, `contextname`, `useallcontextsfordependencyresolution`, `publicassemblies`, `dependencies`; `AddInId` and `VendorId` acceptance unverified; defaults unverified.

---

## Q3. BinaryFormatter, SoapFormatter and other .NET 9/10 breaking APIs under src

Grep command (scope: `src`, all `*.cs`, `*.csproj` and config):
`grep -rn -E "BinaryFormatter|SoapFormatter|NetDataContractSerializer|LosFormatter|ObjectStateFormatter|System\.Runtime\.Remoting|CreateDomain|Thread\.Abort|AppDomain|Serialization\.Formatters|SerializationInfo|\[Serializable\]|ISerializable" src`, plus a second sweep for `WebRequest|SecureString|RijndaelManaged|MD5CryptoServiceProvider|ConfigurationManager|WindowsIdentity|Impersonat|CodeAccessPermission|SecurityPermission|PrincipalPermission|SetAppDomainPolicy|Thread\.Suspend|RemotingConfiguration|EnableUnsafeBinaryFormatter|SYSLIB[0-9]+|DataContractSerializer|XmlSerializer|System\.Drawing|GetDelegateForFunctionPointer`.

- [verified] No use of `BinaryFormatter`, `SoapFormatter`, `NetDataContractSerializer`, `LosFormatter`, `ObjectStateFormatter`, Remoting, `AppDomain.CreateDomain`, `Thread.Abort`, `[Serializable]` or `ISerializable` in any `src` `.cs` file. The only hits are `AppDomain.CurrentDomain.AssemblyResolve` (`src/RvtDevHarness.Shim/LoaderNet48.cs#L98`, `#L161`, `#L349`; `src/RvtDevHarness.Shim/ProtocolBinder.cs#L50`, `#L65`). That is the event, not a removed API, and `ProtocolBinder.cs#L15` says it is "wrapped in `#if !NET`".
- [verified] BinaryFormatter throws on .NET 9+: "The 'in box' BinaryFormatter implementation now throws exceptions at runtime in all cases." and "Those settings are also removed." Source: `https://raw.githubusercontent.com/dotnet/docs/main/docs/core/compatibility/serialization/9.0/binaryformatter-removal.md#L6` and `#L16`. Also `https://raw.githubusercontent.com/dotnet/docs/main/docs/core/compatibility/9.0.md#L116`.
- [verified] The `EnableUnsafeBinaryFormatterSerialization` switch is removed in .NET 9. Hits only in generated `bin\` runtimeconfig files (`src/RvtDevHarness.Mcp/bin/Debug/net8.0/RvtDevHarness.Mcp.runtimeconfig.json#L15`, `src/RvtDevHarness.Core/bin/Debug R26/net8.0-windows/RvtDevHarness.Core.runtimeconfig.json#L11`). These are SDK-generated build output, not source, and no code reads the switch.
- [verified, obsolete not removed] `WebRequest.Create` / `HttpWebRequest` is used in `src/RvtDevHarness.Shim/McpServerLauncher.cs#L755-L757` with `#pragma warning disable SYSLIB0014` and `(HttpWebRequest)WebRequest.Create(...)`. In dotnet/runtime `release/10.0`, `WebRequest.Create` carries `[Obsolete(Obsoletions.WebRequestMessage, DiagnosticId = Obsoletions.WebRequestDiagId, UrlFormat = ...)]` (`webrequest10.cs#L151-L152`) and the class carries the same attribute family. No `error: true` is set, so it is a warning, not an error. Not removed. Shim is net48 on 2024 and net8.0-windows on 2025/2026. The 2027 TFM is an unverified inference (see Q4).
- [verified, not listed] `WindowsIdentity` is used at `src/RvtDevHarness.Shim/PipeServer.cs#L95` and `src/RvtDevHarness.Shim/SessionSecret.cs#L151`. It is not listed in the .NET 9 or .NET 10 compatibility indexes read (`9.0.md`, `10.md`). Not a removal per those sources; behaviour on Revit 2027 unverified.
- [verified, none] `SecureString`, `RijndaelManaged`, `MD5CryptoServiceProvider`, `ConfigurationManager`, `CodeAccessPermission`, `ServicePointManager` and `System.Drawing`: no hits in `src` source. Only in `obj\project.assets.json` (generated).
- [verified] The .NET 10 compatibility index has no collectible-ALC or AssemblyLoadContext entry (grep of `10.md`: 0 hits). WPF rows exist (`10.md` WPF section, `#L167-L172`), and the shim sets `<UseWPF>true</UseWPF>` (`src/RvtDevHarness.Shim/RvtDevHarness.Shim.csproj#L23`).

**Answer Q3:** No hits for BinaryFormatter, SoapFormatter or any other removed serializer in `src`. Two things to note: `WebRequest` is obsolete (warning) and used by the shim; `WindowsIdentity` is used but not listed as changed.

**Version notes (Q3):** .NET 8 (2025/2026): BinaryFormatter switch present but no code uses it. .NET 9/10 (2027): BinaryFormatter throws; switch removed; `WebRequest` obsolete (warning). Behaviour inside Revit 2027 unverified.

---

## Q4. Bin-folder selection for 2023, 2026, 2027

### Trace

1. Source directory resolution. With no `--source`, the installer finds the repo root by walking up from `AppContext.BaseDirectory` (`DeployHelpers.FindRepoRoot`, `src/RvtDevHarness.Cli/Commands/InstallShimCommand.cs#L283`), sets `binRoot = <repo>\src\RvtDevHarness.Shim\bin` (`#L291`), and calls `SelectVersionedSourceDir(binRoot, revitVersion, ...)` (`#L298`).
2. Filter inputs. `expectedTfm = RevitVersionMap.TfmFor(revitVersion)` (`#L314`), `shortRv = RevitVersionMap.ShortFor(revitVersion)` (`#L315`), `allowLegacyLayout = string.CompareOrdinal(revitVersion, "2024") <= 0` (`#L322`), `buildHint = dotnet build ... -c "Debug R{shortRv}"` (`#L323`).
3. Search. `Directory.EnumerateFiles(binRoot, ShimDllName, SearchOption.AllDirectories)` (`#L326`), so the whole `bin` tree is searched recursively for `RvtDevHarness.Shim.dll`.
4. Filter. `MatchesVersion(binRoot, f.DirectoryName!, expectedTfm, shortRv, allowLegacyLayout)` (`#L328`). The relative path is split on directory separators (`#L354-L356`). A directory must have a segment equal to `expectedTfm` (`#L358`, OrdinalIgnoreCase). Then it needs a segment `Debug R{rv}` or `Release R{rv}` (`#L364-L370`). Only if `allowLegacyLayout` may it instead have an exact segment `Debug` or `Release` (`#L372-L377`).
5. Choice. `OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()` (`#L329-L330`), so the newest surviving DLL wins. If nothing survives: the error `No RvtDevHarness.Shim.dll for Revit {V} ({expectedTfm}) found under '{binRoot}'. Build it first: {buildHint}` (`#L332-L337`).
6. `TfmFor` itself: `return year <= 2024 ? "net48" : "net8.0-windows";` (`src/RvtDevHarness.Protocol/RevitVersionMap.cs#L26`). `ShortFor` is `revitVersion.Substring(2)` (`RevitVersionMap.cs#L33`).

### Per-version result

- **2023.** `expectedTfm` = `net48` (`RevitVersionMap.cs#L26`). `shortRv` = `23`. `allowLegacyLayout` = true (`InstallShimCommand.cs#L322`). No `Debug R23` or `Release R23` exists: the shim csproj's Configurations list is `Debug;Release;Debug R24;Debug R25;Debug R26` (`src/RvtDevHarness.Shim/RvtDevHarness.Shim.csproj#L8`). So the only way to match is the legacy path, which needs an exact `Debug` or `Release` segment. On disk, `src/RvtDevHarness.Shim/bin/Debug/net48/RvtDevHarness.Shim.dll` exists. `bin/Debug R24/net48` does not match, because its segment is `Debug R24`, not `Debug`.
  - **Problem:** the plain `Debug` configuration sets `RevitVersion` to 2024 by default (`RvtDevHarness.Shim.csproj#L11`, the fallback when the configuration name lacks R25/R26), so the 2023 candidate is a build compiled against 2024 Revit API (Nice3point 2024.0.* per RS-16). The installer would deploy it to 2023 with no warning. Whether a 2024-built shim loads in Revit 2023 is unverified.
  - Deployed to `%LOCALAPPDATA%\RvtDevHarness\shim\2023` (`InstallShimCommand.cs#L75`) and the manifest to `%APPDATA%\Autodesk\Revit\Addins\2023` (`#L77`).
- **2026.** `expectedTfm` = `net8.0-windows` (`RevitVersionMap.cs#L26`). `shortRv` = `26`. `allowLegacyLayout` = false (`InstallShimCommand.cs#L322`, `"2026"` > `"2024"`). Matching directory: `src/RvtDevHarness.Shim/bin/Debug R26/net8.0-windows/` (exists on disk; csproj Configurations `#L8`, `RevitVersion` 2026 `#L10`, TFM `net8.0-windows` `#L38-L41`). `bin/Debug R25/net8.0-windows` is excluded, because its segment is `Debug R25`.
- **2027.** `expectedTfm` = `net8.0-windows` (current `TfmFor`; `RevitVersionMap.cs#L26`). `shortRv` = `27`. `allowLegacyLayout` = false. No `Debug R27` or `Release R27` configuration exists (`RvtDevHarness.Shim.csproj#L8`), and no `bin/*R27*` directory exists on disk. The installer therefore fails with `No RvtDevHarness.Shim.dll for Revit 2027 (net8.0-windows) found...` (`InstallShimCommand.cs#L332-L337`).
  - **The printed build hint is wrong:** `dotnet build src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj -c "Debug R27"` (`#L323`). By the csproj rules, a `Debug R27` build gets `RevitVersion` = 2024 (`RvtDevHarness.Shim.csproj#L9-L11`), then `TargetFramework` = `net48` (`#L27-L30`), so it lands in `bin/Debug R27/net48/` and `MatchesVersion` rejects it (wrong TFM). Derived from the csproj; not built (build not permitted for this task).
  - When WP-MV.1 changes `TfmFor` to `net10.0-windows` for 2027+, the directory must be `bin\Debug R27\net10.0-windows\`. That also needs a csproj configuration and a TFM branch for 2027 (the csproj has no 2027 branch). That is not in place yet.

### Output path shape (why the segments match)

- [verified, SDK] The SDK appends the TFM to the output path by default: `AppendTargetFrameworkToOutputPath` defaults to `true` (`C:\Program Files\dotnet\sdk\10.0.402\Sdks\Microsoft.NET.Sdk\targets\Microsoft.NET.DefaultOutputPaths.targets#L25`). The platform segment is off unless `PlatformName` is not AnyCPU (`#L26-L28`). `OutputPath` is `$(BaseOutputPath)$(Platform)$(Configuration)\` (`#L104`) and the TFM is appended at `#L141-L146`. The on-disk folders confirm this shape: `bin/Debug R25/net8.0-windows/`, `bin/Debug R26/net8.0-windows/`, `bin/Debug R24/net48/`, `bin/Debug/net48/`.

### Core selection (same installer, secondary)

- [verified] `InstallCore` resolves the core in order: `--core-source` (`InstallShimCommand.cs#L210-L215`), then the `hotreload.json` core entry (`#L220-L234`), then next to the shim source (`#L236-L239`).
- [verified] The `hotreload.json` core entry is `"assemblyPath": "src/RvtDevHarness.Core/bin/{configuration}/{tfm}/RvtDevHarness.Core.dll"` with `"configuration": "Debug R{rv}"` (`hotreload.json#L30-L34`). `{tfm}` expands through `RevitVersionMap.ExpandTokens` (`src/RvtDevHarness.Protocol/HotReloadConfig.cs#L177`), which calls `TfmFor`. For 2023 that is `Debug R23`, which does not exist, so the resolver falls back to the shim source directory.

### Hardcoded TFMs outside TfmFor

- [verified] `InstallShimCommand.cs` has no TFM literal in code. `net8` and `net48` appear only in comments (`#L100`, `#L156`, `#L267-L268`, `#L304`).
- [verified] `DeployHelpers.ShimPatterns` = `{ "*.dll", "*.pdb" }` (`src/RvtDevHarness.Cli/Commands/DeployHelpers.cs#L53`). No TFM.
- [verified] `src/RvtDevHarness.Cli/Commands/InstallMcpCommand.cs#L249` and `#L258` hardcode `"net8.0"` for the MCP server bin path. This is the Revit-independent MCP exe, not the shim. It does not change with Revit version, but it would need updating if MCP moves off net8.
- [verified] `src/RvtDevHarness.Cli/Snippets/DotnetBuildSnippetCompiler.cs#L138` and `#L144` hardcode `net8.0-windows` for the R25 and R26 generated csproj groups (`#L131-L146`), and `#L133` hardcodes `net48` for 2024. A 2027 snippet build would need a new branch here too.
- [verified] The shim and core csproj files hardcode each year's TFM: `src/RvtDevHarness.Shim/RvtDevHarness.Shim.csproj#L27-L42` and `src/RvtDevHarness.Core/RvtDevHarness.Core.csproj#L30-L46`. These define the bin layout the installer scans, so they must change together with `TfmFor`.

**Answer Q4:** The installer searches `src\RvtDevHarness.Shim\bin` recursively and matches TFM plus `Debug R{rv}`/`Release R{rv}`. For 2023 the legacy path picks `bin\Debug\net48`, which is a 2024-built shim. For 2026 it picks `bin\Debug R26\net8.0-windows`. For 2027 nothing matches and the install fails, and the printed build hint is wrong. Only `TfmFor` decides the TFM in the installer's own code. Other TFMs are hardcoded in the shim/core csproj files, the MCP path, and the snippet compiler.

**Version notes (Q4):**
- 2023: `net48`, `allowLegacyLayout` true, matches `bin\Debug\net48` (2024-built). No `R23` configuration.
- 2026: `net8.0-windows`, `allowLegacyLayout` false, matches `bin\Debug R26\net8.0-windows`.
- 2027: `net8.0-windows` (current `TfmFor`), `allowLegacyLayout` false, no configuration, no match; WP-MV.1 would need a `net10.0-windows` branch in `TfmFor`, the csproj, and this matching.

---

## Unverified / could not find

- **Q1:** The per-user `.addin` path string for 2023, 2026 and 2027 (`%APPDATA%\Autodesk\Revit\Addins\<V>\`) is not stated in any Autodesk source read. The API `CurrentUserAddinsLocation` exists (verified), but no string value was found. Tried: `RevitAPI.xml` in 2023 and 2026, `blog.autodesk.io` 2027 (raw).
- **Q2:** Whether Revit 2027 accepts `<AddInId>` and whether it still requires `<VendorId>`. No 2027 install exists. Tried: the 2027 blog sample (uses `clientid`, no `VendorId`).
- **Q2:** The 2027 default when `userevitcontext` is absent. Tried: the 2027 blog; no default stated.
- **Q2:** How the 2026 remarks combine when `UseRevitContext` and `ContextName` are both absent (the XML says "default Revit context" and "separate context created for its folder"). Tried: `RevitAddInUtility.xml#L645-L666`.
- **Q2:** Whether an isolated shim (2026 `UseRevitContext=False` or a `ContextName`) still unifies `IHarnessCore` and resolves `RevitAPI` from the default context. Not tested live. The ImplAlc assumption is at `src/RvtDevHarness.Shim/LoaderAlc.cs#L317-L339`.
- **Q3:** `WindowsIdentity` behaviour on Revit 2027 (net10): not listed as changed in the .NET 9/10 indexes. Not tested.
- **Q3:** `WebRequest` obsolescence is a warning, and I confirmed that only from the attribute in `release/10.0` (no `error: true`). Not built.
- **Q4:** Whether a 2024-built shim (`bin\Debug\net48`, `RevitVersion` 2024) loads in Revit 2023. Not tested. Also whether 2023 needs its own shim configuration.
- **Q4:** The 2027 build hint and the `Debug R27` output path are derived from the csproj rules. Not built (build prohibited for this task).
- **Q4:** Whether the Revit 2023 `RevitAPI.xml`/`RevitAddInUtility.xml` installs reflect the same `AddInId` precedence as 2026. Verified only by shipped manifests, not by reading Revit's parser.
- **General:** The shim's `AddInId` live load on Revit 2024 is recorded in project memory (`MEMORY.md`, the rvtharness entry: "change-preview + options bar live-verified on Revit 2024"). That is a project note, not a primary source, and it is not a 2023/2026/2027 check.
