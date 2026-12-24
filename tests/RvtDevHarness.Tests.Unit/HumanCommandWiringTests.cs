using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Source pins for WP-1.10b: the three human-only privilege-raising commands (the gate toggle's open
    /// direction, Allow Save/Sync's allow direction, Accept) consult <c>HumanCommandContext.TryAllow</c> and
    /// refuse with <c>Result.Cancelled</c>. The commands are Revit-bound and cannot run in this project, so the
    /// pins read the shim sources (comments stripped, so prose can neither satisfy nor break a pin) and check HOW
    /// the result is used, not only that the call exists: the negated result gates the privileged call, sits
    /// before it, returns Cancelled on refusal, and the privileged call appears exactly once. The commands and
    /// directions that only LOWER privilege (or grant none) must stay unguarded - including the gate toggle's
    /// close direction, which replaced the separate Close Gate command (ribbon UI cleanup).
    /// Same approach as <see cref="HumanCommandContextTests"/>' stamp pins (WP-1.14 precedent).
    /// </summary>
    [TestFixture]
    public class HumanCommandWiringTests
    {
        // The exact call shape each command passes: the literal command name, "command data present" from
        // the Revit-supplied argument, and the handler's IsBusy slot fact.
        private const string BusyArg = @"HarnessEventHandlerState\.Handler\?\.IsBusy\s*==\s*true";

        // H1.5-1: a ribbon command's refusal hands Revit an EMPTY message (Revit shows a non-empty one in a modal
        // dialog on Cancelled); the reason reaches the log through TryAllow's SECURITY line.
        private const string EmptyMessageRefusal = @"message\s*=\s*string\.Empty;";

        // PreviewDecisions.Accept still fills its out message on refusal (the options bar logs it); the ribbon
        // command withholds it from Revit (see ShimCommands_NeverHandRevitAMessageOnANonSucceededReturn).
        private static string PrefixRefusal(string messagePrefix) => @"message\s*=\s*""" + messagePrefix + @""" \+ refusal;";

        private static string GuardBlock(string commandName, string presentArg, string refusalMessage) =>
            @"if\s*\(\s*!HumanCommandContext\.TryAllow\(\s*""" + commandName + @"""\s*,\s*" + presentArg + @"\s*,\s*" + BusyArg
            + @"\s*,\s*out\s+var\s+refusal\s*\)\s*\)\s*\{\s*" + refusalMessage + @"\s*return\s+Result\.Cancelled;\s*\}";

        private static string Code(string fileName) => ShimCode.Read(fileName);

        // ---- Open Gate ----

        [Test]
        public void OpenGate_RefusalGatesTheOpen_AndReturnsCancelled()
        {
            var code = Code("OpenTransactionGateCommand.cs");
            var guard = Regex.Matches(code, GuardBlock("OpenTransactionGate", @"commandData\s*!=\s*null", EmptyMessageRefusal));
            var open = Regex.Matches(code, @"TransactionGate\.Open\(\)");
            var refresh = Regex.Matches(code, @"RibbonState\.Refresh\(\)");

            Assert.That(guard.Count, Is.EqualTo(1), "the negated TryAllow result, with an empty message and return Cancelled, once");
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

        // ---- Gate toggle (Open Gate and the former Close Gate in one command) ----

        [Test]
        public void GateToggle_GuardsTheOpenDirectionOnly()
        {
            var code = Code("OpenTransactionGateCommand.cs");

            // The guard is the first statement inside `if (!TransactionGate.IsOpen)` and directly precedes the Open.
            var sequence = @"if\s*\(\s*!\s*TransactionGate\.IsOpen\s*\)\s*\{\s*"
                + GuardBlock("OpenTransactionGate", @"commandData\s*!=\s*null", EmptyMessageRefusal)
                + @"\s*TransactionGate\.Open\(\)\s*;";
            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1), "!IsOpen -> guard (negated, return Cancelled) -> Open, in that order");
            Assert.That(Regex.Matches(code, @"TransactionGate\.IsOpen\b").Count, Is.EqualTo(1), "the direction is read once");
        }

        [Test]
        public void GateToggle_Close_StaysUnguarded()
        {
            var code = Code("OpenTransactionGateCommand.cs");

            Assert.That(Regex.Matches(code, @"TransactionGate\.Close\(\)").Count, Is.EqualTo(1), "the close direction appears exactly once");
            Assert.That(Regex.Matches(code, @"\}\s*else\s*\{\s*TransactionGate\.Close\(\);").Count, Is.EqualTo(1),
                "the else branch is the close and nothing (no TryAllow) sits between else and Close");
            Assert.That(code.IndexOf("TransactionGate.Close()", StringComparison.Ordinal),
                Is.GreaterThan(code.IndexOf("TransactionGate.Open()", StringComparison.Ordinal)));

            // The refresh follows the whole if/else, so both directions relabel the button and a refusal does not.
            var refresh = Regex.Match(code, @"RibbonState\.Refresh\(\)");
            Assert.That(refresh.Index, Is.GreaterThan(code.IndexOf("TransactionGate.Close()", StringComparison.Ordinal)));
        }

        [Test]
        public void GateToggle_IsTheOnlyShimFileThatClosesTheGate_OutsideTheRail()
        {
            var callers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = Regex.Matches(Code(file), @"\bTransactionGate\s*\.\s*Close\b").Count;
                if (count > 0)
                {
                    callers[file] = count;
                }
            }

            Assert.That(callers, Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["OpenTransactionGateCommand.cs"] = 1,
            }), "the separate Close Gate command is gone; the rail closes through RestoreGateClosed, not this name");
        }

        // ---- Allow Save/Sync ----

        [Test]
        public void AllowSaveSync_RefusalGatesTheAllow_InTheAllowDirectionOnly()
        {
            var code = Code("AllowSaveAndSyncCommand.cs");

            // The guard is the first statement inside `if (SaveSyncGuard.Active)` and directly precedes the Allow.
            var sequence = @"if\s*\(\s*SaveSyncGuard\.Active\s*\)\s*\{\s*" + GuardBlock("AllowSaveAndSync", @"commandData\s*!=\s*null", EmptyMessageRefusal)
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

        // ---- Approve Startup ----

        [Test]
        public void ApproveStartup_GuardIsTheFirstThingInTheMethod_AndGatesTheClick()
        {
            var code = Code("ApproveStartupSettingsCommand.cs");
            var sequence = ExecuteEntry + @"try\s*\{\s*"
                + GuardBlock("ApproveStartupSettings", @"commandData\s*!=\s*null", EmptyMessageRefusal)
                + @"\s*StartupApprovalPrompt\.Click\(";

            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1));
            Assert.That(Regex.Matches(code, @"TransactionGate|SaveSyncGuard|StartupRailSeal|McpServer|TaskDialog|MessageBox").Count, Is.EqualTo(0),
                "it never touches the live session and shows no dialog");
        }

        // ---- Accept (ribbon button and options bar share PreviewDecisions.Accept) ----

        [Test]
        public void Accept_RefusalGatesTheReplay_BeforeTheStoreIsTouched()
        {
            var code = Code("PreviewDecisions.cs");

            // requested-from log, then `try {`, then the guard as the first statement in the try.
            var sequence = @"PreviewRibbon\.SafeInfo\(""PreviewDecisions\.Accept: requested from "" \+ Describe\(origin\) \+ ""\.""\);\s*try\s*\{\s*"
                + GuardBlock("AcceptChange", @"uiApp\s*!=\s*null", PrefixRefusal("Accept refused: "));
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
            // Lower privilege only (Reject), no privilege (Prev/Next, Startup Settings), or grant nothing a run does not (MCP toggle)
            // - guarding them would only lock the human out. The gate's close direction is now the else branch of
            // the toggle (GateToggle_Close_StaysUnguarded).
            foreach (var file in new[]
            {
                "RejectChangeCommand.cs", "PrevOptionCommand.cs",
                "NextOptionCommand.cs", "ToggleMcpServerCommand.cs", "AcceptChangeCommand.cs",
                "EditStartupSettingsCommand.cs",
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
        public void TryAllow_IsCalledExactlyOnce_InExactlyTheFourGuardedFiles()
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
                ["ApproveStartupSettingsCommand.cs"] = 1,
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
                "ApproveStartupSettingsCommand.cs",
                "CommandInvoker.cs",
                "HarnessEventHandler.cs",
                "OpenTransactionGateCommand.cs",
                "PreviewDecisions.cs",
                "ReRunLastCommand.cs",
            }));
        }

        // ---- WP-1.10c (audit WP-1.10b F1/F2/F3) ----

        // The exact Execute declaration of the two ribbon commands, and Accept's, so a pin can start AT method
        // entry: nothing may sit between the opening brace and the guard that a posted invocation would run
        // before the refusal (audit X3, X4, X5).
        private const string ExecuteEntry =
            @"public\s+Result\s+Execute\(\s*ExternalCommandData\s+commandData\s*,\s*ref\s+string\s+message\s*,\s*ElementSet\s+elements\s*\)\s*\{\s*";

        private const string AcceptEntry =
            @"internal\s+static\s+Result\s+Accept\(\s*UIApplication\?\s+uiApp\s*,\s*string\s+origin\s*,\s*out\s+string\s+message\s*\)\s*\{\s*";

        [Test]
        public void OpenGate_GuardIsTheFirstThingInTheMethod_ExceptTheIsOpenTest()
        {
            var code = Code("OpenTransactionGateCommand.cs");
            var sequence = ExecuteEntry + @"try\s*\{\s*if\s*\(\s*!\s*TransactionGate\.IsOpen\s*\)\s*\{\s*"
                + GuardBlock("OpenTransactionGate", @"commandData\s*!=\s*null", EmptyMessageRefusal)
                + @"\s*TransactionGate\.Open\(\)\s*;";

            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1),
                "Execute { try { if (!IsOpen) { guard -> Open: nothing but the side-effect-free IsOpen read precedes the guard");
        }

        [Test]
        public void AllowSaveSync_GuardIsTheFirstThingInTheMethod_ExceptTheActiveTest()
        {
            var code = Code("AllowSaveAndSyncCommand.cs");
            var sequence = ExecuteEntry + @"try\s*\{\s*if\s*\(\s*SaveSyncGuard\.Active\s*\)\s*\{\s*"
                + GuardBlock("AllowSaveAndSync", @"commandData\s*!=\s*null", EmptyMessageRefusal)
                + @"\s*SaveSyncGuard\.Allow\(\)\s*;";

            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1),
                "Execute { try { if (Active) { guard -> Allow: nothing but the Active read precedes the guard");
        }

        [Test]
        public void Accept_NothingButTheMessageResetAndTheRequestedLogPrecedesTheGuard()
        {
            var code = Code("PreviewDecisions.cs");
            var sequence = AcceptEntry + @"message\s*=\s*string\.Empty;\s*"
                + @"PreviewRibbon\.SafeInfo\(""PreviewDecisions\.Accept: requested from "" \+ Describe\(origin\) \+ ""\.""\);\s*try\s*\{\s*"
                + GuardBlock("AcceptChange", @"uiApp\s*!=\s*null", PrefixRefusal("Accept refused: "));

            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1),
                "Accept { message reset; requested log; try { guard: the pending change is untouched before the guard");
        }

        [Test]
        public void AcceptCommand_PassesTheRevitSuppliedApplicationStraightThrough()
        {
            var code = Code("AcceptChangeCommand.cs");

            Assert.That(Regex.Matches(code, @"PreviewDecisions\.Accept\(\s*commandData\?\.Application\s*,").Count, Is.EqualTo(1),
                "a null commandData must reach the guard as a null UIApplication (rule 1), never a substituted cached one");
        }

        // ---- H1.5-1: no ribbon command hands Revit a message on a Cancelled/Failed return ----

        // Every IExternalCommand the shim ships. A new one must be added here (and so pass the pin below).
        private static readonly string[] ShimCommandFiles =
        {
            "AcceptChangeCommand.cs", "AllowSaveAndSyncCommand.cs", "ApproveStartupSettingsCommand.cs", "EditStartupSettingsCommand.cs",
            "NextOptionCommand.cs", "OpenTransactionGateCommand.cs", "PrevOptionCommand.cs",
            "ReRunLastCommand.cs", "RejectChangeCommand.cs", "ToggleMcpServerCommand.cs",
        };

        [Test]
        public void ShimCommandFiles_AreExactlyTheShimsExternalCommands()
        {
            var found = ShimCode.AllShimFiles()
                .Where(f => Regex.IsMatch(Code(f), @":\s*IExternalCommand\b"))
                .ToArray();

            Assert.That(found, Is.EqualTo(ShimCommandFiles));
        }

        // Revit shows a non-empty `message` in a modal dialog when Execute returns Cancelled or Failed (H1.5-1,
        // seen live on R24 and R25); a modal blocks the UI thread and times out every in-flight request. So in
        // every command's Execute body, each return other than `return Result.Succeeded;` (a literal Cancelled
        // or Failed, or a pass-through such as `return result;`) must be directly preceded by
        // `message = string.Empty;`, and the return expression itself must not write `message` again (no
        // `ref message` / `out message` argument). The reason goes to the shim log instead.
        [TestCaseSource(nameof(ShimCommandFiles))]
        public void ShimCommands_NeverHandRevitAMessageOnANonSucceededReturn(string file)
        {
            var violations = NonSucceededReturnViolations(RepoSource.ReadShim(file), out var returnCount);
            Assert.That(returnCount, Is.GreaterThan(0), file + ": the Execute body was found");
            Assert.That(violations, Is.Empty, file);
        }

        // Mutation proof for the sweep, kept in the suite: a command shaped like AcceptChangeCommand whose
        // non-Succeeded branch is replaced by each case. "" means the sweep must find nothing; otherwise it must
        // report exactly one violation containing that text.
        private const string MutantHead =
            "public class C : IExternalCommand {\n"
            + "  public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) {\n"
            + "    try {\n"
            + "      var result = PreviewDecisions.Accept(commandData?.Application, \"ribbon\", out var outcome);\n"
            + "      if (result != Result.Succeeded) {\n        ";

        private const string MutantTail =
            "\n      }\n"
            + "      message = outcome;\n"
            + "      return Result.Succeeded;\n"
            + "    } catch (Exception ex) {\n"
            + "      PreviewRibbon.SafeError(\"C: unexpected failure.\", ex);\n"
            + "      message = string.Empty;\n"
            + "      return Result.Cancelled;\n"
            + "    }\n  }\n}\n";

        [TestCase("PreviewRibbon.SafeInfo(\"C: \" + result + \" (message withheld from Revit): \" + outcome); message = string.Empty; return result;", "",
            TestName = "SweepMutant_Clean_HasNoViolation")]
        [TestCase("try { ShimLog.Error(\"C: failed.\"); } catch { /* ignore */ } message = string.Empty; return Result.Failed;", "",
            TestName = "SweepMutant_TryLogCatchForm_HasNoViolation")]
        [TestCase("PreviewRibbon.SafeInfo(\"x\"); message = string.Empty; return PreviewDecisions.Accept(commandData?.Application, \"ribbon\", out message);",
            "passes `message` by ref/out", TestName = "SweepMutant_OutMessageInReturn_IsCaught")]
        [TestCase("PreviewRibbon.SafeInfo(\"x\"); message = string.Empty; return Refill(ref message);",
            "passes `message` by ref/out", TestName = "SweepMutant_RefMessageInReturn_IsCaught")]
        [TestCase("PreviewRibbon.SafeInfo(\"x\"); message = outcome; return result;",
            "must directly follow `message = string.Empty;`", TestName = "SweepMutant_MessageHandedBack_IsCaught")]
        [TestCase("PreviewRibbon.SafeInfo(\"x\"); message = string.Empty; var y = 1; return Result.Cancelled;",
            "must directly follow `message = string.Empty;`", TestName = "SweepMutant_EmptyNotAdjacent_IsCaught")]
        [TestCase("message = string.Empty; return result;",
            "must log its reason", TestName = "SweepMutant_NoLog_IsCaught")]
        [TestCase("// ShimLog.Info(\"a comment is not a log call\");\n        message = string.Empty; return result;",
            "must log its reason", TestName = "SweepMutant_LogOnlyInAComment_IsCaught")]
        [TestCase("PreviewRibbon.SafeInfo(\"x\"); var z = 2; message = string.Empty; return result;",
            "must log its reason", TestName = "SweepMutant_LogNotAdjacent_IsCaught")]
        public void NonSucceededReturnViolations_CatchesEachMutant(string branch, string expected)
        {
            var violations = NonSucceededReturnViolations(MutantHead + branch + MutantTail, out var returnCount);

            Assert.That(returnCount, Is.EqualTo(3), "the mutant's Execute body was found with its three returns");
            if (expected.Length == 0)
            {
                Assert.That(violations, Is.Empty);
            }
            else
            {
                Assert.That(violations, Has.Count.EqualTo(1));
                Assert.That(violations[0], Does.Contain(expected));
            }
        }

        [Test]
        public void NonSucceededReturnViolations_ReportsAMissingExecuteBody()
        {
            var violations = NonSucceededReturnViolations("public class C { public Result Run() { return Result.Failed; } }", out var returnCount);

            Assert.That(returnCount, Is.EqualTo(0));
            Assert.That(violations, Has.Count.EqualTo(1));
            Assert.That(violations[0], Does.Contain("no balanced"));
        }

        /// <summary>
        /// The sweep behind <see cref="ShimCommands_NeverHandRevitAMessageOnANonSucceededReturn"/>, pure and
        /// file-system free so it can also be run on a mutant copy of a command outside the repo. Takes the raw
        /// source (comments are blanked here); returns one line per violation, empty when the file is clean.
        /// </summary>
        internal static List<string> NonSucceededReturnViolations(string source, out int returnCount)
        {
            var violations = new List<string>();
            returnCount = 0;

            var body = ExecuteBody(ShimCode.Strip(source));
            if (body == null)
            {
                violations.Add("no balanced `public Result Execute(ExternalCommandData, ref string message, ElementSet) {` body");
                return violations;
            }

            var returns = Regex.Matches(body, @"\breturn\s+([^;]+);");
            returnCount = returns.Count;

            foreach (Match ret in returns)
            {
                var expression = ret.Groups[1].Value;
                if (Regex.IsMatch(expression, @"^Result\.Succeeded$"))
                {
                    continue;
                }

                // A return expression that takes `message` by ref/out can refill it after the empty assignment.
                if (Regex.IsMatch(expression, @"\b(?:ref|out)\s+message\b"))
                {
                    violations.Add("`" + ret.Value + "` passes `message` by ref/out, so it can refill it after it was emptied");
                }

                var before = body.Substring(0, ret.Index);
                if (!Regex.IsMatch(before, EmptyMessageRefusal + @"\s*\z"))
                {
                    violations.Add("`" + ret.Value + "` must directly follow `message = string.Empty;`");
                }

                // The withheld reason must still reach the shim log: the statement right before the empty
                // message is a log call (bare, or the `try { log } catch { }` form), or the empty message is
                // the first statement of the TryAllow refusal block, whose SECURITY line TryAllow writes.
                else if (!Regex.IsMatch(before, ReasonLoggedBeforeEmptyMessage))
                {
                    violations.Add("`" + ret.Value + "` must log its reason right before `message = string.Empty;`");
                }
            }

            return violations;
        }

        private const string ReasonLoggedBeforeEmptyMessage =
            @"(?:(?:ShimLog\.(?:Info|Error)|PreviewRibbon\.Safe(?:Info|Error))\([^;]*\);(?:\s*\}\s*catch\s*\{\s*\})?"
            + @"|HumanCommandContext\.TryAllow\([^;{}]*out\s+var\s+refusal\s*\)\s*\)\s*\{)\s*"
            + EmptyMessageRefusal + @"\s*\z";

        [Test]
        public void PreviewCommands_PassThroughOnlyANonSucceededResult_WithTheMessageWithheld()
        {
            foreach (var file in new[] { "AcceptChangeCommand.cs", "RejectChangeCommand.cs", "NextOptionCommand.cs", "PrevOptionCommand.cs" })
            {
                var code = Code(file);
                var shape = @"if\s*\(\s*result\s*!=\s*Result\.Succeeded\s*\)\s*\{\s*PreviewRibbon\.SafeInfo\([^;]*outcome\);\s*"
                    + EmptyMessageRefusal + @"\s*return\s+result;\s*\}\s*message\s*=\s*outcome;\s*return\s+Result\.Succeeded;";
                Assert.That(Regex.Matches(code, shape).Count, Is.EqualTo(1), file + ": log the withheld outcome, empty message, pass the result through");
                Assert.That(Regex.Matches(code, @"message\s*=\s*outcome;").Count, Is.EqualTo(1), file + ": the outcome reaches Revit only on Succeeded");
            }
        }

        // The Execute method's body, braces matched on code whose comments are blanked and whose string literals
        // are emptied (an interpolation hole's braces must not count). Null when there is no balanced body.
        private static string? ExecuteBody(string code)
        {
            var noStrings = Regex.Replace(code,
                @"(?:\$@|@\$|@)""(?:""""|[^""])*""|""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\])'", "\"\"", RegexOptions.Singleline);
            var entry = Regex.Match(noStrings, ExecuteEntry);
            if (!entry.Success)
            {
                return null;
            }

            var start = entry.Index + entry.Length;
            var depth = 1;
            for (var i = start; i < noStrings.Length; i++)
            {
                if (noStrings[i] == '{')
                {
                    depth++;
                }
                else if (noStrings[i] == '}' && --depth == 0)
                {
                    return noStrings.Substring(start, i - start);
                }
            }

            return null;
        }

        // Every shim-wide caller of each raise primitive (comments blanked; each primitive's own declaration
        // excluded). A new caller anywhere - including the rail's own restore primitives RestoreGateClosed (it can
        // only close; it replaced the epoch-free opener RestoreGateState) and SaveSyncGuardState.Set - must be
        // added here by a human-reviewed change. WP-1.10d: the patterns name the
        // MEMBER, not a call - no `\(` - and allow whitespace and line breaks around the dot, so a method group
        // (`Action a = TransactionGate.Open;`), `Open ();` and a broken-line call are all counted (audit Y4, Y7,
        // Y7b, Y10). The unqualified forms are covered by the owner-file pins and the `using static` pin below.
        [TestCase(@"\bTransactionGate\s*\.\s*Open\b", "OpenTransactionGateCommand.cs=1")]
        [TestCase(@"\bSaveSyncGuard\s*\.\s*Allow\b", "AllowSaveAndSyncCommand.cs=1")]
        [TestCase(@"(?<!void\s+)\bIssueReplayPermit\b", "PreviewDecisions.cs=1")]
        [TestCase(@"(?<!void\s+)\bRestoreGateClosed\b", "RailSnapshot.cs=3")]
        [TestCase(@"\bSaveSyncGuardState\s*\.\s*Set\b", "RailSnapshot.cs=2;SaveSyncGuard.cs=2")]
        // startup.json: the startup-only openers, each behind the one-shot StartupRailSeal. Only OnStartup applies
        // them, and only OnStartup seals; the seal's two gated writes are the gate's and the guard flag's own.
        [TestCase(@"\bTransactionGate\s*\.\s*OpenAtStartup\b", "ShimApp.cs=1")]
        [TestCase(@"\bSaveSyncGuard\s*\.\s*AllowAtStartup\b", "ShimApp.cs=1")]
        [TestCase(@"\bSaveSyncGuardState\s*\.\s*TryLiftAtStartup\b", "SaveSyncGuard.cs=1")]
        [TestCase(@"\bStartupRailSeal\s*\.\s*Seal\b", "ShimApp.cs=1")]
        // The approval record: one writer, reached by one ribbon command.
        [TestCase(@"\bStartupApproval\s*\.\s*Store\b", "StartupApprovalPrompt.cs=1")]
        [TestCase(@"\bStartupApprovalPrompt\s*\.\s*MarkPainted\b", "RibbonState.cs=1")]
        [TestCase(@"\bStartupApprovalPrompt\s*\.\s*Click\b", "ApproveStartupSettingsCommand.cs=1")]
        [TestCase(@"\bStartupRailSeal\s*\.\s*TryApplyBeforeSeal\b", "SaveSyncGuardState.cs=1;TransactionGate.cs=1")]
        public void RaisePrimitives_HaveExactlyTheExpectedCallers_ShimWide(string primitive, string expected)
        {
            var callers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = Regex.Matches(Code(file), primitive).Count;
                if (count > 0)
                {
                    callers[file] = count;
                }
            }

            var want = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in expected.Split(';'))
            {
                var parts = pair.Split('=');
                want[parts[0]] = int.Parse(parts[1]);
            }

            Assert.That(callers, Is.EqualTo(want), primitive);
        }

        // ---- WP-1.10d (audit WP-1.10c F1/F2/F3) ----

        // F3: the comment stripper must read the interpolated-verbatim forms as strings. If it does not, a crafted
        // literal such as @$"\" ends one quote early and a following /* ... */ pair hides a real call (audit Y12).
        [TestCase(@"var p = @$""\""; var q = "" /* ""; X.Open(); var r = "" */ "";")]
        [TestCase(@"var p = $@""\""; var q = "" /* ""; X.Open(); var r = "" */ "";")]
        public void ShimCodeStrip_ReadsTheInterpolatedVerbatimForms_SoACraftedLiteralCannotHideACall(string source)
        {
            Assert.That(ShimCode.Strip(source), Does.Contain("X.Open();"), "the call sits between two string literals, not inside a comment");
        }

        [Test]
        public void ShimCodeStrip_StillBlanksRealComments_AndKeepsLiterals()
        {
            var stripped = ShimCode.Strip("A.B(); // C.D();\n/* E.F(); */ G.H(); var s = \"// not a comment\"; var v = @\"/* nor this */\";");

            Assert.That(stripped, Does.Contain("A.B();").And.Contain("G.H();"));
            Assert.That(stripped, Does.Not.Contain("C.D").And.Not.Contain("E.F"));
            Assert.That(stripped, Does.Contain("// not a comment").And.Contain("/* nor this */"));
        }

        // F3 backstop: no `@$"` anywhere in the shim, and `$@"` only at its one known site (an interpolated log
        // line, comment-free). Raw text on purpose: this pin must not depend on the stripper it backs up.
        [Test]
        public void InterpolatedVerbatimLiterals_AppearOnlyAtTheKnownSite_ShimWide()
        {
            var sites = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = Regex.Matches(RepoSource.ReadShim(file), @"@\$""|\$@""").Count;
                if (count > 0)
                {
                    sites[file] = count;
                }
            }

            Assert.That(sites, Is.EqualTo(new SortedDictionary<string, int>(StringComparer.Ordinal) { ["PipeServer.cs"] = 1 }));
            Assert.That(Regex.Matches(RepoSource.ReadShim("PipeServer.cs"), @"@\$"""), Is.Empty, "the reversed form is not used at all");
        }

        // F1: the owner files name their own raise primitive exactly once, at the declaration (comments blanked;
        // none of these files carries the word in a string literal, so literals need no blanking). A second hit
        // is an unqualified call from inside the owner, which the qualified shim-wide patterns cannot see (Y1, Y3).
        [Test]
        public void RaisePrimitives_OwnerFiles_NameThemOnlyAtTheDeclaration()
        {
            Assert.That(Regex.Matches(Code("TransactionGate.cs"), @"\bOpen\b").Count, Is.EqualTo(1), "TransactionGate.Open: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("SaveSyncGuard.cs"), @"\bAllow\b").Count, Is.EqualTo(1), "SaveSyncGuard.Allow: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("SaveSyncGuardState.cs"), @"\bSet\b").Count, Is.EqualTo(1), "SaveSyncGuardState.Set: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("TransactionGate.cs"), @"\bOpenAtStartup\b").Count, Is.EqualTo(1), "TransactionGate.OpenAtStartup: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("SaveSyncGuard.cs"), @"\bAllowAtStartup\b").Count, Is.EqualTo(1), "SaveSyncGuard.AllowAtStartup: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("SaveSyncGuardState.cs"), @"\bTryLiftAtStartup\b").Count, Is.EqualTo(1), "SaveSyncGuardState.TryLiftAtStartup: the declaration, no self-call");
            Assert.That(Regex.Matches(Code("StartupRailSeal.cs"), @"\bSeal\s*\(").Count, Is.EqualTo(1), "StartupRailSeal.Seal: the declaration, no self-call");
        }

        // F1: `using static` would let a file call Open()/Allow()/Set() unqualified, so none of the qualified
        // member-name patterns above could see it (Y6).
        private const string UsingStaticOnAnOwner =
            @"using\s+static\s+(?:[\w:]+\s*\.\s*)*(?:TransactionGate|SaveSyncGuard|SaveSyncGuardState)\b";

        [Test]
        public void NoShimFile_UsesStaticOnARaisePrimitiveOwner()
        {
            Assert.That(Regex.IsMatch("using static RvtDevHarness.Shim.TransactionGate;", UsingStaticOnAnOwner), Is.True, "the pattern sees the qualified form");
            Assert.That(Regex.IsMatch("using static SaveSyncGuardState;", UsingStaticOnAnOwner), Is.True, "and the unqualified one");
            Assert.That(Regex.IsMatch("using static RvtDevHarness.Shim.TransactionGateX;", UsingStaticOnAnOwner), Is.False, "but not a longer name");

            foreach (var file in ShimCode.AllShimFiles())
            {
                Assert.That(Regex.Matches(Code(file), UsingStaticOnAnOwner).Count, Is.EqualTo(0), file);
            }
        }

        // F1 residual (WP-1.10d follow-up): a using-alias renames the owner (`using Gate = ...TransactionGate;
        // Gate.Open();`), which none of the member-name patterns can see (audit Y16).
        private const string UsingAliasOfAnOwner =
            @"using\s+\w+\s*=\s*(?:[\w:]+\s*\.\s*)*(?:TransactionGate|SaveSyncGuard|SaveSyncGuardState)\b\s*;";

        [Test]
        public void NoShimFile_AliasesARaisePrimitiveOwner()
        {
            Assert.That(Regex.IsMatch("using Gate = RvtDevHarness.Shim.TransactionGate;", UsingAliasOfAnOwner), Is.True, "the pattern sees the qualified form");
            Assert.That(Regex.IsMatch("using G = SaveSyncGuardState;", UsingAliasOfAnOwner), Is.True, "and the bare one");
            Assert.That(Regex.IsMatch("using G = global::RvtDevHarness.Shim.SaveSyncGuard ;", UsingAliasOfAnOwner), Is.True, "and a global:: one");
            Assert.That(Regex.IsMatch("using Gate = RvtDevHarness.Shim.TransactionGateX;", UsingAliasOfAnOwner), Is.False, "but not a longer name");

            foreach (var file in ShimCode.AllShimFiles())
            {
                Assert.That(Regex.Matches(Code(file), UsingAliasOfAnOwner).Count, Is.EqualTo(0), file);
            }
        }

        // F2: the real entry of Accept's ribbon command. A statement ahead of the Accept call (audit Y8) would run
        // for a posted invocation before PreviewDecisions.Accept ever reaches its guard.
        [Test]
        public void AcceptCommand_AcceptIsTheFirstStatementInTheTry()
        {
            var code = Code("AcceptChangeCommand.cs");
            var sequence = ExecuteEntry + @"try\s*\{\s*var\s+result\s*=\s*PreviewDecisions\.Accept\(\s*commandData\?\.Application\s*,";

            Assert.That(Regex.Matches(code, sequence).Count, Is.EqualTo(1), "Execute { try { var result = PreviewDecisions.Accept(commandData?.Application, ...");
        }

        // F2: each guarded command class is exactly `class X : IExternalCommand { Execute(...) {...} }` - so no
        // instance constructor, no static constructor and no field initializer exists to run before the guard
        // (Y9, Y14), and no partial declaration can add one elsewhere. The explicit constructor-shape check is the
        // same fact stated twice, on purpose, so a failure message names the cause.
        [TestCase("OpenTransactionGateCommand.cs", "OpenTransactionGateCommand", "Succeeded", 3)]
        [TestCase("AllowSaveAndSyncCommand.cs", "AllowSaveAndSyncCommand", "Succeeded", 3)]
        [TestCase("AcceptChangeCommand.cs", "AcceptChangeCommand", "Cancelled", 4)]
        public void GuardedCommands_HaveNoMemberButExecute(string file, string className, string lastResult, int closingBraces)
        {
            var code = Code(file);

            Assert.That(Regex.Matches(code, @"(?<![\w.])" + className + @"\s*\(").Count, Is.EqualTo(0), "no instance, static or primary constructor, no destructor");
            Assert.That(Regex.Matches(code, @"\bclass\b").Count, Is.EqualTo(1), "one type in the file");
            Assert.That(Regex.Matches(code, @"\bpartial\b").Count, Is.EqualTo(0), "no partial declaration to add members from elsewhere");

            var head = @"\bpublic\s+class\s+" + className + @"\s*:\s*IExternalCommand\s*\{\s*" + ExecuteEntry;
            Assert.That(Regex.Matches(code, head).Count, Is.EqualTo(1), "nothing (field, property, constructor) between the class brace and Execute");

            var tail = @"return\s+Result\." + lastResult + @";\s*" + string.Concat(Enumerable.Repeat(@"\}\s*", closingBraces)) + @"\z";
            Assert.That(Regex.Matches(code, tail).Count, Is.EqualTo(1), "nothing after Execute but the closing braces of method, class and namespace");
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
    /// interpolated holes). Verbatim strings are read in all three spellings (<c>@"</c>, <c>$@"</c>, <c>@$"</c>);
    /// the plain branch already covers <c>$"</c>.
    /// </summary>
    internal static class ShimCode
    {
        private static readonly Regex Tokens = new Regex(
            @"(?:\$@|@\$|@)""(?:""""|[^""])*""|""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\])'|//[^\r\n]*|/\*.*?\*/",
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
