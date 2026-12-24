using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Source pins (comments stripped, same approach as <see cref="HumanCommandWiringTests"/>) for the Revit-bound
    /// half of startup.json: <c>ShimApp.OnStartup</c> applies it after the save/sync guard is attached and seals the
    /// startup openers BEFORE the ExternalEvent, the core autoload and both transports exist; nothing in the shim
    /// unseals; the MCP auto-start is one ApplicationInitialized subscription, undone in OnShutdown.
    /// </summary>
    [TestFixture]
    public class StartupRailWiringTests
    {
        private static string OnStartupBody()
        {
            var code = ShimCode.Read("ShimApp.cs");
            var start = Regex.Match(code, @"public\s+Result\s+OnStartup\s*\(");
            var end = Regex.Match(code, @"public\s+Result\s+OnShutdown\s*\(");
            Assert.That(start.Success && end.Success && end.Index > start.Index, Is.True, "OnStartup and OnShutdown found");
            return code.Substring(start.Index, end.Index - start.Index);
        }

        private static int IndexOfOnce(string text, string pattern)
        {
            var matches = Regex.Matches(text, pattern);
            Assert.That(matches.Count, Is.GreaterThanOrEqualTo(1), pattern);
            return matches[0].Index;
        }

        [Test]
        public void OnStartup_AppliesAndSeals_AfterTheGuardAttach_AndBeforeEveryRequestPath()
        {
            var body = OnStartupBody();

            var attach = IndexOfOnce(body, @"SaveSyncGuard\.Attach\(application\)");
            var load = IndexOfOnce(body, @"HarnessStartupConfig\.Load\(");
            var approve = IndexOfOnce(body, @"startupConfig\s*=\s*StartupApproval\.Apply\(requestedStartup,");
            var open = IndexOfOnce(body, @"TransactionGate\.OpenAtStartup\(");
            var lift = IndexOfOnce(body, @"SaveSyncGuard\.AllowAtStartup\(");
            var seal = IndexOfOnce(body, @"StartupRailSeal\.Seal\(\)");
            var externalEvent = IndexOfOnce(body, @"ExternalEvent\.Create\(");
            var autoload = IndexOfOnce(body, @"_coreHost\.AutoLoad\(");
            var http = IndexOfOnce(body, @"_httpServer\.Start\(\)");
            var pipe = IndexOfOnce(body, @"_pipeServer\.Start\(\)");
            var ribbon = IndexOfOnce(body, @"TryBuildRibbon\(");

            Assert.That(attach, Is.LessThan(load), "the guard is attached before startup.json is read");
            Assert.That(load, Is.LessThan(approve));
            Assert.That(approve, Is.LessThan(open), "only the approved configuration reaches the openers");
            Assert.That(Regex.Matches(body, @"\bstartupConfig\s*=").Count, Is.EqualTo(2), "the defaults, then Apply's result; never the raw file");
            Assert.That(open, Is.LessThan(lift));
            Assert.That(lift, Is.LessThan(seal), "both openers run before the seal");
            Assert.That(seal, Is.LessThan(externalEvent), "sealed before the ExternalEvent exists");
            Assert.That(seal, Is.LessThan(autoload), "sealed before any core runs");
            Assert.That(seal, Is.LessThan(http), "sealed before HTTP can accept a request");
            Assert.That(seal, Is.LessThan(pipe), "sealed before the pipe can accept a request");
            Assert.That(seal, Is.LessThan(ribbon), "sealed before any ribbon button exists");
        }

        [Test]
        public void OnStartup_SealsInAFinally_SoAFailedApplyStillSeals()
        {
            var body = OnStartupBody();

            Assert.That(Regex.Matches(body, @"finally\s*\{\s*StartupRailSeal\.Seal\(\);\s*\}").Count, Is.EqualTo(1));
        }

        [Test]
        public void OnStartup_EachOpenerIsGuardedByItsOwnKey()
        {
            var body = OnStartupBody();

            Assert.That(Regex.Matches(body, @"if\s*\(\s*startupConfig\.TransactionGateOpen\s*\)\s*\{\s*TransactionGate\.OpenAtStartup\(startupConfig\.Source\);\s*\}").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(body, @"if\s*\(\s*!startupConfig\.SaveSyncGuardActive\s*\)\s*\{\s*SaveSyncGuard\.AllowAtStartup\(startupConfig\.Source\);\s*\}").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(body, @"if\s*\(\s*startupConfig\.McpAutoStart\s*\)\s*\{\s*TrySubscribeMcpAutoStart\(application\);\s*\}").Count, Is.EqualTo(1));
        }

        [Test]
        public void OnStartup_GatesLine_PrintsTheSource()
        {
            var body = OnStartupBody();

            Assert.That(body, Does.Contain("Harness gates at startup: transactionGateOpen="));
            Assert.That(body, Does.Contain("source={startupConfig.Source}"));
        }

        [Test]
        public void NoShimFile_UnsealsTheStartupOpeners()
        {
            foreach (var file in ShimCode.AllShimFiles())
            {
                var code = ShimCode.Read(file);
                if (file == "StartupRailSeal.cs")
                {
                    Assert.That(Regex.Matches(code, @"\bResetForTests\b").Count, Is.EqualTo(1), "the declaration only");
                    Assert.That(Regex.Matches(code, @"_sealed\s*=\s*false").Count, Is.EqualTo(1), "only ResetForTests lowers the latch");
                    continue;
                }

                Assert.That(Regex.Matches(code, @"\bStartupRailSeal\s*\.\s*ResetForTests\b").Count, Is.EqualTo(0), file);
                Assert.That(Regex.Matches(code, @"using\s+static\s+(?:[\w:]+\s*\.\s*)*StartupRailSeal\b").Count, Is.EqualTo(0), file);
                Assert.That(Regex.Matches(code, @"using\s+\w+\s*=\s*(?:[\w:]+\s*\.\s*)*StartupRailSeal\b\s*;").Count, Is.EqualTo(0), file);
            }
        }

        [Test]
        public void TheStartupOpenersAndTheConfig_AreUnknownToTheCoreAndTheKernelSurface()
        {
            var coreDir = Path.Combine(RepoSource.RepoRoot, "src", "RvtDevHarness.Core");
            var protocolDir = Path.Combine(RepoSource.RepoRoot, "src", "RvtDevHarness.Protocol");
            var names = new[] { "OpenAtStartup", "AllowAtStartup", "TryLiftAtStartup", "StartupRailSeal", "HarnessStartupConfig", "StartupApprovalPrompt", "StartupApproval." };

            var files = Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(protocolDir, "*.cs", SearchOption.AllDirectories))
                .Where(f => f.IndexOf(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0 &&
                            f.IndexOf(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0)
                .Select(f => Tuple.Create(f, File.ReadAllText(f)))
                .Concat(new[] { "KernelServices.cs", "RequestDispatcher.cs", "HarnessEventHandler.cs", "CoreHost.cs", "HttpServer.cs", "PipeServer.cs" }
                    .Select(f => Tuple.Create(f, RepoSource.ReadShim(f))));

            foreach (var file in files)
            {
                foreach (var name in names)
                {
                    Assert.That(file.Item2, Does.Not.Contain(name), file.Item1 + " must not name " + name);
                }
            }
        }

        // Every place that runs hot-loaded or Python code on its own: the work item (run, query, eval, preview,
        // Python, reload-core), the ribbon Re-run and the Accept replay. Captured before the impl is loaded,
        // checked in the finally, after the unload.
        [TestCase("HarnessEventHandler.cs", @"item\.Work\(app\)", @"outerChanged\s*=\s*RailSnapshot\.RestoreIfChanged\(")]
        [TestCase("ReRunLastCommand.cs", @"ImplLoader\.Load\(", @"RailSnapshot\.DisposeBracketed\(")]
        [TestCase("PreviewDecisions.cs", @"return\s+Replay\(uiApp,", @"return\s+Replay\(uiApp,")]
        public void EveryRunPath_IsBracketedByTheApprovalRail(string file, string runs, string lastRailStep)
        {
            var code = ShimCode.Read(file);
            var capture = IndexOfOnce(code, @"var\s+approval\s*=\s*StartupApprovalRail\.Capture\(\);");
            var restore = Regex.Match(code, @"finally\s*\{(?:(?!\bfinally\b).)*?StartupApprovalRail\.RemoveIfChanged\(approval,", RegexOptions.Singleline);

            Assert.That(restore.Success, Is.True, "restored in a finally");
            Assert.That(Regex.Matches(code, @"StartupApprovalRail\.").Count, Is.EqualTo(2));
            Assert.That(capture, Is.LessThan(IndexOfOnce(code, runs)));
            Assert.That(restore.Index + restore.Length, Is.GreaterThan(IndexOfOnce(code, lastRailStep)));
        }

        [Test]
        public void McpAutoStart_IsOneApplicationInitializedSubscription_UndoneInOnShutdown()
        {
            var hits = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = Regex.Matches(ShimCode.Read(file), @"\bApplicationInitialized\s*[+-]=").Count;
                if (count > 0)
                {
                    hits[file] = count;
                }
            }

            Assert.That(hits, Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal) { ["ShimApp.cs"] = 2 }), "one += and one -=");

            var code = ShimCode.Read("ShimApp.cs");
            Assert.That(Regex.Matches(code, @"ApplicationInitialized\s*\+=\s*OnApplicationInitializedMcpAutoStart;").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"ApplicationInitialized\s*-=\s*OnApplicationInitializedMcpAutoStart;").Count, Is.EqualTo(1));

            var shutdown = code.Substring(Regex.Match(code, @"public\s+Result\s+OnShutdown\s*\(").Index);
            Assert.That(shutdown, Does.Contain("TryUnsubscribeMcpAutoStart();"));
        }

        [Test]
        public void McpAutoStart_MakesTheRibbonsStartCall_ThenRefreshes()
        {
            var code = ShimCode.Read("ShimApp.cs");
            var handler = Regex.Match(code, @"private\s+void\s+OnApplicationInitializedMcpAutoStart\s*\(");
            Assert.That(handler.Success, Is.True);
            var body = code.Substring(handler.Index, Regex.Match(code.Substring(handler.Index), @"private\s+void\s+TryUnsubscribeMcpAutoStart").Index);

            Assert.That(body, Does.Contain("Interlocked.Exchange(ref _mcpAutoStartFired, 1)"), "fires at most once");
            Assert.That(body, Does.Contain("McpServerState.Launcher"));
            Assert.That(body, Does.Contain("launcher.Start()"));
            Assert.That(body, Does.Contain("RibbonState.Refresh();"));
            Assert.That(body, Does.Contain("\"WARN: MCP server auto-started by startup.json: running on 127.0.0.1:\""));
            Assert.That(body, Does.Contain("\"WARN: MCP server auto-started by startup.json: FAILED (status=\""));
            Assert.That(body, Does.Not.Contain("TaskDialog").And.Not.Contain("MessageBox"));
        }

        [Test]
        public void Ribbon_AppliesTheStartupToolTips_RightAfterTheRibbonIsBuilt_InsideOnStartup()
        {
            var body = OnStartupBody();

            Assert.That(Regex.Matches(body, @"TryBuildRibbon\(application\);\s*RibbonState\.ApplyStartupToolTips\(startupConfig\);").Count, Is.EqualTo(1),
                "the three state buttons exist, then the tooltips are applied, before OnStartup returns (first paint)");
            Assert.That(Regex.Matches(ShimCode.Read("ShimApp.cs"), @"\bApplyStartupToolTips\b").Count, Is.EqualTo(1), "applied once");
        }
    }
}
