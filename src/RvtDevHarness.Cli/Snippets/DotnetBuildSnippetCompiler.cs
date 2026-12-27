using System;
using System.Collections.Generic;
using System.IO;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>What a snippet compile produced: where the DLL is, its freshness stamp, and its scratch dir.</summary>
    public sealed class SnippetBuild
    {
        public string AssemblyPath { get; set; } = string.Empty;

        /// <summary>The sidecar stamp written by HotReload.targets, or null if the sidecar was missing.</summary>
        public string? SidecarStamp { get; set; }

        public string ScratchDir { get; set; } = string.Empty;

        /// <summary>Why the snippet did not compile; empty on success, or when the build itself could not run.</summary>
        public List<SnippetDiagnostic> Diagnostics { get; set; } = new List<SnippetDiagnostic>();

        /// <summary>What the build printed, for a person to read; the caller decides where it goes.</summary>
        public string Log { get; set; } = string.Empty;
    }

    /// <summary>
    /// The compile seam for <c>query</c>/<c>eval</c> (design §1): the verbs depend only on this interface,
    /// so an in-process Roslyn backend can replace the scratch-project build later without touching them.
    /// </summary>
    public interface ISnippetCompiler
    {
        /// <summary>
        /// Compiles <paramref name="wrapperSource"/> for <paramref name="revitVersion"/>. Returns the build
        /// outputs; <paramref name="exitCode"/> is <see cref="ExitCodes.Ok"/> on success and is passed
        /// straight through by the caller on failure, with <see cref="SnippetBuild.Diagnostics"/> saying why.
        /// </summary>
        SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode);
    }

    /// <summary>
    /// The production <see cref="ISnippetCompiler"/>: materializes a tiny scratch project under
    /// <c>%LOCALAPPDATA%\RvtDevHarness\eval\&lt;revitVersion&gt;</c> and builds it with the SAME
    /// <see cref="BuildCommand.Build"/> path <c>reload-run</c> uses — so a snippet gets the same
    /// <c>SkipAddinDeploy</c> handling and the same freshness-canary sidecar as any other impl.
    ///
    /// The project and targets files are written from embedded constants rather than copied from the repo,
    /// because the CLI is installed as a standalone tool with no repo alongside it.
    /// </summary>
    public sealed class DotnetBuildSnippetCompiler : ISnippetCompiler
    {
        public const string ProjectFileName = "RvtSnippet.csproj";
        public const string SourceFileName = "Snippet.cs";
        public const string TargetsFileName = "HotReload.targets";

        /// <summary>Written by a successful build: the compile symbols, then every reference path.</summary>
        public const string ReferencesFileName = "snippet-refs.txt";

        public SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode)
        {
            var scratchDir = ScratchDirFor(env, revitVersion);
            Directory.CreateDirectory(scratchDir);

            var projectPath = Path.Combine(scratchDir, ProjectFileName);
            File.WriteAllText(Path.Combine(scratchDir, SourceFileName), wrapperSource);
            File.WriteAllText(Path.Combine(scratchDir, TargetsFileName), HotReloadTargets);
            File.WriteAllText(projectPath, SnippetProject);

            var configuration = RevitVersionMap.ExpandTokens("Debug R{rv}", revitVersion);
            var assemblyPath = AssemblyPathFor(scratchDir, revitVersion);

            var resolved = new ResolvedEntry
            {
                // Only the DIRECTORY of ConfigPath is used (as the build's working directory); no
                // hotreload.json is written into the scratch dir and none is needed.
                ConfigPath = Path.Combine(scratchDir, "hotreload.json"),
                Name = "snippet",
                Entry = new CommandEntry
                {
                    AssemblyPath = assemblyPath,
                    FullClassName = SnippetWrapper.FullClassName,
                    Project = projectPath,
                    Configuration = configuration,
                },
                ResolvedAssemblyPath = assemblyPath,
                ResolvedProjectPath = projectPath,
            };

            var log = new StringWriter();
            exitCode = BuildCommand.Build(resolved, env, out var stamp, out _, log);

            return new SnippetBuild
            {
                AssemblyPath = assemblyPath,
                SidecarStamp = stamp,
                ScratchDir = scratchDir,
                Log = log.ToString(),
                Diagnostics = exitCode == ExitCodes.Ok ? new List<SnippetDiagnostic>() : SnippetFeedback.ParseBuildLog(log.ToString()),
            };
        }

        /// <summary>Where the scratch project's build puts the snippet assembly.</summary>
        public static string AssemblyPathFor(string scratchDir, string revitVersion)
        {
            return Path.Combine(
                scratchDir, "bin", RevitVersionMap.ExpandTokens("Debug R{rv}", revitVersion),
                RevitVersionMap.TfmFor(revitVersion), "RvtSnippet.dll");
        }

        /// <summary>One scratch project per Revit version, reused across runs so NuGet restore happens once.</summary>
        public static string ScratchDirFor(CliEnvironment env, string revitVersion)
        {
            return Path.Combine(env.LocalAppDataRoot, "RvtDevHarness", "eval", revitVersion);
        }

        /// <summary>
        /// Embedded copy of <c>templates\Snippet.csproj.template</c>. KEEP THE TWO IDENTICAL — the repo
        /// file is the documented/reviewable form, this constant is what actually gets written.
        /// </summary>
        public const string SnippetProject = @"<Project Sdk=""Microsoft.NET.Sdk"">

  <!--
    Scratch project for `rvtharness query` / `rvtharness eval` (design doc: revit-hot-reload-design.md §1).

    This file is DOCUMENTATION ONLY. The CLI writes its own copy from an embedded constant in
    src\RvtDevHarness.Cli\Snippets\DotnetBuildSnippetCompiler.cs so the tool stays self-contained
    (the scratch project lives under %LOCALAPPDATA%\RvtDevHarness\eval\<revitVersion>\, far from this
    repo). KEEP THE TWO IDENTICAL.

    Shape mirrors samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj: the Configuration
    name selects the Revit version, which selects the TFM and the Nice3point API package version. Every
    property the repo's Directory.Build.props would normally supply is set explicitly here, because the
    scratch directory is outside the repo tree.

    Per-year compile symbols R23..R27 let snippet source use `#if R23` (ElementId is 32-bit only on 2023).
  -->

  <PropertyGroup>
    <Configurations>Debug R23;Debug R24;Debug R25;Debug R26;Debug R27</Configurations>
    <RevitVersion Condition=""'$(RevitVersion)' == '' AND $(Configuration.Contains('R23'))"">2023</RevitVersion>
    <RevitVersion Condition=""'$(RevitVersion)' == '' AND $(Configuration.Contains('R25'))"">2025</RevitVersion>
    <RevitVersion Condition=""'$(RevitVersion)' == '' AND $(Configuration.Contains('R26'))"">2026</RevitVersion>
    <RevitVersion Condition=""'$(RevitVersion)' == '' AND $(Configuration.Contains('R27'))"">2027</RevitVersion>
    <RevitVersion Condition=""'$(RevitVersion)' == ''"">2024</RevitVersion>
    <PlatformTarget>x64</PlatformTarget>
    <AssemblyName>RvtSnippet</AssemblyName>
    <RootNamespace>RvtDevHarness.Eval</RootNamespace>
    <LangVersion>latest</LangVersion>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
    <GenerateAssemblyInfo>true</GenerateAssemblyInfo>
  </PropertyGroup>

  <!-- Revit 2023 / net48. -->
  <PropertyGroup Condition=""'$(RevitVersion)' == '2023'"">
    <TargetFramework>net48</TargetFramework>
    <DefineConstants>$(DefineConstants);R23</DefineConstants>
    <!-- Revit's .NET Framework process ignores portable PDBs in stack traces, so exceptions would have no line. -->
    <DebugType>full</DebugType>
  </PropertyGroup>

  <!-- Revit 2024 / net48. -->
  <PropertyGroup Condition=""'$(RevitVersion)' == '2024'"">
    <TargetFramework>net48</TargetFramework>
    <DefineConstants>$(DefineConstants);R24</DefineConstants>
    <!-- Revit's .NET Framework process ignores portable PDBs in stack traces, so exceptions would have no line. -->
    <DebugType>full</DebugType>
  </PropertyGroup>

  <!-- Revit 2025 / net8. EnableDynamicLoading emits the .deps.json required to hot-load a net8 impl. -->
  <PropertyGroup Condition=""'$(RevitVersion)' == '2025'"">
    <TargetFramework>net8.0-windows</TargetFramework>
    <DefineConstants>$(DefineConstants);R25</DefineConstants>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <!-- Revit 2026 / net8. -->
  <PropertyGroup Condition=""'$(RevitVersion)' == '2026'"">
    <TargetFramework>net8.0-windows</TargetFramework>
    <DefineConstants>$(DefineConstants);R26</DefineConstants>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <!-- Revit 2027 / net10 (the net10 TFM is the Nice3point choice for 2027). -->
  <PropertyGroup Condition=""'$(RevitVersion)' == '2027'"">
    <TargetFramework>net10.0-windows</TargetFramework>
    <DefineConstants>$(DefineConstants);R27</DefineConstants>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <!-- Pinned to <year>.0.* (the LOWEST point release of each Revit year), matching the sample addin:
       compiling against the oldest surface of a Revit year keeps it a subset of every installed point
       release, avoiding the ""module RevitAPI of version X conflicts with preloaded version Y"" journal
       error. ExcludeAssets=runtime because Revit itself supplies the assemblies at run time. -->
  <ItemGroup Condition=""'$(RevitVersion)' == '2023'"">
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPI"" Version=""2023.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPIUI"" Version=""2023.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>

  <ItemGroup Condition=""'$(RevitVersion)' == '2024'"">
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPI"" Version=""2024.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPIUI"" Version=""2024.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>
  <ItemGroup Condition=""'$(RevitVersion)' == '2025'"">
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPI"" Version=""2025.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPIUI"" Version=""2025.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>
  <ItemGroup Condition=""'$(RevitVersion)' == '2026'"">
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPI"" Version=""2026.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPIUI"" Version=""2026.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>

  <ItemGroup Condition=""'$(RevitVersion)' == '2027'"">
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPI"" Version=""2027.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
    <PackageReference Include=""Nice3point.Revit.Api.RevitAPIUI"" Version=""2027.0.*"">
      <ExcludeAssets>runtime</ExcludeAssets>
    </PackageReference>
  </ItemGroup>

  <!-- Freshness canary: the same AssemblyMetadata + sidecar stamp.json every hot-loaded impl carries, so
       a snippet run is canary-checked exactly like `reload-run`. Written beside this file by the CLI. -->
  <Import Project=""HotReload.targets"" />

  <!-- What the compiler was given, one per line, so a long-lived host (the MCP server) can compile the next
       snippet itself against exactly the same references and symbols instead of starting a build. -->
  <Target Name=""RvtHarnessWriteReferences"" AfterTargets=""Build"">
    <WriteLinesToFile File=""$(MSBuildProjectDirectory)\snippet-refs.txt"" Overwrite=""true""
                      Lines=""symbols:$(DefineConstants.Replace(';', ','));@(ReferencePathWithRefAssemblies)"" />
  </Target>

</Project>
";

        /// <summary>
        /// Embedded copy of <c>templates\HotReload.targets</c> (the freshness canary). KEEP THE TWO
        /// IDENTICAL — a divergence here would silently break the canary for snippet runs only.
        /// </summary>
        internal const string HotReloadTargets = @"<Project>
  <!--
    Freshness-canary MSBuild targets (design doc: revit-hot-reload-design.md §3, §6).

    Import from any impl csproj that participates in hot-reload:

        <Import Project=""..\..\templates\HotReload.targets"" />

    What it does, per build:
      1. Computes ONE stamp (ticks + short guid) in a Target (RvtHarnessComputeBuildStamp) that runs
         BeforeTargets=""GetAssemblyAttributes"" — i.e. at build-EXECUTION time, not project-evaluation
         time, so it is fresh even across evaluations the IDE/CLI may cache.
      2. Adds an <AssemblyMetadata> item consumed by the SDK's own GetAssemblyAttributes target
         (Microsoft.NET.GenerateAssemblyInfo.targets), which turns it into a real
         [assembly: AssemblyMetadata(""RvtHarness.BuildStamp"", ""<stamp>"")] attribute on the compiled
         assembly (BuildStamp.MetadataKey in RvtDevHarness.Protocol).
      3. AfterTargets=""Build"" writes the sidecar ""$(TargetDir)$(TargetName).stamp.json"" containing
         {""stamp"":""<same stamp>""} (BuildStamp.TryReadSidecar's sidecar convention) using the SAME
         property, so attribute and sidecar can never disagree within one build.

    Stamping outcome (verified by building twice and diffing S1/S2 — see samples\RvtDevHarness.SampleAddin):
    because the stamp value changes on every build, it invalidates the SDK's own
    CoreGenerateAssemblyInfo cache (its Inputs/Outputs hash the AssemblyMetadata item), which
    regenerates the generated AssemblyInfo.cs, which invalidates CoreCompile's up-to-date check — so
    this achieves ""stamp only when the compile actually runs"" AND forces that compile to actually run
    on every invocation (the assembly is never a no-op incremental rebuild while this is imported).
    That is a stronger guarantee than ""always overwrite metadata on an otherwise-unchanged DLL"", and
    is the intended, accepted trade-off (a compile-loop project is expected to rebuild every time
    anyway).
  -->

  <Target Name=""RvtHarnessComputeBuildStamp"" BeforeTargets=""GetAssemblyAttributes"">
    <PropertyGroup>
      <RvtHarnessBuildStamp>$([System.DateTime]::UtcNow.Ticks)-$([System.Guid]::NewGuid().ToString(""N"").Substring(0,8))</RvtHarnessBuildStamp>
    </PropertyGroup>

    <ItemGroup>
      <AssemblyMetadata Include=""RvtHarness.BuildStamp"" Value=""$(RvtHarnessBuildStamp)"" />
    </ItemGroup>
  </Target>

  <Target Name=""RvtHarnessWriteStampSidecar"" AfterTargets=""Build"">
    <PropertyGroup>
      <_RvtHarnessStampSidecarPath>$(TargetDir)$(TargetName).stamp.json</_RvtHarnessStampSidecarPath>
    </PropertyGroup>

    <WriteLinesToFile File=""$(_RvtHarnessStampSidecarPath)"" Lines='{&quot;stamp&quot;:&quot;$(RvtHarnessBuildStamp)&quot;}' Overwrite=""True"" />

    <ItemGroup>
      <FileWrites Include=""$(_RvtHarnessStampSidecarPath)"" />
    </ItemGroup>
  </Target>

</Project>
";
    }
}
