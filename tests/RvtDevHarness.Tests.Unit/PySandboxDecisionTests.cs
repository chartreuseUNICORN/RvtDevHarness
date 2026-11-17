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
        public void Decide_GateClosedMidRun_KeptClosedByTheRail_Rollbacks()
        {
            // Ribbon UI cleanup: the tamper rail KEEPS a gate closed during the run (less permissive) and reports it.
            // PySandbox reads the end state before the rail check, so the run arrives here as closed-at-end AND
            // tampered; either alone forces a rollback, and the reason is the gate.
            var input = new PyDecisionInput(keepRequested: true, gateOpenAtStart: true, gateOpenAtEnd: false,
                                            epochAtStart: 5, epochAtEnd: 5, railsTampered: true, hostFailed: false);

            Assert.That(PySandboxDecision.Decide(input), Is.EqualTo(PyVerdict.Rollback));
            Assert.That(PySandboxDecision.Reason(input), Is.EqualTo("gate-closed-at-end"));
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

            // WP-1.11b (N-A2): `keep` is never handed on by out/ref/in or as a first call argument. Checked on the RAW text.
            Assert.That(RepoSource.Count(src, @"\b(?:out|ref|in)\s+keep\b"), Is.EqualTo(0), "keep is never passed by out/ref/in");
            Assert.That(RepoSource.Count(src, @"\(\s*keep\s*,"), Is.EqualTo(0), "keep is never a first argument");

            // Every code use of the identifier: char literals, string literals and // comments (which say "keep" in
            // prose, or '"' as a char) are blanked first (char literals first, so a '"' cannot open a fake string),
            // so the count is the declaration plus `if (!keep)` and nothing else (no ref/out/lambda use).
            var code = System.Text.RegularExpressions.Regex.Replace(src, @"'(?:[^'\\\r\n]|\\.)'", "''");
            code = System.Text.RegularExpressions.Regex.Replace(code, @"""(?:[^""\\\r\n]|\\.)*""", @"""""");
            code = System.Text.RegularExpressions.Regex.Replace(code, @"//[^\r\n]*", string.Empty);
            Assert.That(RepoSource.Count(code, @"\bkeep\b"), Is.EqualTo(2), "declaration plus `if (!keep)` only");

            // F2: each case label is followed by its own body (not a bare break or a different return).
            // WP-1.11b amendments A1 (F3) and A2 (N-R3): the body gained the created-documents note; the
            // UnconfirmedMessage wording is unchanged.
            Assert.That(RepoSource.Count(src, @"case PyAnswer\.Unconfirmed:\s*return Error\(ErrorCodes\.Exception, UnconfirmedMessage\(finalized\.Unconfirmed!\) \+ createdNote, runId\);"), Is.EqualTo(1));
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

        // ---- WP-1.11b: PyCreatedDocSet<T> ---------------------------------------------------------------

        /// <summary>Models P14-6: every wrapper is a new object, but two wrappers of one document are Equal.</summary>
        private sealed class FakeDoc
        {
            internal FakeDoc(int id) { Id = id; }

            internal int Id { get; }

            public override bool Equals(object? obj) => obj is FakeDoc other && other.Id == Id;

            public override int GetHashCode() => Id;
        }

        [Test]
        public void Add_SameDocumentDifferentWrapper_CountsOnce()
        {
            var set = new PyCreatedDocSet<FakeDoc>();

            Assert.That(set.Add(new FakeDoc(1), "A"), Is.True);
            Assert.That(set.Add(new FakeDoc(1), "A again"), Is.False);

            Assert.That(set.Count, Is.EqualTo(1));
            Assert.That(set.Incomplete, Is.False);
            Assert.That(set.EventTitleAt(0), Is.EqualTo("A"), "the first sighting's title is kept");
        }

        [Test]
        public void Add_DistinctDocuments_AllTracked_NoCap()
        {
            var set = new PyCreatedDocSet<FakeDoc>();

            for (var i = 0; i < 500; i++)
            {
                Assert.That(set.Add(new FakeDoc(i), "t" + i), Is.True);
            }

            Assert.That(set.Count, Is.EqualTo(500));
            Assert.That(set.DocAt(499).Id, Is.EqualTo(499));
            Assert.That(PySandboxDecision.MaxCreatedDocsReported, Is.EqualTo(100));
            Assert.That(set.Incomplete, Is.False);
        }

        [Test]
        public void Add_Null_MarksIncomplete_AndIsNotTracked()
        {
            var set = new PyCreatedDocSet<FakeDoc>();

            Assert.That(set.Add(null, "x"), Is.False);

            Assert.That(set.Count, Is.EqualTo(0));
            Assert.That(set.Incomplete, Is.True);
        }

        [Test]
        public void MarkIncomplete_SetsFlag()
        {
            var set = new PyCreatedDocSet<FakeDoc>();
            Assert.That(set.Incomplete, Is.False);

            set.MarkIncomplete();

            Assert.That(set.Incomplete, Is.True);
        }

        [Test]
        public void EventTitleAt_ReturnsEventTitle()
        {
            var set = new PyCreatedDocSet<FakeDoc>();
            set.Add(new FakeDoc(1), "One.rvt");
            set.Add(new FakeDoc(2), null);

            Assert.That(set.EventTitleAt(0), Is.EqualTo("One.rvt"));
            Assert.That(set.EventTitleAt(1), Is.Null);
            Assert.That(set.DocAt(1).Id, Is.EqualTo(2));
        }

        /// <summary>A wrapper whose hash cannot be computed (amendment A1, N8).</summary>
        private sealed class UnhashableDoc
        {
            public override bool Equals(object? obj) => ReferenceEquals(this, obj);

            public override int GetHashCode() => throw new InvalidOperationException("unhashable");
        }

        [Test]
        public void Add_Unhashable_StillTracked_NoThrow_NotIncomplete()
        {
            var set = new PyCreatedDocSet<UnhashableDoc>();
            var doc = new UnhashableDoc();

            bool first = false, second = false;
            Assert.DoesNotThrow(() => first = set.Add(doc, "U1"));
            Assert.DoesNotThrow(() => second = set.Add(doc, "U2"));

            // It cannot be deduplicated, so it is tracked on every sighting: a second close of an invalid document
            // is AlreadyGone, which costs nothing. It is never dropped and never marks the set incomplete.
            Assert.That(first, Is.True);
            Assert.That(second, Is.True);
            Assert.That(set.Count, Is.EqualTo(2));
            Assert.That(set.DocAt(0), Is.SameAs(doc));
            Assert.That(set.DocAt(1), Is.SameAs(doc));
            Assert.That(set.EventTitleAt(0), Is.EqualTo("U1"));
            Assert.That(set.EventTitleAt(1), Is.EqualTo("U2"));
            Assert.That(set.Incomplete, Is.False);
        }

        // ---- WP-1.11b: DecideCreated ---------------------------------------------------------------------

        private static PyCreatedAction ReferenceCreatedAction(bool kept, bool knownInvalid, bool activeOrUnknown)
        {
            if (knownInvalid) return PyCreatedAction.AlreadyGone;
            if (kept) return PyCreatedAction.KeepOpen;
            if (activeOrUnknown) return PyCreatedAction.LeaveOpen;
            return PyCreatedAction.Close;
        }

        [Test]
        public void DecideCreated_FullTruthTable()
        {
            for (var mask = 0; mask < 8; mask++)
            {
                bool kept = (mask & 1) != 0, invalid = (mask & 2) != 0, active = (mask & 4) != 0;

                Assert.That(PySandboxDecision.DecideCreated(kept, invalid, active),
                            Is.EqualTo(ReferenceCreatedAction(kept, invalid, active)), "mask " + mask);
            }
        }

        [Test]
        public void Invalid_BeatsKept()
        {
            Assert.That(PySandboxDecision.DecideCreated(true, true, true), Is.EqualTo(PyCreatedAction.AlreadyGone));
            Assert.That(PySandboxDecision.DecideCreated(true, true, false), Is.EqualTo(PyCreatedAction.AlreadyGone));
        }

        [Test]
        public void Kept_NeverCloses()
        {
            Assert.That(PySandboxDecision.DecideCreated(true, false, false), Is.EqualTo(PyCreatedAction.KeepOpen));
            Assert.That(PySandboxDecision.DecideCreated(true, false, true), Is.EqualTo(PyCreatedAction.KeepOpen));
        }

        [Test]
        public void ActiveOrUnknown_NeverCloses_WhenNotKept()
        {
            Assert.That(PySandboxDecision.DecideCreated(false, false, true), Is.EqualTo(PyCreatedAction.LeaveOpen));
        }

        [Test]
        public void Rollback_NotActive_Closes()
        {
            Assert.That(PySandboxDecision.DecideCreated(false, false, false), Is.EqualTo(PyCreatedAction.Close));
        }

        [Test]
        public void Default_IsLeaveOpen()
        {
            Assert.That(default(PyCreatedAction), Is.EqualTo(PyCreatedAction.LeaveOpen));
            Assert.That(default(PyCreatedState), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        // ---- WP-1.11b: CreatedOutcome ---------------------------------------------------------------------

        [Test]
        public void Close_ConfirmedOnlyWhenReturnedTrueNotThrewAndInvalidAfter()
        {
            for (var mask = 0; mask < 8; mask++)
            {
                bool returned = (mask & 1) != 0, threw = (mask & 2) != 0, stillValid = (mask & 4) != 0;
                var expected = returned && !threw && !stillValid ? PyCreatedState.Closed : PyCreatedState.LeftOpen;

                Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.Close, returned, threw, stillValid),
                            Is.EqualTo(expected), "mask " + mask);
            }
        }

        [Test]
        public void CloseReturnsFalse_IsLeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.Close, false, false, false), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        [Test]
        public void CloseThrew_IsLeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.Close, true, true, false), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        [Test]
        public void StillValidAfterClose_IsLeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.Close, true, false, true), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        [Test]
        public void AlreadyGone_Closed()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.AlreadyGone, false, true, true), Is.EqualTo(PyCreatedState.Closed));
        }

        [Test]
        public void KeepOpen_Kept()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.KeepOpen, false, true, true), Is.EqualTo(PyCreatedState.Kept));
        }

        [Test]
        public void LeaveOpen_LeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedOutcome(PyCreatedAction.LeaveOpen, true, false, false), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        [Test]
        public void UndefinedEnum_IsLeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedOutcome((PyCreatedAction)99, true, false, false), Is.EqualTo(PyCreatedState.LeftOpen));
        }

        // ---- WP-1.11b: PickTitle / StateWire ---------------------------------------------------------------

        [Test]
        public void CloseTitleWins()
        {
            Assert.That(PySandboxDecision.PickTitle("Fam.rfa", ""), Is.EqualTo("Fam.rfa"));
            Assert.That(PySandboxDecision.PickTitle("Fam.rfa", "Other"), Is.EqualTo("Fam.rfa"));
        }

        [Test]
        public void EventTitleFallback()
        {
            Assert.That(PySandboxDecision.PickTitle(null, "Project1"), Is.EqualTo("Project1"));
            Assert.That(PySandboxDecision.PickTitle("", "Project1"), Is.EqualTo("Project1"));
        }

        [Test]
        public void BothEmpty_Untitled()
        {
            Assert.That(PySandboxDecision.PickTitle(null, null), Is.EqualTo("(untitled document)"));
            Assert.That(PySandboxDecision.PickTitle("", ""), Is.EqualTo("(untitled document)"));
        }

        [Test]
        public void EditFamilyShape()
        {
            Assert.That(PySandboxDecision.PickTitle("Door.rfa", ""), Is.EqualTo("Door.rfa"));
        }

        [Test]
        public void StateWire_ThreeStrings_UndefinedIsLeftOpen()
        {
            Assert.That(PySandboxDecision.StateWire(PyCreatedState.Closed), Is.EqualTo("closed"));
            Assert.That(PySandboxDecision.StateWire(PyCreatedState.Kept), Is.EqualTo("kept"));
            Assert.That(PySandboxDecision.StateWire(PyCreatedState.LeftOpen), Is.EqualTo("leftOpen"));
            Assert.That(PySandboxDecision.StateWire((PyCreatedState)99), Is.EqualTo("leftOpen"));
        }

        // ---- WP-1.11b: Merge createdDocs ---------------------------------------------------------------------

        private static Dictionary<string, object?> MergeCreated(string hostJson, IList<PyCreatedDoc>? created, bool incomplete = false) =>
            ParseObject(PySandboxDecision.Merge(Host(hostJson), 0, new string[0], new PyDocDelta[0], new PyOpenedDoc[0],
                                                kept: false, txNamesTruncated: false, createdDocs: created,
                                                createdDocsIncomplete: incomplete));

        [Test]
        public void Merge_CreatedDocs_WrittenWithTitleAndState()
        {
            var merged = MergeCreated("{}", new[]
            {
                new PyCreatedDoc("A", PyCreatedState.Closed),
                new PyCreatedDoc("B", PyCreatedState.Kept),
                new PyCreatedDoc("C", PyCreatedState.LeftOpen),
            });

            var list = (List<object?>)merged["createdDocs"]!;
            Assert.That(list, Has.Count.EqualTo(3));
            var states = list.Select(o => (string)((Dictionary<string, object?>)o!)["state"]!).OrderBy(s => s, StringComparer.Ordinal).ToList();
            Assert.That(states, Is.EqualTo(new[] { "closed", "kept", "leftOpen" }));
            var byTitle = list.Cast<Dictionary<string, object?>>().ToDictionary(d => (string)d["title"]!, d => (string)d["state"]!);
            Assert.That(byTitle["A"], Is.EqualTo("closed"));
            Assert.That(byTitle["B"], Is.EqualTo("kept"));
            Assert.That(byTitle["C"], Is.EqualTo("leftOpen"));
            Assert.That(merged.ContainsKey("createdDocsTruncated"), Is.False);
            Assert.That(merged.ContainsKey("createdDocsIncomplete"), Is.False);
        }

        [Test]
        public void Merge_NoCreatedDocs_KeyAbsent()
        {
            Assert.That(MergeCreated("{}", null).ContainsKey("createdDocs"), Is.False);
            Assert.That(MergeCreated("{}", new List<PyCreatedDoc>()).ContainsKey("createdDocs"), Is.False);
            Assert.That(MergeCreated("{}", new PyCreatedDoc[] { null! }).ContainsKey("createdDocs"), Is.False);
        }

        [Test]
        public void Merge_CreatedDocs_NonClosedReportedFirst_CappedAtMax()
        {
            var many = new List<PyCreatedDoc>();
            for (var i = 0; i < 150; i++)
            {
                many.Add(new PyCreatedDoc("c" + i, PyCreatedState.Closed));
            }

            many.Add(new PyCreatedDoc("stuck", PyCreatedState.LeftOpen));

            var merged = MergeCreated("{}", many);

            var list = (List<object?>)merged["createdDocs"]!;
            Assert.That(list, Has.Count.EqualTo(PySandboxDecision.MaxCreatedDocsReported));
            Assert.That(((Dictionary<string, object?>)list[0]!)["title"], Is.EqualTo("stuck"));
            Assert.That(((Dictionary<string, object?>)list[0]!)["state"], Is.EqualTo("leftOpen"));
            Assert.That(merged["createdDocsTruncated"], Is.EqualTo(true));

            var exact = new List<PyCreatedDoc>();
            for (var i = 0; i < PySandboxDecision.MaxCreatedDocsReported; i++)
            {
                exact.Add(new PyCreatedDoc("c" + i, PyCreatedState.Closed));
            }

            var atCap = MergeCreated("{}", exact);
            Assert.That((List<object?>)atCap["createdDocs"]!, Has.Count.EqualTo(PySandboxDecision.MaxCreatedDocsReported));
            Assert.That(atCap.ContainsKey("createdDocsTruncated"), Is.False);
        }

        [Test]
        public void Merge_CreatedDocsIncomplete_ParameterSetsKey()
        {
            Assert.That(MergeCreated("{}", null, incomplete: true)["createdDocsIncomplete"], Is.EqualTo(true));
            Assert.That(MergeCreated("{}", null, incomplete: false).ContainsKey("createdDocsIncomplete"), Is.False);
            Assert.That(MergeCreated("{\"createdDocsIncomplete\":true}", null, incomplete: false).ContainsKey("createdDocsIncomplete"), Is.False);
        }

        [TestCase("CreatedDocs")]
        [TestCase("CREATEDDOCS")]
        [TestCase("createdDocs")]
        [TestCase("createdDocsTruncated")]
        [TestCase("CreatedDocsIncomplete")]
        public void Merge_CaseVariantsOfNewKernelKeys_AreRemoved(string variant)
        {
            var merged = MergeCreated("{\"" + variant + "\":[{\"title\":\"x\",\"state\":\"closed\"}]}", null);

            Assert.That(merged.Keys.Where(k => string.Equals(k, variant, StringComparison.OrdinalIgnoreCase)), Is.Empty,
                        "a host cannot forge " + variant);
        }

        // ---- WP-1.11b amendment A1 (N4): report order is left open, then kept, then closed ---------------------

        private static List<string> CreatedTitles(Dictionary<string, object?> merged) =>
            ((List<object?>)merged["createdDocs"]!).Select(o => (string)((Dictionary<string, object?>)o!)["title"]!).ToList();

        [Test]
        public void Merge_CreatedDocs_OrderIsLeftOpenThenKeptThenClosed_StableWithinEach()
        {
            var merged = MergeCreated("{}", new[]
            {
                new PyCreatedDoc("c1", PyCreatedState.Closed),
                new PyCreatedDoc("k1", PyCreatedState.Kept),
                new PyCreatedDoc("l1", PyCreatedState.LeftOpen),
                new PyCreatedDoc("c2", PyCreatedState.Closed),
                new PyCreatedDoc("k2", PyCreatedState.Kept),
                new PyCreatedDoc("u1", (PyCreatedState)99),
                new PyCreatedDoc("l2", PyCreatedState.LeftOpen),
            });

            Assert.That(CreatedTitles(merged), Is.EqualTo(new[] { "l1", "u1", "l2", "k1", "k2", "c1", "c2" }),
                        "an undefined state reports as leftOpen and ranks with it");
        }

        [Test]
        public void Merge_CreatedDocs_150KeptPlusOneLeftOpen_TheLeftOpenIsReported()
        {
            var many = new List<PyCreatedDoc>();
            for (var i = 0; i < 150; i++)
            {
                many.Add(new PyCreatedDoc("k" + i, PyCreatedState.Kept));
            }

            many.Add(new PyCreatedDoc("stuck", PyCreatedState.LeftOpen));

            var merged = MergeCreated("{}", many);

            var list = (List<object?>)merged["createdDocs"]!;
            Assert.That(list, Has.Count.EqualTo(PySandboxDecision.MaxCreatedDocsReported));
            Assert.That(((Dictionary<string, object?>)list[0]!)["title"], Is.EqualTo("stuck"));
            Assert.That(((Dictionary<string, object?>)list[0]!)["state"], Is.EqualTo("leftOpen"));
            Assert.That(((Dictionary<string, object?>)list[1]!)["state"], Is.EqualTo("kept"));
            Assert.That(merged["createdDocsTruncated"], Is.EqualTo(true));
        }

        [Test]
        public void Merge_CreatedDocs_KeptRankAheadOfClosed_UnderTheCap()
        {
            var many = new List<PyCreatedDoc>();
            for (var i = 0; i < 150; i++)
            {
                many.Add(new PyCreatedDoc("c" + i, PyCreatedState.Closed));
            }

            many.Add(new PyCreatedDoc("kept-one", PyCreatedState.Kept));

            var titles = CreatedTitles(MergeCreated("{}", many));

            Assert.That(titles[0], Is.EqualTo("kept-one"));
            Assert.That(titles, Has.Count.EqualTo(PySandboxDecision.MaxCreatedDocsReported));
        }

        // ---- WP-1.11b amendment A1 (F3): the error-answer note ----------------------------------------------------

        private const string NoteTail = " document(s) this run created are still open and unsaved; see the shim log.";

        [Test]
        public void CreatedLeftOpenNote_NoneLeftOpen_IsEmpty()
        {
            Assert.That(PySandboxDecision.CreatedLeftOpenNote(null), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.CreatedLeftOpenNote(new List<PyCreatedDoc>()), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.CreatedLeftOpenNote(new PyCreatedDoc[] { null! }), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.CreatedLeftOpenNote(new[]
            {
                new PyCreatedDoc("c", PyCreatedState.Closed),
                new PyCreatedDoc("k", PyCreatedState.Kept),
            }), Is.EqualTo(string.Empty));
        }

        [Test]
        public void CreatedLeftOpenNote_ExactText_CountsOnlyLeftOpen()
        {
            Assert.That(PySandboxDecision.CreatedLeftOpenNote(new[] { new PyCreatedDoc("l", PyCreatedState.LeftOpen) }),
                        Is.EqualTo(" 1 document(s) this run created are still open and unsaved; see the shim log."));

            Assert.That(PySandboxDecision.CreatedLeftOpenNote(new[]
            {
                new PyCreatedDoc("c", PyCreatedState.Closed),
                new PyCreatedDoc("l1", PyCreatedState.LeftOpen),
                null!,
                new PyCreatedDoc("k", PyCreatedState.Kept),
                new PyCreatedDoc("l2", PyCreatedState.LeftOpen),
                new PyCreatedDoc("u", (PyCreatedState)99),
            }), Is.EqualTo(" 3" + NoteTail), "two LeftOpen plus one undefined state (reported as leftOpen)");
        }

        [Test]
        public void CreatedLeftOpenNote_CountsTheFullList_NotTheReportCap()
        {
            var many = new List<PyCreatedDoc>();
            for (var i = 0; i < 150; i++)
            {
                many.Add(new PyCreatedDoc("l" + i, PyCreatedState.LeftOpen));
            }

            Assert.That(PySandboxDecision.CreatedLeftOpenNote(many), Is.EqualTo(" 150" + NoteTail));
        }

        // ---- WP-1.11b amendment A2 (re-audit N-R3): the incomplete-tracking note ---------------------------------

        private const string IncompleteNote = " A document this run created may not have been tracked; see the shim log.";

        [Test]
        public void CreatedIncompleteNote_ExactText_OnlyWhenIncomplete()
        {
            Assert.That(PySandboxDecision.CreatedIncompleteNote(true),
                        Is.EqualTo(" A document this run created may not have been tracked; see the shim log."));
            Assert.That(PySandboxDecision.CreatedIncompleteNote(false), Is.EqualTo(string.Empty));
        }

        [Test]
        public void CreatedErrorNote_IsLeftOpenNoteThenIncompleteNote()
        {
            var leftOpen = new[] { new PyCreatedDoc("l", PyCreatedState.LeftOpen), new PyCreatedDoc("k", PyCreatedState.Kept) };

            Assert.That(PySandboxDecision.CreatedErrorNote(null, false), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.CreatedErrorNote(new[] { new PyCreatedDoc("c", PyCreatedState.Closed) }, false), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.CreatedErrorNote(null, true), Is.EqualTo(IncompleteNote));
            Assert.That(PySandboxDecision.CreatedErrorNote(leftOpen, false), Is.EqualTo(" 1" + NoteTail));
            Assert.That(PySandboxDecision.CreatedErrorNote(leftOpen, true), Is.EqualTo(" 1" + NoteTail + IncompleteNote));
        }

        // ---- WP-1.11b amendment A2 (re-audit F2): a single created document is reported ---------------------------

        [Test]
        public void Merge_CreatedDocs_SingleEntry_IsReported()
        {
            var cases = new[]
            {
                new KeyValuePair<PyCreatedState, string>(PyCreatedState.LeftOpen, "leftOpen"),
                new KeyValuePair<PyCreatedState, string>(PyCreatedState.Kept, "kept"),
                new KeyValuePair<PyCreatedState, string>(PyCreatedState.Closed, "closed"),
            };

            foreach (var c in cases)
            {
                var merged = MergeCreated("{}", new[] { new PyCreatedDoc("only", c.Key) });

                Assert.That(merged.ContainsKey("createdDocs"), Is.True, c.Value);
                var list = (List<object?>)merged["createdDocs"]!;
                Assert.That(list, Has.Count.EqualTo(1), c.Value);
                Assert.That(((Dictionary<string, object?>)list[0]!)["title"], Is.EqualTo("only"), c.Value);
                Assert.That(((Dictionary<string, object?>)list[0]!)["state"], Is.EqualTo(c.Value));
                Assert.That(merged.ContainsKey("createdDocsTruncated"), Is.False, c.Value);
            }
        }

        // ---- WP-1.11b amendment A2 (re-audit F4): AnyMatches, the Equals-only open-at-start guard ----------------

        [Test]
        public void AnyMatches_NullOrEmpty_IsFalse()
        {
            Assert.That(PySandboxDecision.AnyMatches<FakeDoc>(null, d => true), Is.False);
            Assert.That(PySandboxDecision.AnyMatches(new List<FakeDoc>(), d => true), Is.False);
            Assert.That(PySandboxDecision.AnyMatches(new FakeDoc[] { null! }, d => true), Is.False, "a null item is never asked");
        }

        [Test]
        public void AnyMatches_FindsFirstMiddleAndLast_ByEqualsAcrossWrappers()
        {
            var atStart = new List<FakeDoc> { new FakeDoc(1), new FakeDoc(2), new FakeDoc(3) };

            Assert.That(PySandboxDecision.AnyMatches(atStart, s => s.Equals(new FakeDoc(1))), Is.True, "first");
            Assert.That(PySandboxDecision.AnyMatches(atStart, s => s.Equals(new FakeDoc(2))), Is.True, "middle");
            Assert.That(PySandboxDecision.AnyMatches(atStart, s => s.Equals(new FakeDoc(3))), Is.True, "last");
            Assert.That(PySandboxDecision.AnyMatches(atStart, s => s.Equals(new FakeDoc(4))), Is.False, "absent");
        }

        [Test]
        public void AnyMatches_AsksEveryItemInOrder_UntilTheFirstMatch()
        {
            var items = new List<FakeDoc> { new FakeDoc(1), null!, new FakeDoc(2), new FakeDoc(3), new FakeDoc(4) };

            var asked = new List<int>();
            Assert.That(PySandboxDecision.AnyMatches(items, s => { asked.Add(s.Id); return false; }), Is.False);
            Assert.That(asked, Is.EqualTo(new[] { 1, 2, 3, 4 }), "every non-null item, first to last, once");

            asked.Clear();
            Assert.That(PySandboxDecision.AnyMatches(items, s => { asked.Add(s.Id); return s.Id == 3; }), Is.True);
            Assert.That(asked, Is.EqualTo(new[] { 1, 2, 3 }), "stops at the first match");
        }

        [Test]
        public void AnyMatches_ThrowingPredicate_Propagates_NullPredicateThrows()
        {
            // CloseCreated's per-document catch then reports the document left open: the fail-closed outcome.
            Assert.Throws<InvalidOperationException>(() =>
                PySandboxDecision.AnyMatches(new[] { new FakeDoc(1) }, s => throw new InvalidOperationException("boom")));
            Assert.Throws<ArgumentNullException>(() => PySandboxDecision.AnyMatches(new[] { new FakeDoc(1) }, null!));
            Assert.Throws<ArgumentNullException>(() => PySandboxDecision.AnyMatches<FakeDoc>(null, null!));
        }

        // ---- WP-1.11b: source pins on PySandbox.cs -----------------------------------------------------------

        [Test]
        public void PySandbox_CreatedDocs_WiringIsPinned()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            Assert.That(RepoSource.Count(src, @"new PyCreatedDocSet<Document>\(\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"app\.DocumentCreated \+= createdHandler"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"app\.DocumentCreated -= createdHandler"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"created\.Add\(d, TitleOrNull\(d\)\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.DecideCreated\(kept, knownInvalid, activeOrUnknown\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.CreatedOutcome\(action, closeReturned, closeThrew, stillValid\)"), Is.EqualTo(1));
            // Amendment A1 (N1) added openAtStart to the call.
            Assert.That(RepoSource.Count(src, @"CloseCreated\(uiApp, created, openAtStart, kept\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.PickTitle\(TitleOrNull\(d\), created\.EventTitleAt\(k\)\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.Merge\(hostObj!, txCount, txNames\.Names, deltas, openedDocs, kept, txNames\.Truncated, createdDocs, created\.Incomplete\)"), Is.EqualTo(1));

            // Close() and Close(true) save: only the two Close(false) calls (opened + created) may exist.
            Assert.That(RepoSource.Count(src, @"\.Close\("), Is.EqualTo(2));
            Assert.That(RepoSource.Count(src, @"\.Close\(false\)"), Is.EqualTo(2));
        }

        // WP-1.11b amendment A1 (audit F2): the subscription, the handler and the single CloseCreated call are pinned
        // by how they are used, not only by their text.

        [Test]
        public void PySandbox_CreatedDocs_SubscriptionAndHandlerUseArePinned()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            // S1: the flag that drives the unsubscribe is set right after the subscribe, and the unsubscribe reads it.
            Assert.That(RepoSource.Count(src, @"app\.DocumentCreated \+= createdHandler;\s*createdSubscribed = true;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"\bcreatedSubscribed\s*=(?!=)"), Is.EqualTo(2), "declaration false, then true after the subscribe");
            Assert.That(RepoSource.Count(src, @"if \(createdSubscribed\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"if \(createdSubscribed\)\s*\{\s*try\s*\{\s*app\.DocumentCreated -= createdHandler;"), Is.EqualTo(1));

            // S3: the subscribed handler is OnCreated itself.
            Assert.That(RepoSource.Count(src, @"var createdHandler = new EventHandler<DocumentCreatedEventArgs>\(OnCreated\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"new EventHandler<DocumentCreatedEventArgs>\("), Is.EqualTo(1));

            // O1: exactly one call (plus the definition); its position after `var kept` is pinned by the order test.
            Assert.That(RepoSource.Count(src, @"\bCloseCreated\("), Is.EqualTo(2), "one call and the definition");

            // S4: both failure paths of the handler mark the set incomplete.
            Assert.That(RepoSource.Count(src, @"created\.MarkIncomplete\(\)"), Is.EqualTo(2));

            // S2: OnCreated filters nothing: its only early return is the null-document path, which marks the set.
            var start = src.IndexOf("void OnCreated(", StringComparison.Ordinal);
            var end = src.IndexOf("var changedHandler", start + 1, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThan(start));
            var handler = src.Substring(start, end - start);
            Assert.That(RepoSource.Count(handler, @"\breturn\b"), Is.EqualTo(1), "one early return");
            Assert.That(RepoSource.Count(handler, @"if \(d == null\)\s*\{\s*created\.MarkIncomplete\(\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(handler, @"\bif\b"), Is.EqualTo(1), "no other condition can skip a created document");
            Assert.That(RepoSource.Count(handler, @"created\.MarkIncomplete\(\)"), Is.EqualTo(2));
            Assert.That(RepoSource.Count(handler, @"created\.Add\("), Is.EqualTo(1));

            // Amendment A2 (re-audit F5): `d` is the event's document, assigned once, and the tracked value is that `d`.
            var handlerCode = StripLiteralsAndComments(handler);
            Assert.That(RepoSource.Count(handlerCode, @"var d = e\?\.Document;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(handlerCode, @"\bd\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(1), "only the declaration assigns d");
            Assert.That(RepoSource.Count(handlerCode, @"\b(?:out|ref|in)\s+d\b"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(handlerCode, @"created\.Add\(d, TitleOrNull\(d\)\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(handlerCode, @"\bd\b"), Is.EqualTo(4), "declaration, null check, Add and TitleOrNull");
        }

        // WP-1.11b amendments A1 (audit F3) and A2 (re-audit N-R3): every error answer after the created documents
        // were handled names how many are still open, and whether a creation may have gone untracked.

        [Test]
        public void PySandbox_ErrorAnswers_CarryTheCreatedNote()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var code = StripLiteralsAndComments(src);

            Assert.That(RepoSource.Count(src, @"var createdNote = PySandboxDecision\.CreatedErrorNote\(createdDocs, created\.Incomplete\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bcreatedNote\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(1), "assigned once, at its declaration");
            Assert.That(RepoSource.Count(src, @"\+ createdNote\b"), Is.EqualTo(7),
                        "Unconfirmed, KeepFailed, RailTamper, HostThrew, HostNotObject, default and the Merge failure");
            Assert.That(RepoSource.Count(code, @"\bcreatedNote\b"), Is.EqualTo(8), "the declaration plus seven uses");
            Assert.That(RepoSource.Count(src, @"PySandboxDecision\.Created(?:LeftOpen|Incomplete|Error)Note\("), Is.EqualTo(1), "the one combined note call");

            // The note is computed after the created documents were handled and before the answer is chosen.
            var closeCreated = src.IndexOf("CloseCreated(uiApp, created, openAtStart, kept)", StringComparison.Ordinal);
            var note = src.IndexOf("var createdNote", StringComparison.Ordinal);
            var answer = src.IndexOf("switch (PySandboxDecision.SelectAnswer(", StringComparison.Ordinal);
            Assert.That(closeCreated, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeCreated, Is.LessThan(note));
            Assert.That(note, Is.LessThan(answer));

            // Each error body in the answer switch carries it before its runId (the HostThrew body sets Message).
            var start = src.IndexOf("switch (PySandboxDecision.SelectAnswer(", StringComparison.Ordinal);
            var end = src.IndexOf("return new CoreResultResponse", start, StringComparison.Ordinal);
            Assert.That(end, Is.GreaterThan(start));
            var tail = src.Substring(start, end - start);
            Assert.That(RepoSource.Count(tail, @"\+ createdNote,\s*runId\)"), Is.EqualTo(6), "every Error(...) body: Unconfirmed, KeepFailed, RailTamper, HostNotObject, default and the Merge failure");
            Assert.That(RepoSource.Count(tail, @"""python sandbox: unexpected answer state"" \+ createdNote, runId\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(tail, @"retry once it finished\."" \+ createdNote,\s*Stack ="), Is.EqualTo(1));
        }

        // WP-1.11b amendment A2 (re-audit F3): the created-documents list flows unchanged from CloseCreated to the
        // log, the note and Merge. Counted on comment- and literal-stripped text.

        [Test]
        public void PySandbox_CreatedDocsFlow_IsNeverAlteredAfterCloseCreated()
        {
            var code = StripLiteralsAndComments(RepoSource.ReadShim("PySandbox.cs"));

            Assert.That(RepoSource.Count(code, @"var createdDocs = CloseCreated\(uiApp, created, openAtStart, kept\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bcreatedDocs\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(1), "assigned once, at its declaration");
            Assert.That(RepoSource.Count(code, @"\bcreatedDocs\.(?!Count\b)"), Is.EqualTo(0), "no member call (Clear, RemoveAll, Add, ...) other than Count");
            Assert.That(RepoSource.Count(code, @"\bcreatedDocs\.Count\b"), Is.EqualTo(1), "the log line");
            Assert.That(RepoSource.Count(code, @"\b(?:out|ref)\s+createdDocs\b"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"\bin\s+createdDocs\b"), Is.EqualTo(1), "only the foreach; never an `in` argument");
            Assert.That(RepoSource.Count(code, @"foreach \(var c in createdDocs\)"), Is.EqualTo(1), "the log counts");
            Assert.That(RepoSource.Count(code, @"PySandboxDecision\.CreatedErrorNote\(createdDocs, created\.Incomplete\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"txNames\.Truncated, createdDocs, created\.Incomplete\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bcreatedDocs\b"), Is.EqualTo(5), "declaration, log loop, log count, note, Merge");

            // The tracked set itself is created once and never replaced.
            Assert.That(RepoSource.Count(code, @"var created = new PyCreatedDocSet<Document>\(\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bcreated\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bcreated\.Incomplete\b"), Is.EqualTo(2), "the note and Merge");

            // `kept` is decided once and never reassigned anywhere in the file.
            Assert.That(RepoSource.Count(code, @"\bkept\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(1), "only `var kept = ...IsKept(...)`");
        }

        /// <summary>Blanks char literals, then string literals, then `//` comments (the 1.11a keep-pin recipe).</summary>
        private static string StripLiteralsAndComments(string src)
        {
            var code = System.Text.RegularExpressions.Regex.Replace(src, @"'(?:[^'\\\r\n]|\\.)'", "''");
            code = System.Text.RegularExpressions.Regex.Replace(code, @"""(?:[^""\\\r\n]|\\.)*""", @"""""");
            return System.Text.RegularExpressions.Regex.Replace(code, @"//[^\r\n]*", string.Empty);
        }

        [Test]
        public void PySandbox_CreatedDocs_OrderIsPinned()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            var finalize = src.IndexOf("FinalizeGroups(groups, groupTitles, verdict)", StringComparison.Ordinal);
            var closeOpened = src.IndexOf("CloseOpened(opened", StringComparison.Ordinal);
            var keptAt = src.IndexOf("var kept = PySandboxDecision.IsKept", StringComparison.Ordinal);
            var closeCreated = src.IndexOf("CloseCreated(uiApp, created, openAtStart, kept)", StringComparison.Ordinal);

            Assert.That(finalize, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeOpened, Is.GreaterThanOrEqualTo(0));
            Assert.That(keptAt, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeCreated, Is.GreaterThanOrEqualTo(0));
            Assert.That(finalize, Is.LessThan(keptAt), "groups end before the keep decision");
            Assert.That(closeOpened, Is.LessThan(keptAt), "opened documents are closed before the keep decision");
            Assert.That(keptAt, Is.LessThan(closeCreated), "created documents are decided only after the keep decision");
        }

        [Test]
        public void PySandbox_CloseCreated_CloseIsGatedByTheDecision()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            var start = src.IndexOf("private static List<PyCreatedDoc> CloseCreated(", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            var end = src.IndexOf("private static", start + 1, StringComparison.Ordinal);
            Assert.That(end, Is.GreaterThan(start));
            var body = src.Substring(start, end - start);

            Assert.That(RepoSource.Count(body, @"\.Close\(false\)"), Is.EqualTo(1), "one Close(false) in the method");
            Assert.That(RepoSource.Count(body, @"\.Close\("), Is.EqualTo(1), "no Close() or Close(true)");

            var caseAt = body.IndexOf("case PyCreatedAction.Close:", StringComparison.Ordinal);
            var closeAt = body.IndexOf(".Close(false)", StringComparison.Ordinal);
            Assert.That(caseAt, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeAt, Is.GreaterThan(caseAt), "Close(false) follows its case label");
            var nextCase = body.IndexOf("case PyCreatedAction.", caseAt + 1, StringComparison.Ordinal);
            var nextDefault = body.IndexOf("default:", caseAt + 1, StringComparison.Ordinal);
            var limit = new[] { nextCase, nextDefault }.Where(i => i >= 0).DefaultIfEmpty(int.MaxValue).Min();
            Assert.That(closeAt, Is.LessThan(limit), "Close(false) precedes the next case or default");
            Assert.That(RepoSource.Count(body, @"case PyCreatedAction\.Close:"), Is.EqualTo(1));

            // Amendment A1 (N3): a missing uiApp is unknown through its own branch, never through `?.` (which would
            // now read as "no active document", meaning not active, so the document would be closed).
            Assert.That(RepoSource.Count(body, @"uiApp\.ActiveUIDocument\?\.Document"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"uiApp\?\."), Is.EqualTo(0));
            Assert.That(RepoSource.Count(body, @"\.Equals\(d\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"ReferenceEquals"), Is.EqualTo(0));

            Assert.That(RepoSource.Count(body, @"closeThrew = true"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"stillValid = true"), Is.EqualTo(1));

            // Was 1 before amendment A1: the N3 change added the explicit missing-uiApp branch next to the catch.
            Assert.That(RepoSource.Count(body, @"activeOrUnknown = true"), Is.EqualTo(2), "the missing-uiApp branch and the catch");
        }

        // WP-1.11b amendment A1 (audit F1): CloseCreated's RESULTS are pinned by how they are computed and used, so a
        // forced action, a constant switch, a negated or constant read, a fixed report state or a reassigned `kept`
        // each changes a count.

        [Test]
        public void PySandbox_CloseCreated_ResultsAreBoundToTheirUse()
        {
            var body = CloseCreatedBody();

            // The action is DecideCreated's result, assigned once, and the switch reads it.
            Assert.That(RepoSource.Count(body, @"var action = PySandboxDecision\.DecideCreated\(kept, knownInvalid, activeOrUnknown\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\baction\s*[|&^+-]?=(?!=)"), Is.EqualTo(1), "only the declaration assigns action");
            Assert.That(RepoSource.Count(body, @"switch \(action\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bswitch\b"), Is.EqualTo(1));

            // knownInvalid: the read, or false when the read throws (then the decision never says AlreadyGone).
            Assert.That(RepoSource.Count(body, @"knownInvalid = !d\.IsValidObject;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"catch\s*\{\s*knownInvalid = false;\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bknownInvalid\s*[|&^]?=(?!=)"), Is.EqualTo(2));

            // activeOrUnknown (N3): a read with no active document is NOT active; a throw is unknown.
            Assert.That(RepoSource.Count(body, @"activeOrUnknown = active != null && active\.Equals\(d\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"if \(uiApp == null\)\s*\{\s*activeOrUnknown = true;\s*\}\s*else\s*\{\s*var active = uiApp\.ActiveUIDocument\?\.Document;\s*activeOrUnknown = active != null && active\.Equals\(d\);\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"catch\s*\{\s*activeOrUnknown = true;\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bactiveOrUnknown\s*[|&^]?=(?!=)"), Is.EqualTo(3));
            Assert.That(RepoSource.Count(body, @"\buiApp\b"), Is.EqualTo(3), "the parameter, the null check and the one read");

            // stillValid: false unless a Close was attempted; then the read, or true when the read throws.
            Assert.That(RepoSource.Count(body, @"var stillValid = false;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"stillValid = d\.IsValidObject;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"catch\s*\{\s*stillValid = true;\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bstillValid\s*[|&^]?=(?!=)"), Is.EqualTo(3));

            // closeReturned / closeThrew: only the Close call and its catch set them.
            Assert.That(RepoSource.Count(body, @"var closeReturned = false;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"closeReturned = d\.Close\(false\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bcloseReturned\s*[|&^]?=(?!=)"), Is.EqualTo(2));
            Assert.That(RepoSource.Count(body, @"var closeThrew = false;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bcloseThrew\s*[|&^]?=(?!=)"), Is.EqualTo(2));

            // The reported state is CreatedOutcome's result; the only other entry is the unexpected-failure LeftOpen.
            Assert.That(RepoSource.Count(body, @"var state = PySandboxDecision\.CreatedOutcome\(action, closeReturned, closeThrew, stillValid\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"\bstate\s*[|&^]?=(?!=)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"result\.Add\(new PyCreatedDoc\(title, state\)\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"result\.Add\(new PyCreatedDoc\(title, PyCreatedState\.LeftOpen\)\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body, @"new PyCreatedDoc\("), Is.EqualTo(2));
            Assert.That(RepoSource.Count(body, @"PyCreatedState\.Closed"), Is.EqualTo(0), "CloseCreated never names Closed itself");

            // `kept` is the caller's decision: never reassigned here (A8/A9).
            Assert.That(RepoSource.Count(body, @"\bkept\s*[|&^]?=(?!=)"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(body, @"\bkept\b\s*(?:\+\+|--)"), Is.EqualTo(0));
        }

        // WP-1.11b amendment A2 (re-audit F1 plus the sweep): every tracked document is visited, and no local result
        // is reassigned. Counted on literal- and comment-stripped text, so prose cannot hide or fake a match.

        [Test]
        public void PySandbox_CloseCreated_LoopAndLocalsArePinned()
        {
            var code = StripLiteralsAndComments(CloseCreatedBody());
            const string Assign = @"\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)";

            // F1: one loop, over every index from 0 to Count - 1, step 1.
            Assert.That(RepoSource.Count(code, @"for \(var k = 0; k < created\.Count; k\+\+\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\b(?:for|foreach|while|do)\b"), Is.EqualTo(1), "the one loop");
            Assert.That(RepoSource.Count(code, @"\bk" + Assign), Is.EqualTo(2), "`var k = 0` and `k++` only");
            Assert.That(RepoSource.Count(code, @"\bk\b"), Is.EqualTo(5), "declaration, bound, step, DocAt(k), EventTitleAt(k)");
            Assert.That(RepoSource.Count(code, @"\bbreak;"), Is.EqualTo(2), "the two switch sections; no loop exit");
            Assert.That(RepoSource.Count(code, @"\breturn\b"), Is.EqualTo(1), "only `return result;` after the loop");
            Assert.That(RepoSource.Count(code, @"\bgoto\b"), Is.EqualTo(0));

            // The document is the k-th tracked one, read once.
            Assert.That(RepoSource.Count(code, @"var d = created\.DocAt\(k\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bd" + Assign), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"created\.EventTitleAt\(k\)"), Is.EqualTo(1));

            // The result list: created once, only appended to, returned.
            Assert.That(RepoSource.Count(code, @"var result = new List<PyCreatedDoc>\(created\.Count\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bresult" + Assign), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bresult\.(?!Add\()"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"\bresult\.Add\("), Is.EqualTo(2));
            Assert.That(RepoSource.Count(code, @"return result;"), Is.EqualTo(1));

            // The title: the fallback, then PickTitle's answer; nothing else writes it.
            Assert.That(RepoSource.Count(code, @"var title = """";"), Is.EqualTo(1), "the fallback literal (blanked)");
            Assert.That(RepoSource.Count(code, @"\btitle" + Assign), Is.EqualTo(2));

            // The active read is assigned once.
            Assert.That(RepoSource.Count(code, @"\bactive" + Assign), Is.EqualTo(1));

            // The remaining results are assigned exactly as ResultsAreBoundToTheirUse expects, also on stripped text.
            Assert.That(RepoSource.Count(code, @"\baction" + Assign), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bstate" + Assign), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bknownInvalid" + Assign), Is.EqualTo(2));
            Assert.That(RepoSource.Count(code, @"\bactiveOrUnknown" + Assign), Is.EqualTo(3));
            Assert.That(RepoSource.Count(code, @"\bstillValid" + Assign), Is.EqualTo(3));
            Assert.That(RepoSource.Count(code, @"\bcloseReturned" + Assign), Is.EqualTo(2));
            Assert.That(RepoSource.Count(code, @"\bcloseThrew" + Assign), Is.EqualTo(2));
            Assert.That(RepoSource.Count(code, @"\bkept" + Assign), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"\b(?:out|ref|in)\s+\w+"), Is.EqualTo(0), "no local is handed out by out/ref/in");
        }

        // WP-1.11b amendments A1 (N1) and A2 (F4, N-R1): a document that was open before the run is never closed nor
        // reported by CloseCreated. It is matched by Equals only (never IsSameDocument's title/path fallback, which
        // could over-match), the skip is logged as SECURITY, and the guard runs before any decision.

        [Test]
        public void PySandbox_CloseCreated_SkipsDocumentsOpenAtStart()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var body = CloseCreatedBody();
            var code = StripLiteralsAndComments(body);

            Assert.That(RepoSource.Count(src, @"private static List<PyCreatedDoc> CloseCreated\(UIApplication\? uiApp, PyCreatedDocSet<Document> created,\s*List<Document> openAtStart, bool kept\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(body,
                @"if \(PySandboxDecision\.AnyMatches\(openAtStart, s => OpenAtStartMatch\(s, d\)\)\)\s*\{\s*" +
                @"SafeError\(""SECURITY: python sandbox: '"" \+ title \+ ""' raised DocumentCreated during the run but was open before it; the harness left it open and did not report it\.""\);\s*" +
                @"continue;\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bopenAtStart\b"), Is.EqualTo(2), "the parameter and the guard");
            Assert.That(RepoSource.Count(code, @"IndexOf\("), Is.EqualTo(0), "never IndexOf/IsSameDocument (title/path over-match)");
            Assert.That(RepoSource.Count(code, @"IsSameDocument"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"AnyMatches\("), Is.EqualTo(1));
            // WP-1.12 (N-A2-1): the guard now asks OpenAtStartMatch (an unreadable comparison answers true), so
            // CloseCreated no longer names SameDocumentByEquals; the helper stays for the OnOpened dedupe.
            Assert.That(RepoSource.Count(code, @"SameDocumentByEquals\("), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"OpenAtStartMatch\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"SameDocumentByEquals\("), Is.EqualTo(2), "definition, OnOpened dedupe");
            Assert.That(RepoSource.Count(src, @"IndexOf\(d, openAtStart\) >= 0"), Is.EqualTo(1), "CloseOpened only");
            Assert.That(RepoSource.Count(body, @"SafeError\(""SECURITY: "), Is.EqualTo(3), "the guard skip, a left-open document, an unexpected failure");
            Assert.That(RepoSource.Count(body, @"WARNING"), Is.EqualTo(0));

            var guard = body.IndexOf("if (PySandboxDecision.AnyMatches(openAtStart,", StringComparison.Ordinal);
            var decide = body.IndexOf("PySandboxDecision.DecideCreated(", StringComparison.Ordinal);
            var close = body.IndexOf(".Close(false)", StringComparison.Ordinal);
            var report = body.IndexOf("result.Add(new PyCreatedDoc(title, state));", StringComparison.Ordinal);
            Assert.That(guard, Is.GreaterThanOrEqualTo(0));
            Assert.That(guard, Is.LessThan(decide), "the guard comes before the decision");
            Assert.That(guard, Is.LessThan(close));
            Assert.That(guard, Is.LessThan(report));
            Assert.That(RepoSource.Count(body, @"\bcontinue;"), Is.EqualTo(1), "the guard is the only skip");
        }

        private static string CloseCreatedBody()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var start = src.IndexOf("private static List<PyCreatedDoc> CloseCreated(", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            var end = src.IndexOf("private static", start + 1, StringComparison.Ordinal);
            Assert.That(end, Is.GreaterThan(start));
            return src.Substring(start, end - start);
        }

        // WP-1.11b (orchestrator decision): OnOpened's dedupe compared wrappers by reference, which is always false
        // for the same document (P14-6: every Document is a fresh wrapper). It must compare by Equals.

        [Test]
        public void PySandbox_OpenedDedupe_UsesEquals_NotReferenceEquals()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            Assert.That(RepoSource.Count(src, @"ReferenceEquals\(known"), Is.EqualTo(0), "the opened-document dedupe never compares references");
            Assert.That(RepoSource.Count(src, @"if \(SameDocumentByEquals\(known, d\)\)"), Is.EqualTo(1), "the dedupe goes through the Equals helper");
            Assert.That(RepoSource.Count(src, @"a\.Equals\(b\)"), Is.EqualTo(1), "the helper compares by Equals");

            // Amendment A1 (F4): the helper's whole expression, so no extra conjunct can make it always false.
            Assert.That(RepoSource.Count(src, @"return a != null && b != null && a\.Equals\(b\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"private static bool SameDocumentByEquals\(Document\? a, Document\? b\)\s*\{\s*try\s*\{\s*return a != null && b != null && a\.Equals\(b\);\s*\}\s*catch\s*\{\s*return false;\s*\}\s*\}"), Is.EqualTo(1));

            // The one remaining ReferenceEquals is IsSameDocument's fast path, which is followed by Equals.
            Assert.That(RepoSource.Count(src, @"ReferenceEquals"), Is.EqualTo(1), "exactly one ReferenceEquals remains in the file");
            Assert.That(RepoSource.Count(src, @"ReferenceEquals\(candidate, sandboxed\) \|\| candidate\.Equals\(sandboxed\)"), Is.EqualTo(1));
        }

        // WP-1.11b amendment A2 (re-audit F4): CloseOpened's open-at-start guard and the DocumentChanged capture still
        // rely on IndexOf/IsSameDocument, so both bodies are pinned whole (title AND path, no early true, every index).

        [Test]
        public void PySandbox_IsSameDocumentAndIndexOf_ArePinnedWhole()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");

            Assert.That(RepoSource.Count(src,
                @"private static bool IsSameDocument\(Document\? candidate, Document sandboxed\)\s*\{\s*try\s*\{\s*" +
                @"if \(candidate == null\)\s*\{\s*return false;\s*\}\s*" +
                @"if \(ReferenceEquals\(candidate, sandboxed\) \|\| candidate\.Equals\(sandboxed\)\)\s*\{\s*return true;\s*\}\s*" +
                @"return string\.Equals\(candidate\.Title, sandboxed\.Title, StringComparison\.Ordinal\)\s*" +
                @"&& string\.Equals\(candidate\.PathName, sandboxed\.PathName, StringComparison\.Ordinal\);\s*" +
                @"\}\s*catch\s*\{\s*return false;\s*\}\s*\}"), Is.EqualTo(1));

            Assert.That(RepoSource.Count(src,
                @"private static int IndexOf\(Document\? candidate, List<Document> docs\)\s*\{\s*" +
                @"if \(candidate == null\)\s*\{\s*return -1;\s*\}\s*" +
                @"for \(var i = 0; i < docs\.Count; i\+\+\)\s*\{\s*if \(IsSameDocument\(candidate, docs\[i\]\)\)\s*\{\s*return i;\s*\}\s*\}\s*" +
                @"return -1;\s*\}"), Is.EqualTo(1));

            Assert.That(RepoSource.Count(src, @"\bIsSameDocument\("), Is.EqualTo(2), "the definition and IndexOf");
            Assert.That(RepoSource.Count(src, @"(?<!\.)\bIndexOf\("), Is.EqualTo(3), "the definition, OnChanged and CloseOpened");
        }

        // ================================================================================================
        // WP-1.12: SaveSyncGuard refuses every save while a Python run is in flight, whatever the lift state
        // (scope A: in flight only; after the run only the normal guard rules apply).
        // ================================================================================================

        // ---- WP-1.12: DecideSave / ShouldCancel / SaveRefusalText ----------------------------------------

        // The expected values are written out per row (not computed), so a mutated ladder cannot agree with itself.
        // (SaveRefusalReason is internal, so a public test method takes its member name and parses it.)
        [TestCase(false, false, "None")]
        [TestCase(true, false, "GuardArmed")]
        [TestCase(false, true, "PythonRunInFlight")]
        [TestCase(true, true, "GuardArmed")]
        public void DecideSave_FullTruthTable(bool guardActive, bool inFlight, string expectedName)
        {
            var expected = (SaveRefusalReason)Enum.Parse(typeof(SaveRefusalReason), expectedName);

            Assert.That(PySandboxDecision.DecideSave(guardActive, inFlight), Is.EqualTo(expected));
            Assert.That(Enum.GetName(typeof(SaveRefusalReason), PySandboxDecision.DecideSave(guardActive, inFlight)), Is.EqualTo(expectedName));
        }

        [Test]
        public void DecideSave_LiftedGuard_StillRefusesInFlight()
        {
            // The human lifted the guard (guardActive false); a run in flight still refuses, for its own reason.
            Assert.That(PySandboxDecision.DecideSave(false, true), Is.EqualTo(SaveRefusalReason.PythonRunInFlight));
        }

        [Test]
        public void DecideSave_GuardArmedBeatsInFlight()
        {
            Assert.That(PySandboxDecision.DecideSave(true, true), Is.EqualTo(SaveRefusalReason.GuardArmed));
        }

        [Test]
        public void DecideSave_NothingArmedAndNoRun_IsNone()
        {
            Assert.That(PySandboxDecision.DecideSave(false, false), Is.EqualTo(SaveRefusalReason.None));
        }

        [Test]
        public void DecideSave_ArgumentOrder_IsGuardThenRun()
        {
            // Swapping the two booleans would turn "guard armed, no run" into "no guard, run in flight".
            Assert.That(PySandboxDecision.DecideSave(true, false), Is.Not.EqualTo(PySandboxDecision.DecideSave(false, true)));
        }

        [Test]
        public void SaveRefusalReason_ZeroIsUnknown_ValuesAreDistinct_DefaultRefuses()
        {
            Assert.That(default(SaveRefusalReason), Is.EqualTo(SaveRefusalReason.Unknown));
            Assert.That((int)SaveRefusalReason.Unknown, Is.EqualTo(0));
            Assert.That(new[]
            {
                SaveRefusalReason.Unknown, SaveRefusalReason.None, SaveRefusalReason.GuardArmed, SaveRefusalReason.PythonRunInFlight,
            }.Distinct().Count(), Is.EqualTo(4));
            Assert.That(PySandboxDecision.ShouldCancel(default(SaveRefusalReason)), Is.True);
        }

        [Test]
        public void ShouldCancel_OnlyNoneProceeds()
        {
            Assert.That(PySandboxDecision.ShouldCancel(SaveRefusalReason.None), Is.False);

            Assert.That(PySandboxDecision.ShouldCancel(SaveRefusalReason.GuardArmed), Is.True);
            Assert.That(PySandboxDecision.ShouldCancel(SaveRefusalReason.PythonRunInFlight), Is.True);
            Assert.That(PySandboxDecision.ShouldCancel(SaveRefusalReason.Unknown), Is.True);
            Assert.That(PySandboxDecision.ShouldCancel((SaveRefusalReason)99), Is.True);
            Assert.That(PySandboxDecision.ShouldCancel((SaveRefusalReason)(-1)), Is.True);
        }

        [Test]
        public void SaveRefusalText_PerReason()
        {
            // The guard-armed line stays byte-identical to the pre-WP-1.12 text (H1-C18 greps it): no suffix at all.
            Assert.That(PySandboxDecision.SaveRefusalText(SaveRefusalReason.GuardArmed), Is.EqualTo(string.Empty));
            Assert.That(PySandboxDecision.SaveRefusalText(SaveRefusalReason.PythonRunInFlight), Is.EqualTo("a Python run is in flight"));

            const string Fallback = "the harness could not tell why; refused";
            Assert.That(PySandboxDecision.SaveRefusalText(SaveRefusalReason.Unknown), Is.EqualTo(Fallback));
            Assert.That(PySandboxDecision.SaveRefusalText(SaveRefusalReason.None), Is.EqualTo(Fallback));
            Assert.That(PySandboxDecision.SaveRefusalText((SaveRefusalReason)99), Is.EqualTo(Fallback));
        }

        // ---- WP-1.12: PyRunFlag ----------------------------------------------------------------------------

        [Test]
        public void PyRunFlag_New_IsNotInFlight_DepthZero()
        {
            var flag = new PyRunFlag();

            Assert.That(flag.InFlight, Is.False);
            Assert.That(flag.Depth, Is.EqualTo(0));
        }

        [Test]
        public void PyRunFlag_BeginEnd_NotInFlight()
        {
            var flag = new PyRunFlag();

            flag.BeginRun();
            Assert.That(flag.InFlight, Is.True, "inside the run");
            Assert.That(flag.Depth, Is.EqualTo(1));

            flag.EndRun();
            Assert.That(flag.InFlight, Is.False, "after the run");
            Assert.That(flag.Depth, Is.EqualTo(0));
        }

        [Test]
        public void PyRunFlag_Nested_BeginBeginEnd_StillInFlight()
        {
            var flag = new PyRunFlag();

            flag.BeginRun();
            flag.BeginRun();
            Assert.That(flag.Depth, Is.EqualTo(2), "a second Begin counts; it neither no-ops nor sets 1");

            flag.EndRun();
            Assert.That(flag.InFlight, Is.True, "the inner End must not clear the outer run's window");
            Assert.That(flag.Depth, Is.EqualTo(1), "the inner End takes exactly one off; it never sets zero");
        }

        [Test]
        public void PyRunFlag_Nested_BeginBeginEndEnd_NotInFlight()
        {
            var flag = new PyRunFlag();

            flag.BeginRun();
            flag.BeginRun();
            flag.EndRun();
            flag.EndRun();

            Assert.That(flag.InFlight, Is.False);
            Assert.That(flag.Depth, Is.EqualTo(0));
        }

        [Test]
        public void PyRunFlag_EndWithoutBegin_StaysZero_ThenBeginIsInFlight()
        {
            var flag = new PyRunFlag();

            flag.EndRun();
            Assert.That(flag.Depth, Is.EqualTo(0));
            Assert.That(flag.InFlight, Is.False);

            flag.BeginRun();
            Assert.That(flag.InFlight, Is.True, "an early End must not leave a negative balance that hides the next run");
            Assert.That(flag.Depth, Is.EqualTo(1));
        }

        [Test]
        public void PyRunFlag_ExtraEnds_DoNotGoNegative()
        {
            var flag = new PyRunFlag();

            flag.EndRun();
            flag.EndRun();
            flag.EndRun();
            Assert.That(flag.Depth, Is.EqualTo(0));

            flag.BeginRun();
            Assert.That(flag.InFlight, Is.True);
            Assert.That(flag.Depth, Is.EqualTo(1));

            // And after a balanced run, extra Ends still stop at zero.
            flag.EndRun();
            flag.EndRun();
            Assert.That(flag.Depth, Is.EqualTo(0));
            Assert.That(flag.InFlight, Is.False);
        }

        [Test]
        public void PyRunFlag_Saturates_NoOverflow()
        {
            // 2 billion Begin calls are too slow, so the saturation bound itself is pinned in the source test below;
            // here the counter is shown to count every Begin exactly and unwind exactly.
            var flag = new PyRunFlag();

            for (var i = 0; i < 100; i++)
            {
                flag.BeginRun();
            }

            Assert.That(flag.Depth, Is.EqualTo(100));
            Assert.That(flag.InFlight, Is.True);

            for (var i = 0; i < 99; i++)
            {
                flag.EndRun();
            }

            Assert.That(flag.Depth, Is.EqualTo(1));
            Assert.That(flag.InFlight, Is.True);

            flag.EndRun();
            Assert.That(flag.InFlight, Is.False);
        }

        [Test]
        public void PyRunFlag_ConcurrentBeginsAndEnds_BalanceExactly()
        {
            var flag = new PyRunFlag();
            const int Threads = 8;
            const int PerThread = 2000;

            void Hammer(Action op)
            {
                var workers = new System.Threading.Thread[Threads];
                for (var t = 0; t < Threads; t++)
                {
                    workers[t] = new System.Threading.Thread(() =>
                    {
                        for (var i = 0; i < PerThread; i++)
                        {
                            op();
                        }
                    });
                    workers[t].Start();
                }

                foreach (var w in workers)
                {
                    w.Join();
                }
            }

            Hammer(flag.BeginRun);
            Assert.That(flag.Depth, Is.EqualTo(Threads * PerThread), "no lost increment");

            Hammer(flag.EndRun);
            Assert.That(flag.Depth, Is.EqualTo(0), "no lost decrement, never negative");
            Assert.That(flag.InFlight, Is.False);
        }

        // ---- WP-1.12: source pins (Revit-bound wiring) ------------------------------------------------------

        private static string SliceBetween(string src, string startMarker, string endMarker)
        {
            var start = src.IndexOf(startMarker, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "start marker: " + startMarker);
            var end = src.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
            Assert.That(end, Is.GreaterThan(start), "end marker: " + endMarker);
            return src.Substring(start, end - start);
        }

        private static string BlockSlice(string guardSource) =>
            SliceBetween(guardSource, "private static void Block(", "private static");

        private static string RunSlice(string sandboxSource) =>
            SliceBetween(sandboxSource, "internal static PipeResponse Run(", "private static PipeResponse RunCore");

        [Test]
        public void SaveSyncGuard_Block_DecisionFlowIsPinned()
        {
            var src = RepoSource.ReadShim("SaveSyncGuard.cs");
            var slice = BlockSlice(src);
            var code = StripLiteralsAndComments(slice);
            const string Assign = @"\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)";

            // The guard flag is read ONCE and the reason is its decision's result, each assigned only at its declaration.
            Assert.That(RepoSource.Count(code, @"var guardActive = SaveSyncGuardState\.IsActive;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"SaveSyncGuardState\.IsActive"), Is.EqualTo(1), "the guard state is read once");
            Assert.That(RepoSource.Count(code, @"var reason = PySandboxDecision\.DecideSave\(guardActive, PythonRun\.InFlight\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bPythonRun\."), Is.EqualTo(1), "the in-flight flag is read once, in the decision");
            Assert.That(RepoSource.Count(code, @"\b(?:guardActive|reason)\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(2), "each assigned once, at its declaration");
            Assert.That(RepoSource.Count(code, @"\bguardActive\b"), Is.EqualTo(2), "declaration and the DecideSave argument");
            Assert.That(RepoSource.Count(code, @"\breason\b"), Is.EqualTo(3), "declaration, ShouldCancel, SaveRefusalText");
            Assert.That(RepoSource.Count(code, @"\b(?:out|ref|in)\s+\w+"), Is.EqualTo(0), "no local is handed out by out/ref/in");

            // The return guard: a null event argument, or a decision that says proceed, returns before anything is cancelled.
            Assert.That(RepoSource.Count(code, @"if \(args == null \|\| !PySandboxDecision\.ShouldCancel\(reason\)\)\s*\{\s*return;\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\breturn\b"), Is.EqualTo(1), "the one early return");

            // The title and the text of the reason: declared once, used where the log line reads them.
            Assert.That(RepoSource.Count(code, @"var title = string\.IsNullOrEmpty\(documentTitle\) \? """" : documentTitle;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"var why = PySandboxDecision\.SaveRefusalText\(reason\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\b(?:title|why)" + Assign), Is.EqualTo(2), "each assigned once, at its declaration");
            Assert.That(RepoSource.Count(code, @"\bwhy\b"), Is.EqualTo(3), "declaration and the two reads in the log call");
            Assert.That(RepoSource.Count(code, @"why\.Length == 0\s*\?"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"isError: why\.Length != 0\)"), Is.EqualTo(1));

            // Two cancel calls, each only after its own Cancellable test (WP-1.12 A1, audit N3): the decision path,
            // and the fail-closed catch path, which also checks args for null and sits in its own swallowing try.
            Assert.That(RepoSource.Count(code, @"if \(args\.Cancellable\)\s*\{\s*args\.Cancel\(\);"), Is.EqualTo(1), "the decision path");
            Assert.That(RepoSource.Count(code,
                @"catch \(Exception ex\)\s*\{\s*try\s*\{\s*if \(args != null && args\.Cancellable\)\s*\{\s*args\.Cancel\(\);\s*\}\s*\}\s*catch\s*\{\s*\}\s*" +
                @"SafeLog\(\$"""", ex, isError: true\);\s*\}"), Is.EqualTo(1), "the catch path: guarded cancel first, then the unchanged log line");
            Assert.That(RepoSource.Count(code, @"\bargs\.Cancel\(\)"), Is.EqualTo(2), "decision path and catch path");
            Assert.That(RepoSource.Count(code, @"\bargs\.Cancellable\b"), Is.EqualTo(2), "each cancel has its own Cancellable test");
            Assert.That(RepoSource.Count(code, @"\bif\b"), Is.EqualTo(3), "the return guard, the Cancellable test and the catch path's test; no other branch");
            Assert.That(RepoSource.Count(code, @"\bcatch\b"), Is.EqualTo(2), "the handler catch and the catch path's own swallowing catch");

            // Order: the decision path's cancel comes before the handler catch; the catch path's cancel is inside it.
            var decisionCancel = code.IndexOf("args.Cancel()", StringComparison.Ordinal);
            var handlerCatch = code.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
            var catchCancel = code.LastIndexOf("args.Cancel()", StringComparison.Ordinal);
            Assert.That(decisionCancel, Is.GreaterThan(0));
            Assert.That(handlerCatch, Is.GreaterThan(decisionCancel), "the decision path's cancel is inside the try");
            Assert.That(catchCancel, Is.GreaterThan(handlerCatch), "the catch path's cancel is inside the handler catch");

            // The log lines. The guard-armed line is byte-identical to the one H1-C18 greps; the reason line adds SECURITY and the text.
            Assert.That(RepoSource.Count(slice, @"\$""SaveSyncGuard blocked \{operation\} of '\{title\}'"""), Is.EqualTo(1));
            Assert.That(RepoSource.Count(slice, @"\$""SECURITY: SaveSyncGuard blocked \{operation\} of '\{title\}': \{why\}"""), Is.EqualTo(1));
            Assert.That(RepoSource.Count(slice, @"\$""SaveSyncGuard could NOT block \{operation\} of '\{title\}': the event is not cancellable, so the operation proceeds\."""), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bSafeLog\("), Is.EqualTo(3), "log call (reason or armed), could-not-block, handler failure");
        }

        [Test]
        public void SaveSyncGuard_Block_WholeBodyIsPinned()
        {
            var slice = BlockSlice(RepoSource.ReadShim("SaveSyncGuard.cs"));

            Assert.That(RepoSource.Count(slice,
                @"\Aprivate static void Block\(RevitAPIPreEventArgs\? args, string operation, string\? documentTitle\)\s*\{\s*try\s*\{\s*" +
                @"var guardActive = SaveSyncGuardState\.IsActive;\s*" +
                @"var reason = PySandboxDecision\.DecideSave\(guardActive, PythonRun\.InFlight\);\s*" +
                @"if \(args == null \|\| !PySandboxDecision\.ShouldCancel\(reason\)\)\s*\{\s*return;\s*\}\s*" +
                @"var title = string\.IsNullOrEmpty\(documentTitle\) \? ""\(unknown document\)"" : documentTitle;\s*" +
                @"var why = PySandboxDecision\.SaveRefusalText\(reason\);\s*" +
                @"if \(args\.Cancellable\)\s*\{\s*args\.Cancel\(\);\s*" +
                @"SafeLog\(\s*why\.Length == 0\s*\?\s*\$""SaveSyncGuard blocked \{operation\} of '\{title\}'""\s*" +
                @":\s*\$""SECURITY: SaveSyncGuard blocked \{operation\} of '\{title\}': \{why\}"",\s*null,\s*isError: why\.Length != 0\);\s*\}\s*" +
                @"else\s*\{\s*SafeLog\(\s*\$""SaveSyncGuard could NOT block \{operation\} of '\{title\}': the event is not cancellable, so the operation proceeds\."",\s*null,\s*isError: true\);\s*\}\s*\}\s*" +
                @"catch \(Exception ex\)\s*\{\s*" +
                @"// Fail closed \(WP-1\.12 A1, audit N3\): a decision that could not be made still cancels a cancellable event\.\s*" +
                @"try\s*\{\s*if \(args != null && args\.Cancellable\)\s*\{\s*args\.Cancel\(\);\s*\}\s*\}\s*" +
                @"catch\s*\{\s*// Nothing may escape into Revit's save pipeline\.\s*\}\s*" +
                @"SafeLog\(\$""SaveSyncGuard handler for \{operation\} failed\."", ex, isError: true\);\s*\}\s*\}\s*\z"),
                Is.EqualTo(1));
        }

        [Test]
        public void SaveSyncGuard_FlagWiring_IsPinned()
        {
            var src = RepoSource.ReadShim("SaveSyncGuard.cs");
            var code = StripLiteralsAndComments(src);

            // One in-memory flag, never reassigned; only its three members are used.
            Assert.That(RepoSource.Count(code, @"private static readonly PyRunFlag PythonRun = new PyRunFlag\(\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"new PyRunFlag\(\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bPythonRun\s*=(?!=)"), Is.EqualTo(1), "readonly, one instance, never reassigned");
            Assert.That(RepoSource.Count(code, @"\bPythonRun\b"), Is.EqualTo(5), "declaration, BeginPythonRun, EndPythonRun, PythonRunDepth, the Block read; Allow/Restore never touch it");

            var members = System.Text.RegularExpressions.Regex.Matches(code, @"\bPythonRun\.(\w+)")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).OrderBy(s => s, StringComparer.Ordinal).ToList();
            Assert.That(members, Is.EqualTo(new[] { "BeginRun", "Depth", "EndRun", "InFlight" }), "no Clear, no other member; Depth is read-only (WP-1.12 A1)");

            Assert.That(RepoSource.Count(code, @"internal static void BeginPythonRun\(\)\s*\{\s*PythonRun\.BeginRun\(\);\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"internal static void EndPythonRun\(\)\s*\{\s*PythonRun\.EndRun\(\);\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bBeginPythonRun\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bEndPythonRun\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"public static .*(?:BeginPythonRun|EndPythonRun|PythonRunDepth)"), Is.EqualTo(0), "internal only");

            // WP-1.12 A1 (audit N1): the depth is exposed read-only, as an expression-bodied getter on the one flag;
            // no setter, no set-to-value member, no other reader in this file.
            Assert.That(RepoSource.Count(code, @"internal static int PythonRunDepth => PythonRun\.Depth;"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bPythonRunDepth\b"), Is.EqualTo(1), "the declaration only");
            Assert.That(RepoSource.Count(code, @"\bset\b"), Is.EqualTo(0), "no property setter in this file");

            // Two cancel calls (decision path and fail-closed catch path, WP-1.12 A1 audit N3), each behind its own
            // Cancellable test; the handlers still pass the document title.
            Assert.That(RepoSource.Count(src, @"\.Cancel\(\)"), Is.EqualTo(2), "the decision path and the catch path");
            Assert.That(RepoSource.Count(code, @"\bCancellable\b"), Is.EqualTo(2));
            Assert.That(RepoSource.Count(src, @"Block\(e, ""Save"", e\?\.Document\?\.Title\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"Block\(e, ""SaveAs"", e\?\.Document\?\.Title\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"Block\(e, ""SynchronizeWithCentral"", e\?\.Document\?\.Title\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bBlock\("), Is.EqualTo(4), "the definition and the three handlers");

            // The guard's own lift and re-arm are unchanged, and no new caller of the state setter exists.
            Assert.That(RepoSource.Count(code, @"SaveSyncGuardState\s*\.\s*Set\b"), Is.EqualTo(2), "Allow and Restore only");
            Assert.That(RepoSource.Count(code, @"\bAllow\b"), Is.EqualTo(1), "the declaration only");
            Assert.That(RepoSource.Count(code, @"SaveSyncGuardState\.IsActive"), Is.EqualTo(2), "the Active property and Block");
            Assert.That(RepoSource.Count(src, @"TaskDialog|MessageBox"), Is.EqualTo(0), "no dialogs in shim code");
            Assert.That(RepoSource.Count(src, @"PackageReference"), Is.EqualTo(0));
        }

        [Test]
        public void PyRunFlag_SourceBodies_ArePinned()
        {
            var src = RepoSource.ReadShim("PySandboxDecision.cs");
            var slice = SliceBetween(src, "internal sealed class PyRunFlag", "internal readonly struct PyFinalizePlan");
            var code = StripLiteralsAndComments(slice);

            Assert.That(RepoSource.Count(code, @"private readonly object _sync = new object\(\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"private int _depth;"), Is.EqualTo(1));

            // The saturation bound cannot be reached by a test, so it is pinned here: Begin counts only below
            // int.MaxValue - 1; End takes one off only above zero; nothing else writes the counter.
            Assert.That(RepoSource.Count(code, @"internal void BeginRun\(\)\s*\{\s*lock \(_sync\)\s*\{\s*if \(_depth < int\.MaxValue - 1\)\s*\{\s*_depth\+\+;\s*\}\s*\}\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"internal void EndRun\(\)\s*\{\s*lock \(_sync\)\s*\{\s*if \(_depth > 0\)\s*\{\s*_depth--;\s*\}\s*\}\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"internal bool InFlight\s*\{\s*get\s*\{\s*lock \(_sync\)\s*\{\s*return _depth > 0;\s*\}\s*\}\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"internal int Depth\s*\{\s*get\s*\{\s*lock \(_sync\)\s*\{\s*return _depth;\s*\}\s*\}\s*\}"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\b_depth\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)"), Is.EqualTo(2), "only the increment and the decrement write the counter");
            Assert.That(RepoSource.Count(code, @"\b_depth\b"), Is.EqualTo(7), "declaration, Begin bound and increment, End bound and decrement, InFlight, Depth");
            Assert.That(RepoSource.Count(code, @"\block\s*\("), Is.EqualTo(4), "every member reads or writes under the lock");
            Assert.That(RepoSource.Count(code, @"\b(?:out|ref|in)\s+\w+"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(code, @"\bpublic\b"), Is.EqualTo(0), "internal only");
            Assert.That(RepoSource.Count(code, @"\bthrow\b"), Is.EqualTo(0), "never throws");
        }

        [Test]
        public void PySandboxDecision_StaysRevitFree_AndAnyMatchesCommentNamesTheProductionPredicate()
        {
            var src = RepoSource.ReadShim("PySandboxDecision.cs");

            Assert.That(RepoSource.Count(src, @"Autodesk\.Revit"), Is.EqualTo(0), "link-compiled into the unit tests and Tests.Revit (net48)");
            Assert.That(RepoSource.Count(src, @"\bTaskDialog\b|\bMessageBox\b"), Is.EqualTo(0));

            // The corrected AnyMatches comment: a throwing predicate propagates; the production predicate answers
            // TRUE on a throw (document left open), while the dedupe helper answers false.
            var doc = SliceBetween(src, "/// True when <paramref name=\"isMatch\"/> answers true", "internal static bool AnyMatches<T>");
            Assert.That(RepoSource.Count(doc, @"PySandbox\.OpenAtStartMatch"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(doc, @"answers TRUE on a throw"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(doc, @"SameDocumentByEquals"), Is.EqualTo(1), "named as the false-on-throw dedupe helper");
            Assert.That(RepoSource.Count(doc, @"propagat"), Is.EqualTo(1));
        }

        [Test]
        public void PySandbox_Run_FlagBracketsRunCore_OnEveryPath()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var code = StripLiteralsAndComments(src);
            var run = StripLiteralsAndComments(RunSlice(src));
            var runCore = StripLiteralsAndComments(SliceBetween(src, "private static PipeResponse RunCore(", "private readonly struct Finalized"));

            // Begin directly before the try that holds RunCore; End first in a finally after the catch, so an exception
            // (caught) and every early return of RunCore still end it.
            Assert.That(RepoSource.Count(code, @"SaveSyncGuard\.BeginPythonRun\(\);\s*try\s*\{\s*return RunCore\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"finally\s*\{\s*SaveSyncGuard\.EndPythonRun\(\);\s*SafeErrorWhenSet\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code,
                @"SaveSyncGuard\.BeginPythonRun\(\);\s*try\s*\{\s*return RunCore\(uiApp, host, op, requestJson, runId, keepRequested\);\s*\}\s*" +
                @"catch \(Exception ex\)\s*\{[^{}]*\}\s*finally\s*\{\s*SaveSyncGuard\.EndPythonRun\(\);\s*" +
                @"SafeErrorWhenSet\(PySandboxDecision\.DepthChangedMessage\(depthBefore, SaveSyncGuard\.PythonRunDepth\)\);\s*\}\s*\}"), Is.EqualTo(1),
                "Begin, try { return RunCore }, catch, finally { End; depth check }, then the end of Run");
            Assert.That(RepoSource.Count(code, @"\bBeginPythonRun\b"), Is.EqualTo(1), "paired exactly once");
            Assert.That(RepoSource.Count(code, @"\bEndPythonRun\b"), Is.EqualTo(1), "paired exactly once");
            Assert.That(RepoSource.Count(code, @"\bSaveSyncGuard\b"), Is.EqualTo(4), "the two flag calls and the two depth reads; Run never reads or changes the guard itself");

            // Order, on the stripped text.
            var begin = code.IndexOf("SaveSyncGuard.BeginPythonRun()", StringComparison.Ordinal);
            var call = code.IndexOf("return RunCore(", StringComparison.Ordinal);
            var end = code.IndexOf("SaveSyncGuard.EndPythonRun()", StringComparison.Ordinal);
            var runCoreAt = code.IndexOf("private static PipeResponse RunCore", StringComparison.Ordinal);
            var catchAt = code.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
            Assert.That(begin, Is.GreaterThanOrEqualTo(0));
            Assert.That(call, Is.GreaterThan(begin), "Begin before RunCore");
            Assert.That(catchAt, Is.GreaterThan(call));
            Assert.That(end, Is.GreaterThan(catchAt), "End in the finally, after the catch");
            Assert.That(end, Is.LessThan(runCoreAt), "End is inside Run");

            // The Run slice: one Begin, one End, the try's return and the catch's return only.
            Assert.That(RepoSource.Count(run, @"\bBeginPythonRun\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bEndPythonRun\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\breturn\b"), Is.EqualTo(2), "the try return and the catch return");
            Assert.That(RepoSource.Count(run, @"\btry\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bcatch\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bfinally\b"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bRunCore\("), Is.EqualTo(1));

            // RunCore itself never touches the flag: no second Begin (a nested count) and no early End.
            Assert.That(RepoSource.Count(runCore, @"BeginPythonRun|EndPythonRun|SaveSyncGuard"), Is.EqualTo(0));
        }

        [Test]
        public void PySandbox_OpenAtStartMatch_IsPinnedWhole_AndOnlyTheCreatedGuardUsesIt()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var code = StripLiteralsAndComments(src);

            // N-A2-1: an unreadable comparison answers TRUE (the document is left open, never closed).
            Assert.That(RepoSource.Count(src,
                @"private static bool OpenAtStartMatch\(Document\? known, Document\? candidate\)\s*\{\s*try\s*\{\s*return known != null && known\.Equals\(candidate\);\s*\}\s*catch\s*\{\s*return true;\s*\}\s*\}"),
                Is.EqualTo(1));
            Assert.That(RepoSource.Count(src, @"OpenAtStartMatch\("), Is.EqualTo(2), "the definition and the CloseCreated guard");
            Assert.That(RepoSource.Count(code, @"known\.Equals\(candidate\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"return true;"), Is.GreaterThanOrEqualTo(1));

            // The guard calls it with (open at start, created) in that order and with nothing around it.
            Assert.That(RepoSource.Count(code, @"AnyMatches\(openAtStart, s => OpenAtStartMatch\(s, d\)\)"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bAnyMatches\("), Is.EqualTo(1), "one guard");

            // The OnOpened dedupe keeps its own helper; OnOpened and OnCreated carry neither the guard helper nor the flag.
            var onOpened = SliceBetween(src, "void OnOpened(", "void OnCreated(");
            var onCreated = SliceBetween(src, "void OnCreated(", "var changedHandler");
            foreach (var handler in new[] { onOpened, onCreated })
            {
                Assert.That(RepoSource.Count(handler, @"SaveSyncGuard|OpenAtStartMatch"), Is.EqualTo(0));
            }

            Assert.That(RepoSource.Count(onOpened, @"if \(SameDocumentByEquals\(known, d\)\)"), Is.EqualTo(1));

            // Nothing in the edit adds a close, a commit, a save, a sync or a reference comparison.
            Assert.That(RepoSource.Count(src, @"\.Close\("), Is.EqualTo(2));
            Assert.That(RepoSource.Count(src, @"\.Commit\(\)"), Is.EqualTo(0));
            Assert.That(RepoSource.Count(src, @"ReferenceEquals"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\.Save(?:As)?\(|SynchronizeWithCentral"), Is.EqualTo(0));
        }

        // ================================================================================================
        // WP-1.12 amendment A1 (audit WP-1.12: F1 whole Run body, F2 shim-wide caller map, N1 depth detection,
        // N3 fail-closed catch, N5 subscriptions).
        // ================================================================================================

        private const string AssignOp = @"\s*(?:[-+*/%|&^?]{0,2}=(?!=)|\+\+|--)";

        /// <summary>Comments blanked (block comments too, literal-aware), then literals blanked: what the compiler sees as code.</summary>
        private static string CodeOnly(string text) => StripLiteralsAndComments(ShimCode.Strip(text));

        /// <summary>The Run slice with comments blanked (literals kept) and every whitespace run collapsed to one space.</summary>
        private static string RunBodyCollapsed(string sandboxSource) =>
            System.Text.RegularExpressions.Regex.Replace(ShimCode.Strip(RunSlice(sandboxSource)), @"\s+", " ").Trim();

        // ---- F1: the whole Run body ----------------------------------------------------------------------

        [Test]
        public void PySandbox_Run_WholeBodyIsPinned()
        {
            // Token for token, from the signature to the closing brace (the slice ends where RunCore begins, so
            // nothing can follow it). Begin cannot be made conditional, moved, doubled or dropped, and the depth
            // check cannot be dropped, swapped or re-routed, without this text changing (audit X6, X6b, X6c).
            const string Expected =
                "internal static PipeResponse Run(UIApplication uiApp, PythonHostRegistry.Registration host, string op, string requestJson, string? runId, bool keepRequested) " +
                "{ var depthBefore = SaveSyncGuard.PythonRunDepth; SaveSyncGuard.BeginPythonRun(); " +
                "try { return RunCore(uiApp, host, op, requestJson, runId, keepRequested); } " +
                "catch (Exception ex) { SafeError(\"python sandbox: unexpected failure.\", ex); " +
                "return Error(ErrorCodes.Exception, \"python sandbox failed unexpectedly; any document groups it had started were ended as logged - inspect the model and 'rvtharness logs'\", runId); } " +
                "finally { SaveSyncGuard.EndPythonRun(); SafeErrorWhenSet(PySandboxDecision.DepthChangedMessage(depthBefore, SaveSyncGuard.PythonRunDepth)); } }";

            Assert.That(RunBodyCollapsed(RepoSource.ReadShim("PySandbox.cs")), Is.EqualTo(Expected));
        }

        [Test]
        public void PySandbox_Run_HasNoControlFlowKeyword()
        {
            const string Keywords = @"\b(?:if|else|switch|case|while|do|for|foreach|goto)\b";

            // The pattern sees the shapes the audit used (an unbraced if, an empty-then else).
            Assert.That(RepoSource.Count(CodeOnly("if (keepRequested) SaveSyncGuard.BeginPythonRun();"), Keywords), Is.EqualTo(1));
            Assert.That(RepoSource.Count(CodeOnly("if (op == null) { } else SaveSyncGuard.BeginPythonRun();"), Keywords), Is.EqualTo(2));

            var run = CodeOnly(RunSlice(RepoSource.ReadShim("PySandbox.cs")));
            Assert.That(RepoSource.Count(run, Keywords), Is.EqualTo(0), "Run is straight-line: the branch for the depth check lives in SafeErrorWhenSet");
            Assert.That(RepoSource.Count(run, @"&&|\|\||\?\?"), Is.EqualTo(0), "no short-circuit operator either");
        }

        // ---- N1: depth read before Begin and after End, detection only ------------------------------------

        [Test]
        public void PySandbox_Run_DepthReadsAndTheirUseArePinned()
        {
            var src = RepoSource.ReadShim("PySandbox.cs");
            var run = CodeOnly(RunSlice(src));

            // depthBefore: assigned once, at its declaration, directly before Begin; read once, as the FIRST argument.
            Assert.That(RepoSource.Count(run, @"var depthBefore = SaveSyncGuard\.PythonRunDepth;\s*SaveSyncGuard\.BeginPythonRun\(\);"), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bdepthBefore" + AssignOp), Is.EqualTo(1), "assigned only at its declaration");
            Assert.That(RepoSource.Count(run, @"\bdepthBefore\b"), Is.EqualTo(2), "declaration and the DepthChangedMessage before-argument");

            // The after-read: directly after End, inside the finally, as the SECOND argument; the message goes to the
            // error-level helper.
            Assert.That(RepoSource.Count(run,
                @"finally\s*\{\s*SaveSyncGuard\.EndPythonRun\(\);\s*SafeErrorWhenSet\(PySandboxDecision\.DepthChangedMessage\(depthBefore, SaveSyncGuard\.PythonRunDepth\)\);\s*\}"),
                Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bPythonRunDepth\b"), Is.EqualTo(2), "one read before Begin, one after End");
            Assert.That(RepoSource.Count(run, @"\bDepthChangedMessage\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bSafeErrorWhenSet\("), Is.EqualTo(1));
            Assert.That(RepoSource.Count(run, @"\bSafeInfo\b"), Is.EqualTo(0), "the depth line is never logged at Info");
            Assert.That(RepoSource.Count(run, @"\b(?:out|ref|in)\s+\w+"), Is.EqualTo(0));

            // Order on the code text: before-read < Begin < try < finally < End < after-read.
            var firstRead = run.IndexOf("SaveSyncGuard.PythonRunDepth", StringComparison.Ordinal);
            var begin = run.IndexOf("SaveSyncGuard.BeginPythonRun()", StringComparison.Ordinal);
            var fin = run.IndexOf("finally", StringComparison.Ordinal);
            var end = run.IndexOf("SaveSyncGuard.EndPythonRun()", StringComparison.Ordinal);
            var lastRead = run.LastIndexOf("SaveSyncGuard.PythonRunDepth", StringComparison.Ordinal);
            Assert.That(firstRead, Is.GreaterThan(0));
            Assert.That(begin, Is.GreaterThan(firstRead), "the before-read precedes Begin");
            Assert.That(fin, Is.GreaterThan(begin));
            Assert.That(end, Is.GreaterThan(fin), "End is in the finally");
            Assert.That(lastRead, Is.GreaterThan(end), "the after-read follows End");

            // The null-safe helper: whole body, error level, and Run is its only caller.
            var code = CodeOnly(src);
            Assert.That(RepoSource.Count(code,
                @"private static void SafeErrorWhenSet\(string\? message\)\s*\{\s*if \(message != null\)\s*\{\s*SafeError\(message\);\s*\}\s*\}"),
                Is.EqualTo(1));
            Assert.That(RepoSource.Count(code, @"\bSafeErrorWhenSet\b"), Is.EqualTo(2), "the definition and Run");
            Assert.That(RepoSource.Count(code, @"\bDepthChangedMessage\b"), Is.EqualTo(1), "Run only");
            Assert.That(RepoSource.Count(code, @"\bPythonRunDepth\b"), Is.EqualTo(2), "Run only");
        }

        [TestCase(0, 0)]
        [TestCase(1, 1)]
        [TestCase(2, 2)]
        [TestCase(int.MaxValue - 1, int.MaxValue - 1)]
        public void DepthChangedMessage_Unchanged_IsNull(int before, int after)
        {
            Assert.That(PySandboxDecision.DepthChangedMessage(before, after), Is.Null);
        }

        // The expected text is written out per row (not built from the arguments), so a swapped or mutated format cannot agree with itself.
        [TestCase(0, 1, "SECURITY: python sandbox: run-in-flight depth changed across the run (before=0, after=1)")]
        [TestCase(1, 0, "SECURITY: python sandbox: run-in-flight depth changed across the run (before=1, after=0)")]
        [TestCase(1, 2, "SECURITY: python sandbox: run-in-flight depth changed across the run (before=1, after=2)")]
        [TestCase(3, 1, "SECURITY: python sandbox: run-in-flight depth changed across the run (before=3, after=1)")]
        [TestCase(0, 2147483646, "SECURITY: python sandbox: run-in-flight depth changed across the run (before=0, after=2147483646)")]
        public void DepthChangedMessage_Changed_IsTheExactSecurityLine(int before, int after, string expected)
        {
            Assert.That(PySandboxDecision.DepthChangedMessage(before, after), Is.EqualTo(expected));
        }

        [Test]
        public void DepthChangedMessage_ArgumentOrder_IsBeforeThenAfter()
        {
            Assert.That(PySandboxDecision.DepthChangedMessage(4, 5), Does.EndWith("(before=4, after=5)"));
            Assert.That(PySandboxDecision.DepthChangedMessage(4, 5), Is.Not.EqualTo(PySandboxDecision.DepthChangedMessage(5, 4)));
        }

        [Test]
        public void DepthChangedMessage_IsCultureInvariant()
        {
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                // sv-SE uses U+2212 as its negative sign under ICU; the line must still read a plain hyphen-minus.
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("sv-SE");
                Assert.That(PySandboxDecision.DepthChangedMessage(-1, 0), Does.EndWith("(before=-1, after=0)"));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = saved;
            }
        }

        [Test]
        public void PyRunFlag_HasNoSetToValueMember()
        {
            const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
                                                       System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                       System.Reflection.BindingFlags.DeclaredOnly;
            var t = typeof(PyRunFlag);

            Assert.That(t.GetMethods(All).Select(m => m.Name).OrderBy(s => s, StringComparer.Ordinal),
                Is.EqualTo(new[] { "BeginRun", "EndRun", "get_Depth", "get_InFlight" }), "no Clear, no setter, no set-to-value method");
            Assert.That(t.GetProperty("Depth", All)!.CanWrite, Is.False);
            Assert.That(t.GetProperty("InFlight", All)!.CanWrite, Is.False);
            Assert.That(t.GetFields(All).Select(f => f.Name).OrderBy(s => s, StringComparer.Ordinal), Is.EqualTo(new[] { "_depth", "_sync" }));
        }

        // ---- F2: shim-wide caller map for the in-flight flag (comments blanked; declarations excluded) ------

        // Every shim file is scanned (ShimCode.Read: block and line comments blanked, literals kept). A second caller
        // anywhere - a ribbon command ending the window (audit K1), a kernel path adding a Begin (K2) - must be
        // added here by a human-reviewed change.
        [TestCase(@"(?<!void\s+)\bBeginPythonRun\b", "PySandbox.cs=1")]
        [TestCase(@"(?<!void\s+)\bEndPythonRun\b", "PySandbox.cs=1")]
        [TestCase(@"\bvoid\s+(?:BeginPythonRun|EndPythonRun)\b", "SaveSyncGuard.cs=2")]
        [TestCase(@"\bPythonRun\s*\.", "SaveSyncGuard.cs=4")]
        [TestCase(@"\bPythonRun\b", "SaveSyncGuard.cs=5")]
        [TestCase(@"(?<!int\s+)\bPythonRunDepth\b", "PySandbox.cs=2")]
        [TestCase(@"\bint\s+PythonRunDepth\b", "SaveSyncGuard.cs=1")]
        [TestCase(@"(?<!string\?\s+)\bDepthChangedMessage\b", "PySandbox.cs=1")]
        [TestCase(@"\bSafeErrorWhenSet\b", "PySandbox.cs=2")]
        [TestCase(@"\bnew\s+PyRunFlag\b", "SaveSyncGuard.cs=1")]
        public void PythonRunFlag_HasExactlyTheExpectedCallers_ShimWide(string pattern, string expected)
        {
            var callers = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in ShimCode.AllShimFiles())
            {
                var count = System.Text.RegularExpressions.Regex.Matches(ShimCode.Read(file), pattern).Count;
                if (count > 0)
                {
                    callers[file] = count;
                }
            }

            var want = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in expected.Split(';'))
            {
                var parts = pair.Split('=');
                want[parts[0]] = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            }

            Assert.That(callers, Is.EqualTo(want), pattern);
        }

        // ---- N5: the three pre-event subscriptions ------------------------------------------------------------

        [TestCase("DocumentSaving")]
        [TestCase("DocumentSavingAs")]
        [TestCase("DocumentSynchronizingWithCentral")]
        public void SaveSyncGuard_EachPreEvent_IsSubscribedOnceInAttach_AndUnsubscribedOnceInDetach(string evt)
        {
            var code = ShimCode.Read("SaveSyncGuard.cs");
            var attach = SliceBetween(code, "internal static void Attach(", "internal static void Detach(");
            var detach = SliceBetween(code, "internal static void Detach(", "private static void OnDocumentSaving(");

            int Hits(string slice, string op) =>
                System.Text.RegularExpressions.Regex.Matches(slice,
                        @"controlled\.(DocumentSaving|DocumentSavingAs|DocumentSynchronizingWithCentral)\s*" + op + @"\s*On\1\s*;")
                    .Cast<System.Text.RegularExpressions.Match>().Count(m => m.Groups[1].Value == evt);

            Assert.That(Hits(attach, @"\+="), Is.EqualTo(1), "Attach subscribes " + evt + " to On" + evt + " once");
            Assert.That(Hits(detach, @"-="), Is.EqualTo(1), "Detach unsubscribes " + evt + " once");
            Assert.That(Hits(attach, @"-="), Is.EqualTo(0), "Attach never unsubscribes");
            Assert.That(Hits(detach, @"\+="), Is.EqualTo(0), "Detach never subscribes");
            Assert.That(RepoSource.Count(code, @"\bOn" + evt + @"\b"), Is.EqualTo(3), "the handler, its subscription and its unsubscription");

            // Nothing else is subscribed or unsubscribed in either method.
            Assert.That(RepoSource.Count(attach, @"\+="), Is.EqualTo(3));
            Assert.That(RepoSource.Count(attach, @"-="), Is.EqualTo(0));
            Assert.That(RepoSource.Count(detach, @"-="), Is.EqualTo(3));
            Assert.That(RepoSource.Count(detach, @"\+="), Is.EqualTo(0));
        }
    }
}
