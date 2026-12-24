using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using RvtDevHarness.Mcp;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <see cref="McpAuditLog"/> is the durable per-call NDJSON ledger under the user's own
    /// %LOCALAPPDATA%: the controlling rail is that model-supplied free text (snippets, filters, labels,
    /// transaction names, usings) is never written in cleartext, only as a length tag, while the verb and
    /// flag names stay literal. Every test here reads/writes only under a temp directory it deletes.
    /// </summary>
    [TestFixture]
    public class McpAuditLogTests
    {
        private string _tempDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessMcpAuditTests", Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void Redact_WithQueryVerb_RedactsThePositionalSnippetOnly()
        {
            var result = McpAuditLog.Redact(new[] { "query", "SELECT *", "--json" });

            Assert.That(result, Is.EqualTo(new[] { "query", "<len=8>", "--json" }));
        }

        [Test]
        public void Redact_WithFilterFlag_RedactsTheFollowingValue()
        {
            var result = McpAuditLog.Redact(new[] { "test", "-filter", "Category==Smoke" });

            Assert.That(result[1], Is.EqualTo("-filter"));
            Assert.That(result[2], Is.EqualTo($"<len={"Category==Smoke".Length}>"));
        }

        [Test]
        public void Redact_WithTransactionFlag_RedactsTheFollowingValue()
        {
            var result = McpAuditLog.Redact(new[] { "eval", "Snip();", "--transaction", "My Transaction" });

            Assert.That(result[2], Is.EqualTo("--transaction"));
            Assert.That(result[3], Is.EqualTo($"<len={"My Transaction".Length}>"));
        }

        [Test]
        public void Redact_WithLabelFlag_RedactsTheFollowingValue()
        {
            var result = McpAuditLog.Redact(new[] { "preview", "Snip();", "--label", "Option A" });

            Assert.That(result[2], Is.EqualTo("--label"));
            Assert.That(result[3], Is.EqualTo($"<len={"Option A".Length}>"));
        }

        [Test]
        public void Redact_WithUsingsFlag_RedactsTheFollowingValue()
        {
            var result = McpAuditLog.Redact(new[] { "eval", "Snip();", "--using", "Foo.Bar,Baz.Qux" });

            Assert.That(result[2], Is.EqualTo("--using"));
            Assert.That(result[3], Is.EqualTo($"<len={"Foo.Bar,Baz.Qux".Length}>"));
        }

        [Test]
        public void Redact_WithStatusVerb_LeavesEverythingLiteral()
        {
            var result = McpAuditLog.Redact(new[] { "status", "--json" });

            Assert.That(result, Is.EqualTo(new[] { "status", "--json" }));
        }

        [Test]
        public void HashArgs_IsDeterministicAndSensitiveToOrder()
        {
            var vector = new[] { "query", "SELECT *", "--json" };
            var reordered = new[] { "query", "--json", "SELECT *" };

            var first = McpAuditLog.HashArgs(vector);
            var second = McpAuditLog.HashArgs(vector);
            var reorderedHash = McpAuditLog.HashArgs(reordered);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(reorderedHash, Is.Not.EqualTo(first));
            Assert.That(first, Has.Length.EqualTo(64));
            Assert.That(first, Is.EqualTo(first.ToLowerInvariant()));
            Assert.That(first.All(c => "0123456789abcdef".Contains(c)), Is.True);
        }

        [Test]
        public void HashArgs_HashesTheUnredactedValues()
        {
            var args = new[] { "query", "secret snippet" };

            var unredactedHash = McpAuditLog.HashArgs(args);
            var redactedHash = McpAuditLog.HashArgs(McpAuditLog.Redact(args));

            Assert.That(unredactedHash, Is.Not.EqualTo(redactedHash));
        }

        [Test]
        public void Record_WritesOneNdjsonLineWithTheEightFields()
        {
            var log = new McpAuditLog(_tempDir);

            log.Record("revit_query", new[] { "query", "SELECT *", "--json" }, 0, 12);

            var file = Directory.GetFiles(_tempDir).Single();
            var line = File.ReadAllLines(file).Single();
            var root = JsonSerializer.Deserialize<JsonElement>(line);

            var names = root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            var expected = new[] { "argsHash", "durationMs", "exitCode", "redactedArgs", "runId", "session", "tool", "ts" };
            Assert.That(names, Is.EqualTo(expected));
            Assert.That(root.GetProperty("runId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(root.GetProperty("tool").GetString(), Is.EqualTo("revit_query"));
            Assert.That(root.GetProperty("exitCode").GetInt32(), Is.EqualTo(0));
            Assert.That(root.GetProperty("durationMs").GetInt64(), Is.EqualTo(12));
        }

        [Test]
        public void Record_CreatesTheAuditDirectoryOnFirstWrite()
        {
            var subDir = Path.Combine(_tempDir, "not-yet-created");
            var log = new McpAuditLog(subDir);

            log.Record("harness_status", new[] { "status", "--json" }, 0, 1);

            Assert.That(Directory.Exists(subDir), Is.True);
            Assert.That(Directory.GetFiles(subDir), Has.Length.EqualTo(1));
        }

        [Test]
        public void Record_UsesUtcDateInTheFileName()
        {
            var log = new McpAuditLog(_tempDir);

            log.Record("harness_status", new[] { "status", "--json" }, 0, 1);

            var expectedName = $"mcp-{DateTime.UtcNow:yyyyMMdd}.ndjson";
            var file = Directory.GetFiles(_tempDir).Single();
            Assert.That(Path.GetFileName(file), Is.EqualTo(expectedName));
        }

        [Test]
        public void Record_AppendsASecondLineOnASecondCall()
        {
            var log = new McpAuditLog(_tempDir);

            log.Record("harness_status", new[] { "status", "--json" }, 0, 1);
            log.Record("harness_status", new[] { "status", "--json" }, 0, 2);

            var file = Directory.GetFiles(_tempDir).Single();
            var lines = File.ReadAllLines(file);
            Assert.That(lines, Has.Length.EqualTo(2));
            foreach (var line in lines)
            {
                Assert.DoesNotThrow(() => JsonSerializer.Deserialize<JsonElement>(line));
            }
        }

        [Test]
        public void Record_WhenTheDirectoryIsUnwritable_DoesNotThrow()
        {
            Directory.CreateDirectory(_tempDir);
            var filePath = Path.Combine(_tempDir, "not-a-directory.txt");
            File.WriteAllText(filePath, "this is a file, not a directory");

            var log = new McpAuditLog(filePath);

            Assert.DoesNotThrow(() => log.Record("harness_status", new[] { "status", "--json" }, 0, 1));
        }

        [Test]
        public void Record_WritesRedactedPlaceholders_NeverTheCleartext()
        {
            var log = new McpAuditLog(_tempDir);
            const string snippet = "SENTINEL_SNIPPET_7f3a";
            const string transactionName = "SENTINEL_TX_9c1b";

            log.Record("revit_eval", new[] { "eval", snippet, "--transaction", transactionName }, 0, 1);

            var file = Directory.GetFiles(_tempDir).Single();
            var line = File.ReadAllLines(file).Single();

            Assert.That(line, Does.Contain($"<len={snippet.Length}>"));
            Assert.That(line, Does.Contain($"<len={transactionName.Length}>"));
            Assert.That(line, Does.Not.Contain(snippet));
            Assert.That(line, Does.Not.Contain(transactionName));
            Assert.DoesNotThrow(() => JsonDocument.Parse(line));
        }

        [Test]
        public void Record_ToTempDir_NeverTouchesTheDefaultAuditDirectory()
        {
            var defaultDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RvtDevHarness", "audit");
            var defaultFile = Path.Combine(defaultDir, $"mcp-{DateTime.UtcNow:yyyyMMdd}.ndjson");

            var existedBefore = Directory.Exists(defaultDir);
            var fileCountBefore = existedBefore ? Directory.GetFiles(defaultDir).Length : 0;
            var lengthBefore = File.Exists(defaultFile) ? new FileInfo(defaultFile).Length : -1L;

            var log = new McpAuditLog(_tempDir);
            log.Record("harness_status", new[] { "status", "--json" }, 0, 1);

            var existedAfter = Directory.Exists(defaultDir);
            var fileCountAfter = existedAfter ? Directory.GetFiles(defaultDir).Length : 0;
            var lengthAfter = File.Exists(defaultFile) ? new FileInfo(defaultFile).Length : -1L;

            Assert.That(existedAfter, Is.EqualTo(existedBefore));
            Assert.That(fileCountAfter, Is.EqualTo(fileCountBefore));
            Assert.That(lengthAfter, Is.EqualTo(lengthBefore));
        }
    }
}
