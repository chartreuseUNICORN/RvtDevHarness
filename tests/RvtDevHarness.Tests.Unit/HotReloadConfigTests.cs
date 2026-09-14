using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class HotReloadConfigTests
    {
        private const string SampleJson = @"{
            ""version"": 1,
            ""revitVersion"": ""2024"",
            ""commands"": {
                ""hello"": {
                    ""assemblyPath"": ""bin/Debug/Impl.dll"",
                    ""fullClassName"": ""My.Namespace.HelloCommand"",
                    ""project"": ""Impl"",
                    ""configuration"": ""Debug""
                }
            },
            ""lastRun"": ""hello"",
            ""testRunner"": ""scripts/run-revit-tests.ps1"",
            ""logs"": {
                ""clef"": ""logs/dev/shim.clef"",
                ""marker"": ""logs/dev/last-run-start.txt""
            }
        }";

        private const string CoreSampleJson = @"{
            ""version"": 1,
            ""revitVersion"": ""2024"",
            ""commands"": {
                ""hello"": {
                    ""assemblyPath"": ""bin/Debug/Impl.dll"",
                    ""fullClassName"": ""My.Namespace.HelloCommand""
                }
            },
            ""core"": {
                ""assemblyPath"": ""src/Core/bin/{configuration}/{tfm}/RvtDevHarness.Core.dll"",
                ""project"": ""src/Core/RvtDevHarness.Core.csproj"",
                ""configuration"": ""Debug R{rv}""
            }
        }";

        private string _tempDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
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
        public void Load_ParsesSampleJson()
        {
            var path = Path.Combine(_tempDir, "hotreload.json");
            File.WriteAllText(path, SampleJson);

            var config = HotReloadConfig.Load(path);

            Assert.That(config.Version, Is.EqualTo(1));
            Assert.That(config.RevitVersion, Is.EqualTo("2024"));
            Assert.That(config.Commands.ContainsKey("hello"), Is.True);
            Assert.That(config.Commands["hello"].AssemblyPath, Is.EqualTo("bin/Debug/Impl.dll"));
            Assert.That(config.Commands["hello"].FullClassName, Is.EqualTo("My.Namespace.HelloCommand"));
            Assert.That(config.Commands["hello"].Project, Is.EqualTo("Impl"));
            Assert.That(config.Commands["hello"].Configuration, Is.EqualTo("Debug"));
            Assert.That(config.LastRun, Is.EqualTo("hello"));
            Assert.That(config.TestRunner, Is.EqualTo("scripts/run-revit-tests.ps1"));
            Assert.That(config.Logs, Is.Not.Null);
            Assert.That(config.Logs!.Clef, Is.EqualTo("logs/dev/shim.clef"));
            Assert.That(config.Logs.Marker, Is.EqualTo("logs/dev/last-run-start.txt"));
        }

        [Test]
        public void SaveAndLoad_RoundTrips()
        {
            var path = Path.Combine(_tempDir, "hotreload.json");
            var original = HotReloadConfig.Load(WriteSample(path));

            var savedPath = Path.Combine(_tempDir, "roundtrip.json");
            original.Save(savedPath);
            var reloaded = HotReloadConfig.Load(savedPath);

            Assert.That(reloaded.Version, Is.EqualTo(original.Version));
            Assert.That(reloaded.RevitVersion, Is.EqualTo(original.RevitVersion));
            Assert.That(reloaded.LastRun, Is.EqualTo(original.LastRun));
            Assert.That(reloaded.TestRunner, Is.EqualTo(original.TestRunner));
            Assert.That(reloaded.Commands.Count, Is.EqualTo(original.Commands.Count));
            Assert.That(reloaded.Commands["hello"].AssemblyPath, Is.EqualTo(original.Commands["hello"].AssemblyPath));
            Assert.That(reloaded.Commands["hello"].FullClassName, Is.EqualTo(original.Commands["hello"].FullClassName));
            Assert.That(reloaded.Logs!.Clef, Is.EqualTo(original.Logs!.Clef));
            Assert.That(reloaded.Logs.Marker, Is.EqualTo(original.Logs.Marker));
        }

        [Test]
        public void FindConfig_WalksUpFromNestedDirectory()
        {
            var configPath = WriteSample(Path.Combine(_tempDir, "hotreload.json"));
            var nested = Path.Combine(_tempDir, "a", "b", "c");
            Directory.CreateDirectory(nested);

            var found = HotReloadConfig.FindConfig(nested);

            Assert.That(found, Is.EqualTo(configPath));
        }

        [Test]
        public void FindConfig_ReturnsNull_WhenAbsent()
        {
            var isolatedDir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests-IsolatedRoot", Guid.NewGuid().ToString("N"));
            var nested = Path.Combine(isolatedDir, "x", "y");
            Directory.CreateDirectory(nested);
            try
            {
                // Note: only reliable if no hotreload.json exists in any parent up to the drive root
                // in this environment; the walk terminates at the root regardless.
                var found = HotReloadConfig.FindConfig(nested);
                Assert.That(found, Is.Null);
            }
            finally
            {
                Directory.Delete(isolatedDir, recursive: true);
            }
        }

        [Test]
        public void Validate_CatchesMissingAssemblyPath()
        {
            var config = new HotReloadConfig { Version = 1 };
            config.Commands["bad"] = new CommandEntry { AssemblyPath = "", FullClassName = "T" };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("assemblyPath"));
        }

        [Test]
        public void Validate_CatchesMissingFullClassName()
        {
            var config = new HotReloadConfig { Version = 1 };
            config.Commands["bad"] = new CommandEntry { AssemblyPath = "a.dll", FullClassName = "" };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("fullClassName"));
        }

        [Test]
        public void Validate_CatchesLastRunNamingNonexistentCommand()
        {
            var config = new HotReloadConfig { Version = 1, LastRun = "missing" };
            config.Commands["ok"] = new CommandEntry { AssemblyPath = "a.dll", FullClassName = "T" };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("lastRun"));
        }

        [Test]
        public void Validate_CatchesWrongVersion()
        {
            var config = new HotReloadConfig { Version = 2 };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("version"));
        }

        [Test]
        public void Validate_ReturnsEmpty_ForWellFormedConfig()
        {
            var config = new HotReloadConfig { Version = 1, LastRun = "hello" };
            config.Commands["hello"] = new CommandEntry { AssemblyPath = "a.dll", FullClassName = "T" };

            var problems = config.Validate();

            Assert.That(problems, Is.Empty);
        }

        [Test]
        public void ResolvePath_ResolvesRelativeAgainstConfigDirectory()
        {
            var configPath = Path.Combine(_tempDir, "hotreload.json");

            var resolved = HotReloadConfig.ResolvePath(configPath, "bin/Debug/Impl.dll");

            var expected = Path.GetFullPath(Path.Combine(_tempDir, "bin", "Debug", "Impl.dll"));
            Assert.That(resolved, Is.EqualTo(expected));
        }

        [Test]
        public void ResolvePath_LeavesRootedPathUnchanged()
        {
            var configPath = Path.Combine(_tempDir, "hotreload.json");
            var rooted = Path.Combine(_tempDir, "elsewhere", "Impl.dll");

            var resolved = HotReloadConfig.ResolvePath(configPath, rooted);

            Assert.That(resolved, Is.EqualTo(rooted));
        }

        [Test]
        public void ResolveEntry_Expands_For2024_DebugR24_Net48()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024" };
            config.Commands["hello"] = new CommandEntry
            {
                AssemblyPath = "bin/{configuration}/{tfm}/App.dll",
                FullClassName = "My.HelloCommand",
                Project = "App.csproj",
                Configuration = "Debug R{rv}",
            };

            var resolved = config.ResolveEntry("hello", "2024");

            Assert.That(resolved.Configuration, Is.EqualTo("Debug R24"));
            Assert.That(resolved.AssemblyPath, Is.EqualTo("bin/Debug R24/net48/App.dll"));
            Assert.That(resolved.FullClassName, Is.EqualTo("My.HelloCommand"));
            // The stored entry is not mutated.
            Assert.That(config.Commands["hello"].Configuration, Is.EqualTo("Debug R{rv}"));
            Assert.That(config.Commands["hello"].AssemblyPath, Is.EqualTo("bin/{configuration}/{tfm}/App.dll"));
        }

        [Test]
        public void ResolveEntry_Expands_For2025_DebugR25_Net8()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024" };
            config.Commands["hello"] = new CommandEntry
            {
                AssemblyPath = "bin/{configuration}/{tfm}/App.dll",
                FullClassName = "My.HelloCommand",
                Configuration = "Debug R{rv}",
            };

            // Resolve for a version other than the config's own to prove the argument drives expansion.
            var resolved = config.ResolveEntry("hello", "2025");

            Assert.That(resolved.Configuration, Is.EqualTo("Debug R25"));
            Assert.That(resolved.AssemblyPath, Is.EqualTo("bin/Debug R25/net8.0-windows/App.dll"));
        }

        [Test]
        public void Validate_TokenizedConfig_IsClean()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024", LastRun = "hello" };
            config.Commands["hello"] = new CommandEntry
            {
                AssemblyPath = "bin/{configuration}/{tfm}/App.dll",
                FullClassName = "My.HelloCommand",
                Configuration = "Debug R{rv}",
            };

            Assert.That(config.Validate(), Is.Empty);
        }

        [Test]
        public void Validate_FlagsBogusToken()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024" };
            config.Commands["hello"] = new CommandEntry
            {
                AssemblyPath = "bin/{typo}/{tfm}/App.dll",
                FullClassName = "My.HelloCommand",
                Configuration = "Debug R{rv}",
            };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("{typo}"));
            Assert.That(problems, Has.Some.Contains("assemblyPath"));
        }

        [Test]
        public void Load_ParsesOptionalCoreEntry_AndSaveRoundTripsIt()
        {
            var path = Path.Combine(_tempDir, "hotreload.json");
            File.WriteAllText(path, CoreSampleJson);

            var config = HotReloadConfig.Load(path);

            Assert.That(config.Core, Is.Not.Null);
            Assert.That(config.Core!.AssemblyPath, Is.EqualTo("src/Core/bin/{configuration}/{tfm}/RvtDevHarness.Core.dll"));
            Assert.That(config.Core.Project, Is.EqualTo("src/Core/RvtDevHarness.Core.csproj"));
            Assert.That(config.Core.Configuration, Is.EqualTo("Debug R{rv}"));
            Assert.That(config.Core.FullClassName, Is.Empty);

            var savedPath = Path.Combine(_tempDir, "roundtrip-core.json");
            config.Save(savedPath);
            var reloaded = HotReloadConfig.Load(savedPath);

            Assert.That(reloaded.Core, Is.Not.Null);
            Assert.That(reloaded.Core!.AssemblyPath, Is.EqualTo(config.Core.AssemblyPath));
            Assert.That(reloaded.Core.FullClassName, Is.EqualTo(config.Core.FullClassName));
            Assert.That(reloaded.Core.Project, Is.EqualTo(config.Core.Project));
            Assert.That(reloaded.Core.Configuration, Is.EqualTo(config.Core.Configuration));
        }

        [Test]
        public void Load_CoreIsNull_WhenAbsent()
        {
            var path = WriteSample(Path.Combine(_tempDir, "hotreload.json"));

            var config = HotReloadConfig.Load(path);

            Assert.That(config.Core, Is.Null);

            // ...and a config without a core entry does not grow a "core" key when saved.
            var savedPath = Path.Combine(_tempDir, "roundtrip-nocore.json");
            config.Save(savedPath);
            Assert.That(File.ReadAllText(savedPath), Does.Not.Contain("\"core\""));
            Assert.That(HotReloadConfig.Load(savedPath).Core, Is.Null);
        }

        [Test]
        public void Validate_CatchesCoreEntryWithMissingAssemblyPath()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024" };
            config.Core = new CommandEntry { AssemblyPath = "", Project = "src/Core/RvtDevHarness.Core.csproj" };

            var problems = config.Validate();

            Assert.That(problems, Has.Some.Contains("assemblyPath"));
        }

        [Test]
        public void Validate_CoreEntry_IsClean_WithoutProjectOrFullClassName()
        {
            var config = new HotReloadConfig { Version = 1, RevitVersion = "2024" };
            config.Core = new CommandEntry { AssemblyPath = "bin/{configuration}/{tfm}/Core.dll", Configuration = "Debug R{rv}" };

            Assert.That(config.Validate(), Is.Empty);
        }

        [Test]
        public void ExpandEntry_WorksOnACoreEntry_Unchanged()
        {
            var core = new CommandEntry
            {
                AssemblyPath = "src/Core/bin/{configuration}/{tfm}/RvtDevHarness.Core.dll",
                Configuration = "Debug R{rv}",
                Project = "src/Core/RvtDevHarness.Core.csproj",
            };

            var expanded = HotReloadConfig.ExpandEntry(core, "2024");

            Assert.That(expanded.Configuration, Is.EqualTo("Debug R24"));
            Assert.That(expanded.AssemblyPath, Is.EqualTo("src/Core/bin/Debug R24/net48/RvtDevHarness.Core.dll"));
            Assert.That(expanded.FullClassName, Is.Empty);
            Assert.That(expanded.Project, Is.EqualTo("src/Core/RvtDevHarness.Core.csproj"));
        }

        private static string WriteSample(string path)
        {
            File.WriteAllText(path, SampleJson);
            return path;
        }
    }
}
