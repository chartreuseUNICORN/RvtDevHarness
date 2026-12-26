using System;
using System.Collections.Generic;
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
    /// <c>dotnet build</c>. It replaces the DLL, PDB and freshness sidecar that build left behind and keeps its
    /// <c>.deps.json</c>, so the shim loads the same set of files either way and the canary works unchanged.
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
                return new SnippetBuild { ScratchDir = dir, Log = $"Another harness process has been building in '{dir}' for a minute." };
            }

            var references = SnippetReferences.Load(revitVersion, env, _bootstrap, out var failed);
            if (references == null)
            {
                exitCode = ExitCodes.Failure;
                return failed!;
            }

            var stamp = DateTime.UtcNow.Ticks + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var sourcePath = Path.Combine(dir, DotnetBuildSnippetCompiler.SourceFileName);
            var assemblyPath = DotnetBuildSnippetCompiler.AssemblyPathFor(dir, revitVersion);
            var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            File.WriteAllText(sourcePath, wrapperSource);

            var compilation = Parse(references, wrapperSource, sourcePath).AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                $"[assembly: System.Reflection.AssemblyMetadata(\"{BuildStamp.MetadataKey}\", \"{stamp}\")]\n" +
                "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\n",
                references.ParseOptions));

            using var dll = new MemoryStream();
            using var pdb = new MemoryStream();
            var emitted = compilation.Emit(
                dll, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: pdbPath));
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
            using (SnippetReferences.TryLock(DotnetBuildSnippetCompiler.ScratchDirFor(env, revitVersion), LockWait))
            {
                return SnippetReferences.Load(revitVersion, env, _bootstrap, out failed);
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
                        Message = d.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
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
