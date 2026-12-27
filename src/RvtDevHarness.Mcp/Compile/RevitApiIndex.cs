using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>The public Revit API of one year, read from its reference assemblies and their documentation files.</summary>
    internal sealed class RevitApiIndex
    {
        private static readonly ConditionalWeakTable<IAssemblySymbol, List<INamedTypeSymbol>> TypesByAssembly =
            new ConditionalWeakTable<IAssemblySymbol, List<INamedTypeSymbol>>();

        private static readonly SymbolDisplayFormat SignatureFormat = new SymbolDisplayFormat(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType |
                SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeContainingType |
                SymbolDisplayMemberOptions.IncludeConstantValue,
            parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
                SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue,
            propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

        /// <summary>Every public type of RevitAPI and RevitAPIUI, nested ones included.</summary>
        public IReadOnlyList<INamedTypeSymbol> Types { get; }

        private RevitApiIndex(IReadOnlyList<INamedTypeSymbol> types)
        {
            Types = types;
        }

        public static RevitApiIndex For(CSharpCompilation compilation)
        {
            var types = compilation.References
                .Select(r => compilation.GetAssemblyOrModuleSymbol(r) as IAssemblySymbol)
                .Where(a => a != null && a.Name.StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase))
                .SelectMany(a => TypesByAssembly.GetValue(a!, x => TypesIn(x.GlobalNamespace).ToList()))
                .ToList();
            return new RevitApiIndex(types);
        }

        /// <summary>The public members an agent can call on a type, inherited ones included, accessors left out.</summary>
        public static IEnumerable<ISymbol> MembersOf(ITypeSymbol type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var bases = type.TypeKind == TypeKind.Interface
                ? new[] { type }.Concat(type.AllInterfaces)
                : Chain(type).Where(t => t.SpecialType != SpecialType.System_Object);
            foreach (var member in bases.SelectMany(t => t.GetMembers()))
            {
                if (member.DeclaredAccessibility != Accessibility.Public || member is INamedTypeSymbol ||
                    (member is IMethodSymbol method && method.MethodKind != MethodKind.Ordinary && method.MethodKind != MethodKind.Constructor) ||
                    (member is IMethodSymbol { MethodKind: MethodKind.Constructor } && !SymbolEqualityComparer.Default.Equals(member.ContainingType, type)))
                {
                    continue;
                }
                if (seen.Add(member.Kind + member.ToDisplayString(OwnFormat)))
                {
                    yield return member;
                }
            }
        }

        // Without the containing type, so an override hides the member it overrides.
        private static readonly SymbolDisplayFormat OwnFormat = new SymbolDisplayFormat(
            memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
            parameterOptions: SymbolDisplayParameterOptions.IncludeType);

        public static string Signature(ISymbol symbol)
        {
            var obsolete = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == nameof(ObsoleteAttribute));
            return symbol.ToDisplayString(SignatureFormat) + (obsolete == null
                ? string.Empty
                : " [obsolete: " + (obsolete.ConstructorArguments.FirstOrDefault().Value as string ?? "do not use") + "]");
        }

        public static string Describe(INamedTypeSymbol type)
        {
            var text = type.TypeKind.ToString().ToLowerInvariant() + " " + type.ToDisplayString();
            var based = type.BaseType;
            return based != null && based.SpecialType == SpecialType.None && type.TypeKind == TypeKind.Class
                ? text + " : " + based.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                : text;
        }

        // ---- documentation ----

        /// <summary>First sentence of a symbol's summary, or null.</summary>
        public static string? Brief(ISymbol symbol)
        {
            var summary = Text(Documentation(symbol)?.Element("summary"));
            if (string.IsNullOrEmpty(summary))
            {
                return null;
            }
            var stop = summary!.IndexOf(". ", StringComparison.Ordinal);
            return stop > 0 ? summary.Substring(0, stop + 1) : summary;
        }

        /// <summary>The whole documentation of one member: summary, parameters, return value, exceptions and remarks.</summary>
        public static string Documented(ISymbol symbol)
        {
            var text = new StringBuilder(symbol is INamedTypeSymbol type ? Describe(type) : Signature(symbol));
            var doc = Documentation(symbol);
            if (doc == null)
            {
                return text.Append("\n  (no documentation)").ToString();
            }

            Line(text, null, doc.Element("summary"));
            foreach (var parameter in doc.Elements("param")) Line(text, parameter.Attribute("name")?.Value, parameter);
            Line(text, "returns", doc.Element("returns"));
            foreach (var thrown in doc.Elements("exception"))
            {
                var name = thrown.Attribute("cref")?.Value ?? "exception";
                Line(text, "throws " + name.Substring(name.LastIndexOf('.') + 1), thrown);
            }
            Line(text, "remarks", doc.Element("remarks"));
            Line(text, "since", doc.Element("since"));
            return text.ToString();
        }

        private static void Line(StringBuilder text, string? label, XElement? element)
        {
            var value = Text(element);
            if (!string.IsNullOrEmpty(value))
            {
                text.Append("\n  ").Append(label == null ? string.Empty : label + ": ").Append(value);
            }
        }

        private static XElement? Documentation(ISymbol symbol)
        {
            var xml = symbol.GetDocumentationCommentXml();
            if (string.IsNullOrWhiteSpace(xml))
            {
                return null;
            }
            try
            {
                return XElement.Parse("<doc>" + xml + "</doc>") is var root && root.Element("member") is XElement member ? member : root;
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static string? Text(XElement? element)
        {
            if (element == null)
            {
                return null;
            }
            foreach (var reference in element.Descendants().Where(e => e.IsEmpty && e.Attribute("cref") != null).ToList())
            {
                var cref = reference.Attribute("cref")!.Value;
                reference.ReplaceWith(cref.Substring(cref.IndexOf(':') + 1));
            }
            return Regex.Replace(element.Value, @"\s+", " ").Trim();
        }

        private static IEnumerable<ITypeSymbol> Chain(ITypeSymbol? type)
        {
            for (; type != null; type = type.BaseType)
            {
                yield return type;
            }
        }

        private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceSymbol space)
                {
                    foreach (var type in TypesIn(space)) yield return type;
                }
                else if (member is INamedTypeSymbol type && type.DeclaredAccessibility == Accessibility.Public)
                {
                    yield return type;
                    foreach (var nested in TypesIn(type)) yield return nested;
                }
            }
        }
    }
}
