using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>
    /// Compiles snippets inside the MCP process, so only the first snippet of a Revit year pays for a
    /// <c>dotnet build</c>. It writes the DLL, PDB, freshness sidecar and <c>.deps.json</c> that build would have written,
    /// in a folder of this process, so the shim loads the same set of files either way and the canary works unchanged.
    /// </summary>
    public sealed class InProcessSnippetCompiler : ISnippetCompiler
    {
        /// <summary>One per process: the loaded references are what makes the second snippet fast.</summary>
        public static InProcessSnippetCompiler Shared { get; } = new InProcessSnippetCompiler(new DotnetBuildSnippetCompiler());

        private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(60);

        private readonly ISnippetCompiler _bootstrap;

        public InProcessSnippetCompiler(ISnippetCompiler bootstrap)
        {
            _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
        }

        public SnippetBuild Compile(string wrapperSource, string revitVersion, CliEnvironment env, out int exitCode)
        {
            var dir = DotnetBuildSnippetCompiler.ScratchDirFor(env, revitVersion);
            using var held = SnippetReferences.TryLock(dir, LockWait);
            if (held == null)
            {
                exitCode = ExitCodes.BusyOrTimeout;
                return Busy(dir);
            }

            var references = SnippetReferences.Load(revitVersion, env, _bootstrap, out var failed);
            if (references == null)
            {
                exitCode = ExitCodes.Failure;
                return failed!;
            }

            var stamp = DateTime.UtcNow.Ticks + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var sourcePath = Path.Combine(dir, DotnetBuildSnippetCompiler.SourceFileName);
            var assemblyPath = OwnOutput(dir, DotnetBuildSnippetCompiler.AssemblyPathFor(dir, revitVersion));
            var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            File.WriteAllText(sourcePath, wrapperSource);

            var compilation = Parse(references, wrapperSource, sourcePath).AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                $"[assembly: System.Reflection.AssemblyMetadata(\"{BuildStamp.MetadataKey}\", \"{stamp}\")]\n" +
                "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\n",
                references.ParseOptions));

            using var dll = new MemoryStream();
            using var pdb = new MemoryStream();
            var format = DebugFormatFor(revitVersion);
            var emitted = compilation.Emit(dll, pdb, options: new EmitOptions(debugInformationFormat: format, pdbFilePath: pdbPath));
            if (format == DebugInformationFormat.Pdb && emitted.Diagnostics.Any(d => d.Id == PdbWriterFailed))
            {
                // Without the native writer the snippet still has to run: it only loses the lines of its exceptions.
                dll.SetLength(0);
                pdb.SetLength(0);
                emitted = compilation.Emit(
                    dll, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: pdbPath));
            }
            if (!emitted.Success)
            {
                exitCode = ExitCodes.Failure;
                return new SnippetBuild
                {
                    AssemblyPath = assemblyPath,
                    ScratchDir = dir,
                    Diagnostics = Errors(compilation, emitted.Diagnostics),
                };
            }

            // The sidecar goes last: a run that finds the old one with the new DLL reports a stale load, never a wrong one.
            File.WriteAllBytes(pdbPath, pdb.ToArray());
            File.WriteAllBytes(assemblyPath, dll.ToArray());
            File.WriteAllText(Path.ChangeExtension(assemblyPath, ".stamp.json"), "{\"stamp\":\"" + stamp + "\"}");

            exitCode = ExitCodes.Ok;
            return new SnippetBuild { AssemblyPath = assemblyPath, SidecarStamp = stamp, ScratchDir = dir };
        }

        /// <summary>The errors in a wrapped snippet without writing or running anything; null when the year's references could not be prepared.</summary>
        public List<SnippetDiagnostic>? Check(string wrapperSource, string revitVersion, CliEnvironment env, out SnippetBuild? failed)
        {
            var references = References(revitVersion, env, out failed);
            if (references == null)
            {
                return null;
            }
            var compilation = Parse(references, wrapperSource, DotnetBuildSnippetCompiler.SourceFileName);
            return Errors(compilation, compilation.GetDiagnostics());
        }

        /// <summary>What a year's snippets compile against; null when it could not be prepared.</summary>
        internal SnippetReferences? References(string revitVersion, CliEnvironment env, out SnippetBuild? failed)
        {
            var dir = DotnetBuildSnippetCompiler.ScratchDirFor(env, revitVersion);
            using var held = SnippetReferences.TryLock(dir, LockWait);
            if (held == null)
            {
                failed = Busy(dir);
                return null;
            }
            return SnippetReferences.Load(revitVersion, env, _bootstrap, out failed);
        }

        private static SnippetBuild Busy(string dir) =>
            new SnippetBuild { ScratchDir = dir, Log = $"Another harness process has been building in '{dir}' for a minute." };

        /// <summary>
        /// This process's own output folder, with the build's <c>.deps.json</c>. Each Revit session has its own MCP server,
        /// so two sessions of one year never load each other's snippet. Folders of processes that ended are removed.
        /// </summary>
        private static string OwnOutput(string dir, string built)
        {
            const string prefix = "mcp-";
            var own = Path.Combine(dir, prefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            if (!Directory.Exists(own))
            {
                foreach (var old in Directory.GetDirectories(dir, prefix + "*"))
                {
                    if (int.TryParse(Path.GetFileName(old).Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && !IsRunning(pid))
                    {
                        try { Directory.Delete(old, recursive: true); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                    }
                }
                Directory.CreateDirectory(own);
            }

            var deps = Path.ChangeExtension(built, ".deps.json");
            if (File.Exists(deps))
            {
                File.Copy(deps, Path.Combine(own, Path.GetFileName(deps)), overwrite: true);
            }
            return Path.Combine(own, Path.GetFileName(built));
        }

        /// <summary>The compiler's error when it cannot write debug information.</summary>
        private const string PdbWriterFailed = "CS0041";

        /// <summary>
        /// Revit's .NET Framework process (2023, 2024) ignores portable PDBs in stack traces, so an exception there has no
        /// line. Those years get a Windows PDB, as the scratch project's build gives them; only Windows can write one.
        /// </summary>
        private static DebugInformationFormat DebugFormatFor(string revitVersion) =>
            OperatingSystem.IsWindows() && RevitVersionMap.TfmFor(revitVersion).StartsWith("net4", StringComparison.Ordinal)
                ? DebugInformationFormat.Pdb
                : DebugInformationFormat.PortablePdb;

        private static bool IsRunning(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                return true; // not known: leave its folder alone
            }
        }

        private static CSharpCompilation Parse(SnippetReferences references, string source, string path) =>
            references.Empty.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                SourceText.From(source, Encoding.UTF8), references.ParseOptions, path));

        private static List<SnippetDiagnostic> Errors(CSharpCompilation compilation, IEnumerable<Diagnostic> diagnostics)
        {
            var advisor = new CompileAdvisor(compilation);
            return diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d =>
                {
                    var span = d.Location.GetMappedLineSpan();
                    var own = span.IsValid && span.HasMappedPath &&
                        span.Path.EndsWith(SnippetWrapper.SourceFile, StringComparison.OrdinalIgnoreCase);
                    var result = new SnippetDiagnostic
                    {
                        Stage = SnippetDiagnostic.Compile,
                        Code = d.Id,
                        Message = d.GetMessage(CultureInfo.InvariantCulture),
                        Line = own ? span.StartLinePosition.Line + 1 : (int?)null,
                        Column = own ? span.StartLinePosition.Character + 1 : (int?)null,
                    };
                    result.Suggestions.AddRange(advisor.For(d));
                    return result;
                })
                .OrderBy(d => d.Line ?? int.MaxValue)
                .ToList();
        }
    }
}
