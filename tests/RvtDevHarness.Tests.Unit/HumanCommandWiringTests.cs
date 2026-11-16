using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Source pins for WP-1.10b: the three human-only privilege-raising commands (Open Gate, Allow Save/Sync,
    /// Accept) consult <c>HumanCommandContext.TryAllow</c> and refuse with <c>Result.Cancelled</c>. The commands
    /// are Revit-bound and cannot run in this project, so the pins read the shim sources (comments stripped, so
    /// prose can neither satisfy nor break a pin) and check HOW the result is used, not only that the call
    /// exists: the negated result gates the privileged call, sits before it, returns Cancelled on refusal, and
    /// the privileged call appears exactly once. The commands that only LOWER privilege (or grant none) must
    /// stay unguarded. Same approach as <see cref="HumanCommandContextTests"/>' stamp pins (WP-1.14 precedent).
    /// </summary>
    [TestFixture]
    public class HumanCommandWiringTests
    {
        // The exact call shape each command passes: the literal command name, "command data present" from
        // the Revit-supplied argument, and the handler's IsBusy slot fact.
        private const string BusyArg = @"HarnessEventHandlerState\.Handler\?\.IsBusy\s*==\s*true";

        private static string GuardBlock(string commandName, string presentArg, string messagePrefix) =>
            @"if\s*\(\s*!HumanCommandContext\.TryAllow\(\s*""" + commandName + @"""\s*,\s*" + presentArg + @"\s*,\s*" + BusyArg
            + @"\s*,\s*out\s+var\s+refusal\s*\)\s*\)\s*\{\s*message\s*=\s*""" + messagePrefix + @""" \+ refusal;\s*return\s+Result\.Cancelled;\s*\}";

        private static string Code(string fileName) => ShimCode.Read(fileName);

        // ---- Open Gate ----

        [Test]
        public void OpenGate_RefusalGatesTheOpen_AndReturnsCancelled()
        {
            var code = Code("OpenTransactionGateCommand.cs");
            var guard = Regex.Matches(code, GuardBlock("OpenTransactionGate", @"commandData\s*!=\s*null", "Open Gate refused: "));
            var open = Regex.Matches(code, @"TransactionGate\.Open\(\)");
            var refresh = Regex.Matches(code, @"RibbonState\.Refresh\(\)");

            Assert.That(guard.Count, Is.EqualTo(1), "the negated TryAllow result, with its message and return Cancelled, once");
            Assert.That(Regex.Matches(code, @"HumanCommandContext\.TryAllow\(").Count, Is.EqualTo(1));
            Assert.That(open.Count, Is.EqualTo(1), "the privileged call appears exactly once");
            Assert.That(refresh.Count, Is.EqualTo(1));

            var guardEnd = guard[0].Index + guard[0].Length;
            Assert.That(guardEnd, Is.LessThanOrEqualTo(open[0].Index), "the guard (and its return) sits before TransactionGate.Open");
            Assert.That(guardEnd, Is.LessThanOrEqualTo(refresh[0].Index), "a refusal must not refresh the ribbon either");
        }

        [Test]
        public void OpenGate_ResultCodes_AndNoDialog()
        {
            var code = Code("OpenTransactionGateCommand.cs");

            Assert.That(Regex.Matches(code, @"return\s+Result\.Cancelled;").Count, Is.EqualTo(1), "refusal returns Cancelled");
            Assert.That(Regex.Matches(code, @"return\s+Result\.Succeeded;").Count, Is.EqualTo(1), "every other path still succeeds");
            Assert.That(Regex.Matches(code, @"Result\.Failed").Count, Is.EqualTo(0), "Failed would make Revit show its own error dialog");
            Assert.That(Regex.Matches(code, @"TaskDialog|MessageBox").Count, Is.EqualTo(0));
            Assert.That(code.LastIndexOf("return Result.Succeeded;", StringComparison.Ordinal), Is.GreaterThan(code.IndexOf("return Result.Cancelled;", StringComparison.Ordinal)));
        }

        // ---- Allow Save/Sync ----

        [Test]
        public void AllowSaveSync_RefusalGatesTheAllow_InTheAllowDirectionOnly()
        {
            var code = Code("AllowSaveAndSyncCommand.cs");

            // The guard is the first statement inside `if (SaveSyncGuard.Active)` and directly precedes the Allow.
            var sequence = @"if\s*\(\s*SaveSyncGuard\.Active\s*\)\s*\{\s*" + GuardBlock("AllowSaveAndSync", @"commandData\s*!=\s*null", "Allow Save/Sync refused: ")
                + @"\s*SaveSyncGuard\.Allow\(\)\s*;";
            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1), "Active -> guard (negated, return Cancelled) -> Allow, in that order");

            Assert.That(Regex.Matches(code, @"HumanCommandContext\.TryAllow\(").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"SaveSyncGuard\.Allow\(\)").Count, Is.EqualTo(1), "the privileged call appears exactly once");
        }

        [Test]
        public void AllowSaveSync_ReArm_StaysUnguarded()
        {
            var code = Code("AllowSaveAndSyncCommand.cs");

            Assert.That(Regex.Matches(code, @"SaveSyncGuard\.Restore\(\)").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"\}\s*else\s*\{\s*SaveSyncGuard\.Restore\(\);").Count, Is.EqualTo(1),
                "the else branch is the re-arm and nothing (no TryAllow) sits between else and Restore");
            Assert.That(code.IndexOf("SaveSyncGuard.Restore()", StringComparison.Ordinal),
                Is.GreaterThan(code.IndexOf("SaveSyncGuard.Allow()", StringComparison.Ordinal)));
        }

        [Test]
        public void AllowSaveSync_ResultCodes_AndNoDialog()
        {
            var code = Code("AllowSaveAndSyncCommand.cs");

            Assert.That(Regex.Matches(code, @"return\s+Result\.Cancelled;").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"return\s+Result\.Succeeded;").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"Result\.Failed").Count, Is.EqualTo(0));
            Assert.That(Regex.Matches(code, @"TaskDialog|MessageBox").Count, Is.EqualTo(0));

            // The early return skips the ribbon refresh: nothing changed.
            var refusalReturn = Regex.Match(code, @"return\s+Result\.Cancelled;");
            var refresh = Regex.Match(code, @"RibbonState\.Refresh\(\)");
            Assert.That(refusalReturn.Index, Is.LessThan(refresh.Index));
        }

        // ---- Accept (ribbon button and options bar share PreviewDecisions.Accept) ----

        [Test]
        public void Accept_RefusalGatesTheReplay_BeforeTheStoreIsTouched()
        {
            var code = Code("PreviewDecisions.cs");

            // requested-from log, then `try {`, then the guard as the first statement in the try.
            var sequence = @"PreviewRibbon\.SafeInfo\(""PreviewDecisions\.Accept: requested from "" \+ Describe\(origin\) \+ ""\.""\);\s*try\s*\{\s*"
                + GuardBlock("AcceptChange", @"uiApp\s*!=\s*null", "Accept refused: ");
            var guard = Regex.Matches(code, sequence);
            Assert.That(guard.Count, Is.EqualTo(1), "log -> try -> negated TryAllow guard with return Cancelled");
            Assert.That(Regex.Matches(code, @"HumanCommandContext\.TryAllow\(").Count, Is.EqualTo(1));

            var guardEnd = guard[0].Index + guard[0].Length;
            var storeRead = Regex.Match(code, @"var\s+store\s*=\s*PendingChangeState\.Store;");
            var begin = Regex.Match(code, @"store\.TryBeginAccept\(");
            var replayCall = Regex.Matches(code, @"return\s+Replay\(uiApp,\s*option,\s*ref\s+message\);");
            var permit = Regex.Matches(code, @"TransactionGate\.IssueReplayPermit\(\)");

            Assert.That(replayCall.Count, Is.EqualTo(1), "Replay is reached only from Accept");
            Assert.That(permit.Count, Is.EqualTo(1), "the permit is issued exactly once, inside Replay");
            Assert.That(guardEnd, Is.LessThanOrEqualTo(storeRead.Index), "a refusal must not read the pending store");
            Assert.That(guardEnd, Is.LessThanOrEqualTo(begin.Index), "TryBeginAccept (which consumes the pending change) comes after the guard");
            Assert.That(guardEnd, Is.LessThanOrEqualTo(replayCall[0].Index));
            Assert.That(guardEnd, Is.LessThanOrEqualTo(permit[0].Index));
        }

        [Test]
        public void Accept_StaysTheOnlyCallerOfReplay_AndTheCommandAndBarBothGoThroughIt()
        {
            Assert.That(Regex.Matches(Code("PreviewDecisions.cs"), @"(?<![.\w])Replay\(").Count, Is.EqualTo(2), "one declaration, one call (in Accept)");

            // The ribbon button and the options bar both end in the one guarded body; neither carries its own copy.
            Assert.That(Regex.Matches(Code("AcceptChangeCommand.cs"), @"PreviewDecisions\.Accept\(").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(Code("PreviewDecisionEvent.cs"), @"PreviewDecisions\.Accept\(").Count, Is.EqualTo(1));
            Assert.That(Code("AcceptChangeCommand.cs"), Does.Not.Contain("HumanCommandContext"));
            Assert.That(Code("PreviewDecisionEvent.cs"), Does.Not.Contain("HumanCommandContext"));
        }

        [Test]
        public void Accept_ResultCodes_AndNoDialog()
        {
            var code = Code("PreviewDecisions.cs");
            var accept = Between(code, @"internal static Result Accept\(", @"internal static Result Reject\(");

            Assert.That(Regex.Matches(accept, @"return\s+Result\.Succeeded;").Count, Is.EqualTo(0), "Accept itself never returns Succeeded on a refusal path");
            Assert.That(Regex.Matches(accept, @"return\s+Result\.Cancelled;").Count, Is.EqualTo(4), "guard, busy, nothing-awaiting, catch");
            Assert.That(Regex.Matches(code, @"TaskDialog|MessageBox").Count, Is.EqualTo(0));
        }

        [Test]
        public void Reject_And_Cycle_StayUnguarded()
        {
            var code = Code("PreviewDecisions.cs");
            var reject = Between(code, @"internal static Result Reject\(", @"internal static Result Cycle\(");
            var cycle = Between(code, @"internal static Result Cycle\(", @"private static Result Replay\(");

            Assert.That(reject, Does.Not.Contain("HumanCommandContext"));
            Assert.That(cycle, Does.Not.Contain("HumanCommandContext"));
            Assert.That(reject, Does.Contain("store.Resolve(PendingChangeStates.Rejected"), "the slice really is Reject's body");
            Assert.That(cycle, Does.Contain("store.OptionCount"), "the slice really is Cycle's body");
        }

        // ---- the do-not-guard decisions, and the whole set of files that name the context ----

        [Test]
        public void UnguardedCommands_NameNoHumanCommandContext()
        {
            // Lower privilege only (Close Gate, Reject), no privilege (Prev/Next), or grant nothing a run does not
            // (MCP toggle) - guarding them would only lock the human out.
            foreach (var file in new[]
            {
                "CloseTransactionGateCommand.cs", "RejectChangeCommand.cs", "PrevOptionCommand.cs",
                "NextOptionCommand.cs", "ToggleMcpServerCommand.cs", "AcceptChangeCommand.cs",
            })
            {
                Assert.That(Code(file), Does.Not.Contain("HumanCommandContext"), file);
            }
        }

        [Test]
        public void ReRun_IsNotGuarded_ButStampsTheUnloadOnce()
        {
            var code = Code("ReRunLastCommand.cs");

            Assert.That(code, Does.Not.Contain("TryAllow"), "Re-run goes through CommandInvoker.Invoke (same gate as run): unguarded by decision");
            Assert.That(Regex.Matches(code, @"HumanCommandContext\.").Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"HumanCommandContext\.MarkHarnessActivity\(\)").Count, Is.EqualTo(1));
        }

        [Test]
        public void TryAllow_IsCalledExactlyThreeTimes_InExactlyTheThreeGuardedFiles()
        {
            var callers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                if (file == "HumanCommandContext.cs")
                {
                    continue;
                }

                var count = Regex.Matches(Code(file), @"\bTryAllow\b").Count;
                if (count > 0)
                {
                    callers[file] = count;
                }
            }

            Assert.That(callers, Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["AllowSaveAndSyncCommand.cs"] = 1,
                ["OpenTransactionGateCommand.cs"] = 1,
                ["PreviewDecisions.cs"] = 1,
            }));
        }

        [Test]
        public void HumanCommandContext_IsNamedOnlyByTheGuardsAndTheStampSites()
        {
            var named = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                if (file != "HumanCommandContext.cs" && Code(file).Contains("HumanCommandContext"))
                {
                    named.Add(file);
                }
            }

            Assert.That(named, Is.EqualTo(new[]
            {
                "AllowSaveAndSyncCommand.cs",
                "CommandInvoker.cs",
                "HarnessEventHandler.cs",
                "OpenTransactionGateCommand.cs",
                "PreviewDecisions.cs",
                "ReRunLastCommand.cs",
            }));
        }

        // ---- helpers ----

        private static string Between(string code, string startPattern, string endPattern)
        {
            var start = Regex.Match(code, startPattern);
            Assert.That(start.Success, Is.True, "start marker " + startPattern);
            var end = Regex.Match(code.Substring(start.Index + start.Length), endPattern);
            Assert.That(end.Success, Is.True, "end marker " + endPattern);
            return code.Substring(start.Index, start.Length + end.Index);
        }
    }

    /// <summary>
    /// Shim sources with comments blanked (string and char literals kept), so a source pin cannot be satisfied
    /// or broken by prose. Not a C# parser: enough for the files these pins read (no nested quotes in
    /// interpolated holes).
    /// </summary>
    internal static class ShimCode
    {
        private static readonly Regex Tokens = new Regex(
            @"@""(?:""""|[^""])*""|""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\])'|//[^\r\n]*|/\*.*?\*/",
            RegexOptions.Singleline);

        internal static string Strip(string text) =>
            Tokens.Replace(text, m => m.Value.StartsWith("//", StringComparison.Ordinal) || m.Value.StartsWith("/*", StringComparison.Ordinal) ? " " : m.Value);

        internal static string Read(string fileName) => Strip(RepoSource.ReadShim(fileName));

        internal static IEnumerable<string> AllShimFiles() =>
            Directory.GetFiles(RepoSource.ShimDir, "*.cs", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .OrderBy(f => f, StringComparer.Ordinal)!;
    }
}
