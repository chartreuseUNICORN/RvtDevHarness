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
        /// Generates the wrapper source. <paramref name="transactionName"/> is only meaningful for
        /// <see cref="SnippetKind.Eval"/>; when non-null the body is wrapped in a started/committed
        /// <c>Transaction</c>. No <c>#nullable</c> directive is emitted — the scratch project sets
        /// <c>&lt;Nullable&gt;disable&lt;/Nullable&gt;</c>.
        /// </summary>
        public static string Generate(
            string source, SnippetKind kind, IReadOnlyList<string>? extraUsings, string? transactionName)
        {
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

            sb.AppendLine("namespace RvtDevHarness.Eval");
            sb.AppendLine("{");
            if (kind == SnippetKind.Query)
            {
                sb.AppendLine("    [RvtDevHarness.HarnessQuery]");
            }
            sb.AppendLine("    public sealed class Snippet");
            sb.AppendLine("    {");
            sb.AppendLine("        public object Execute(UIApplication app)");
            sb.AppendLine("        {");
            sb.AppendLine("            var uidoc = app.ActiveUIDocument;");
            sb.AppendLine("            var doc = uidoc == null ? null : uidoc.Document;");
            sb.AppendLine("            object result = null;");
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
