using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>One thing that went wrong, in the same shape whether the compiler, the snippet or Revit reported it.</summary>
    public sealed class SnippetDiagnostic
    {
        public const string Compile = "compile";
        public const string Exception = "exception";
        public const string Revit = "revit";

        public string Stage { get; set; } = string.Empty;

        /// <summary>"error" or "warning".</summary>
        public string Severity { get; set; } = "error";

        /// <summary>A compiler error number, an exception type or a Revit failure definition id.</summary>
        public string? Code { get; set; }
        public string Message { get; set; } = string.Empty;

        /// <summary>The Revit transaction the failure belongs to; null for the other stages.</summary>
        public string? Transaction { get; set; }

        /// <summary>1-based line of the agent's own snippet; null when it is not known.</summary>
        public int? Line { get; set; }
        public int? Column { get; set; }

        /// <summary>The text of <see cref="Line"/>.</summary>
        public string? Source { get; set; }
        public List<long> ElementIds { get; } = new List<long>();
        public int Count { get; set; } = 1;

        /// <summary>Real API members close to what the code asked for; filled only by the in-process compiler.</summary>
        public List<string> Suggestions { get; } = new List<string>();

        public bool IsError => Severity == "error";

        public Dictionary<string, object?> ToJson()
        {
            var map = new Dictionary<string, object?>
            {
                ["stage"] = Stage,
                ["severity"] = Severity,
                ["code"] = Code,
                ["message"] = Message,
                ["line"] = Line,
            };
            if (Column != null) map["column"] = Column;
            if (Source != null) map["source"] = Source;
            if (Transaction != null) map["transaction"] = Transaction;
            if (ElementIds.Count > 0) map["element_ids"] = ElementIds.Select(id => (object?)id).ToList();
            map["count"] = Count;
            if (Suggestions.Count > 0) map["suggestions"] = Suggestions.Select(s => (object?)s).ToList();
            return map;
        }

        public string Describe()
        {
            var text = new StringBuilder();
            text.Append(Severity).Append(" (").Append(Stage);
            if (Code != null) text.Append(' ').Append(Code);
            text.Append(')');
            if (Line != null) text.Append(" line ").Append(Line.Value.ToString(CultureInfo.InvariantCulture));
            text.Append(": ").Append(Message);
            if (Count > 1) text.Append(" (x").Append(Count.ToString(CultureInfo.InvariantCulture)).Append(')');
            if (Transaction != null) text.Append(" [transaction '").Append(Transaction).Append("']");
            if (ElementIds.Count > 0) text.Append(" [elements ").Append(string.Join(", ", ElementIds)).Append(']');
            if (Source != null) text.Append(Environment.NewLine).Append("    > ").Append(Source.Trim());
            foreach (var suggestion in Suggestions) text.Append(Environment.NewLine).Append("    try: ").Append(suggestion);
            return text.ToString();
        }
    }

    /// <summary>
    /// What one query/eval/preview tells the agent beyond its result: whether the model changed, what went wrong and
    /// what to do next. Reads what <see cref="SnippetRuntime"/> wrote and removes its framing from the texts.
    /// </summary>
    public sealed class SnippetFeedback
    {
        /// <summary>The key that marks a successful result as the wrapper's envelope rather than the snippet's own dictionary.</summary>
        public const string EnvelopeKey = "rvtharness-snippet";

        /// <summary>Starts the one line of JSON the wrapper adds to a failure's stack or to a refused preview.</summary>
        public const string DetailsMarker = "rvtharness-details:";

        public const string Kept = "kept";
        public const string RolledBack = "rolled_back";
        public const string None = "none";

        /// <summary>The run may still be going, or may have finished unseen.</summary>
        public const string Unknown = "unknown";

        /// <summary>How many diagnostics are reported; <see cref="Total"/> still counts all of them.</summary>
        private const int MaxDiagnostics = 20;

        private static readonly Regex StackLine = new Regex(
            Regex.Escape(SnippetWrapper.SourceFile) + @":\D*(\d+)", RegexOptions.CultureInvariant);

        // "C:\...\agent-snippet.cs(3,14): error CS1061: text [C:\...\RvtSnippet.csproj]"
        private static readonly Regex BuildLine = new Regex(
            @"^\s*(?<file>.*?)(?:\((?<line>\d+),(?<column>\d+)(?:,\d+,\d+)?\))?\s*:\s*error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<text>.*?)(?:\s+\[[^\]]*\])?\s*$",
            RegexOptions.CultureInvariant);

        public string Change { get; set; } = None;
        public List<SnippetDiagnostic> Diagnostics { get; } = new List<SnippetDiagnostic>();

        /// <summary>Everything that was reported, counting repeats, before grouping and capping.</summary>
        public int Total { get; private set; }
        public string? Next { get; set; }

        /// <summary>Whether a compile, an exception or Revit made the run fail (as opposed to a closed gate or no Revit).</summary>
        public bool Failed => Diagnostics.Any(d => d.IsError);

        // ---- building one ----

        public static SnippetFeedback ForCompile(IEnumerable<SnippetDiagnostic> diagnostics, string source)
        {
            var feedback = new SnippetFeedback();
            feedback.Add(diagnostics, source);
            feedback.Next = "Nothing was run. Fix the code and run it again. If a name does not exist, look it up in the Revit API instead of guessing.";
            return feedback;
        }

        /// <summary>
        /// Reads the answer of one run and, in place, strips the wrapper's framing from <paramref name="result"/>
        /// so that its message, stack and failure list hold only what the snippet or Revit said.
        /// </summary>
        public static SnippetFeedback FromResult(SnippetKind kind, PipeClientResult result, string source)
        {
            var feedback = new SnippetFeedback();
            Dictionary<string, object?>? details = null;

            if (result.Result != null)
            {
                details = Envelope(result.Result.Message);
                if (details != null)
                {
                    result.Result.Message = ResultText(details);
                }
            }
            else if (result.Preview != null)
            {
                var preview = result.Preview;
                details = Envelope(preview.Message);
                if (details != null)
                {
                    preview.Message = ResultText(details);
                }
                else
                {
                    details = TakeDetails(preview.Message, out var clean);
                    preview.Message = clean.TrimEnd(' ', '|');
                    var framing = preview.Failures.FindIndex(f => f.StartsWith(DetailsMarker, StringComparison.Ordinal));
                    if (framing >= 0)
                    {
                        preview.Failures.RemoveRange(framing, preview.Failures.Count - framing);
                    }
                }
            }
            else if (result.Error != null)
            {
                var error = result.Error;
                details = TakeDetails(error.Stack, out var stack);
                error.Stack = error.Stack == null ? null : stack;

                if (error.Code == ErrorCodes.Exception && (details == null || Flag(details, "threw")))
                {
                    feedback.Add(new[] { FromException(error, details != null) }, source);
                }
            }

            var total = 0;
            if (details != null)
            {
                feedback.Add(Failures(details), source);
                total = (int)Number(details, "total");
            }
            if (result.Error?.Code == ErrorCodes.Exception && feedback.Diagnostics.Count == 0)
            {
                // Revit ended the transaction without posting a failure.
                feedback.Add(new[] { new SnippetDiagnostic { Stage = SnippetDiagnostic.Revit, Message = result.Error.Message } }, source);
            }
            feedback.Total = Math.Max(feedback.Total, total);

            feedback.Change = ChangeOf(kind, result, details);
            feedback.Next = NextStep(kind, result, feedback);
            return feedback;
        }

        /// <summary>The compiler errors in a <c>dotnet build</c> log. MSBuild prints each one twice; repeats are dropped.</summary>
        public static List<SnippetDiagnostic> ParseBuildLog(string log)
        {
            var found = new List<SnippetDiagnostic>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in (log ?? string.Empty).Split('\n'))
            {
                var match = BuildLine.Match(raw.TrimEnd('\r'));
                if (!match.Success)
                {
                    continue;
                }

                var own = match.Groups["file"].Value.EndsWith(SnippetWrapper.SourceFile, StringComparison.OrdinalIgnoreCase);
                var diagnostic = new SnippetDiagnostic
                {
                    Stage = SnippetDiagnostic.Compile,
                    Code = match.Groups["code"].Value,
                    Message = match.Groups["text"].Value,
                    Line = own && match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture) : (int?)null,
                    Column = own && match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture) : (int?)null,
                };
                if (seen.Add(diagnostic.Code + "|" + diagnostic.Line + "|" + diagnostic.Column + "|" + diagnostic.Message))
                {
                    found.Add(diagnostic);
                }
            }
            return found;
        }

        // ---- output ----

        public void WriteTo(IDictionary<string, object?> json)
        {
            json["change"] = Change;
            json["diagnostics"] = Diagnostics.Select(d => (object?)d.ToJson()).ToList();
            json["total"] = Total;
            json["next"] = Next;
        }

        public IEnumerable<string> Lines()
        {
            if (Diagnostics.Count > 0)
            {
                yield return "Diagnostics:";
                foreach (var diagnostic in Diagnostics)
                {
                    yield return "  " + diagnostic.Describe();
                }
            }
            yield return "Change: " + Change;
            if (Next != null)
            {
                yield return "Next: " + Next;
            }
        }

        // ---- reading what the wrapper wrote ----

        private void Add(IEnumerable<SnippetDiagnostic> diagnostics, string source)
        {
            var lines = (source ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            foreach (var diagnostic in diagnostics)
            {
                Total += diagnostic.Count;
                if (diagnostic.Line is int line && line >= 1 && line <= lines.Length)
                {
                    diagnostic.Source = Cap(lines[line - 1].TrimEnd(), 300);
                }
                else
                {
                    diagnostic.Line = null; // past the end: the wrapper's own code, or a snippet that was edited since
                    diagnostic.Column = null;
                }
                diagnostic.Message = Cap(diagnostic.Message, 2000);
                Diagnostics.Add(diagnostic);
            }

            var ordered = Diagnostics.OrderBy(d => d.IsError ? 0 : 1).Take(MaxDiagnostics).ToList();
            Diagnostics.Clear();
            Diagnostics.AddRange(ordered);
        }

        private static Dictionary<string, object?>? Envelope(string? message)
        {
            if (string.IsNullOrEmpty(message) || !message!.StartsWith("{\"" + EnvelopeKey + "\":", StringComparison.Ordinal))
            {
                return null;
            }
            return Parse(message);
        }

        private static string ResultText(Dictionary<string, object?> details)
        {
            details.TryGetValue("result", out var value);
            return value == null ? string.Empty : value as string ?? JsonCodec.Serialize(value);
        }

        private static Dictionary<string, object?>? TakeDetails(string? text, out string clean)
        {
            clean = text ?? string.Empty;
            var start = clean.IndexOf(DetailsMarker, StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }

            var from = start + DetailsMarker.Length;
            var end = clean.IndexOf('\n', from);
            var json = end < 0 ? clean.Substring(from) : clean.Substring(from, end - from);
            var rest = end < 0 ? string.Empty : clean.Substring(end + 1);
            clean = clean.Substring(0, start).TrimEnd('\r', '\n') + (rest.Length > 0 ? "\n" + rest : string.Empty);
            return Parse(json.Trim());
        }

        private static Dictionary<string, object?>? Parse(string json)
        {
            try
            {
                return JsonCodec.Parse(json) as Dictionary<string, object?>;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static SnippetDiagnostic FromException(ErrorResponse error, bool typed)
        {
            // The runner writes "InvalidOperationException: text"; a query's exception arrives as text alone.
            var message = error.Message ?? string.Empty;
            var type = typed ? message.Split(new[] { ": " }, 2, StringSplitOptions.None)[0] : FirstWord(error.Stack) ?? string.Empty;
            if (typed && message.Length > type.Length + 2)
            {
                message = message.Substring(type.Length + 2);
            }

            var match = StackLine.Match(error.Stack ?? string.Empty);
            return new SnippetDiagnostic
            {
                Stage = SnippetDiagnostic.Exception,
                Code = type,
                Message = message,
                Line = match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var line) ? line : (int?)null,
            };
        }

        /// <summary>The exception type at the start of a stack ("System.ArgumentException: text"), without its namespace.</summary>
        private static string? FirstWord(string? stack)
        {
            var end = (stack ?? string.Empty).IndexOfAny(new[] { ':', '\r', '\n', ' ' });
            if (end <= 0)
            {
                return null;
            }
            var name = stack!.Substring(0, end);
            return name.Substring(name.LastIndexOf('.') + 1);
        }

        private static IEnumerable<SnippetDiagnostic> Failures(Dictionary<string, object?> details)
        {
            if (!details.TryGetValue("failures", out var raw) || !(raw is List<object?> list))
            {
                yield break;
            }

            foreach (var item in list.OfType<Dictionary<string, object?>>())
            {
                var diagnostic = new SnippetDiagnostic
                {
                    Stage = SnippetDiagnostic.Revit,
                    Severity = Text(item, "severity") == "warning" ? "warning" : "error",
                    Code = Text(item, "code"),
                    Message = Text(item, "message") ?? string.Empty,
                    Transaction = Text(item, "transaction"),
                    Count = Math.Max(1, (int)Number(item, "count")),
                };
                if (item.TryGetValue("element_ids", out var ids) && ids is List<object?> values)
                {
                    diagnostic.ElementIds.AddRange(values.OfType<long>());
                }
                yield return diagnostic;
            }
        }

        // ---- meaning ----

        private static string ChangeOf(SnippetKind kind, PipeClientResult result, Dictionary<string, object?>? details)
        {
            if (kind == SnippetKind.Query)
            {
                // Preflight refuses a query that opens a transaction, and without one Revit refuses the change.
                return None;
            }

            var reported = details == null ? null : Text(details, "change");
            if (kind == SnippetKind.Preview)
            {
                // The shim undoes the previewed document, so the runner reports only what another document kept. An
                // exception without its details comes from the shim itself: it could not confirm that it undid the preview.
                return reported == Kept ? Kept
                    : result.Error?.Code == ErrorCodes.Exception && details == null ? Unknown
                    : None;
            }
            if (reported == Kept || reported == RolledBack || reported == None)
            {
                return reported;
            }

            if (result.ExitCode == ExitCodes.NoShimPipe)
            {
                return result.MayHaveRun ? Unknown : None;
            }

            // No answer, or one the wrapper did not write: say so rather than guess.
            switch (result.Error?.Code)
            {
                case ErrorCodes.GateClosed:
                case ErrorCodes.Busy:
                case ErrorCodes.Denied:
                case ErrorCodes.NoCore:
                case ErrorCodes.LoadFailed:
                case ErrorCodes.TypeNotFound:
                case ErrorCodes.Unauthorized:
                case ErrorCodes.PreviewOnly:
                    return None;
                default:
                    return Unknown;
            }
        }

        private static string? NextStep(SnippetKind kind, PipeClientResult result, SnippetFeedback feedback)
        {
            if (feedback.Change == Unknown)
            {
                return "It is not known whether the change was kept. Check the model with a query before running this again.";
            }
            if (kind == SnippetKind.Preview && feedback.Change == Kept)
            {
                return "The code changed another open document, and that change WAS kept: a preview only undoes the active document. " +
                    "Tell the user.";
            }
            if (feedback.Failed && feedback.Change == Kept)
            {
                return "Part of the change WAS kept. Check the model with a query before running this again.";
            }
            if (feedback.Failed || (feedback.Change == RolledBack && result.Error != null) || result.Preview?.State == "previewed-refused")
            {
                return kind == SnippetKind.Query
                    ? "Fix the code and run it again."
                    : "Nothing was kept. Fix the code and run it again.";
            }
            if (feedback.Diagnostics.Count > 0 && feedback.Change == Kept)
            {
                return "The change was kept, with the warnings above. Decide whether they matter before you report success.";
            }
            if (kind == SnippetKind.Eval && result.ExitCode == ExitCodes.Ok && feedback.Change == None)
            {
                return "The code ran but changed nothing in the model.";
            }
            return null;
        }

        private static string? Text(Dictionary<string, object?> map, string key) =>
            map.TryGetValue(key, out var value) ? value as string : null;

        private static long Number(Dictionary<string, object?> map, string key) =>
            map.TryGetValue(key, out var value) && value is long number ? number : 0;

        private static bool Flag(Dictionary<string, object?> map, string key) =>
            map.TryGetValue(key, out var value) && value is true;

        private static string Cap(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "…";
    }
}
