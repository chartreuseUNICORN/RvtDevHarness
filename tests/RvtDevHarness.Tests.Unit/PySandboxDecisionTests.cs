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
    }
}
