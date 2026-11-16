using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="HumanCommandContext"/> (WP-1.10a, link-compiled): the decision behind
    /// the human-only ribbon commands, plus source pins on the three "harness activity ended" stamp sites.
    /// Process-wide statics (the stamp, the seams), so the fixture is non-parallelizable and resets in
    /// SetUp and TearDown, same discipline as <see cref="PythonBridgeTests"/>.
    /// <para>
    /// Fakes: <c>_tick</c> drives the 3000 ms window clock, <c>_inputClock</c> the GetTickCount stamp (it
    /// follows <c>_tick</c> unless a test pins it), <c>_input</c> the last system input tick.
    /// </para>
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HumanCommandContextTests
    {
        private uint _tick;
        private uint? _inputClock;
        private bool _inputClockFollowsTick;
        private uint? _input;
        private List<string> _errors = new List<string>();
        private List<string> _infos = new List<string>();

        [SetUp]
        public void SetUp()
        {
            HumanCommandContext.ResetForTests();
            _tick = 0;
            _inputClock = null;
            _inputClockFollowsTick = true;
            _input = null;
            _errors = new List<string>();
            _infos = new List<string>();
            HumanCommandContext.TickSource = () => _tick;
            HumanCommandContext.InputClockSource = () => _inputClockFollowsTick ? _tick : _inputClock;
            HumanCommandContext.LastInputSource = () => _input;
            HumanCommandContext.ErrorLog = m => _errors.Add(m);
            HumanCommandContext.InfoLog = m => _infos.Add(m);
        }

        [TearDown]
        public void TearDown() => HumanCommandContext.ResetForTests();

        private bool Try(out string reason, bool commandData = true, bool busy = false)
            => HumanCommandContext.TryAllow("TestCommand", commandData, busy, out reason);

        private void MarkAt(uint tick)
        {
            _tick = tick;
            HumanCommandContext.MarkHarnessActivity();
        }

        // ---- no activity / rules 1 and 2 ----

        [Test]
        public void NoActivityYet_Allows()
        {
            _tick = 5;
            _input = null;

            Assert.That(Try(out var reason), Is.True);
            Assert.That(reason, Is.EqualTo(string.Empty));
            Assert.That(_errors, Is.Empty, "an allow writes no SECURITY line");
            Assert.That(_infos, Is.Empty, "a fresh session never reaches the input rule");
        }

        [Test]
        public void NullCommandData_Refuses_EvenWithNoActivity()
        {
            Assert.That(Try(out var reason, commandData: false), Is.False);
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonNoCommandData));
            Assert.That(reason, Is.EqualTo("no command data"));
        }

        [Test]
        public void Busy_Refuses_EvenWithNoActivity()
        {
            Assert.That(Try(out var reason, busy: true), Is.False);
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonBusy));
            Assert.That(reason, Is.EqualTo("a harness request is in flight"));
        }

        [Test]
        public void Refusal_WritesOneSecurityLine_NamingTheCommandAndReason()
        {
            Assert.That(HumanCommandContext.TryAllow("OpenTransactionGate", false, false, out _), Is.False);

            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Is.EqualTo(
                "SECURITY: refused human-only command 'OpenTransactionGate': no command data; gate and guard unchanged."));
        }

        // ---- rule 3: the 3000 ms window ----

        [Test]
        public void Within3000_AfterMark_Refuses()
        {
            MarkAt(10000);
            _input = 20000;

            _tick = 10089;
            Assert.That(Try(out var early), Is.False);
            Assert.That(early, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));

            _tick = 12999;
            Assert.That(Try(out var late), Is.False);
            Assert.That(late, Is.EqualTo("within 3000 ms of harness activity"));
        }

        [Test]
        public void At3000_WithInput_Allows()
        {
            MarkAt(10000);
            _input = 12500;
            _tick = 13000;

            Assert.That(Try(out var reason), Is.True);
            Assert.That(reason, Is.EqualTo(string.Empty));
        }

        [Test]
        public void Window_IsStrictlyThe3000Constant()
        {
            Assert.That(HumanCommandContext.MinQuietMs, Is.EqualTo(3000u));

            MarkAt(10000);
            _input = 10001;

            _tick = 12999;
            Assert.That(Try(out _), Is.False, "2999 ms after: refused");
            _tick = 13000;
            Assert.That(Try(out _), Is.True, "3000 ms after: allowed");
        }

        [Test]
        public void Remark_ExtendsWindow()
        {
            MarkAt(10000);
            _input = 14000;
            _tick = 13500;
            Assert.That(Try(out _), Is.True, "3500 ms after the first mark: allowed");

            MarkAt(13600);
            _tick = 14000;
            Assert.That(Try(out var reason), Is.False, "400 ms after the second mark: refused again");
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));
        }

        // ---- rule 4: user input strictly after the stamp ----

        [Test]
        public void NoInputSinceActivity_Refuses()
        {
            MarkAt(10000);
            _tick = 20000;

            _input = 10000;
            Assert.That(Try(out var equal), Is.False, "input == stamp is not strictly after");
            Assert.That(equal, Is.EqualTo(HumanCommandContext.ReasonNoInput));

            _input = 9999;
            Assert.That(Try(out var before), Is.False);
            Assert.That(before, Is.EqualTo("no user input since harness activity"));

            _input = 10001;
            Assert.That(Try(out var after), Is.True, "input one tick after the stamp: allowed");
            Assert.That(after, Is.EqualTo(string.Empty));
        }

        [Test]
        public void InputStamp_ComesFromTheInputClock_NotTheWindowClock()
        {
            // Window clock and GetTickCount deliberately disagree: dwTime is compared with the GetTickCount stamp.
            _inputClockFollowsTick = false;
            _inputClock = 50000;
            MarkAt(10000);
            _tick = 13000;

            _input = 20000; // after the window-clock stamp (10000) but before the GetTickCount stamp (50000)
            Assert.That(Try(out var reason), Is.False);
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonNoInput));

            _input = 50001;
            Assert.That(Try(out _), Is.True);
        }

        [Test]
        public void InputUnavailable_SkipsInputRule_WindowStillApplies()
        {
            MarkAt(10000);
            _input = null;

            _tick = 10500;
            Assert.That(Try(out var inside), Is.False, "the window still applies");
            Assert.That(inside, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));
            Assert.That(_infos, Is.Empty, "the input rule is not reached inside the window");

            _tick = 13000;
            Assert.That(Try(out var after), Is.True, "no input info -> input rule skipped -> allowed");
            Assert.That(after, Is.EqualTo(string.Empty));
            Assert.That(_infos, Is.EqualTo(new[] { "GetLastInputInfo unavailable; input rule skipped" }));

            Assert.That(Try(out _), Is.True);
            Assert.That(_infos, Has.Count.EqualTo(1), "the INFO line is logged once only");
        }

        [Test]
        public void InputClockUnavailableAtMark_SkipsInputRule()
        {
            _inputClockFollowsTick = false;
            _inputClock = null;
            MarkAt(10000);
            _input = 1; // would refuse if a stamp existed
            _tick = 13000;

            Assert.That(Try(out var reason), Is.True);
            Assert.That(reason, Is.EqualTo(string.Empty));
            Assert.That(_infos, Has.Count.EqualTo(1));
        }

        [Test]
        public void ThrowingInputSource_FailsOpen_NotClosed()
        {
            MarkAt(10000);
            HumanCommandContext.LastInputSource = () => throw new InvalidOperationException("boom");
            _tick = 13000;

            Assert.That(Try(out var reason), Is.True);
            Assert.That(reason, Is.EqualTo(string.Empty));
            Assert.That(_infos, Has.Count.EqualTo(1));
        }

        // ---- wrap safety ----

        [Test]
        public void TickWrap_IsSafe()
        {
            MarkAt(uint.MaxValue - 100);

            _tick = 2500; // 2601 ms after the stamp, across the wrap
            _input = 2000;
            Assert.That(Try(out var inside), Is.False, "no false allow inside the window across the wrap");
            Assert.That(inside, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));

            _tick = 3000; // 3101 ms after
            _input = uint.MaxValue - 200; // before the stamp, across the wrap
            Assert.That(Try(out var stale), Is.False);
            Assert.That(stale, Is.EqualTo(HumanCommandContext.ReasonNoInput));

            _input = 2000; // after the stamp, across the wrap
            Assert.That(Try(out var allowed), Is.True, "allowed after the window with input after the stamp");
            Assert.That(allowed, Is.EqualTo(string.Empty));
        }

        // ---- never throws ----

        [Test]
        public void Refusal_NeverThrows_And_ResultReasonNonEmpty()
        {
            HumanCommandContext.ErrorLog = _ => throw new InvalidOperationException("log sink down");

            bool allowed = true;
            string reason = string.Empty;
            Assert.DoesNotThrow(() => allowed = HumanCommandContext.TryAllow("TestCommand", false, false, out reason));

            Assert.That(allowed, Is.False);
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void InternalFailure_Refuses_AsInternalError()
        {
            MarkAt(10000);
            HumanCommandContext.TickSource = () => throw new InvalidOperationException("clock down");

            bool allowed = true;
            string reason = string.Empty;
            Assert.DoesNotThrow(() => allowed = Try(out reason));

            Assert.That(allowed, Is.False, "an internal failure fails closed for privilege-raising commands");
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonInternalError));
            Assert.That(_errors, Has.Count.EqualTo(1));
            Assert.That(_errors[0], Does.StartWith("SECURITY: refused human-only command 'TestCommand': internal error"));
        }

        [Test]
        public void Mark_NeverThrows_And_FailedMarkKeepsThePreviousStamp()
        {
            MarkAt(10000);
            HumanCommandContext.TickSource = () => throw new InvalidOperationException("clock down");
            Assert.DoesNotThrow(() => HumanCommandContext.MarkHarnessActivity());

            HumanCommandContext.TickSource = () => _tick;
            _input = 12000;

            _tick = 10100;
            Assert.That(Try(out var inside), Is.False, "the 10000 stamp survived the failed mark: still inside its window");
            Assert.That(inside, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));

            _tick = 13000;
            Assert.That(Try(out var after), Is.True);
            Assert.That(after, Is.EqualTo(string.Empty));
        }

        [Test]
        public void Mark_WithThrowingInputClock_StillStampsTheWindow()
        {
            HumanCommandContext.InputClockSource = () => throw new InvalidOperationException("kernel32 down");
            Assert.DoesNotThrow(() => MarkAt(10000));

            _tick = 10100;
            Assert.That(Try(out var reason), Is.False);
            Assert.That(reason, Is.EqualTo(HumanCommandContext.ReasonWithinWindow));
        }

        [Test]
        public void Allow_ReasonEmpty()
        {
            MarkAt(10000);
            _input = 11000;
            _tick = 20000;

            Assert.That(Try(out var reason), Is.True);
            Assert.That(reason, Is.Not.Null);
            Assert.That(reason, Is.Empty);
        }

        // ---- the real Win32 calls ----

        [Test]
        public void NativeInput_RealCall_DoesNotThrow()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                Assert.Ignore("Win32 only.");
            }

            HumanCommandContext.ResetForTests(); // the default seams

            uint? input = null;
            uint? clock = null;
            Assert.DoesNotThrow(() => input = HumanCommandContext.LastInputSource());
            Assert.DoesNotThrow(() => clock = HumanCommandContext.InputClockSource());

            Assert.That(clock.HasValue, Is.True, "GetTickCount cannot fail");

            // No `dwTime <= GetTickCount` assertion (WP-1.10a audit N5): SendInput can supply its own tick count
            // for an input event, so dwTime may legitimately be ahead of the clock read. `input` is only
            // required not to throw (null or any value is fine).
            TestContext.WriteLine("LastInputTick=" + (input.HasValue ? input.Value.ToString() : "null"));

            // GetTickCount and Environment.TickCount share one base on this runtime (RS-15 Q3); loose bound.
            var envTick = unchecked((uint)Environment.TickCount);
            var delta = unchecked((int)(envTick - clock!.Value));
            Assert.That(delta, Is.InRange(-1000, 1000));
        }

        // ---- source pins ----

        [Test]
        public void Source_HumanCommandContext_IsRevitFreeAndDialogFree()
        {
            var text = RepoSource.ReadShim("HumanCommandContext.cs");

            Assert.That(text, Does.Not.Contain("Autodesk.Revit"));
            Assert.That(text, Does.Not.Contain("TaskDialog"));
            Assert.That(text, Does.Not.Contain("MessageBox"));
            Assert.That(RepoSource.Count(text, @"\[DllImport\("), Is.EqualTo(2), "GetLastInputInfo and GetTickCount only");
            Assert.That(RepoSource.Count(text, @"DllImport\(""user32\.dll"""), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"DllImport\(""kernel32\.dll"""), Is.EqualTo(1));
        }

        [Test]
        public void Source_InputRuleStamp_IsNotTakenFromEnvironmentTickCount()
        {
            var text = RepoSource.ReadShim("HumanCommandContext.cs");

            Assert.That(RepoSource.Count(text, @"InputClockSource\s*=\s*NativeInput\.TickCount;"), Is.EqualTo(2),
                "declaration and ResetForTests both default to the GetTickCount P/Invoke");
            Assert.That(RepoSource.Count(text, @"Environment\.TickCount"), Is.EqualTo(2),
                "only the window clock's default and its ResetForTests copy");
        }

        [Test]
        public void Source_HarnessEventHandler_StampsBeforeRelease_Once()
        {
            var text = RepoSource.ReadShim("HarnessEventHandler.cs");

            Assert.That(RepoSource.Count(text, @"HumanCommandContext\.MarkHarnessActivity\(\);\s*Release\(item\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(text, @"HumanCommandContext\."), Is.EqualTo(1));
        }

        [Test]
        public void Source_CommandInvoker_StampsAfterEachOfTheThreeRailRestores()
        {
            var text = RepoSource.ReadShim("CommandInvoker.cs");

            Assert.That(RepoSource.Count(text, @"HumanCommandContext\.MarkHarnessActivity\(\)"), Is.EqualTo(3));
            Assert.That(RepoSource.Count(text, @"RailSnapshot\.RestoreIfChanged\("), Is.EqualTo(3));
            Assert.That(
                RepoSource.Count(text, @"RailSnapshot\.RestoreIfChanged\(rails, fullClassName\);\s*HumanCommandContext\.MarkHarnessActivity\(\);"),
                Is.EqualTo(3), "each stamp sits directly after its rail restore");
        }

        [Test]
        public void Source_HarnessEventHandler_StampIsInsideTheFinally_WithTheRelease()
        {
            // WP-1.10a audit F2 (mutant B1): an abandoned or throwing item must still stamp and still release.
            var code = ShimCode.Read("HarnessEventHandler.cs");

            Assert.That(RepoSource.Count(code, @"finally\s*\{\s*HumanCommandContext\.MarkHarnessActivity\(\);\s*Release\(item\);\s*\}"), Is.EqualTo(1));
        }

        [Test]
        public void Source_UnloadAfterReRunAndAccept_IsStampedDirectlyAfterDisposeBracketed()
        {
            // WP-1.10a audit F1: on R25 an impl's AssemblyLoadContext.Unloading handler runs synchronously
            // during DisposeBracketed, after the earlier stamps, so the unload gets a stamp of its own.
            var reRun = ShimCode.Read("ReRunLastCommand.cs");
            Assert.That(RepoSource.Count(reRun, @"RailSnapshot\.DisposeBracketed\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(reRun, @"HumanCommandContext\.MarkHarnessActivity\(\)"), Is.EqualTo(1));
            Assert.That(
                RepoSource.Count(reRun, @"finally\s*\{\s*unloadTampered\s*=\s*RailSnapshot\.DisposeBracketed\(loaded, fullClassName \+ "" \(unload\)""\);\s*HumanCommandContext\.MarkHarnessActivity\(\);\s*\}"),
                Is.EqualTo(1), "stamp directly after the unload, inside the same finally");

            var accept = ShimCode.Read("PreviewDecisions.cs");
            Assert.That(RepoSource.Count(accept, @"RailSnapshot\.DisposeBracketed\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(accept, @"HumanCommandContext\.MarkHarnessActivity\(\)"), Is.EqualTo(1));
            Assert.That(
                RepoSource.Count(accept, @"unloadTampered\s*=\s*RailSnapshot\.DisposeBracketed\(impl, option\.ClassName \+ "" \(unload\)""\);\s*HumanCommandContext\.MarkHarnessActivity\(\);\s*\}"),
                Is.EqualTo(1), "stamp directly after the unload, still inside the replay's finally");
        }

        [Test]
        public void Source_MarkHarnessActivity_HasExactlySixCallSites_ShimWide()
        {
            // WP-1.10a audit F2 (mutant B2): a stamp in an Idling path would hold the window open for the whole
            // session and lock the human out of Open Gate, Allow Save/Sync and Accept. Handler 1 + CommandInvoker 3
            // + ReRun unload 1 + Accept unload 1.
            var perFile = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                if (file == "HumanCommandContext.cs")
                {
                    continue;
                }

                var count = RepoSource.Count(ShimCode.Read(file), @"MarkHarnessActivity\(");
                if (count > 0)
                {
                    perFile[file] = count;
                }
            }

            Assert.That(perFile.Values.Sum(), Is.EqualTo(6));
            Assert.That(perFile, Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["CommandInvoker.cs"] = 3,
                ["HarnessEventHandler.cs"] = 1,
                ["PreviewDecisions.cs"] = 1,
                ["ReRunLastCommand.cs"] = 1,
            }));
        }

        [Test]
        public void Source_RailSnapshotAndAppEventRelay_NeverStamp()
        {
            // RailSnapshot brackets every Idling delivery (including idle ticks): a stamp there would hold the
            // window open forever and lock the human out.
            Assert.That(RepoSource.ReadShim("RailSnapshot.cs"), Does.Not.Contain("HumanCommandContext"));
            Assert.That(RepoSource.ReadShim("AppEventRelay.cs"), Does.Not.Contain("HumanCommandContext"));
        }
    }
}
