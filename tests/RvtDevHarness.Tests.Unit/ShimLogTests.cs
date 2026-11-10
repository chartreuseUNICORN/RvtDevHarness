using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit-free coverage of <see cref="ShimLog.BuildClefLine"/> (link-compiled into this project,
    /// design §13, mirrors <see cref="LoaderNet48Tests"/>): the pure CLEF-compact JSON builder, tested
    /// without touching <see cref="ShimLog.Init"/>/disk so these tests never write under
    /// %LOCALAPPDATA%\RvtDevHarness.
    /// </summary>
    [TestFixture]
    public class ShimLogTests
    {
        [Test]
        public void BuildClefLine_InformationLevel_ParsesAndOmitsAtLKey()
        {
            var json = ShimLog.BuildClefLine("hello world", "Information", null, 4242, "abcd1234");

            var parsed = JsonCodec.Parse(json) as Dictionary<string, object?>;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["@mt"], Is.EqualTo("hello world"));
            Assert.That(parsed.ContainsKey("@l"), Is.False, "CLEF omits @l at Information level.");
            Assert.That(parsed.ContainsKey("@x"), Is.False);
            Assert.That(parsed["Session"], Is.EqualTo(4242));
            Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"));
            Assert.That(parsed["@t"], Is.TypeOf<string>());
        }

        [Test]
        public void BuildClefLine_ErrorLevel_ParsesWithAtLAndAtXKeys()
        {
            var ex = new InvalidOperationException("boom");

            var json = ShimLog.BuildClefLine("it broke", "Error", ex, 99, "runrun01");

            var parsed = JsonCodec.Parse(json) as Dictionary<string, object?>;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!["@mt"], Is.EqualTo("it broke"));
            Assert.That(parsed["@l"], Is.EqualTo("Error"));
            Assert.That(parsed["@x"] as string, Does.Contain("boom"));
            Assert.That(parsed["Session"], Is.EqualTo(99));
            Assert.That(parsed["RunId"], Is.EqualTo("runrun01"));
        }

        // -------- request scope ids in the CLEF line (WP-1.7) --------

        [Test]
        public void BuildClefLine_WithoutScopeIds_OmitsHarnessRunAndReqId()
        {
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(ShimLog.BuildClefLine("m", "Information", null, 1, "abcd1234"))!;

            Assert.That(parsed.ContainsKey("HarnessRun"), Is.False);
            Assert.That(parsed.ContainsKey("ReqId"), Is.False);
            Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"));
        }

        [Test]
        public void BuildClefLine_WithScopeIds_AddsHarnessRunAndReqId_AndKeepsSessionRunId()
        {
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(ShimLog.BuildClefLine("m", "Information", null, 1, "abcd1234", "r-1", "q-9"))!;

            Assert.That(parsed["HarnessRun"], Is.EqualTo("r-1"));
            Assert.That(parsed["ReqId"], Is.EqualTo("q-9"));
            Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"), "RunId stays the per-session id");
        }

        [Test]
        public void BuildClefLine_HostileIds_StayOneJsonLine()
        {
            // Unsanitised on purpose: the JSON writer alone must keep it inside one line and one value.
            const string hostile = "a\r\n{\"@mt\":\"forged\"}";

            var json = ShimLog.BuildClefLine("m", "Information", null, 1, "abcd1234", hostile, hostile);

            Assert.That(json, Does.Not.Contain("\r"));
            Assert.That(json, Does.Not.Contain("\n"));
            var parsed = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
            Assert.That(parsed["@mt"], Is.EqualTo("m"));
            Assert.That(parsed["HarnessRun"], Is.EqualTo(hostile));
            Assert.That(parsed["ReqId"], Is.EqualTo(hostile));
            Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"));
        }

        // -------- RunScope --------

        [Test]
        public void RunScope_EnterDispose_SetsAndRestores()
        {
            Assert.That(RunScope.Current, Is.Null);

            var scope = RunScope.Enter("r", "q");
            try
            {
                Assert.That(RunScope.Current, Is.SameAs(scope));
                Assert.That(RunScope.CurrentRunId, Is.EqualTo("r"));
                Assert.That(RunScope.CurrentReqId, Is.EqualTo("q"));
            }
            finally
            {
                scope.Dispose();
            }

            Assert.That(RunScope.Current, Is.Null);
            Assert.DoesNotThrow(() => scope.Dispose());
            Assert.That(RunScope.Current, Is.Null, "a second Dispose changes nothing");
        }

        [Test]
        public void RunScope_SecondDisposeOfAnInnerScope_DoesNotDisturbTheOuterOne()
        {
            using (RunScope.Enter("o", "1"))
            {
                var inner = RunScope.Enter("i", "2");
                inner.Dispose();
                Assert.That(RunScope.CurrentRunId, Is.EqualTo("o"));

                inner.Dispose();
                Assert.That(RunScope.CurrentRunId, Is.EqualTo("o"), "an idempotent Dispose must not pop the outer scope");
            }

            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void RunScope_LateSecondDisposeOfAFinishedScope_DoesNotPopTheNextRequestsScope()
        {
            var first = RunScope.Enter("a", "1");
            first.Dispose();

            using (RunScope.Enter("b", "2"))
            {
                first.Dispose();
                Assert.That(RunScope.CurrentRunId, Is.EqualTo("b"), "a disposed scope must never touch the current one again");
                Assert.That(RunScope.CurrentReqId, Is.EqualTo("2"));
            }

            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void RunScope_Nested_RestoresPrevious()
        {
            using (RunScope.Enter("o", "1"))
            {
                using (RunScope.Enter("i", "2"))
                {
                    Assert.That(RunScope.CurrentRunId, Is.EqualTo("i"));
                    Assert.That(RunScope.CurrentReqId, Is.EqualTo("2"));
                }

                Assert.That(RunScope.CurrentRunId, Is.EqualTo("o"));
                Assert.That(RunScope.CurrentReqId, Is.EqualTo("1"));
            }

            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void RunScope_ExceptionInsideTheScope_StillRestores()
        {
            Assert.Throws<InvalidOperationException>(() =>
            {
                using (RunScope.Enter("r", "q"))
                {
                    throw new InvalidOperationException("boom");
                }
            });

            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void RunScope_DoesNotLeakIntoTheNextRequestOnTheSameThread()
        {
            string? seenBySecond = "unset";

            using (RunScope.Enter("first", "1"))
            {
            }

            // The next "request" on this thread arrives without a run id.
            using (RunScope.Enter(null, "2"))
            {
                seenBySecond = RunScope.CurrentRunId;
            }

            Assert.That(seenBySecond, Is.Null);
            Assert.That(RunScope.Current, Is.Null);
        }

        [Test]
        public void RunScope_IsPerThread()
        {
            using (RunScope.Enter("r", "q"))
            {
                var other = Task.Run(() => RunScope.Current).Result;

                Assert.That(other, Is.Null);
                Assert.That(RunScope.CurrentRunId, Is.EqualTo("r"));
            }
        }

        [TestCase("abc-1_2.3:4", "abc-1_2.3:4")]
        [TestCase("a b", "a_b")]
        [TestCase("a\r\nb", "a__b")]
        [TestCase("x]y[z", "x_y_z")]
        [TestCase("\u00e9", "_")]
        [TestCase("\u2028", "_")]
        [TestCase("\u2029", "_")]
        [TestCase("\u0085", "_")]
        [TestCase("a\0b", "a_b")]
        [TestCase("\"\\/{}", "_____")]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void RunScope_Sanitize(string? input, string? expected)
        {
            Assert.That(RunScope.Sanitize(input), Is.EqualTo(expected));
            Assert.That(RunScope.Sanitize(RunScope.Sanitize(input)), Is.EqualTo(RunScope.Sanitize(input)), "idempotent");
        }

        [Test]
        public void RunScope_Sanitize_CapsTheLength()
        {
            Assert.That(RunScope.Sanitize(new string('a', 100)), Is.EqualTo(new string('a', RunScope.MaxLength)));
            Assert.That(RunScope.MaxLength, Is.EqualTo(64));
        }

        [Test]
        public void RunScope_EnterWithEmptyIds_HasNullIds()
        {
            using (RunScope.Enter("", ""))
            {
                Assert.That(RunScope.Current, Is.Not.Null);
                Assert.That(RunScope.CurrentRunId, Is.Null);
                Assert.That(RunScope.CurrentReqId, Is.Null);
            }
        }

        [Test]
        public void RunScope_Enter_SanitisesOnce_SoAHostileIdCannotBreakOrForgeALine()
        {
            // CR/LF, a tag-closing ']', spaces, a fake SECURITY prefix and a 1 MB tail.
            var hostile = "x]\r\n2026-01-01 00:00:00.000 +00:00 [ERR] (S1/abcd1234) SECURITY: forged" + new string('A', 1024 * 1024);

            using (RunScope.Enter(hostile, hostile))
            {
                var runId = RunScope.CurrentRunId!;
                var reqId = RunScope.CurrentReqId!;
                Assert.That(runId.Length, Is.EqualTo(RunScope.MaxLength));
                Assert.That(reqId, Is.EqualTo(runId));

                var text = ShimLog.BuildTextLine("T", "INF", 42, "abcd1234", runId, "hello", null);
                Assert.That(text, Does.Not.Contain("\r"));
                Assert.That(text, Does.Not.Contain("\n"));
                Assert.That(text, Does.Not.Contain(" SECURITY:"));
                Assert.That(text, Is.EqualTo("T [INF] (S42/abcd1234) [run=" + runId + "] hello"));
                Assert.That(runId, Does.Not.Contain("]").And.Not.Contain("[").And.Not.Contain(" "));
                Assert.That(text.IndexOf(']', text.IndexOf("[run=", StringComparison.Ordinal)), Is.EqualTo(text.Length - " hello".Length - 1), "the tag closes only where the builder closes it");

                var clef = ShimLog.BuildClefLine("hello", "Information", null, 42, "abcd1234", runId, reqId);
                Assert.That(clef, Does.Not.Contain("\r").And.Not.Contain("\n"));
                var parsed = (Dictionary<string, object?>)JsonCodec.Parse(clef)!;
                Assert.That(parsed["@mt"], Is.EqualTo("hello"));
                Assert.That(parsed["RunId"], Is.EqualTo("abcd1234"));
                Assert.That(parsed["HarnessRun"], Is.EqualTo(runId));
                Assert.That(parsed["ReqId"], Is.EqualTo(reqId));
            }
        }

        // -------- text line --------

        [Test]
        public void BuildTextLine_WithRunId_AppendsRunTag_WithoutOmitsIt()
        {
            Assert.That(ShimLog.BuildTextLine("T", "INF", 42, "abcd1234", "r-1", "hello", null), Is.EqualTo("T [INF] (S42/abcd1234) [run=r-1] hello"));
            Assert.That(ShimLog.BuildTextLine("T", "INF", 42, "abcd1234", null, "hello", null), Is.EqualTo("T [INF] (S42/abcd1234) hello"));
            Assert.That(ShimLog.BuildTextLine("T", "DBG", 1, "s", null, string.Empty, null), Does.Not.Contain("[run="));

            var ex = new InvalidOperationException("boom");
            var withEx = ShimLog.BuildTextLine("T", "ERR", 42, "abcd1234", "r-1", "it broke", ex);
            Assert.That(withEx, Is.EqualTo("T [ERR] (S42/abcd1234) [run=r-1] it broke" + Environment.NewLine + ex));
            Assert.That(withEx, Does.EndWith(Environment.NewLine + ex));
        }
    }
}
