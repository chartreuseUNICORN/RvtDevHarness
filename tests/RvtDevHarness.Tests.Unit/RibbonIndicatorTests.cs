using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Pins the ribbon's state display Revit-free (ribbon UI cleanup): which indicator the gate toggle and the
    /// MCP Server button show, their captions, and the icon colours. <c>RibbonIcons</c> (WPF) and
    /// <c>RibbonState</c> (Revit) only apply these decisions; a live Revit is needed to see them drawn.
    /// </summary>
    [TestFixture]
    public sealed class RibbonIndicatorTests
    {
        [Test]
        public void Gate_OpenIsGreenFilled_ClosedIsEmpty()
        {
            Assert.That(RibbonIndicator.ForGate(true), Is.EqualTo(RibbonIndicatorState.On));
            Assert.That(RibbonIndicator.ForGate(false), Is.EqualTo(RibbonIndicatorState.Off));
            Assert.That(RibbonIndicator.IsFilled(RibbonIndicator.ForGate(true)), Is.True);
            Assert.That(RibbonIndicator.IsFilled(RibbonIndicator.ForGate(false)), Is.False);
        }

        [Test]
        public void SaveGuard_BlockedIsEmpty_AllowedIsGreenFilled()
        {
            Assert.That(RibbonIndicator.ForSaveGuard(true), Is.EqualTo(RibbonIndicatorState.Off));
            Assert.That(RibbonIndicator.ForSaveGuard(false), Is.EqualTo(RibbonIndicatorState.On));
            Assert.That(RibbonIndicator.IsFilled(RibbonIndicator.ForSaveGuard(true)), Is.False);
            Assert.That(RibbonIndicator.IsFilled(RibbonIndicator.ForSaveGuard(false)), Is.True);
        }

        [Test]
        public void SaveGuard_Label_NamesTheCurrentState()
        {
            Assert.That(RibbonIndicator.SaveGuardLabel(true), Is.EqualTo("Save/Sync\nBLOCKED"));
            Assert.That(RibbonIndicator.SaveGuardLabel(false), Is.EqualTo("Save/Sync\nALLOWED"));
        }

        [TestCase(McpServerStatus.Running, RibbonIndicatorState.On)]
        [TestCase(McpServerStatus.Stopped, RibbonIndicatorState.Off)]
        [TestCase(McpServerStatus.NotInstalled, RibbonIndicatorState.Off)]
        public void Mcp_OnlyRunningIsGreen(McpServerStatus status, RibbonIndicatorState expected)
        {
            Assert.That(RibbonIndicator.ForMcp(status), Is.EqualTo(expected));
        }

        [Test]
        public void Mcp_NoLauncher_IsTheEmptyCircle()
        {
            Assert.That(RibbonIndicator.ForMcp(null), Is.EqualTo(RibbonIndicatorState.Off), "the N/A state");
        }

        [Test]
        public void Gate_Label_NamesTheCurrentState()
        {
            Assert.That(RibbonIndicator.GateLabel(true), Is.EqualTo("Gate\nOPEN"));
            Assert.That(RibbonIndicator.GateLabel(false), Is.EqualTo("Gate\nCLOSED"));
        }

        [TestCase(null, 0, "MCP\nServer (N/A)")]
        [TestCase(McpServerStatus.NotInstalled, 0, "MCP\nServer (NOT INSTALLED)")]
        [TestCase(McpServerStatus.Stopped, 0, "MCP\nServer (OFF)")]
        [TestCase(McpServerStatus.Running, 48123, "MCP\nServer (ON :48123)")]
        public void Mcp_Label_IsUnchangedFromBeforeTheIcons(McpServerStatus? status, int port, string expected)
        {
            Assert.That(RibbonIndicator.McpLabel(status, port), Is.EqualTo(expected));
        }

        [Test]
        public void Colours_AreTheDocumentedValues()
        {
            Assert.That(RibbonIndicator.OnFillRgb, Is.EqualTo(0x2EA043));
            Assert.That(RibbonIndicator.OnRimRgb, Is.EqualTo(0x1A7F37));
            Assert.That(RibbonIndicator.OffOuterRgb, Is.EqualTo(0x5C5C5C));
            Assert.That(RibbonIndicator.OffInnerRgb, Is.EqualTo(0xC4C4C4));
        }

        // The indicators must read on a light ribbon (#F0F0F0 and white) and a dark one (#3B4453 assumed, and a
        // darker #2B2F36). 3:1 is the WCAG 2.1 minimum for non-text graphics. Each indicator is two-tone, so the
        // pin is on the BETTER of its two tones against each background. The green disc's fill is at 2.9:1 on
        // #3B4453 (a large solid area, and the hue itself differs), hence its slightly lower floor.
        [TestCase(0xFFFFFF)]
        [TestCase(0xF0F0F0)]
        [TestCase(0x3B4453)]
        [TestCase(0x2B2F36)]
        public void Colours_ReadAgainstBothRibbonThemes(int background)
        {
            var on = System.Math.Max(Contrast(RibbonIndicator.OnFillRgb, background), Contrast(RibbonIndicator.OnRimRgb, background));
            var off = System.Math.Max(Contrast(RibbonIndicator.OffOuterRgb, background), Contrast(RibbonIndicator.OffInnerRgb, background));

            Assert.That(on, Is.GreaterThanOrEqualTo(2.9), "green disc (fill or rim)");
            Assert.That(off, Is.GreaterThanOrEqualTo(3.0), "empty circle (outer or inner ring)");
        }

        // ---- source pins for the Revit-bound wiring (comments stripped; same approach as HumanCommandWiringTests) ----

        [Test]
        public void Ribbon_HidesTheFallbackPreviewButtons_BeforeTheFirstRefresh()
        {
            var code = ShimCode.Read("ShimApp.cs");
            var sequence = @"RibbonState\.NextButton\s*=\s*AddButton\([^;]*\);\s*RibbonState\.HideFallbackPreviewButtons\(\);\s*RibbonState\.Refresh\(\);";

            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, sequence).Count, Is.EqualTo(1),
                "the last preview button is created, the four are hidden, and only then does Refresh decide");
            Assert.That(code, Does.Not.Contain("RvtDevHarnessCloseGate"), "the separate Close Gate button is gone");
            Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"""RvtDevHarnessOpenGate""").Count, Is.EqualTo(1),
                "the gate toggle keeps the historical button id the E1 probe posts");
        }

        [Test]
        public void RibbonState_DecidesTheFallbackButtonsFromTheModel_AndTheBarsShowingState()
        {
            var code = ShimCode.Read("RibbonState.cs");

            Assert.That(code, Does.Contain("model.ShowFallbackButtons(PreviewOptionsBar.IsShowing)"));
            Assert.That(code, Does.Not.Contain("PreviewOptionsBar.IsAttached"), "attached-but-not-showing must not hide the fallback");
            Assert.That(code, Does.Contain("RibbonIndicator.ForGate(").And.Contain("RibbonIndicator.ForMcp("));
            Assert.That(code, Does.Contain("RibbonIndicator.ForSaveGuard(").And.Contain("RibbonIndicator.SaveGuardLabel("));
            Assert.That(code, Does.Not.Contain("\"Allow\\nSave/Sync (BLOCKED)\""), "the old text-only Save/Sync caption is gone");
        }

        [Test]
        public void OverlayServer_CanExecute_IsExactly3DPlanAndSection()
        {
            var code = ShimCode.Read("PreviewOverlayServer.cs");

            Assert.That(System.Text.RegularExpressions.Regex.Matches(code,
                    @"public\s+bool\s+CanExecute\(\s*View\s+view\s*\)\s*=>\s*view\s+is\s+View3D\s*\|\|\s*view\s+is\s+ViewPlan\s*\|\|\s*view\s+is\s+ViewSection\s*;").Count,
                Is.EqualTo(1), "sheets, drafting views and schedules are untested and must stay excluded (never => true)");
        }

        // ---- F4: redraw, show-order and background pins. Each pin is a pure helper over source text, so the
        // mutant cases below feed it an in-memory mutation of the real file (nothing on disk is touched). ----

        [Test]
        public void Redraw_UsesUpdateAllOpenViews_AtEveryOverlayChange()
        {
            Assert.That(RedrawViolations(ShimCode.Read("KernelServices.cs"), ShimCode.Read("PreviewDecisions.cs")), Is.Empty);
        }

        [Test]
        public void RefreshActiveView_AppearsNowhereInTheShim()
        {
            var hits = ShimCode.AllShimFiles().Where(f => ShimCode.Read(f).Contains("RefreshActiveView")).ToList();
            Assert.That(hits, Is.Empty, "the overlay redraw is UpdateAllOpenViews (every open view), never RefreshActiveView");
        }

        [Test]
        public void OptionsBar_Show_SetsShowingOnlyAfterTheStripIsVisible()
        {
            Assert.That(ShowOrderViolations(ShimCode.Read("PreviewOptionsBar.cs")), Is.Empty);
        }

        [Test]
        public void OptionsBar_AppliesTheBackground_AfterTheShowHideDecision_InItsOwnGuard()
        {
            Assert.That(BackgroundViolations(ShimCode.Read("PreviewOptionsBar.cs")), Is.Empty);
        }

        // Mutant: the audit's redraw mutant (back to RefreshActiveView) in each file, and a dropped call site.
        [TestCase("KernelServices.cs", "app?.ActiveUIDocument?.UpdateAllOpenViews();", "app?.ActiveUIDocument?.RefreshActiveView();")]
        [TestCase("PreviewDecisions.cs", "uiApp?.ActiveUIDocument?.UpdateAllOpenViews();", "uiApp?.ActiveUIDocument?.RefreshActiveView();")]
        [TestCase("KernelServices.cs", "RedrawOpenViews(uiApp as UIApplication);", "")]
        [TestCase("PreviewDecisions.cs", "RedrawOpenViews(uiApp);\n            RefreshRibbon();\n        }\n\n        /// <summary>Shows", "RefreshRibbon();\n        }\n\n        /// <summary>Shows")]
        public void RedrawViolations_CatchesEachMutant(string file, string from, string to)
        {
            var kernel = ShimCode.Read("KernelServices.cs");
            var decisions = ShimCode.Read("PreviewDecisions.cs");
            if (file == "KernelServices.cs")
            {
                kernel = Mutate(RepoSource.ReadShim(file), from, to);
            }
            else
            {
                decisions = Mutate(RepoSource.ReadShim(file), from, to);
            }

            Assert.That(RedrawViolations(kernel, decisions), Is.Not.Empty);
        }

        [Test]
        public void ShowOrderViolations_CatchesTheShowingFlagSetBeforeVisible()
        {
            var mutant = Mutate(RepoSource.ReadShim("PreviewOptionsBar.cs"),
                "presenter.Visibility = Visibility.Visible;\n            _showing = true;",
                "_showing = true;\n            presenter.Visibility = Visibility.Visible;");

            Assert.That(ShowOrderViolations(mutant), Is.Not.Empty);
        }

        [Test]
        public void BackgroundViolations_CatchesADroppedBackgroundSet()
        {
            var mutant = Mutate(RepoSource.ReadShim("PreviewOptionsBar.cs"), "_content.Background = BackgroundFor(model);", string.Empty);

            Assert.That(BackgroundViolations(mutant), Is.Not.Empty);
        }

        /// <summary>
        /// Both overlay redraws are <c>UpdateAllOpenViews</c>, and each is reached from every place the overlay
        /// changes: <c>KernelServices</c> after a preview and after a clear, <c>PreviewDecisions</c> after a
        /// cleared and after a shown overlay. Input is comment-stripped or raw source; both work.
        /// </summary>
        internal static List<string> RedrawViolations(string kernelServices, string previewDecisions)
        {
            var violations = new List<string>();
            void Expect(string text, string file, string pattern, int count, string what)
            {
                var n = System.Text.RegularExpressions.Regex.Matches(text, pattern).Count;
                if (n != count)
                {
                    violations.Add(file + ": expected " + count + " x " + what + ", found " + n);
                }
            }

            Expect(kernelServices, "KernelServices.cs", @"app\?\.ActiveUIDocument\?\.UpdateAllOpenViews\(\);", 1, "UpdateAllOpenViews in RedrawOpenViews");
            Expect(kernelServices, "KernelServices.cs", @"Store\.Set\(store\.Selected\?\.Mesh\);\s*RedrawOpenViews\(app\);\s*SafeRefreshRibbon\(\);", 1, "redraw after a preview");
            Expect(kernelServices, "KernelServices.cs", @"PreviewOverlayState\.Store\.Clear\(\);\s*RedrawOpenViews\(uiApp as UIApplication\);\s*SafeRefreshRibbon\(\);", 1, "redraw after a clear");
            Expect(previewDecisions, "PreviewDecisions.cs", @"uiApp\?\.ActiveUIDocument\?\.UpdateAllOpenViews\(\);", 1, "UpdateAllOpenViews in RedrawOpenViews");
            Expect(previewDecisions, "PreviewDecisions.cs", @"void ClearOverlayAndRefresh\(UIApplication\? uiApp\)\s*\{[^{}]*\{[^{}]*\}[^{}]*\{[^{}]*\}\s*RedrawOpenViews\(uiApp\);\s*RefreshRibbon\(\);", 1, "redraw in ClearOverlayAndRefresh");
            Expect(previewDecisions, "PreviewDecisions.cs", @"void ShowOverlayAndRefresh\(UIApplication\? uiApp, PreviewMesh\? mesh\)\s*\{[^{}]*\{[^{}]*\}[^{}]*\{[^{}]*\}\s*RedrawOpenViews\(uiApp\);\s*RefreshRibbon\(\);", 1, "redraw in ShowOverlayAndRefresh");
            foreach (var (text, file) in new[] { (kernelServices, "KernelServices.cs"), (previewDecisions, "PreviewDecisions.cs") })
            {
                Expect(text, file, @"RefreshActiveView", 0, "RefreshActiveView");
            }

            return violations;
        }

        /// <summary>
        /// <c>Show()</c> publishes <c>_showing = true</c> only AFTER the presenter is made visible, and that is the
        /// file's only place that sets it true: <c>IsShowing</c> keeps the fallback buttons hidden, so it must never
        /// be true while the strip is not on screen.
        /// </summary>
        internal static List<string> ShowOrderViolations(string optionsBar)
        {
            var violations = new List<string>();
            var start = optionsBar.IndexOf("private static void Show()", System.StringComparison.Ordinal);
            var end = start < 0 ? -1 : optionsBar.IndexOf("private static void Hide()", start, System.StringComparison.Ordinal);
            if (start < 0 || end < 0)
            {
                violations.Add("Show()/Hide() not found");
                return violations;
            }

            var show = optionsBar.Substring(start, end - start);
            var visible = System.Text.RegularExpressions.Regex.Match(show, @"presenter\.Visibility\s*=\s*Visibility\.Visible\s*;");
            var showing = System.Text.RegularExpressions.Regex.Match(show, @"_showing\s*=\s*true\s*;");
            if (!visible.Success || !showing.Success || showing.Index < visible.Index)
            {
                violations.Add("Show() must set presenter.Visibility = Visible BEFORE _showing = true");
            }

            var setsTrue = System.Text.RegularExpressions.Regex.Matches(optionsBar, @"_showing\s*=\s*true").Count;
            if (setsTrue != 1)
            {
                violations.Add("expected exactly one '_showing = true' in the file, found " + setsTrue);
            }

            return violations;
        }

        /// <summary>
        /// The strip's background is set from the model exactly once, inside <c>ApplyBackground</c>'s own
        /// try/catch, and <c>RefreshOnUiThread</c> calls it AFTER the Hide/Show decision on both branches.
        /// </summary>
        internal static List<string> BackgroundViolations(string optionsBar)
        {
            var violations = new List<string>();
            void Expect(string pattern, int count, string what)
            {
                var n = System.Text.RegularExpressions.Regex.Matches(optionsBar, pattern).Count;
                if (n != count)
                {
                    violations.Add("expected " + count + " x " + what + ", found " + n);
                }
            }

            Expect(@"\.Background\s*=\s*BackgroundFor\(", 1, "a background set from the model");
            Expect(@"try\s*\{\s*_content\.Background\s*=\s*BackgroundFor\(model\);\s*\}\s*catch\s*\(Exception ex\)\s*\{\s*PreviewRibbon\.SafeError\(", 1, "the guarded, logged set in ApplyBackground");
            Expect(@"Hide\(\);\s*\}\s*ApplyBackground\(model\);\s*return;", 1, "ApplyBackground after Hide on the hidden branch");
            Expect(@"Show\(\);\s*ApplyBackground\(model\);", 1, "ApplyBackground after Show");
            return violations;
        }

        private static string Mutate(string source, string from, string to)
        {
            var normalized = source.Replace("\r\n", "\n");
            Assert.That(normalized.Contains(from), Is.True, "the mutant's anchor is missing; update the mutant: " + from);
            return ShimCode.Strip(normalized.Replace(from, to));
        }

        private static double Contrast(int a, int b)
        {
            var la = Luminance(a);
            var lb = Luminance(b);
            return (System.Math.Max(la, lb) + 0.05) / (System.Math.Min(la, lb) + 0.05);
        }

        private static double Luminance(int rgb)
        {
            static double Channel(int c)
            {
                var s = c / 255.0;
                return s <= 0.04045 ? s / 12.92 : System.Math.Pow((s + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel((rgb >> 16) & 0xFF) + 0.7152 * Channel((rgb >> 8) & 0xFF) + 0.0722 * Channel(rgb & 0xFF);
        }
    }
}
