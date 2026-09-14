using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Exact-shape checks on the three client-config snippets <c>install-mcp</c> prints. The JSON ones are
    /// parsed back with <see cref="JsonCodec"/> so a formatting change cannot silently alter the contract
    /// a Claude Code / Claude Desktop client actually reads.
    /// </summary>
    [TestFixture]
    public class McpConfigSnippetsTests
    {
        private const string Repo = @"C:\Users\me\source\repos\RvtDevHarness";
        private const string ExePath = @"C:\Users\me\AppData\Local\RvtDevHarness\mcp\RvtDevHarness.Mcp.exe";

        [Test]
        public void ProjectMcpJson_Always_ParsesToStdioEntryWithPortableCommandAndRepo()
        {
            var json = McpConfigSnippets.ProjectMcpJson();

            var root = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
            var servers = (Dictionary<string, object?>)root["mcpServers"]!;
            var entry = (Dictionary<string, object?>)servers["rvtharness"]!;

            Assert.That(root.Keys, Is.EquivalentTo(new[] { "mcpServers" }));
            Assert.That(servers.Keys, Is.EquivalentTo(new[] { "rvtharness" }));
            Assert.That(entry["type"], Is.EqualTo("stdio"));
            Assert.That(entry["command"], Is.EqualTo("${LOCALAPPDATA}/RvtDevHarness/mcp/RvtDevHarness.Mcp.exe"));

            var args = (List<object?>)entry["args"]!;
            Assert.That(args, Is.EqualTo(new List<object?> { "stdio", "--repo", "${CLAUDE_PROJECT_DIR:-.}" }));
        }

        [Test]
        public void ProjectMcpJson_Always_CarriesNoMachineSpecificPath()
        {
            // This snippet lands in a file that is checked in and shared, so an absolute repo path from
            // whoever ran install-mcp last would break it for everyone else.
            var json = McpConfigSnippets.ProjectMcpJson();

            Assert.That(json, Does.Not.Contain("\\\\"));
            Assert.That(json, Does.Not.Contain(":/"), "No drive-rooted path may appear in the project snippet.");
            Assert.That(json, Does.Contain("${CLAUDE_PROJECT_DIR:-.}"));
            // Two-space indentation, args kept on one line.
            Assert.That(json, Does.Contain("\n  \"mcpServers\": {"));
            Assert.That(json, Does.Contain("\"args\": [\"stdio\", \"--repo\""));
        }

        [Test]
        public void ClaudeCodeAddCommand_Always_QuotesExeAndRepo()
        {
            var command = McpConfigSnippets.ClaudeCodeAddCommand(ExePath, Repo);

            Assert.That(command, Is.EqualTo(
                "claude mcp add rvtharness -- \"" + ExePath + "\" stdio --repo \"" + Repo + "\""));
        }

        [Test]
        public void DesktopConfigEntry_Always_IsOneLineFragmentWithAbsoluteExeAndNoType()
        {
            var fragment = McpConfigSnippets.DesktopConfigEntry(ExePath, Repo);

            Assert.That(fragment, Does.Not.Contain("\n"));
            Assert.That(fragment, Does.Not.Contain("\"type\""));

            // It is a fragment, so wrap it back into an object to verify the shape it will land in.
            var root = (Dictionary<string, object?>)JsonCodec.Parse("{" + fragment + "}")!;
            var entry = (Dictionary<string, object?>)root["rvtharness"]!;
            Assert.That(entry.Keys, Is.EquivalentTo(new[] { "command", "args" }));
            Assert.That(entry["command"], Is.EqualTo(ExePath));
            Assert.That((List<object?>)entry["args"]!, Is.EqualTo(new List<object?> { "stdio", "--repo", Repo }));
        }

        [Test]
        public void ServerEntry_WithoutType_OmitsTypeKeyButKeepsCommandAndArgs()
        {
            var entry = McpConfigSnippets.ServerEntry(ExePath, Repo, includeType: false);

            Assert.That(entry.ContainsKey("type"), Is.False);
            Assert.That(entry["command"], Is.EqualTo(ExePath));
        }

        [Test]
        public void Pretty_NestedObject_RoundTripsThroughJsonCodec()
        {
            var value = new Dictionary<string, object?>
            {
                ["a"] = new Dictionary<string, object?> { ["b"] = 1L },
                ["c"] = new List<object?> { "x", "y" },
                ["d"] = new Dictionary<string, object?>(),
            };

            var text = McpConfigSnippets.Pretty(value);
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(text)!;

            Assert.That(((Dictionary<string, object?>)parsed["a"]!)["b"], Is.EqualTo(1L));
            Assert.That((List<object?>)parsed["c"]!, Is.EqualTo(new List<object?> { "x", "y" }));
            Assert.That(((Dictionary<string, object?>)parsed["d"]!).Count, Is.Zero);
        }
    }
}
