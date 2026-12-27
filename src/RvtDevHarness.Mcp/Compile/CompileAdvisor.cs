using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>
    /// For a compiler error about a name or a call, the real members or overloads closest to what was written, so an
    /// agent that guessed at the Revit API can correct itself from the error alone.
    /// </summary>
    internal sealed class CompileAdvisor
    {
        private const int MaxSuggestions = 5;

        private readonly CSharpCompilation _compilation;
        private RevitApiIndex? _index;

        public CompileAdvisor(CSharpCompilation compilation)
        {
            _compilation = compilation;
        }

        public IReadOnlyList<string> For(Diagnostic diagnostic)
        {
            var tree = diagnostic.Location.SourceTree;
            if (tree == null)
            {
                return Array.Empty<string>();
            }

            var node = tree.GetRoot().FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            switch (diagnostic.Id)
            {
                case "CS1061": // no such member on an instance
                case "CS0117": // no such member on a type
                    return Members(tree, node);
                case "CS0246": // no such type
                case "CS0103": // no such name
                case "CS0234": // no such type in the namespace
                    return Types(node);
                case "CS1501": // no overload with that many arguments
                case "CS1503": // an argument of the wrong type
                case "CS1729": // the same for a constructor
                case "CS7036": // a missing argument
                case "CS1739": // no parameter with that name
                    return Overloads(tree, node);
                default:
                    return Array.Empty<string>();
            }
        }

        private IReadOnlyList<string> Members(SyntaxTree tree, SyntaxNode node)
        {
            var name = node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText;
            var access = node.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault(m => m.Name.Identifier.ValueText == name);
            if (name == null || access == null)
            {
                return Array.Empty<string>();
            }

            var model = _compilation.GetSemanticModel(tree);
            var type = model.GetSymbolInfo(access.Expression).Symbol as ITypeSymbol ?? model.GetTypeInfo(access.Expression).Type;
            if (type == null || type.TypeKind == TypeKind.Error)
            {
                return Array.Empty<string>();
            }

            return NameMatch.Closest(name, RevitApiIndex.MembersOf(type), m => m.Name)
                .GroupBy(m => m.Name, StringComparer.Ordinal)
                .Take(MaxSuggestions)
                .Select(g => RevitApiIndex.Signature(g.First()) + (g.Count() > 1 ? $" (+{g.Count() - 1} overloads)" : string.Empty))
                .ToList();
        }

        private IReadOnlyList<string> Types(SyntaxNode node)
        {
            var name = node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText;
            if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0]))
            {
                return Array.Empty<string>(); // a missing variable, not a type
            }

            _index ??= RevitApiIndex.For(_compilation);
            var exact = _index.Types.Where(t => t.Name == name).ToList();
            if (exact.Count > 0)
            {
                return exact.Take(MaxSuggestions)
                    .Select(t => t.ToDisplayString() + " (add '" + t.ContainingNamespace.ToDisplayString() + "' to usings)")
                    .ToList();
            }
            return NameMatch.Closest(name, _index.Types, t => t.Name).Take(MaxSuggestions).Select(t => t.ToDisplayString()).ToList();
        }

        private IReadOnlyList<string> Overloads(SyntaxTree tree, SyntaxNode node)
        {
            var call = node.AncestorsAndSelf().FirstOrDefault(
                n => n is InvocationExpressionSyntax || n is BaseObjectCreationExpressionSyntax);
            if (call == null)
            {
                return Array.Empty<string>();
            }

            var model = _compilation.GetSemanticModel(tree);
            var target = call is InvocationExpressionSyntax invocation ? invocation.Expression : call;
            var candidates = model.GetMemberGroup(target).OfType<IMethodSymbol>().ToList();
            if (candidates.Count == 0)
            {
                candidates = model.GetSymbolInfo(call).CandidateSymbols.OfType<IMethodSymbol>().ToList();
            }

            return candidates
                .Where(m => m.DeclaredAccessibility == Accessibility.Public)
                .Select(RevitApiIndex.Signature).Distinct().Take(MaxSuggestions).ToList();
        }
    }
}
