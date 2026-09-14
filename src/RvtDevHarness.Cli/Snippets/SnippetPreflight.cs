using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>Which verb a snippet was submitted under. Decides wrapping and pre-check strictness.</summary>
    public enum SnippetKind
    {
        /// <summary>Read-only model interrogation; the wrapper carries <c>[RvtDevHarness.HarnessQuery]</c>.</summary>
        Query,

        /// <summary>Model-mutating snippet; gated by the shim's human-controlled transaction gate.</summary>
        Eval,
    }

    /// <summary>
    /// Textual pre-checks run before anything is compiled or sent (design §1). Defense-in-depth on top of
    /// the shim-side save/sync guard, the transaction gate and the query sandbox — never the only
    /// protection, because source text can always be obfuscated (string concatenation, escapes, a helper
    /// type). Refusals are exit 7 and cost nothing (no build, no round trip).
    ///
    /// The patterns tolerate whitespace around the member access and the opening paren, because C# does:
    /// <c>doc . Save ()</c> compiles to exactly the same call as <c>doc.Save()</c> and a pattern anchored
    /// on the literal text would wave it through. They do NOT try to defeat escapes or reflection by
    /// pattern — for a query the answer to reflection is a blanket refusal (below), and for anything
    /// cleverer the shim-side controls, not this file, are what actually hold.
    /// </summary>
    public static class SnippetPreflight
    {
        private const string ReadOnlyAdvice =
            "A query is read-only — use 'rvtharness eval --transaction \"<name>\"' to modify the model.";

        private const string ReflectionAdvice =
            "Queries may not use reflection; use 'rvtharness eval' with the gate open instead.";

        // Case-sensitive by design: these are C# identifiers, and a case-insensitive match would reject
        // harmless prose in string literals more often than it would catch a real call.
        private static readonly (string Pattern, string What)[] AlwaysForbidden =
        {
            (@"\.\s*Save\s*\(", "Save("),
            (@"\.\s*SaveAs\s*\(", "SaveAs("),
            ("SynchronizeWithCentral", "SynchronizeWithCentral"),
        };

        // Query-only refusals. The mutation set is matched on the MEMBER, not on a particular receiver:
        // 'Document.Delete' only ever caught the one spelling, while '.Delete(' catches doc.Delete(...),
        // document.Delete(...) and anythingElse.Delete(...) alike. The reflection set exists because a
        // read-only query has no legitimate need to reach a member by name at run time — that is exactly
        // how a "query" would call Save, open a Transaction, or poke the shim's own gate.
        private static readonly (string Pattern, string What, string Advice)[] QueryForbidden =
        {
            (@"\bTransaction\b", "Transaction", ReadOnlyAdvice),
            (@"\bSubTransaction\b", "SubTransaction", ReadOnlyAdvice),
            (@"\bTransactionGroup\b", "TransactionGroup", ReadOnlyAdvice),
            (@"\.\s*Delete\s*\(", "Delete(", ReadOnlyAdvice),
            (@"GetMethod\s*\(", "GetMethod(", ReflectionAdvice),
            (@"\bInvoke\s*\(", "Invoke(", ReflectionAdvice),
            (@"\bdynamic\b", "dynamic", ReflectionAdvice),
        };

        /// <summary>Returns one problem string per forbidden token found; empty when the snippet is acceptable.</summary>
        public static IList<string> Check(string source, SnippetKind kind)
        {
            var problems = new List<string>();
            if (string.IsNullOrEmpty(source))
            {
                return problems;
            }

            foreach (var rule in AlwaysForbidden)
            {
                if (Regex.IsMatch(source, rule.Pattern))
                {
                    problems.Add(
                        $"Snippet refused: it contains '{rule.What}'. Saving and synchronizing are never " +
                        "performed by the harness; a human must do that in Revit.");
                }
            }

            if (kind == SnippetKind.Query)
            {
                foreach (var rule in QueryForbidden)
                {
                    if (Regex.IsMatch(source, rule.Pattern))
                    {
                        problems.Add($"Query snippet refused: it contains '{rule.What}'. {rule.Advice}");
                    }
                }
            }

            return problems;
        }
    }
}
