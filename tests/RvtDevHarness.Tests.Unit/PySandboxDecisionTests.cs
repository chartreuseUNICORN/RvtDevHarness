using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="PySandboxDecision"/> (WP-1.5b, link-compiled): the whole keep/rollback
    /// decision for a Python run, the request's <c>tx</c> parse, the op shape check, the host-response parse and
    /// the kernel-key merge. <c>PySandbox.Run</c> itself (groups, events, closing documents) is Revit-bound and is
    /// NOT covered here; it is covered by the shim builds, the structural greps and the H1 live checks.
    /// </summary>
    [TestFixture]
    public class PySandboxDecisionTests
    {
        private static PyDecisionInput Good(long epoch = 7) =>
            new PyDecisionInput(keepRequested: true, gateOpenAtStart: true, gateOpenAtEnd: true,
                                epochAtStart: epoch, epochAtEnd: epoch, railsTampered: false, hostFailed: false);

        // ---- Decide ------------------------------------------------------------------------------------

        [Test]
        public void Decide_AllConditionsHold_Keeps()
        {
            Assert.That(PySandboxDecision.Decide(Good()), Is.EqualTo(PyVerdict.Keep));
        }

        [TestCase("not-requested")]
        [TestCase("closed-at-start")]
        [TestCase("closed-at-end")]
        [TestCase("epoch+1")]
        [TestCase("tampered")]
        [TestCase("host-failed")]
        public void Decide_EachSingleFailure_Rollbacks(string failure)
        {
            var input = failure switch
            {
                "not-requested" => new PyDecisionInput(false, true, true, 7, 7, false, false),
                "closed-at-start" => new PyDecisionInput(true, false, true, 7, 7, false, false),
                "closed-at-end" => new PyDecisionInput(true, true, false, 7, 7, false, false),
                "epoch+1" => new PyDecisionInput(true, true, true, 7, 8, false, false),
                "tampered" => new PyDecisionInput(true, true, true, 7, 7, true, false),
                "host-failed" => new PyDecisionInput(true, true, true, 7, 7, false, true),
                _ => throw new ArgumentOutOfRangeException(nameof(failure)),
            };

            Assert.That(PySandboxDecision.Decide(input), Is.EqualTo(PyVerdict.Rollback));
        }

        [Test]
        public void Decide_ExhaustiveTruthTable_KeepsOnlyWhenAllGood()
        {
            var keeps = 0;
            for (var mask = 0; mask < 64; mask++)
            {
                var keepRequested = (mask & 1) != 0;
                var openAtStart = (mask & 2) != 0;
                var openAtEnd = (mask & 4) != 0;
                var epochEqual = (mask & 8) != 0;
                var notTampered = (mask & 16) != 0;
                var hostOk = (mask & 32) != 0;

                var input = new PyDecisionInput(keepRequested, openAtStart, openAtEnd,
                                                epochAtStart: 41, epochAtEnd: epochEqual ? 41 : 42,
                                                railsTampered: !notTampered, hostFailed: !hostOk);
                var expected = mask == 63 ? PyVerdict.Keep : PyVerdict.Rollback;

                Assert.That(PySandboxDecision.Decide(input), Is.EqualTo(expected), "mask " + mask);
                if (PySandboxDecision.Decide(input) == PyVerdict.Keep)
                {
                    keeps++;
                }
            }

            Assert.That(keeps, Is.EqualTo(1));
        }

        [TestCase(0L)]
        [TestCase(1L)]
        public void Decide_GateClosedAtStart_OpenedDuringRun_NeverKeeps(long epochDelta)
        {
            // The host (or anything it ran) opened the gate after the start state was captured. The start
            // state wins whatever the end state and the epoch say: the host cannot upgrade itself.
            var input = new PyDecisionInput(keepRequested: true, gateOpenAtStart: false, gateOpenAtEnd: true,
                                            epochAtStart: 3, epochAtEnd: 3 + epochDelta,
                                            railsTampered: false, hostFailed: false);

            Assert.That(PySandboxDecision.Decide(input), Is.EqualTo(PyVerdict.Rollback));
        }

        [Test]
        public void Decide_DefaultInput_AndDefaultVerdict_AreRollback()
        {
            Assert.That(PySandboxDecision.Decide(default(PyDecisionInput)), Is.EqualTo(PyVerdict.Rollback));
            Assert.That(default(PyVerdict), Is.EqualTo(PyVerdict.Rollback));
        }

        [Test]
        public void Decide_EpochRewound_Rollbacks()
        {
            Assert.That(PySandboxDecision.Decide(new PyDecisionInput(true, true, true, 9, 8, false, false)),
                        Is.EqualTo(PyVerdict.Rollback));
        }

        // ---- Reason ------------------------------------------------------------------------------------

        [Test]
        public void Reason_PrecedenceOrder_AndKeep()
        {
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(false, false, false, 1, 2, true, true)),
                        Is.EqualTo("tx-not-requested"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, false, false, 1, 2, true, true)),
                        Is.EqualTo("gate-closed-at-start"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, true, false, 1, 2, true, true)),
                        Is.EqualTo("gate-closed-at-end"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, true, true, 1, 2, true, true)),
                        Is.EqualTo("epoch-changed"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, true, true, 2, 2, true, true)),
                        Is.EqualTo("rails-tampered"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, true, true, 2, 2, false, true)),
                        Is.EqualTo("host-failed"));
            Assert.That(PySandboxDecision.Reason(new PyDecisionInput(true, true, true, 2, 2, false, false)),
                        Is.EqualTo("keep"));
        }

        [Test]
        public void Reason_IsKeep_ExactlyWhenDecideKeeps()
        {
            for (var mask = 0; mask < 64; mask++)
            {
                var input = new PyDecisionInput((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0,
                                                5, (mask & 8) != 0 ? 5 : 6, (mask & 16) == 0, (mask & 32) == 0);
                Assert.That(PySandboxDecision.Reason(input) == "keep",
                            Is.EqualTo(PySandboxDecision.Decide(input) == PyVerdict.Keep), "mask " + mask);
            }
        }

        // ---- ParseKeep ---------------------------------------------------------------------------------

        [TestCase("{\"tx\":\"keep\"}", ExpectedResult = true)]
        [TestCase(" { \"tx\" : \"keep\" , \"other\" : [1, 2] } ", ExpectedResult = true)]
        [TestCase("{\"tx\":\"Keep\"}", ExpectedResult = false)]
        [TestCase("{\"tx\":\"KEEP\"}", ExpectedResult = false)]
        [TestCase("{\"tx\":\" keep\"}", ExpectedResult = false)]
        [TestCase("{\"tx\":\"keep \"}", ExpectedResult = false)]
        [TestCase("{\"tx\":true}", ExpectedResult = false)]
        [TestCase("{\"tx\":[\"keep\"]}", ExpectedResult = false)]
        [TestCase("{\"tx\":{\"tx\":\"keep\"}}", ExpectedResult = false)]
        [TestCase("{\"tx\":\"rollback\"}", ExpectedResult = false)]
        [TestCase("{\"tx\":null}", ExpectedResult = false)]
        [TestCase("{\"tx\":1}", ExpectedResult = false)]
        [TestCase("{\"TX\":\"keep\"}", ExpectedResult = false)]
        [TestCase("{\"nested\":{\"tx\":\"keep\"}}", ExpectedResult = false)]
        [TestCase("{}", ExpectedResult = false)]
        [TestCase("[]", ExpectedResult = false)]
        [TestCase("[{\"tx\":\"keep\"}]", ExpectedResult = false)]
        [TestCase("\"keep\"", ExpectedResult = false)]
        [TestCase("null", ExpectedResult = false)]
        [TestCase("", ExpectedResult = false)]
        [TestCase(null, ExpectedResult = false)]
        [TestCase("{bad", ExpectedResult = false)]
        [TestCase("{\"tx\":\"keep\"} trailing", ExpectedResult = false)]
        public bool ParseKeep_OnlyTheExactWireValueKeeps(string? json)
        {
            return PySandboxDecision.ParseKeep(json);
        }

        [Test]
        public void ParseKeep_NestingDeeperThan64_IsFalse_ButJustUnderTheCapStillParses()
        {
            // Object = depth 1, so 64 arrays make 65 levels (refused by JsonCodec) and 63 make 64 (accepted).
            var tooDeep = "{\"tx\":\"keep\",\"a\":" + new string('[', 64) + new string(']', 64) + "}";
            var atCap = "{\"tx\":\"keep\",\"a\":" + new string('[', 63) + new string(']', 63) + "}";

            Assert.That(PySandboxDecision.ParseKeep(tooDeep), Is.False);
            Assert.That(PySandboxDecision.ParseKeep(atCap), Is.True);
        }

        [Test]
        public void ParseKeep_OneMegabyteStringValue_IsFalse()
        {
            var json = "{\"tx\":\"" + new string('k', 1 << 20) + "\"}";
            Assert.That(PySandboxDecision.ParseKeep(json), Is.False);
        }

        // ---- IsSafeOp ----------------------------------------------------------------------------------

        [TestCase("py.eval", ExpectedResult = true)]
        [TestCase("py.run-tests", ExpectedResult = true)]
        [TestCase("a", ExpectedResult = true)]
        [TestCase("0.9-z", ExpectedResult = true)]
        [TestCase(null, ExpectedResult = false)]
        [TestCase("", ExpectedResult = false)]
        [TestCase("Py.eval", ExpectedResult = false)]
        [TestCase("py eval", ExpectedResult = false)]
        [TestCase("py_eval", ExpectedResult = false)]
        [TestCase("py.eval\n", ExpectedResult = false)]
        [TestCase("py/eval", ExpectedResult = false)]
        [TestCase("\u00e9", ExpectedResult = false)]
        [TestCase("py.\u2028eval", ExpectedResult = false)]
        public bool IsSafeOp_ShapeCheck(string? op)
        {
            return PySandboxDecision.IsSafeOp(op);
        }

        [Test]
        public void IsSafeOp_LengthBounds_1To64()
        {
            Assert.That(PySandboxDecision.IsSafeOp(new string('a', 64)), Is.True);
            Assert.That(PySandboxDecision.IsSafeOp(new string('a', 65)), Is.False);
        }

        // ---- TryParseHostObject ------------------------------------------------------------------------

        [Test]
        public void TryParseHostObject_Object_ReturnsTheDictionary()
        {
            var dict = PySandboxDecision.TryParseHostObject("{\"a\":1,\"b\":[true,\"s\"]}");

            Assert.That(dict, Is.Not.Null);
            Assert.That(dict!["a"], Is.EqualTo(1L));
            Assert.That(dict.ContainsKey("b"), Is.True);
        }

        [TestCase("[]")]
        [TestCase("\"s\"")]
        [TestCase("null")]
        [TestCase(null)]
        [TestCase("")]
        [TestCase("{bad")]
        [TestCase("{\"a\":1e999}")]
        public void TryParseHostObject_NotASerializableObject_ReturnsNull(string? json)
        {
            Assert.That(PySandboxDecision.TryParseHostObject(json), Is.Null);
        }

        // ---- Merge -------------------------------------------------------------------------------------

        private static Dictionary<string, object?> Host(string json) =>
            PySandboxDecision.TryParseHostObject(json) ?? throw new InvalidOperationException("bad fixture");

        private static Dictionary<string, object?> ParseObject(string json) =>
            (Dictionary<string, object?>)JsonCodec.Parse(json)!;

        [Test]
        public void Merge_KernelKeysOverwriteHostKeys()
        {
            var host = Host("{\"kept\":true,\"tx_count\":99,\"x\":1}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 3, new[] { "t1" }, new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            Assert.That(merged["kept"], Is.EqualTo(false));
            Assert.That(merged["tx_count"], Is.EqualTo(3L));
            Assert.That(merged["x"], Is.EqualTo(1L));
        }

        [Test]
        public void Merge_HostCannotForgeAnyKernelKey()
        {
            var host = Host("{\"kept\":true,\"tx_count\":99,\"txNames\":[\"forged\"],\"delta\":\"forged\"," +
                            "\"openedDocs\":\"forged\",\"deltaTruncated\":true}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 0, new string[0], new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            Assert.That(merged["kept"], Is.EqualTo(false));
            Assert.That(merged["tx_count"], Is.EqualTo(0L));
            Assert.That((List<object?>)merged["txNames"]!, Is.Empty);
            Assert.That((List<object?>)merged["delta"]!, Is.Empty);
            Assert.That((List<object?>)merged["openedDocs"]!, Is.Empty);
            Assert.That(merged.ContainsKey("deltaTruncated"), Is.False);
        }

        [Test]
        public void Merge_ContainsExactlyTheFiveKeysPlusHostKeys()
        {
            var host = Host("{\"a\":1,\"b\":\"s\"}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 1, new[] { "t" },
                                                             new[] { new PyDocDelta("D", new[] { 1L }, null, null) },
                                                             new[] { new PyOpenedDoc("O", true) }, kept: true));

            Assert.That(merged.Keys.OrderBy(k => k, StringComparer.Ordinal),
                        Is.EqualTo(new[] { "a", "b", "delta", "kept", "openedDocs", "txNames", "tx_count" }));
        }

        [Test]
        public void Merge_Output_RoundTripsThroughJsonCodecParse()
        {
            var host = Host("{\"result\":{\"n\":2},\"note\":\"hi \\\"there\\\"\"}");
            var delta = new[]
            {
                new PyDocDelta("Model A.rvt", new[] { 1L, 5000000000L }, new[] { 2L }, new[] { 3L, 4L }),
                new PyDocDelta("Family \"B\"", new long[0], new long[0], new long[0]),
            };
            var opened = new[] { new PyOpenedDoc("Other.rvt", true), new PyOpenedDoc("Active.rvt", false) };

            var text = PySandboxDecision.Merge(host, 2, new[] { "Create wall", "Set mark" }, delta, opened, kept: true);
            var merged = ParseObject(text);

            Assert.That(merged["tx_count"], Is.EqualTo(2L));
            Assert.That((List<object?>)merged["txNames"]!, Is.EqualTo(new object?[] { "Create wall", "Set mark" }));
            Assert.That(merged["kept"], Is.EqualTo(true));
            Assert.That(((Dictionary<string, object?>)merged["result"]!)["n"], Is.EqualTo(2L));
            Assert.That(merged["note"], Is.EqualTo("hi \"there\""));

            var deltas = (List<object?>)merged["delta"]!;
            Assert.That(deltas, Has.Count.EqualTo(2));
            var first = (Dictionary<string, object?>)deltas[0]!;
            Assert.That(first["doc"], Is.EqualTo("Model A.rvt"));
            Assert.That((List<object?>)first["added"]!, Is.EqualTo(new object?[] { 1L, 5000000000L }));
            Assert.That((List<object?>)first["modified"]!, Is.EqualTo(new object?[] { 2L }));
            Assert.That((List<object?>)first["deleted"]!, Is.EqualTo(new object?[] { 3L, 4L }));
            Assert.That(((Dictionary<string, object?>)deltas[1]!)["doc"], Is.EqualTo("Family \"B\""));

            var openedDocs = (List<object?>)merged["openedDocs"]!;
            Assert.That(openedDocs, Has.Count.EqualTo(2));
            Assert.That(((Dictionary<string, object?>)openedDocs[0]!)["title"], Is.EqualTo("Other.rvt"));
            Assert.That(((Dictionary<string, object?>)openedDocs[0]!)["closed"], Is.EqualTo(true));
            Assert.That(((Dictionary<string, object?>)openedDocs[1]!)["closed"], Is.EqualTo(false));

            // Re-serialising the parsed value is stable (the output is canonical codec text).
            Assert.That(JsonCodec.Serialize(merged), Is.EqualTo(text));
        }

        [Test]
        public void Merge_DeltaListCappedAt10000_SetsDeltaTruncated()
        {
            var many = Enumerable.Range(1, PySandboxDecision.MaxIdsPerList + 1).Select(i => (long)i).ToArray();

            var merged = ParseObject(PySandboxDecision.Merge(Host("{}"), 1, new string[0],
                                                             new[] { new PyDocDelta("D", new long[0], many, new long[0]) },
                                                             new PyOpenedDoc[0], kept: false));

            var doc = (Dictionary<string, object?>)((List<object?>)merged["delta"]!)[0]!;
            Assert.That((List<object?>)doc["modified"]!, Has.Count.EqualTo(PySandboxDecision.MaxIdsPerList));
            Assert.That(merged["deltaTruncated"], Is.EqualTo(true));
        }

        [Test]
        public void Merge_NoTruncation_OmitsDeltaTruncated()
        {
            var exactlyCap = Enumerable.Range(1, PySandboxDecision.MaxIdsPerList).Select(i => (long)i).ToArray();

            var merged = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, new string[0],
                                                             new[] { new PyDocDelta("D", exactlyCap, exactlyCap, exactlyCap) },
                                                             new PyOpenedDoc[0], kept: false));

            Assert.That(merged.ContainsKey("deltaTruncated"), Is.False);
            var doc = (Dictionary<string, object?>)((List<object?>)merged["delta"]!)[0]!;
            Assert.That((List<object?>)doc["added"]!, Has.Count.EqualTo(PySandboxDecision.MaxIdsPerList));
        }

        [Test]
        public void Merge_NullListsAndItems_AreTreatedAsEmpty()
        {
            var merged = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, null!, new PyDocDelta[] { null! },
                                                             null!, kept: false));

            Assert.That((List<object?>)merged["txNames"]!, Is.Empty);
            Assert.That((List<object?>)merged["delta"]!, Is.Empty);
            Assert.That((List<object?>)merged["openedDocs"]!, Is.Empty);
            Assert.That(merged["kept"], Is.EqualTo(false));
        }

        // ---- WP-1.11a: Merge, case-insensitive kernel keys, txNames cap ---------------------------------

        [TestCase("Kept", "kept", true)]
        [TestCase("KEPT", "kept", true)]
        [TestCase("Tx_Count", "tx_count", true)]
        [TestCase("TXNAMES", "txNames", true)]
        [TestCase("txnames", "txNames", true)]
        [TestCase("Delta", "delta", true)]
        [TestCase("OPENEDDOCS", "openedDocs", true)]
        [TestCase("deltaTruncated", "deltaTruncated", false)]
        [TestCase("DELTATRUNCATED", "deltaTruncated", false)]
        [TestCase("DeltaTruncated", "deltaTruncated", false)]
        [TestCase("TxNamesTruncated", "txNamesTruncated", false)]
        [TestCase("txnamestruncated", "txNamesTruncated", false)]
        public void Merge_CaseVariantsOfEveryKernelKey_AreRemoved(string variant, string kernel, bool alwaysWritten)
        {
            var host = Host("{\"" + variant + "\":true,\"a\":1}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 0, new string[0], new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            var matches = merged.Keys.Where(k => string.Equals(k, kernel, StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.That(matches, Has.Count.EqualTo(alwaysWritten ? 1 : 0), string.Join(",", matches));
            Assert.That(matches, Is.All.EqualTo(kernel), "only the kernel spelling may remain");
            Assert.That(merged["kept"], Is.EqualTo(false));
            Assert.That(merged["a"], Is.EqualTo(1L));
        }

        [Test]
        public void Merge_AuditProbe_KeptAndKeptVariantTogether_NeverForgesKept()
        {
            var host = Host("{\"kept\":false,\"Kept\":true,\"KEPT\":true}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 0, new string[0], new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            Assert.That(merged.Keys.Where(k => string.Equals(k, "kept", StringComparison.OrdinalIgnoreCase)),
                        Is.EqualTo(new[] { "kept" }));
            Assert.That(merged["kept"], Is.EqualTo(false));
        }

        [Test]
        public void Merge_NonKernelHostKeys_Survive()
        {
            var host = Host("{\"a\":1,\"type\":\"t\",\"code\":\"c\",\"Message\":\"m\"}");

            var merged = ParseObject(PySandboxDecision.Merge(host, 0, new string[0], new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            Assert.That(merged["a"], Is.EqualTo(1L));
            Assert.That(merged["type"], Is.EqualTo("t"));
            Assert.That(merged["code"], Is.EqualTo("c"));
            Assert.That(merged["Message"], Is.EqualTo("m"));
        }

        [Test]
        public void Merge_TxNames_DedupedAndCapped_SetsTxNamesTruncated()
        {
            var names = new List<string>();
            for (var i = 0; i < 1500; i++)
            {
                names.Add("name-" + i);
                names.Add("name-0"); // duplicate noise
            }

            var merged = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, names, new PyDocDelta[0],
                                                             new PyOpenedDoc[0], kept: false));

            var list = (List<object?>)merged["txNames"]!;
            Assert.That(list, Has.Count.EqualTo(PySandboxDecision.MaxTxNames));
            Assert.That(PySandboxDecision.MaxTxNames, Is.EqualTo(1000));
            Assert.That(list[0], Is.EqualTo("name-0"));
            Assert.That(list[999], Is.EqualTo("name-999"));
            Assert.That(merged["txNamesTruncated"], Is.EqualTo(true));
        }

        [Test]
        public void Merge_TxNames_ExactlyCapDistinct_OrDuplicatesAlone_LeaveKeyAbsent()
        {
            var exactly = Enumerable.Range(0, PySandboxDecision.MaxTxNames).Select(i => "n" + i).ToList();
            var withDuplicates = exactly.Concat(exactly).ToList();

            var a = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, exactly, new PyDocDelta[0], new PyOpenedDoc[0], kept: false));
            var b = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, withDuplicates, new PyDocDelta[0], new PyOpenedDoc[0], kept: false));
            var c = ParseObject(PySandboxDecision.Merge(Host("{}"), 0, new[] { "x", "x", "x" }, new PyDocDelta[0], new PyOpenedDoc[0], kept: false));

            Assert.That(((List<object?>)a["txNames"]!), Has.Count.EqualTo(PySandboxDecision.MaxTxNames));
            Assert.That(a.ContainsKey("txNamesTruncated"), Is.False);
            Assert.That(((List<object?>)b["txNames"]!), Has.Count.EqualTo(PySandboxDecision.MaxTxNames));
            Assert.That(b.ContainsKey("txNamesTruncated"), Is.False);
            Assert.That(((List<object?>)c["txNames"]!), Is.EqualTo(new object?[] { "x" }));
            Assert.That(c.ContainsKey("txNamesTruncated"), Is.False);
        }

        [Test]
        public void Merge_TxNamesTruncatedParameter_SetsKey()
        {
            var set = ParseObject(PySandboxDecision.Merge(Host("{}"), 3, new[] { "a", "b", "c" }, new PyDocDelta[0],
                                                          new PyOpenedDoc[0], kept: false, txNamesTruncated: true));
            Assert.That(set["txNamesTruncated"], Is.EqualTo(true));

            var forged = ParseObject(PySandboxDecision.Merge(Host("{\"txNamesTruncated\":true}"), 3, new[] { "a", "b", "c" },
                                                             new PyDocDelta[0], new PyOpenedDoc[0], kept: false,
                                                             txNamesTruncated: false));
            Assert.That(forged.ContainsKey("txNamesTruncated"), Is.False);
        }

        // ---- WP-1.11a: PyTxNameSet ----------------------------------------------------------------------

        [Test]
        public void Add_DuplicateIsIgnored_AndNullEmptyIgnored()
        {
            var set = new PyTxNameSet();

            Assert.That(set.Add("Create wall"), Is.True);
            Assert.That(set.Add("Create wall"), Is.False);
            Assert.That(set.Add("create wall"), Is.True, "dedupe is ordinal");
            Assert.That(set.Add(null), Is.False);
            Assert.That(set.Add(string.Empty), Is.False);

            Assert.That(set.Names, Is.EqualTo(new[] { "Create wall", "create wall" }));
            Assert.That(set.Truncated, Is.False);
        }

        [Test]
        public void Add_StopsAtMaxTxNames_SetsTruncatedOnlyOnTheNewName()
        {
            var set = new PyTxNameSet();
            for (var i = 0; i < PySandboxDecision.MaxTxNames; i++)
            {
                Assert.That(set.Add("n" + i), Is.True);
            }

            Assert.That(set.Truncated, Is.False);
            Assert.That(set.Add("n0"), Is.False, "a duplicate at the cap is not a truncation");
            Assert.That(set.Truncated, Is.False);

            Assert.That(set.Add("one-too-many"), Is.False);
            Assert.That(set.Truncated, Is.True);
            Assert.That(set.Names, Has.Count.EqualTo(PySandboxDecision.MaxTxNames));
            Assert.That(set.Names, Does.Not.Contain("one-too-many"));
        }

        [Test]
        public void Add_TwentyThousandUniqueNames_FinishesQuickly()
        {
            var set = new PyTxNameSet();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 20000; i++)
            {
                set.Add("transaction name " + i);
            }

            sw.Stop();

            Assert.That(set.Names, Has.Count.EqualTo(PySandboxDecision.MaxTxNames));
            Assert.That(set.Truncated, Is.True);
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(2000));
        }

        // ---- WP-1.11a: PlanFinalize (M-A at the logic level) --------------------------------------------

        [Test]
        public void PlanFinalize_Rollback_NeverCallsPredicate_KeepFalse()
        {
            var calls = 0;

            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Rollback, 3, i => { calls++; return true; });

            Assert.That(plan.Keep, Is.False);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(-1));
            Assert.That(calls, Is.EqualTo(0));
        }

        [Test]
        public void PlanFinalize_Keep_AllStarted_KeepsEveryGroup()
        {
            var seen = new List<int>();

            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Keep, 3, i => { seen.Add(i); return true; });

            Assert.That(plan.Keep, Is.True);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(-1));
            Assert.That(seen, Is.EqualTo(new[] { 0, 1, 2 }));
        }

        [Test]
        public void PlanFinalize_Keep_ZeroGroups_Keeps()
        {
            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Keep, 0, i => false);

            Assert.That(plan.Keep, Is.True);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(-1));
        }

        [Test]
        public void PlanFinalize_Keep_FirstNotStarted_WithdrawsAndStops()
        {
            var calls = 0;

            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Keep, 3, i => { calls++; return i != 1; });

            Assert.That(plan.Keep, Is.False);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void PlanFinalize_Keep_PredicateThrows_FailsClosed()
        {
            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Keep, 3,
                                                      i => i == 0 ? true : throw new InvalidOperationException("boom"));

            Assert.That(plan.Keep, Is.False);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(1));
        }

        [Test]
        public void PlanFinalize_Keep_NullPredicate_FailsClosed()
        {
            var plan = PySandboxDecision.PlanFinalize(PyVerdict.Keep, 2, null!);

            Assert.That(plan.Keep, Is.False);
            Assert.That(plan.KeepFailedIndex, Is.EqualTo(0));
        }

        [Test]
        public void PlanFinalize_DefaultVerdict_IsRollback()
        {
            Assert.That(PySandboxDecision.PlanFinalize(default(PyVerdict), 2, _ => true).Keep, Is.False);
            Assert.That(default(PyFinalizePlan).Keep, Is.False);
        }

        // ---- WP-1.11a: SelectAnswer (M-B at the logic level) --------------------------------------------

        private static PyAnswer ReferenceAnswer(bool unconfirmed, bool keepFailed, bool tampered, bool hostFailed, bool hostThrew)
        {
            if (unconfirmed) return PyAnswer.Unconfirmed;
            if (keepFailed) return PyAnswer.KeepFailed;
            if (tampered) return PyAnswer.RailTamper;
            if (hostFailed)
            {
                return hostThrew ? PyAnswer.HostThrew : PyAnswer.HostNotObject;
            }

            return PyAnswer.Success;
        }

        [Test]
        public void SelectAnswer_Precedence_FullTruthTable()
        {
            for (var mask = 0; mask < 32; mask++)
            {
                bool unconfirmed = (mask & 1) != 0, keepFailed = (mask & 2) != 0, tampered = (mask & 4) != 0,
                     hostFailed = (mask & 8) != 0, hostThrew = (mask & 16) != 0;

                Assert.That(PySandboxDecision.SelectAnswer(unconfirmed, keepFailed, tampered, hostFailed, hostThrew),
                            Is.EqualTo(ReferenceAnswer(unconfirmed, keepFailed, tampered, hostFailed, hostThrew)),
                            "mask " + mask);
            }
        }

        [Test]
        public void SelectAnswer_Unconfirmed_BeatsRailTamper()
        {
            Assert.That(PySandboxDecision.SelectAnswer(true, false, true, false, false), Is.EqualTo(PyAnswer.Unconfirmed));
            Assert.That(PySandboxDecision.SelectAnswer(true, true, true, true, true), Is.EqualTo(PyAnswer.Unconfirmed));
        }

        [Test]
        public void SelectAnswer_KeepFailed_BeatsRailTamper()
        {
            Assert.That(PySandboxDecision.SelectAnswer(false, true, true, false, false), Is.EqualTo(PyAnswer.KeepFailed));
        }

        [Test]
        public void SelectAnswer_RailTamper_BeatsHostThrew()
        {
            Assert.That(PySandboxDecision.SelectAnswer(false, false, true, true, true), Is.EqualTo(PyAnswer.RailTamper));
        }

        [Test]
        public void SelectAnswer_HostThrew_OnlyWhenHostFailed()
        {
            Assert.That(PySandboxDecision.SelectAnswer(false, false, false, true, true), Is.EqualTo(PyAnswer.HostThrew));
            Assert.That(PySandboxDecision.SelectAnswer(false, false, false, false, true), Is.EqualTo(PyAnswer.Success));
        }

        [Test]
        public void SelectAnswer_HostFailedNoThrow_IsHostNotObject()
        {
            Assert.That(PySandboxDecision.SelectAnswer(false, false, false, true, false), Is.EqualTo(PyAnswer.HostNotObject));
        }

        [Test]
        public void SelectAnswer_AllFalse_IsSuccess()
        {
            Assert.That(PySandboxDecision.SelectAnswer(false, false, false, false, false), Is.EqualTo(PyAnswer.Success));
            Assert.That(default(PyAnswer), Is.EqualTo(PyAnswer.Success));
        }

        // ---- WP-1.11a: IsKept ---------------------------------------------------------------------------

        [Test]
        public void IsKept_TruthTable()
        {
            foreach (var verdict in new[] { PyVerdict.Keep, PyVerdict.Rollback })
            {
                foreach (var keepFailed in new[] { false, true })
                {
                    foreach (var unconfirmed in new[] { false, true })
                    {
                        var expected = verdict == PyVerdict.Keep && !keepFailed && !unconfirmed;
                        Assert.That(PySandboxDecision.IsKept(verdict, keepFailed, unconfirmed), Is.EqualTo(expected),
                                    verdict + "/" + keepFailed + "/" + unconfirmed);
                    }
                }
            }
        }

        [Test]
        public void IsKept_RollbackNeverKept()
        {
            Assert.That(PySandboxDecision.IsKept(PyVerdict.Rollback, false, false), Is.False);
            Assert.That(PySandboxDecision.IsKept(default(PyVerdict), false, false), Is.False);
            Assert.That(PySandboxDecision.IsKept(PyVerdict.Keep, false, false), Is.True);
        }

        // ---- WP-1.11a: SanitizeStack --------------------------------------------------------------------

        [Test]
        public void SanitizeStack_NullEmpty_Unchanged()
        {
            Assert.That(PySandboxDecision.SanitizeStack(null), Is.Null);
            Assert.That(PySandboxDecision.SanitizeStack(string.Empty), Is.EqualTo(string.Empty));
        }

        [Test]
        public void SanitizeStack_KeepsTabLfCr_MapsOtherControls()
        {
            var result = PySandboxDecision.SanitizeStack("a\tb\r\nc\u001bd\u0085e\u2028f\u007fg");

            Assert.That(result, Is.EqualTo("a\tb\r\nc d e f g"));
            Assert.That(PySandboxDecision.SanitizeStack("x\u2029y\u0000z\u009fw"), Is.EqualTo("x y z w"));
        }

        [Test]
        public void SanitizeStack_CutsAtMaxStackLength_AppendsEllipsis()
        {
            var result = PySandboxDecision.SanitizeStack(new string('s', PySandboxDecision.MaxStackLength + 3))!;

            Assert.That(PySandboxDecision.MaxStackLength, Is.EqualTo(8192));
            Assert.That(result.Length, Is.EqualTo(PySandboxDecision.MaxStackLength + 3));
            Assert.That(result, Does.EndWith("..."));
            Assert.That(result.Substring(0, PySandboxDecision.MaxStackLength), Is.EqualTo(new string('s', PySandboxDecision.MaxStackLength)));
        }

        [Test]
        public void SanitizeStack_ExactlyCap_Unchanged()
        {
            var text = new string('s', PySandboxDecision.MaxStackLength);

            Assert.That(PySandboxDecision.SanitizeStack(text), Is.EqualTo(text));
        }

        [Test]
        public void SanitizeStack_NeverSplitsSurrogatePair()
        {
            var text = new string('a', PySandboxDecision.MaxStackLength - 1) + "\U0001F600" + "tail";

            var result = PySandboxDecision.SanitizeStack(text)!;

            Assert.That(result, Does.EndWith("..."));
            var beforeEllipsis = result.Substring(0, result.Length - 3);
            Assert.That(char.IsHighSurrogate(beforeEllipsis[beforeEllipsis.Length - 1]), Is.False);
            Assert.That(beforeEllipsis, Is.EqualTo(new string('a', PySandboxDecision.MaxStackLength - 1)));
        }

        // ---- WP-1.11a: source pins on PySandbox.cs (M-A / M-B at the call site) --------------------------

        [Test]
        public void PySandbox_FinalizeWiring_IsPinned()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            Assert.That(RepoSource.Count(src, @"FinalizeGroups\(groups, groupTitles, verdict\)"), Is.EqualTo(1), "verdict-driven finalize");
            Assert.That(RepoSource.Count(src, @"FinalizeGroups\(groups, groupTitles, PyVerdict\.Rollback\)"), Is.EqualTo(1), "start-failure rollback");
            Assert.That(RepoSource.Count(src, @"FinalizeGroups\("), Is.EqualTo(3), "two calls and the definition");
            Assert.That(RepoSource.Count(src, @"PyVerdict\.Keep"), Is.EqualTo(1), "only the log expression names Keep");
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.PlanFinalize\(verdict, groups\.Count,"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.IsKept\(verdict, finalized\.KeepFailed != null, finalized\.Unconfirmed != null\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.SelectAnswer\(finalized\.Unconfirmed != null, finalized\.KeepFailed != null, railsTampered, hostFailed, hostEx != null\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.SanitizeStack\(SafeToString\(hostEx\)\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"\.Assimilate\(\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"\.Commit\(\)"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(src, @"txNames\.Contains"), Is.EqualTo(0));
        }

        // WP-1.11a amendment A1 (audit F1, F2): the plan's RESULT is consumed, and each case label is bound to its body.

        [Test]
        public void PySandbox_KeepResultAndAnswerCases_AreBoundToTheirBodies()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            // F1: `keep` is the plan's result, written exactly once, and the rollback branch reads it.
            Assert.That(RepoSource.Count(src, @"var keep = plan\.Keep;"), Is.EqualTo(1), "keep is the plan result");
            Assert.That(RepoSource.Count(src, @"\bkeep\s*=(?!=)"), Is.EqualTo(1), "only the declaration assigns keep (any spacing)");
            Assert.That(RepoSource.Count(src, @"\bkeep\s*[|&^]="), Is.EqualTo(0), "no compound assignment to keep");
            Assert.That(RepoSource.Count(src, @"if \(!keep\)"), Is.EqualTo(1), "the rollback branch reads keep");

            // Every code use of the identifier: string literals and // comments (which say "keep" in prose) are
            // blanked first, so the count is the declaration plus `if (!keep)` and nothing else (no ref/out/lambda use).
            var code = System.Text.RegularExpressions.Regex.Replace(src, @"""(?:[^""\\\r\n]|\\.)*""", @"""""");
            code = System.Text.RegularExpressions.Regex.Replace(code, @"//[^\r\n]*", string.Empty);
            Assert.That(RepoSource.Count(code, @"\bkeep\b"), Is.EqualTo(2), "declaration plus `if (!keep)` only");

            // F2: each case label is followed by its own body (not a bare break or a different return).
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.Unconfirmed:\s*return Error\(ErrorCodes\.Exception, UnconfirmedMessage\(finalized\.Unconfirmed!\), runId\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.KeepFailed:\s*return Error\(ErrorCodes\.Exception,\s*""python sandbox: keep was approved but assimilating '"""), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.RailTamper:\s*return Error\(RailTamper\.ErrorCode,\s*RailTamper\.Message\(label, null\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.HostThrew when hostEx != null:\s*\{\s*var typeName = RunScope\.Sanitize\(SafeTypeName\(hostEx\)\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.HostNotObject:\s*return Error\(ErrorCodes\.Exception,\s*""the Python host returned a response that is not a JSON object"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.Success:\s*break;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"default:\s*return Error\(ErrorCodes\.Exception, ""python sandbox: unexpected answer state"""), Is.EqualTo(1), "an unknown answer state is an error, never a fall-through");

            // The switch has exactly one `break;` (Success), so no other case can fall out of the switch.
            var start = src.IndexOf("switch (PySandboxDecision.SelectAnswer(", StringComparison.Ordinal);
            var end = src.IndexOf("default:", start, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThan(start));
            Assert.That(RepoSource.Count(src.Substring(start, end - start), @"break;"), Is.EqualTo(1), "only Success breaks");
        }
    }
}
