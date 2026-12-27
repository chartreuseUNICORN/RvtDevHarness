using System;
using System.Collections.Generic;
using System.Text;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>
    /// Turns a snippet body into the one compilable source file the scratch project builds (design §1).
    ///
    /// The generated type exposes the duck-typed <c>public object Execute(UIApplication app)</c> the shim's
    /// <c>CommandInvoker</c> already supports. The agent's code becomes the body of <c>__Body</c>, with
    /// <c>app</c>/<c>uidoc</c>/<c>doc</c>/<c>result</c> in scope, so a <c>return</c> in it leaves the body and never
    /// skips the commit. A <c>#line</c> directive makes compiler errors and stack traces name the agent's own line
    /// in <see cref="SourceFile"/>, and the code is inserted unindented so columns match too.
    ///
    /// For <see cref="SnippetKind.Query"/> the wrapper ALSO declares
    /// <c>RvtDevHarness.HarnessQueryAttribute</c> inside the generated assembly and applies it: the shim
    /// matches that attribute by full name, so the snippet assembly still references only Revit API + BCL
    /// (the type-identity boundary, design §12 — no shared harness assembly is ever referenced).
    /// <see cref="SnippetKind.Preview"/> does the same with <c>RvtDevHarness.HarnessPreviewAttribute</c>, and is
    /// otherwise an <see cref="SnippetKind.Eval"/> with a required <c>--transaction</c>.
    ///
    /// Eval and preview run through <see cref="SnippetRuntime"/>, which records Revit's warnings and errors, rolls an
    /// error back without a dialog (a modal would block the UI thread and every request) and reports whether the
    /// change was kept. Nothing here is a control — the shim's gate and rolled-back group are.
    /// </summary>
    public static class SnippetWrapper
    {
        private static readonly string[] DefaultUsings =
        {
            "System",
            "System.Collections.Generic",
            "System.Linq",
            "Autodesk.Revit.DB",
            "Autodesk.Revit.UI",
        };

        /// <summary>The full class name the shim is asked to load; matches the generated namespace/type.</summary>
        public const string FullClassName = "RvtDevHarness.Eval.Snippet";

        /// <summary>
        /// Prefix of the result a preview wrapper returns when Revit refused the snippet's transaction.
        /// The kernel matches this same literal to decide the <c>previewed-refused</c> state, so the two
        /// spellings must stay identical — change one and you must change the other.
        /// </summary>
        public const string RefusedPrefix = "rvtharness-preview-refused:";

        /// <summary>The file name the agent's code carries in compiler errors and stack traces.</summary>
        public const string SourceFile = "agent-snippet.cs";

        /// <summary>
        /// Generates the wrapper source. <paramref name="transactionName"/> is only meaningful for
        /// <see cref="SnippetKind.Eval"/> and <see cref="SnippetKind.Preview"/>; when non-null the body is
        /// wrapped in a started/committed <c>Transaction</c>. It is REQUIRED for a preview (a dry run with
        /// nothing to roll back captures nothing), and its absence throws <see cref="ArgumentException"/>.
        /// No <c>#nullable</c> directive is emitted — the scratch project sets
        /// <c>&lt;Nullable&gt;disable&lt;/Nullable&gt;</c>. <paramref name="rollBackOnWarning"/> makes a Revit warning
        /// undo the change like an error does.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// <paramref name="kind"/> is <see cref="SnippetKind.Preview"/> and no transaction name was given.
        /// </exception>
        public static string Generate(
            string source, SnippetKind kind, IReadOnlyList<string>? extraUsings, string? transactionName,
            bool rollBackOnWarning = false)
        {
            if (kind == SnippetKind.Preview && string.IsNullOrWhiteSpace(transactionName))
            {
                throw new ArgumentException(
                    "A preview needs a transaction name: pass --transaction \"<name>\".",
                    nameof(transactionName));
            }

            var sb = new StringBuilder();

            foreach (var ns in DefaultUsings)
            {
                sb.Append("using ").Append(ns).AppendLine(";");
            }
            if (extraUsings != null)
            {
                foreach (var ns in extraUsings)
                {
                    var trimmed = (ns ?? string.Empty).Trim();
                    if (trimmed.Length > 0 && Array.IndexOf(DefaultUsings, trimmed) < 0)
                    {
                        sb.Append("using ").Append(trimmed).AppendLine(";");
                    }
                }
            }
            sb.AppendLine();

            if (kind == SnippetKind.Query)
            {
                // Declared HERE, in the generated assembly, precisely because the shim matches it by full
                // name; a shared attribute assembly would break the hot-load type-identity boundary.
                sb.AppendLine("namespace RvtDevHarness");
                sb.AppendLine("{");
                sb.AppendLine("    [AttributeUsage(AttributeTargets.Class)]");
                sb.AppendLine("    public sealed class HarnessQueryAttribute : Attribute { }");
                sb.AppendLine("}");
                sb.AppendLine();
            }
            else if (kind == SnippetKind.Preview)
            {
                // Same reasoning as the query marker: declared in the generated assembly, matched by full
                // name (RvtDevHarness.HarnessPreviewAttribute) on the shim side.
                sb.AppendLine("namespace RvtDevHarness");
                sb.AppendLine("{");
                sb.AppendLine("    [AttributeUsage(AttributeTargets.Class)]");
                sb.AppendLine("    public sealed class HarnessPreviewAttribute : Attribute { }");
                sb.AppendLine("}");
                sb.AppendLine();
            }

            sb.AppendLine("namespace RvtDevHarness.Eval");
            sb.AppendLine("{");
            if (kind == SnippetKind.Query)
            {
                sb.AppendLine("    [RvtDevHarness.HarnessQuery]");
            }
            else if (kind == SnippetKind.Preview)
            {
                sb.AppendLine("    [RvtDevHarness.HarnessPreview]");
            }
            sb.AppendLine("    public sealed class Snippet");
            sb.AppendLine("    {");
            sb.AppendLine("        public object Execute(UIApplication app)");
            sb.AppendLine("        {");
            if (kind == SnippetKind.Query)
            {
                // Nothing a query does can be committed, so there is nothing to watch; an exception goes straight out.
                sb.AppendLine("            var uidoc = app.ActiveUIDocument;");
                sb.AppendLine("            var doc = uidoc == null ? null : uidoc.Document;");
                sb.AppendLine("            return __SnippetRunner.Materialize(__Body(app, uidoc, doc), 0);");
            }
            else
            {
                sb.Append("            return new __SnippetRunner(app, ")
                    .Append(kind == SnippetKind.Preview ? "true" : "false").Append(", ")
                    .Append(transactionName == null ? "null" : Literal(transactionName)).Append(", ")
                    .Append(rollBackOnWarning ? "true" : "false").AppendLine(").Run(__Body);");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private object __Body(UIApplication app, UIDocument uidoc, Document doc)");
            sb.AppendLine("        {");
            sb.AppendLine("            object result = null;");
            AppendBody(sb, source ?? string.Empty, kind);
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.Append(SnippetRuntime.Source.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
            sb.AppendLine("}");

            return sb.ToString();
        }

        private static void AppendBody(StringBuilder sb, string source, SnippetKind kind)
        {
            var trimmed = source.Trim();

            // A query that is an expression (no statement separator, not an explicit return) is assigned to `result`;
            // anything else is inserted verbatim, and may itself `return X;` or set `result`.
            var isExpression = kind == SnippetKind.Query
                && trimmed.Length > 0
                && !trimmed.Contains(";")
                && !trimmed.StartsWith("return", StringComparison.Ordinal);

            if (isExpression)
            {
                sb.AppendLine("            result = (");
            }
            sb.Append("#line 1 \"").Append(SourceFile).AppendLine("\"");
            sb.AppendLine(source);
            sb.AppendLine("#line default");
            if (isExpression)
            {
                sb.AppendLine("            );");
            }
        }

        /// <summary>Renders <paramref name="value"/> as a C# quoted string literal, escaping what must be escaped.</summary>
        internal static string Literal(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append(@"\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append(@"\r"); break;
                    case '\n': sb.Append(@"\n"); break;
                    case '\t': sb.Append(@"\t"); break;
                    case '\0': sb.Append(@"\0"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append(@"\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
