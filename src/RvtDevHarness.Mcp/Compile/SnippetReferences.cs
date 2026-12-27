using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>
    /// The references and symbols one Revit year's snippets compile against, loaded once per process. They are the
    /// ones the scratch project's own build resolved (<c>snippet-refs.txt</c>), so compiling here and with
    /// <c>dotnet build</c> cannot disagree. The first use of a year runs that build once.
    /// </summary>
    public sealed class SnippetReferences
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, SnippetReferences> Cache =
            new Dictionary<string, SnippetReferences>(StringComparer.OrdinalIgnoreCase);

        private readonly string _listing;

        public string Year { get; }
        public CSharpParseOptions ParseOptions { get; }

        /// <summary>An empty compilation holding every reference; adding a tree to it reuses the loaded metadata.</summary>
        public CSharpCompilation Empty { get; }

        private SnippetReferences(string year, string listing)
        {
            Year = year;
            _listing = listing;

            var lines = Lines(listing);
            var symbols = lines[0].Substring(SymbolsPrefix.Length).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            ParseOptions = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: symbols);

            Empty = CSharpCompilation.Create(
                "RvtSnippet",
                references: lines.Skip(1).Select(Reference),
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    platform: Platform.X64,
                    assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default));
        }

        private const string SymbolsPrefix = "symbols:";

        /// <summary>
        /// The references for a year, building the scratch project first when it has not been built with the current
        /// project file. Null when that build failed; <paramref name="failed"/> then says why.
        /// </summary>
        public static SnippetReferences? Load(string year, CliEnvironment env, ISnippetCompiler bootstrap, out SnippetBuild? failed)
        {
            failed = null;
            lock (Sync)
            {
                var dir = DotnetBuildSnippetCompiler.ScratchDirFor(env, year);
                var listing = ReadListing(dir, year);
                if (listing == null)
                {
                    var build = bootstrap.Compile(SnippetWrapper.Generate("null", SnippetKind.Query, null, null), year, env, out var exitCode);
                    listing = exitCode == ExitCodes.Ok ? ReadListing(dir, year) : null;
                    if (listing == null)
                    {
                        // The code compiled here is ours, so nothing in this log is about the agent's snippet.
                        build.Diagnostics.Clear();
                        failed = build;
                        return null;
                    }
                }

                if (!Cache.TryGetValue(dir, out var known) || known._listing != listing)
                {
                    known = new SnippetReferences(year, listing);
                    Cache[dir] = known;
                }
                return known;
            }
        }

        /// <summary>Holds a year's scratch folder against other harness processes while its output is replaced.</summary>
        public static IDisposable? TryLock(string scratchDir, TimeSpan wait)
        {
            Directory.CreateDirectory(scratchDir);
            var deadline = DateTime.UtcNow + wait;
            while (true)
            {
                try
                {
                    return new FileStream(Path.Combine(scratchDir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(50);
                }
                catch (IOException)
                {
                    return null;
                }
            }
        }

        private static string? ReadListing(string dir, string year)
        {
            var listing = Path.Combine(dir, DotnetBuildSnippetCompiler.ReferencesFileName);
            var project = Path.Combine(dir, DotnetBuildSnippetCompiler.ProjectFileName);
            if (!File.Exists(listing) || !File.Exists(project) ||
                File.ReadAllText(project) != DotnetBuildSnippetCompiler.SnippetProject ||
                !File.Exists(DotnetBuildSnippetCompiler.AssemblyPathFor(dir, year)))
            {
                return null;
            }

            var text = File.ReadAllText(listing);
            var lines = Lines(text);
            return lines.Length > 1 && lines[0].StartsWith(SymbolsPrefix, StringComparison.Ordinal) && lines.Skip(1).All(File.Exists)
                ? text
                : null;
        }

        private static string[] Lines(string text) =>
            text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static MetadataReference Reference(string path)
        {
            // Only the Revit API is looked up by name, so only its documentation is worth loading.
            var xml = Path.ChangeExtension(path, ".xml");
            var documented = Path.GetFileName(path).StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase) && File.Exists(xml);
            return MetadataReference.CreateFromFile(path, documentation: documented ? new XmlDocumentationFile(xml) : null);
        }
    }
}
