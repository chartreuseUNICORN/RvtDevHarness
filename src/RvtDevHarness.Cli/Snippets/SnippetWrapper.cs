using System;
using System.Collections.Generic;
using System.Text;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>
    /// Turns a snippet body into the one compilable source file the scratch project builds (design §1).
    ///
    /// The generated type exposes the duck-typed <c>public object Execute(UIApplication app)</c> the shim's
    /// <c>CommandInvoker</c> already supports, with <c>app</c>/<c>uidoc</c>/<c>doc</c>/<c>result</c> in scope.
    /// For <see cref="SnippetKind.Query"/> the wrapper ALSO declares
    /// <c>RvtDevHarness.HarnessQueryAttribute</c> inside the generated assembly and applies it: the shim
    /// matches that attribute by full name, so the snippet assembly still references only Revit API + BCL
    /// (the type-identity boundary, design §12 — no shared harness assembly is ever referenced).
    ///
    /// <see cref="SnippetKind.Preview"/> follows the same pattern with
    /// <c>RvtDevHarness.HarnessPreviewAttribute</c>, and is otherwise an <see cref="SnippetKind.Eval"/>
    /// with a required <c>--transaction</c>: the same snippet text must produce the same assembly on
    /// either verb apart from the marker, which is what lets an accepted preview be replayed without
    /// recompiling (change-preview design §3). What the marker buys the wrapper is a dialog-free failure
    /// policy: the snippet's own transaction carries an <c>IFailuresPreprocessor</c> that records every
    /// posted failure, deletes warnings, and rolls back silently on an error, reporting
    /// <see cref="RefusedPrefix"/> plus the messages instead of blocking the UI thread on a modal
    /// (design §5). Nothing here is a control — the shim's rolled-back group is.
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

        /// <summary>
        /// Generates the wrapper source. <paramref name="transactionName"/> is only meaningful for
        /// <see cref="SnippetKind.Eval"/> and <see cref="SnippetKind.Preview"/>; when non-null the body is
        /// wrapped in a started/committed <c>Transaction</c>. It is REQUIRED for a preview (a dry run with
        /// nothing to roll back captures nothing), and its absence throws <see cref="ArgumentException"/>.
        /// No <c>#nullable</c> directive is emitted — the scratch project sets
        /// <c>&lt;Nullable&gt;disable&lt;/Nullable&gt;</c>.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// <paramref name="kind"/> is <see cref="SnippetKind.Preview"/> and no transaction name was given.
        /// </exception>
        public static string Generate(
            string source, SnippetKind kind, IReadOnlyList<string>? extraUsings, string? transactionName)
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
            if (kind == SnippetKind.Preview)
            {
                AppendFailuresPreprocessor(sb);
            }
            sb.AppendLine("        public object Execute(UIApplication app)");
            sb.AppendLine("        {");
            sb.AppendLine("            var uidoc = app.ActiveUIDocument;");
            sb.AppendLine("            var doc = uidoc == null ? null : uidoc.Document;");
            sb.AppendLine("            object result = null;");
            if (kind == SnippetKind.Preview)
            {
                sb.AppendLine("            var failures = new List<string>();");
            }
            AppendBody(sb, source ?? string.Empty, kind, transactionName);
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            return sb.ToString();
        }

        private static void AppendBody(StringBuilder sb, string source, SnippetKind kind, string? transactionName)
        {
            var trimmed = source.Trim();

            if (kind == SnippetKind.Query)
            {
                // An expression (no statement separator, not an explicit return) is assigned to `result`;
                // anything else is inserted verbatim. Because the method returns object, a statement-form
                // query may also just `return X;` itself.
                var isExpression = trimmed.Length > 0
                    && !trimmed.Contains(";")
                    && !trimmed.StartsWith("return", StringComparison.Ordinal);

                if (isExpression)
                {
                    sb.Append("            result = (").Append(trimmed).AppendLine(");");
                    return;
                }

                AppendVerbatim(sb, source, "            ");
                return;
            }

            if (kind == SnippetKind.Preview)
            {
                // transactionName is non-null here: Generate refuses a preview without one.
                AppendPreviewBody(sb, source, transactionName!);
                return;
            }

            if (transactionName == null)
            {
                AppendVerbatim(sb, source, "            ");
                return;
            }

            sb.AppendLine("            if (doc == null) throw new InvalidOperationException(\"No active document for --transaction.\");");
            sb.Append("            using (var t = new Transaction(doc, ").Append(Literal(transactionName)).AppendLine("))");
            sb.AppendLine("            {");
            sb.AppendLine("                t.Start();");
            AppendVerbatim(sb, source, "                ");
            sb.AppendLine("                t.Commit();");
            sb.AppendLine("            }");
            sb.AppendLine("            if (result == null) result = \"ok\";");
        }

        /// <summary>
        /// Emits the preview body: the eval transaction wrapper plus the dialog-free failure policy of
        /// change-preview design §5. The snippet's own transaction is what commits inside the shim's
        /// always-rolled-back group, so a Revit refusal has to be reported, never displayed — a modal on
        /// the UI thread would hang every request in flight.
        /// </summary>
        private static void AppendPreviewBody(StringBuilder sb, string source, string transactionName)
        {
            sb.AppendLine("            if (doc == null) throw new InvalidOperationException(\"No active document for --transaction.\");");
            sb.Append("            using (var t = new Transaction(doc, ").Append(Literal(transactionName)).AppendLine("))");
            sb.AppendLine("            {");
            sb.AppendLine("                var opts = t.GetFailureHandlingOptions();");
            sb.AppendLine("                opts.SetClearAfterRollback(true);");
            sb.AppendLine("                opts.SetDelayedMiniWarnings(false);");
            sb.AppendLine("                opts.SetFailuresPreprocessor(new __Failures(failures));");
            sb.AppendLine("                t.SetFailureHandlingOptions(opts);");
            sb.AppendLine("                t.Start();");
            AppendVerbatim(sb, source, "                ");
            sb.AppendLine("                var status = t.Commit();");
            sb.AppendLine("                if (status != TransactionStatus.Committed)");
            sb.AppendLine("                {");
            sb.Append("                    result = ").Append(Literal(RefusedPrefix + " "))
                .AppendLine(" + string.Join(\" | \", failures);");
            sb.AppendLine("                    return result;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            if (result == null) result = failures.Count == 0 ? \"ok\" : \"ok (warnings: \" + string.Join(\" | \", failures) + \")\";");
        }

        /// <summary>
        /// Emits the nested <c>IFailuresPreprocessor</c> the preview transaction installs: it records
        /// every posted failure into the wrapper's sink, deletes warnings so they cannot reach a dialog,
        /// and asks for a silent rollback on an error or a corruption. Per the Revit API's own note on
        /// <c>ProceedWithRollBack</c>, the handler clears failures after rollback before returning it;
        /// otherwise default processing continues and the failures may still be shown to the user.
        /// </summary>
        private static void AppendFailuresPreprocessor(StringBuilder sb)
        {
            sb.AppendLine("        private sealed class __Failures : IFailuresPreprocessor");
            sb.AppendLine("        {");
            sb.AppendLine("            private readonly List<string> _sink;");
            sb.AppendLine();
            sb.AppendLine("            public __Failures(List<string> sink) { _sink = sink; }");
            sb.AppendLine();
            sb.AppendLine("            public FailureProcessingResult PreprocessFailures(FailuresAccessor a)");
            sb.AppendLine("            {");
            sb.AppendLine("                var rollBack = false;");
            sb.AppendLine("                foreach (var m in a.GetFailureMessages())");
            sb.AppendLine("                {");
            sb.AppendLine("                    var severity = m.GetSeverity();");
            sb.AppendLine("                    var ids = new List<string>();");
            // Revit 2023's ElementId is 32-bit only (IntegerValue, no Value); the scratch project defines R23 for it.
            sb.AppendLine("#if R23");
            sb.AppendLine("                    foreach (var id in m.GetFailingElementIds()) { ids.Add(id.IntegerValue.ToString()); }");
            sb.AppendLine("#else");
            sb.AppendLine("                    foreach (var id in m.GetFailingElementIds()) { ids.Add(id.Value.ToString()); }");
            sb.AppendLine("#endif");
            sb.AppendLine("                    _sink.Add(severity.ToString() + \": \" + m.GetDescriptionText() + \" [\" + string.Join(\",\", ids) + \"]\");");
            sb.AppendLine("                    if (severity == FailureSeverity.Error || severity == FailureSeverity.DocumentCorruption)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        rollBack = true;");
            sb.AppendLine("                    }");
            sb.AppendLine("                    else if (severity == FailureSeverity.Warning)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        a.DeleteWarning(m);");
            sb.AppendLine("                    }");
            sb.AppendLine("                }");
            sb.AppendLine("                if (!rollBack) { return FailureProcessingResult.Continue; }");
            sb.AppendLine("                var o = a.GetFailureHandlingOptions();");
            sb.AppendLine("                o.SetClearAfterRollback(true);");
            sb.AppendLine("                a.SetFailureHandlingOptions(o);");
            sb.AppendLine("                return FailureProcessingResult.ProceedWithRollBack;");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void AppendVerbatim(StringBuilder sb, string source, string indent)
        {
            foreach (var line in source.Replace("\r\n", "\n").Split('\n'))
            {
                sb.Append(indent).AppendLine(line);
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
