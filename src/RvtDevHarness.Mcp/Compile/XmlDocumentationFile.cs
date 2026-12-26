using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace RvtDevHarness.Mcp.Compile
{
    /// <summary>The documentation file beside a reference assembly, read the first time something in it is looked up.</summary>
    internal sealed class XmlDocumentationFile : DocumentationProvider
    {
        private readonly string _path;
        private readonly Lazy<Dictionary<string, string>> _members;

        public XmlDocumentationFile(string path)
        {
            _path = path;
            _members = new Lazy<Dictionary<string, string>>(Read);
        }

        protected override string? GetDocumentationForSymbol(
            string documentationMemberID, CultureInfo preferredCulture, CancellationToken cancellationToken = default) =>
            _members.Value.GetValueOrDefault(documentationMemberID);

        private Dictionary<string, string> Read()
        {
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (var member in XDocument.Load(_path).Descendants("member"))
                {
                    if (member.Attribute("name")?.Value is string name)
                    {
                        members[name] = member.ToString(SaveOptions.DisableFormatting);
                    }
                }
            }
            catch (Exception ex) when (ex is XmlException || ex is IOException)
            {
                // The names and signatures are still there; only the prose is missing.
            }
            return members;
        }

        public override bool Equals(object? obj) => obj is XmlDocumentationFile other && other._path == _path;

        public override int GetHashCode() => _path.GetHashCode(StringComparison.Ordinal);
    }
}
