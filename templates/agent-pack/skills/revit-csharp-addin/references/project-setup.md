# Project and multi-targeting setup

Contents: configurations and TFMs · Revit API packages (pin versus float) · deploy and
SkipAddinDeploy · manifests · small rules that bite.

## Configurations select the Revit year

One csproj serves every Revit year. The build Configuration names the year (`Debug R23`,
`Debug R24`, `Debug R25`, `Debug R26`, `Debug R27`); the year selects the TFM: 2023 and 2024
`net48`, 2025 and 2026 `net8.0-windows`, 2027 `net10.0-windows`. The plain `Debug`/`Release`
configuration means Revit 2024. Output lands in `bin\<Configuration>\<tfm>\`. Skeleton (the shape
the harness's own sample add-in uses):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <Configurations>Debug;Release;Debug R23;Debug R24;Debug R25;Debug R26;Debug R27</Configurations>
    <RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R23'))">2023</RevitVersion>
    <RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R25'))">2025</RevitVersion>
    <RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R26'))">2026</RevitVersion>
    <RevitVersion Condition="'$(RevitVersion)' == '' AND $(Configuration.Contains('R27'))">2027</RevitVersion>
    <RevitVersion Condition="'$(RevitVersion)' == ''">2024</RevitVersion>
    <PlatformTarget>x64</PlatformTarget>
  </PropertyGroup>

  <PropertyGroup Condition="'$(RevitVersion)' == '2024'">
    <TargetFramework>net48</TargetFramework>
    <DefineConstants>$(DefineConstants);R24</DefineConstants>
  </PropertyGroup>
  <PropertyGroup Condition="'$(RevitVersion)' == '2025'">
    <TargetFramework>net8.0-windows</TargetFramework>
    <DefineConstants>$(DefineConstants);R25</DefineConstants>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <!-- 2023: same as 2024 with R23 (32-bit ElementId); 2026: same as 2025 with R26;
       2027: same as 2025 with net10.0-windows and R27 -->

  <ItemGroup Condition="'$(RevitVersion)' == '2024'">
    <PackageReference Include="Nice3point.Revit.Api.RevitAPI" Version="2024.0.*">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include="Nice3point.Revit.Api.RevitAPIUI" Version="2024.0.*">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>
  <!-- repeat the ItemGroup per year: 2023.0.*, 2025.0.*, 2026.0.*, 2027.0.* -->

  <Import Project="<repo>\...\HotReload.targets" />  <!-- the repo's copy of the harness canary targets; see SKILL.md -->
</Project>
```

- `EnableDynamicLoading=true` on net8 makes the build emit the `.deps.json` that a hot-loading
  `AssemblyLoadContext` needs.
- Some repos name configurations `Debug.R24` with no TFM folder in `bin\`. Either works; the names
  in `hotreload.json` must match the csproj exactly.
- Nice3point's packages are reported to auto-define `REVIT20xx_OR_GREATER` constants (UNVERIFIED
  here); the skeleton above defines its own `R23`-`R27` constants.

## Revit API packages: reference-only, and pin versus float

- Reference Revit's assemblies through the `Nice3point.Revit.Api.*` packages with
  `ExcludeAssets=runtime`: Revit supplies the DLLs at run time, so nothing is copied into bin.
  Same for `Nice3point.Revit.Api.AdWindows` when you touch the ribbon chrome.
- **Pinning, an open disagreement.** Current best reading: pin each year to its LOWEST point release
  (`2024.0.*`, `2025.0.*`). Evidence: a live Revit journal showed
  `RevitAPI 24.3.40.0 vs preloaded 24.3.30.0`, a conflict produced by compiling against a newer
  point release than the installed one; compiling against the oldest surface keeps you a subset of
  every installed point release. Other recorded project templates float instead
  (`Version="$(RevitVersion).*"`, newest point release). Open question: whether floating is safe
  when every target machine runs the newest point release. Pin unless the human decides otherwise,
  and say which you chose.

## Deploy, and SkipAddinDeploy

- Gate EVERY deploy mechanism (copy targets, publish steps, post-build scripts) on
  `SkipAddinDeploy`, for example
  `<Target Name="DeployAddin" AfterTargets="Build" Condition="'$(SkipAddinDeploy)' != 'true'">`.
  WHY: Revit holds deployed DLLs open; a deploy while it runs fails the build.
- Build with `-p:SkipAddinDeploy=true` whenever Revit is open (the harness CLI always does).
- `MSB3027`/`MSB3021` with no `CSnnnn` error means compilation succeeded and only the locked-file
  copy failed. Retry once; if it persists, find the deploy step that ignores the flag.
- Under the harness, the hot-loadable command assembly is not deployed with a manifest on dev
  machines; only the shim loads it. Startup-bound parts (ribbon, updaters, panes) still need a
  manifest-loaded application.

## Manifests

- `.addin` files live in `%APPDATA%\Autodesk\Revit\Addins\<year>\`. Revit scans only the top level,
  so a manifest moved into a subfolder (for example `_inactive\`) is deactivated.
- Anatomy, as in the harness shim's working manifest:

  ```xml
  <RevitAddIns>
    <AddIn Type="Application">
      <Name>MyAddin</Name>
      <Assembly>MyAddin\MyAddin.dll</Assembly>
      <FullClassName>MyAddin.App</FullClassName>
      <AddInId>00000000-0000-0000-0000-000000000000</AddInId>  <!-- a unique GUID per add-in -->
      <VendorId>ABCD</VendorId>
    </AddIn>
  </RevitAddIns>
  ```

  Some notes name the id element `ClientId`; the element the working manifest uses is `AddInId`.
  Whether Revit also accepts `ClientId` is UNVERIFIED here.
- Revit shows an unsigned-add-in security dialog on first load and after every rebuild of a
  manifest-loaded DLL ("Always Load" trusts a per-DLL hash). Only the human clicks it. Assemblies the
  harness hot-loads did not re-prompt (observed behaviour, not an Autodesk guarantee).
- Manifests are read only at Revit startup: a manifest change needs a restart.

## Small rules that bite

- `Lazy<T>` for session-long initialisation: use `LazyThreadSafetyMode.PublicationOnly`. WHY: the
  default mode caches a factory exception, which then kills that feature for the whole session.
- Write reports from inside Revit to a fixed `%LOCALAPPDATA%\<app>\` path, never
  `Path.GetTempPath()`: Revit redirects its process TEMP to a per-session GUID folder you cannot find
  from outside.
- Send anything longer than about 1000 characters to a file: an `ExternalCommand` error message is
  reported as capped at 1023 characters and only surfaced on `Failed` (UNVERIFIED, repo-asserted).
- Return an empty `message` from a failing command and show no dialogs (see `revit-api`,
  `gotchas\ui-ribbon.md`).
