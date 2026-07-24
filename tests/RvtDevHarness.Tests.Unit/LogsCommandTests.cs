using System;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Cli.Commands;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class LogsCommandTests
    {
        private string _tempDir = string.Empty;
        private string _localAppDataRoot = string.Empty;
        private string? _originalLastRunBaseDirOverride;
        private StringWriter _out = new StringWriter();
        private StringWriter _err = new StringWriter();
        private CliEnvironment _env = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessLogsTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _localAppDataRoot = Path.Combine(_tempDir, "localappdata");

            // Isolate the last-run.json marker fallback so --since-run never reads the real %LOCALAPPDATA%.
            _originalLastRunBaseDirOverride = LastRun.BaseDirOverride;
            LastRun.BaseDirOverride = Path.Combine(_tempDir, "lastrun-appdata");

            _out = new StringWriter();
            _err = new StringWriter();
            _env = new CliEnvironment(new FakeProcessLister(), new FakePipeProber(), new FakeFileHasher(),
                new FakeShimLocator(), _out, _err, _tempDir,
                Path.Combine(_tempDir, "appdata"), _localAppDataRoot);
        }

        [TearDown]
        public void TearDown()
        {
            LastRun.BaseDirOverride = _originalLastRunBaseDirOverride;
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        /// <summary>Builds one CLEF line. Pass level=null for Information (omits @l, per the CLEF convention).</summary>
        private static string Clef(DateTimeOffset utc, string message, string? level = null, string? exception = null)
        {
            var t = utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            var sb = $@"{{""@t"":""{t}"",""@mt"":""{message}""";
            if (level != null)
            {
                sb += $@",""@l"":""{level}""";
            }
            if (exception != null)
            {
                sb += $@",""@x"":""{exception}""";
            }
            sb += "}";
            return sb;
        }

        private string WriteClef(string fileName, params string[] lines)
        {
            var path = Path.Combine(_tempDir, fileName);
            File.WriteAllLines(path, lines);
            return path;
        }

        private void WriteConfig(string? clef = null, string? marker = null)
        {
            var logsLine = string.Empty;
            if (clef != null || marker != null)
            {
                var parts = string.Empty;
                if (clef != null) parts += $@"""clef"": ""{clef}""";
                if (marker != null) parts += (clef != null ? "," : string.Empty) + $@"""marker"": ""{marker}""";
                logsLine = $@", ""logs"": {{ {parts} }}";
            }
            var json = $@"{{
                ""version"": 1,
                ""revitVersion"": ""2024"",
                ""commands"": {{}}{logsLine}
            }}";
            File.WriteAllText(Path.Combine(_tempDir, "hotreload.json"), json);
        }

        [Test]
        public void MissingFile_ReturnsUsageOrConfig()
        {
            // No config → fallback to shim.clef under the injected localAppDataRoot, which does not exist.
            var exit = new LogsCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            var expected = Path.Combine(_localAppDataRoot, "RvtDevHarness", "logs", "shim.clef");
            Assert.That(_err.ToString(), Does.Contain(expected));
        }

        [Test]
        public void FallsBackToShimClef_WhenNoConfigAndNoFileOverride()
        {
            var shimClefDir = Path.Combine(_localAppDataRoot, "RvtDevHarness", "logs");
            Directory.CreateDirectory(shimClefDir);
            File.WriteAllLines(Path.Combine(shimClefDir, "shim.clef"), new[]
            {
                Clef(DateTimeOffset.UtcNow, "shim started"),
            });

            var exit = new LogsCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("shim.clef (shim CLEF (fallback))"));
            Assert.That(_out.ToString(), Does.Contain("shim started"));
        }

        [Test]
        public void AbsentLevel_IsInformation_ShownByDefault_FilteredByErrors()
        {
            var path = WriteClef("app.clef",
                Clef(DateTimeOffset.UtcNow, "an info line"));
            WriteConfig();

            var defaultExit = new LogsCommand().Run(new[] { "--file", path }, _env);
            Assert.That(defaultExit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("[INF] an info line"));

            _out.GetStringBuilder().Clear();
            var errExit = new LogsCommand().Run(new[] { "--file", path, "--errors" }, _env);
            Assert.That(errExit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Not.Contain("an info line"));
        }

        [Test]
        public void ErrorLevel_KeptByErrorsFilter()
        {
            var path = WriteClef("app.clef",
                Clef(DateTimeOffset.UtcNow, "an info line"),
                Clef(DateTimeOffset.UtcNow, "a bad thing", "Error"));

            var exit = new LogsCommand().Run(new[] { "--file", path, "--errors" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("[ERR] a bad thing"));
            Assert.That(_out.ToString(), Does.Not.Contain("an info line"));
        }

        [Test]
        public void MalformedLine_SkippedAndCounted()
        {
            var path = WriteClef("app.clef",
                Clef(DateTimeOffset.UtcNow, "good one"),
                "this is not json at all",
                Clef(DateTimeOffset.UtcNow, "good two"));

            var exit = new LogsCommand().Run(new[] { "--file", path }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("good one"));
            Assert.That(_out.ToString(), Does.Contain("good two"));
            Assert.That(_out.ToString(), Does.Contain("skipped 1 malformed lines"));
        }

        [Test]
        public void ExceptionText_RenderedOnFollowingLine()
        {
            var path = WriteClef("app.clef",
                Clef(DateTimeOffset.UtcNow, "boom", "Error", "System.Exception: kaboom"));

            var exit = new LogsCommand().Run(new[] { "--file", path }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("[ERR] boom"));
            Assert.That(_out.ToString(), Does.Contain("System.Exception: kaboom"));
        }

        [Test]
        public void SinceRun_WithMarkerFile_FiltersEntriesBeforeMarker()
        {
            var markerInstant = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            var path = WriteClef("app.clef",
                Clef(markerInstant.AddHours(-1), "before the run"),
                Clef(markerInstant.AddHours(1), "after the run"));

            var markerPath = Path.Combine(_tempDir, "marker.txt");
            File.WriteAllText(markerPath, "x");
            File.SetLastWriteTimeUtc(markerPath, markerInstant.UtcDateTime);
            WriteConfig(marker: "marker.txt");

            var exit = new LogsCommand().Run(new[] { "--file", path, "--since-run" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("after the run"));
            Assert.That(_out.ToString(), Does.Not.Contain("before the run"));
        }

        [Test]
        public void SinceRun_NoMarkerSource_ReturnsUsageOrConfig()
        {
            var path = WriteClef("app.clef", Clef(DateTimeOffset.UtcNow, "line"));
            WriteConfig(); // no marker, and LastRun.BaseDirOverride points at a non-existent temp dir.

            var exit = new LogsCommand().Run(new[] { "--file", path, "--since-run" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(_err.ToString(), Does.Contain("marker"));
        }

        [Test]
        public void Tail_TruncatesToLastN()
        {
            var baseInstant = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var path = WriteClef("app.clef",
                Clef(baseInstant.AddMinutes(1), "line 1"),
                Clef(baseInstant.AddMinutes(2), "line 2"),
                Clef(baseInstant.AddMinutes(3), "line 3"),
                Clef(baseInstant.AddMinutes(4), "line 4"));

            var exit = new LogsCommand().Run(new[] { "--file", path, "--tail", "2" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("line 3"));
            Assert.That(_out.ToString(), Does.Contain("line 4"));
            Assert.That(_out.ToString(), Does.Not.Contain("line 1"));
            Assert.That(_out.ToString(), Does.Not.Contain("line 2"));
        }

        [Test]
        public void FileOverride_WinsOverConfigClef()
        {
            var configClef = WriteClef("config.clef", Clef(DateTimeOffset.UtcNow, "from config clef"));
            var overrideClef = WriteClef("override.clef", Clef(DateTimeOffset.UtcNow, "from override clef"));
            WriteConfig(clef: "config.clef");

            var exit = new LogsCommand().Run(new[] { "--file", overrideClef }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("from override clef"));
            Assert.That(_out.ToString(), Does.Not.Contain("from config clef"));
            Assert.That(configClef, Is.Not.Null); // silence unused-warning intent; config file exists but is not read
        }

        [Test]
        public void ConfigClef_UsedWhenNoOverride()
        {
            WriteClef("config.clef", Clef(DateTimeOffset.UtcNow, "from config clef"));
            WriteConfig(clef: "config.clef");

            var exit = new LogsCommand().Run(Array.Empty<string>(), _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
            Assert.That(_out.ToString(), Does.Contain("from config clef"));
            Assert.That(_out.ToString(), Does.Contain("(config logs.clef)"));
        }

        [Test]
        public void ZeroMatches_StillExitsOk()
        {
            var path = WriteClef("app.clef", Clef(DateTimeOffset.UtcNow, "just info"));

            var exit = new LogsCommand().Run(new[] { "--file", path, "--errors" }, _env);

            Assert.That(exit, Is.EqualTo(ExitCodes.Ok));
        }
    }
}
