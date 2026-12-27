using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Snippets;
using RvtDevHarness.Mcp.Compile;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Looks up the real Revit API of a given year. It never contacts Revit, so the stdio bridge answers it itself and
    /// it works with Revit closed.
    /// </summary>
    public sealed class RevitApiLookup
    {
        public const string ToolName = "revit_api";

        private const int DefaultLimit = 30;
        private const int MaxLimit = 200;

        private readonly Func<CliEnvironment> _environment;
        private readonly ISessionSource _sessions;
        private readonly int? _pinnedPid;
        private readonly InProcessSnippetCompiler _compiler;

        /// <param name="pinnedPid">The one Revit this server belongs to; its year is then the default.</param>
        public RevitApiLookup(Func<CliEnvironment> environment, ISessionSource sessions, int? pinnedPid, InProcessSnippetCompiler? compiler = null)
        {
            _environment = environment ?? throw new ArgumentNullException(nameof(environment));
            _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _pinnedPid = pinnedPid;
            _compiler = compiler ?? InProcessSnippetCompiler.Shared;
        }

        public static RevitApiLookup CreateDefault(string? repo, int? pinnedPid) => new RevitApiLookup(
            () =>
            {
                var env = CliToolRunner.CreateProductionEnvironment(repo);
                env.ProcessRunner = new ProcessRunner { DetachInput = true };
                return env;
            },
            SessionDirectory.CreateDefault(),
            pinnedPid);

        /// <summary>The bridge's way in: it has the raw arguments, already checked to be ones this tool has.</summary>
        internal CallToolResult Answer(IDictionary<string, JsonElement>? args)
        {
            T? Read<T>(string name) => args != null && args.TryGetValue(name, out var value) ? value.Deserialize<T>() : default;
            try
            {
                return Answer(
                    Read<string>("action"), Read<string>("query"), Read<string>("snippet"), Read<string[]>("usings"),
                    Read<string>("revit_year"), Read<int?>("offset"), Read<int?>("limit"));
            }
            catch (JsonException ex)
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(
                    ExitCodes.UsageOrConfig, string.Empty, "An argument has the wrong type: " + ex.Message));
            }
        }

        public CallToolResult Answer(
            string? action, string? query, string? snippet, string[]? usings, string? year, int? offset, int? limit)
        {
            try
            {
                var outcome = Run(action, query, snippet, usings, year, offset ?? 0, limit ?? DefaultLimit, out var extra);
                var errors = extra != null && extra.TryGetValue("diagnostics", out var found) ? JsonSerializer.Serialize(found) : null;
                return CliToolRunner.ToCallToolResult(outcome, null, extra, errors);
            }
            catch (Exception ex)
            {
                return CliToolRunner.ToCallToolResult(new ToolOutcome(ExitCodes.Failure, string.Empty, "The API lookup failed: " + ex.Message));
            }
        }

        private ToolOutcome Run(
            string? action, string? query, string? snippet, string[]? usings, string? year, int offset, int limit,
            out Dictionary<string, object?>? extra)
        {
            extra = null;
            if (action != "search" && action != "member" && action != "check")
            {
                return Usage("'action' must be search, member or check.");
            }
            if (action == "check" ? string.IsNullOrWhiteSpace(snippet) : string.IsNullOrWhiteSpace(query))
            {
                return Usage(action == "check" ? "'check' needs a 'snippet'." : $"'{action}' needs a 'query'.");
            }
            if (offset < 0 || limit < 1 || limit > MaxLimit)
            {
                return Usage($"'offset' must be 0 or more and 'limit' between 1 and {MaxLimit}.");
            }

            var env = _environment();
            if (!TryYear(year, out var chosen, out var problem))
            {
                return Usage(problem!);
            }

            if (action == "check")
            {
                return Check(snippet!, usings, chosen, env, out extra);
            }

            var references = _compiler.References(chosen, env, out var failed);
            if (references == null)
            {
                return Unprepared(chosen, failed);
            }

            var index = RevitApiIndex.For(references.Empty);
            extra = new Dictionary<string, object?> { ["revit_year"] = chosen };
            return action == "search"
                ? Search(index, query!.Trim(), chosen, offset, limit, extra)
                : Member(index, query!.Trim(), chosen, offset, limit, extra);
        }

        // ---- the three actions ----

        private static ToolOutcome Search(
            RevitApiIndex index, string query, string year, int offset, int limit, Dictionary<string, object?> extra)
        {
            // Every word must be found in "Type.Member"; the last one is what the names are ranked by.
            var words = query.Split(new[] { ' ', '.', ',', '(' , ')' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                return Usage("'query' has no name in it.");
            }

            var hits = new List<(int Score, string Name, ISymbol Symbol)>();
            foreach (var type in index.Types)
            {
                Consider(type.Name, type);
                foreach (var member in type.GetMembers())
                {
                    if (member.DeclaredAccessibility == Accessibility.Public && !member.IsImplicitlyDeclared && !(member is INamedTypeSymbol) &&
                        !(member is IMethodSymbol { MethodKind: not MethodKind.Ordinary }))
                    {
                        Consider(type.Name + "." + member.Name, member);
                    }
                }
            }

            void Consider(string name, ISymbol symbol)
            {
                if (!words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
                var score = words.Min(w => NameMatch.Score(w, symbol.Name));
                // A hit only on the type's name would list every member of it; the type itself is the answer.
                if (score < 30)
                {
                    hits.Add((score, name, symbol));
                }
            }

            var groups = hits.GroupBy(h => h.Name, StringComparer.Ordinal)
                .OrderBy(g => g.First().Score).ThenBy(g => g.First().Symbol is INamedTypeSymbol ? 0 : 1)
                .ThenBy(g => g.Key.Length).ThenBy(g => g.Key, StringComparer.Ordinal)
                .ToList();
            if (groups.Count == 0)
            {
                var near = NameMatch.Closest(words[words.Length - 1], index.Types, t => t.Name).Take(5).Select(t => t.ToDisplayString()).ToList();
                return NotFound($"Nothing in the Revit {year} API matches '{query}'.", near);
            }

            var text = Heading($"Revit {year} API, '{query}'", groups.Count, offset, limit, extra);
            foreach (var group in groups.Skip(offset).Take(limit))
            {
                var symbol = group.First().Symbol;
                text.Append('\n').Append(symbol is INamedTypeSymbol type ? RevitApiIndex.Describe(type) : RevitApiIndex.Signature(symbol));
                if (group.Count() > 1) text.Append(" (+").Append(group.Count() - 1).Append(" overloads)");
                if (RevitApiIndex.Brief(symbol) is string brief) text.Append("\n    ").Append(brief);
            }
            return new ToolOutcome(ExitCodes.Ok, text.ToString(), string.Empty);
        }

        private static ToolOutcome Member(
            RevitApiIndex index, string query, string year, int offset, int limit, Dictionary<string, object?> extra)
        {
            var name = query.Split('(')[0].Trim();
            var types = TypesNamed(index, name);
            if (types.Count > 0)
            {
                var type = types[0];
                var members = RevitApiIndex.MembersOf(type)
                    .OrderBy(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, type) ? 0 : 1)
                    .ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
                var text = new StringBuilder(RevitApiIndex.Documented(type));
                if (types.Count > 1)
                {
                    text.Append("\n  also: ").Append(string.Join(", ", types.Skip(1).Select(t => t.ToDisplayString())));
                }
                text.Append("\n\n").Append(Heading($"Members of {type.Name} in Revit {year}", members.Count, offset, limit, extra));
                foreach (var member in members.Skip(offset).Take(limit))
                {
                    text.Append("\n  ").Append(RevitApiIndex.Signature(member));
                }
                return new ToolOutcome(ExitCodes.Ok, text.ToString(), string.Empty);
            }

            var dot = name.LastIndexOf('.');
            if (dot <= 0)
            {
                return NotFound(
                    $"The Revit {year} API has no type '{name}'. For a member, pass Type.Member; to look by word, use action 'search'.",
                    NameMatch.Closest(name, index.Types, t => t.Name).Take(5).Select(t => t.ToDisplayString()).ToList());
            }

            var owners = TypesNamed(index, name.Substring(0, dot));
            var wanted = name.Substring(dot + 1);
            if (owners.Count == 0)
            {
                return NotFound(
                    $"The Revit {year} API has no type '{name.Substring(0, dot)}'.",
                    NameMatch.Closest(LastPart(name.Substring(0, dot)), index.Types, t => t.Name).Take(5).Select(t => t.ToDisplayString()).ToList());
            }

            var found = owners.SelectMany(RevitApiIndex.MembersOf)
                .Where(m => string.Equals(m.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                    (m.Name == ".ctor" && string.Equals(wanted, m.ContainingType.Name, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (found.Count == 0)
            {
                return NotFound(
                    $"{owners[0].ToDisplayString()} has no public member '{wanted}' in Revit {year}.",
                    NameMatch.Closest(wanted, RevitApiIndex.MembersOf(owners[0]), m => m.Name).Take(5).Select(RevitApiIndex.Signature).ToList());
            }

            var answer = Heading($"{name} in Revit {year}", found.Count, offset, limit, extra);
            foreach (var member in found.Skip(offset).Take(limit))
            {
                answer.Append("\n\n").Append(RevitApiIndex.Documented(member));
            }
            return new ToolOutcome(ExitCodes.Ok, answer.ToString(), string.Empty);
        }

        private ToolOutcome Check(string snippet, string[]? usings, string year, CliEnvironment env, out Dictionary<string, object?> extra)
        {
            extra = new Dictionary<string, object?> { ["revit_year"] = year };

            // An expression only compiles as a query, statements compile the same either way.
            var wrapper = SnippetWrapper.Generate(snippet, SnippetKind.Query, usings, null);
            var errors = _compiler.Check(wrapper, year, env, out var failed);
            if (errors == null)
            {
                return Unprepared(year, failed);
            }

            if (errors.Count == 0)
            {
                return new ToolOutcome(ExitCodes.Ok, $"The snippet compiles against Revit {year}. Nothing was run.", string.Empty);
            }

            var feedback = SnippetFeedback.ForCompile(errors, snippet);
            feedback.Next = null;
            feedback.WriteTo(extra);
            extra["next"] = "Fix these before running it.";
            return new ToolOutcome(ExitCodes.Failure, $"Does not compile against Revit {year}. Nothing was run.", string.Empty) { ErrorCode = "compile-failed" };
        }

        // ---- helpers ----

        private bool TryYear(string? year, out string chosen, out string? problem)
        {
            problem = null;
            chosen = (year ?? string.Empty).Trim();
            if (chosen.Length == 0)
            {
                var years = _sessions.List()
                    .Where(e => _pinnedPid == null || e.Pid == _pinnedPid)
                    .Select(e => e.RevitVersion).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
                if (years.Count != 1)
                {
                    problem = years.Count == 0
                        ? "No Revit is running to take the year from: pass 'revit_year', e.g. \"2025\"."
                        : "Several Revit years are running (" + string.Join(", ", years) + "): pass 'revit_year'.";
                    return false;
                }
                chosen = years[0]!;
            }

            try
            {
                RevitVersionMap.TfmFor(chosen);
                return true;
            }
            catch (ArgumentException)
            {
                problem = "'revit_year' must be a Revit year such as \"2025\".";
                return false;
            }
        }

        private static List<INamedTypeSymbol> TypesNamed(RevitApiIndex index, string name)
        {
            var last = LastPart(name);
            return index.Types
                .Where(t => string.Equals(t.Name, last, StringComparison.OrdinalIgnoreCase) &&
                    (last.Length == name.Length || t.ToDisplayString().EndsWith("." + name, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(t.ToDisplayString(), name, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(t => t.ToDisplayString().Length)
                .ToList();
        }

        private static string LastPart(string name) => name.Substring(name.LastIndexOf('.') + 1);

        private static StringBuilder Heading(string what, int total, int offset, int limit, Dictionary<string, object?> extra)
        {
            var shown = Math.Max(0, Math.Min(limit, total - offset));
            extra["total"] = total;
            var text = new StringBuilder(what).Append(": ").Append(total.ToString(CultureInfo.InvariantCulture));
            if (shown < total)
            {
                text.Append(shown == 0 ? $", none from offset {offset}" : $", showing {offset + 1} to {offset + shown}");
                if (offset + shown < total && shown > 0)
                {
                    extra["next_offset"] = offset + shown;
                    text.Append($"; pass offset={offset + shown} for more");
                }
            }
            return text;
        }

        private static ToolOutcome Usage(string message) => new ToolOutcome(ExitCodes.UsageOrConfig, string.Empty, message);

        private static ToolOutcome NotFound(string message, IReadOnlyList<string> near) => new ToolOutcome(
            ExitCodes.Failure,
            near.Count == 0 ? message : message + "\nClosest:\n  " + string.Join("\n  ", near),
            string.Empty) { ErrorCode = "not-in-api" };

        private static ToolOutcome Unprepared(string year, SnippetBuild? build) => new ToolOutcome(
            ExitCodes.Failure, string.Empty,
            $"The Revit {year} API references could not be prepared (the first use of a year downloads them with dotnet).\n{build?.Log}")
            { ErrorCode = "api-unavailable" };
    }

    [McpServerToolType]
    public sealed class RevitApiTool
    {
        [McpServerTool(Name = RevitApiLookup.ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
            UseStructuredContent = true, OutputSchemaType = typeof(ToolEnvelope))]
        [Description("Looks up the real Revit API, so you never guess a class or method. Works with Revit closed and runs nothing. " +
                     "action=search: names containing every word of 'query' (e.g. \"wall create\"). " +
                     "action=member: full signatures, parameters, exceptions and remarks for Type.Member (e.g. \"Wall.Create\"), or the " +
                     "member list of a type (e.g. \"Wall\"). " +
                     "action=check: compiles 'snippet' as revit_query would (revit_eval takes statements, not a lone expression) and returns each error with its line and the " +
                     "closest real members. " +
                     "Use it before writing code for a class you have not used in this conversation. " +
                     "The first lookup for a year can take a minute while its references are downloaded.")]
        public static CallToolResult RevitApi(
            RevitApiLookup lookup,
            [Description("search, member or check.")] string action,
            [Description("What to look up, for search and member.")] string? query = null,
            [Description("The C# code to compile, for check. Same contract as revit_query's snippet.")] string? snippet = null,
            [Description("Extra namespaces to import, for check.")] string[]? usings = null,
            [Description("Revit year, \"2023\" to \"2027\". Default: the year of the running Revit, when only one year is running.")] string? revit_year = null,
            [Description("Skip this many results (default 0).")] int? offset = null,
            [Description("Return at most this many results (default 30, at most 200).")] int? limit = null)
            => lookup.Answer(action, query, snippet, usings, revit_year, offset, limit);
    }
}
