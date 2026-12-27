using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RvtDevHarness.Core.Viz;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>The <c>core.viz.*</c> ops against a fake view and the real overlay store.</summary>
    [TestFixture]
    public class VizOpsTests
    {
        private const string Shape = "\"shapes\":[{\"type\":\"point\",\"points\":[[0,0,0]]}]";

        private DocFakeKernel _kernel = null!;
        private FakeVizSession _session = null!;

        [SetUp]
        public void SetUp()
        {
            _kernel = new DocFakeKernel { GateOpen = true };
            _session = new FakeVizSession();
        }

        private PipeResponse Send(string verb, string spec) =>
            VizOps.Handle(_kernel, verb, "core.viz." + verb, "{\"id\":\"r1\",\"timeoutMs\":5000,\"spec\":" + spec + "}", null, _ => _session);

        private Dictionary<string, object?> Ok(string verb, string spec)
        {
            var response = Send(verb, spec);
            Assert.That(response, Is.InstanceOf<CoreResultResponse>(), (response as ErrorResponse)?.Message);
            var result = (CoreResultResponse)response;
            Assert.That(result.Ok, Is.True, result.Data);
            return (Dictionary<string, object?>)JsonCodec.Parse(result.Data!)!;
        }

        private string Refused(string verb, string spec, string code)
        {
            var result = (CoreResultResponse)Send(verb, spec);
            Assert.That(result.Ok, Is.False, result.Data);
            Assert.That(result.Data, Does.Contain("\"" + code + "\""));
            return result.Data!;
        }

        // ---- the gate -----------------------------------------------------------------------------------------

        [TestCase("isolate", "{\"ids\":[1]}")]
        [TestCase("hide", "{\"ids\":[1]}")]
        [TestCase("reset", "{}")]
        [TestCase("color", "{\"ids\":[1],\"color\":\"#FF0000\",\"model\":\"M\"}")]
        [TestCase("overlay", "{\"ids\":[1],\"model\":\"M\"}")]
        [TestCase("analysis", "{\"values\":[{\"id\":1,\"value\":2}],\"model\":\"M\"}")]
        [TestCase("analysis-clear", "{}")]
        public void ViewEditingOps_NeedTheOpenGate(string verb, string spec)
        {
            _kernel.GateOpen = false;

            var response = Send(verb, spec);

            Assert.That((response as ErrorResponse)?.Code, Is.EqualTo(ErrorCodes.GateClosed));
            Assert.That(_session.Calls, Is.Empty);
            Assert.That(_kernel.Overlays.Layers, Is.Empty);

            _kernel.GateOpen = true;
            Ok(verb, spec);
        }

        [TestCase("select", "{\"ids\":[1]}")]
        [TestCase("zoom", "{\"ids\":[1]}")]
        [TestCase("overlay-list", "{}")]
        [TestCase("overlay-clear", "{}")]
        public void OpsThatEditNothing_WorkWithTheGateClosed(string verb, string spec)
        {
            _kernel.GateOpen = false;
            Ok(verb, spec);
        }

        [Test]
        public void EveryVerb_IsCoveredByOneOfTheTwoGateTests()
        {
            Assert.That(VizOps.Verbs.Count(), Is.EqualTo(11));
        }

        // ---- arguments ----------------------------------------------------------------------------------------

        [TestCase("isolate", "{}", "needs ids or categories")]
        [TestCase("isolate", "{\"ids\":[0]}", "positive whole numbers")]
        [TestCase("isolate", "{\"ids\":[1],\"color\":\"#FF0000\"}", "does not apply to isolate")]
        [TestCase("reset", "{\"ids\":[1]}", "takes no arguments")]
        [TestCase("color", "{\"ids\":[1],\"color\":\"#FF0000\"}", "model is required")]
        [TestCase("color", "{\"ids\":[1],\"model\":\"M\"}", "color needs a color")]
        [TestCase("color", "{\"ids\":[1],\"color\":\"red\",\"model\":\"M\"}", "#FF8800")]
        [TestCase("color", "{\"values\":[{\"id\":1,\"value\":1}],\"ids\":[1],\"model\":\"M\"}", "already names its elements")]
        [TestCase("color", "{\"values\":[{\"id\":1,\"value\":1},{\"id\":1,\"value\":2}],\"model\":\"M\"}", "twice")]
        [TestCase("color", "{\"ids\":[1],\"parameter\":\"Area\",\"min\":3,\"max\":3,\"model\":\"M\"}", "min must be below max")]
        [TestCase("color", "{\"ids\":[1],\"color\":\"#FF0000\",\"model\":\"a\\nb\"}", "control characters")]
        [TestCase("overlay", "{\"model\":\"M\"}", "something to draw")]
        [TestCase("overlay", "{\"model\":\"M\",\"shapes\":[{\"type\":\"box\",\"points\":[[0,0,0]]}]}", "exactly two points")]
        [TestCase("overlay", "{\"model\":\"M\",\"shapes\":[{\"type\":\"line\",\"points\":[[0,0],[1,1]]}]}", "[x, y, z]")]
        [TestCase("overlay", "{\"model\":\"M\",\"shapes\":[{\"type\":\"point\",\"points\":[[0,0,0]],\"label\":\"x\"}]}", "no field 'label'")]
        [TestCase("analysis", "{\"model\":\"M\",\"samples\":[{\"point\":[0,0,0],\"value\":1}]}", "whose faces to paint")]
        [TestCase("analysis", "{\"model\":\"M\",\"style\":\"vectors\",\"samples\":[{\"point\":[0,0,0],\"value\":1}]}", "needs a vector")]
        [TestCase("analysis", "{\"model\":\"M\",\"values\":[{\"id\":1,\"value\":\"a\"}]}", "numbers only")]
        [TestCase("color", "{\"ids\":[1],\"color\":\"#FF0000\",\"palette\":\"heat\",\"model\":\"M\"}", "need data to color by")]
        [TestCase("overlay", "{\"values\":[{\"id\":1,\"value\":1}],\"color\":\"#FF0000\",\"model\":\"M\"}", "not both")]
        [TestCase("overlay", "{\"model\":\"M\",\"shapes\":[{\"type\":\"point\",\"points\":[[1e300,0,0]]}]}", "too large")]
        [TestCase("analysis", "{\"values\":[{\"id\":1,\"value\":1}],\"style\":\"markers\",\"faces\":\"top\",\"model\":\"M\"}", "surface and bands")]
        public void BadArguments_AreNamed_AndNeverReachRevit(string verb, string spec, string expected)
        {
            Assert.That(Refused(verb, spec, VizOps.BadArguments), Does.Contain(expected));
            Assert.That(_kernel.DispatchCalls, Is.Zero);
        }

        [Test]
        public void Model_IsAcceptedWhereNoFrameIsOpened()
        {
            Ok("isolate", "{\"ids\":[1],\"model\":\"M\"}");
            Assert.That(_session.Frame, Is.Null, "hide and isolate use Revit's own temporary mode");
        }

        [Test]
        public void TheEnvelope_ReachesTheDispatcher()
        {
            Ok("select", "{\"ids\":[1]}");
            Assert.That((_kernel.LastRequestId, _kernel.LastTimeoutMs, _kernel.LastOpLabel), Is.EqualTo(("r1", 5000L, "core.viz.select")));
        }

        // ---- targets ------------------------------------------------------------------------------------------

        [Test]
        public void Isolate_ReportsWhatWasNotFound()
        {
            var data = Ok("isolate", "{\"ids\":[4,99],\"categories\":[\"Walls\"]}");

            Assert.That(_session.Calls, Is.EqualTo(new[] { "isolate 4,1,2,3" }));
            Assert.That(data["elements"], Is.EqualTo(4L));
            Assert.That(JsonCodec.Serialize(data["not_found"]), Is.EqualTo("{\"count\":1,\"ids\":[99]}"));
        }

        [Test]
        public void NothingMatched_IsRefused_AndChangesNothing()
        {
            Refused("hide", "{\"ids\":[99]}", VizOps.NothingMatched);
            Refused("color", "{\"categories\":[\"Doors\"],\"color\":\"#FF0000\",\"model\":\"M\"}", VizOps.NothingMatched);
            Assert.That(_session.Calls, Is.Empty);
        }

        [Test]
        public void NoDocument_IsRefused()
        {
            _session.View = null;
            Refused("overlay-list", "{}", VizOps.NoDocument);
        }

        // ---- frame and color ----------------------------------------------------------------------------------

        [Test]
        public void TheFrame_CarriesTheModelName()
        {
            var data = Ok("color", "{\"ids\":[1,2],\"color\":\"#102030\",\"transparency\":40,\"model\":\"Claude Opus\"}");

            Assert.That(data["frame"], Is.EqualTo("RvtDevHarness - Claude Opus"));
            Assert.That(_session.Frame, Is.EqualTo("RvtDevHarness - Claude Opus"));
            Assert.That(_session.Overrides.Single().Color.Hex, Is.EqualTo("#102030"));
            Assert.That(_session.Overrides.Single().Transparency, Is.EqualTo(40));
        }

        [Test]
        public void ColorByValue_GroupsElements_AndReturnsTheLegend()
        {
            var data = Ok("color", "{\"values\":[{\"id\":1,\"value\":0},{\"id\":2,\"value\":10},{\"id\":3,\"value\":10},{\"id\":99,\"value\":5}],\"steps\":2,\"model\":\"M\"}");

            Assert.That(_session.Overrides.Select(o => string.Join(",", o.Ids)), Is.EqualTo(new[] { "1", "2,3" }));
            Assert.That(JsonCodec.Serialize(data["legend"]), Is.EqualTo(
                "[{\"color\":\"#440154\",\"label\":\"0 to 5\",\"count\":1},{\"color\":\"#FDE725\",\"label\":\"5 to 10\",\"count\":2}]"));
            Assert.That(data.ContainsKey("not_found"), Is.True);
        }

        [Test]
        public void ColorByParameter_WithNoValues_IsRefusedBeforeTheFrameOpens()
        {
            Refused("color", "{\"ids\":[1],\"parameter\":\"Nope\",\"model\":\"M\"}", VizOps.NothingMatched);
            Assert.That(_session.Frame, Is.Null);
        }

        // ---- overlays -----------------------------------------------------------------------------------------

        [Test]
        public void Overlay_DrawsInTheActiveView_ReplacesItsNamesake_AndReportsElementsWithoutASurface()
        {
            var data = Ok("overlay", "{\"ids\":[1,9],\"model\":\"M\",\"name\":\"a\"," + Shape + "}");
            Ok("overlay", "{\"model\":\"M\",\"name\":\"a\"," + Shape + "}");
            Ok("overlay", "{\"model\":\"M\",\"name\":\"b\"," + Shape + "}");

            Assert.That(JsonCodec.Serialize(data["without_geometry"]), Is.EqualTo("{\"count\":1,\"ids\":[9]}"));
            Assert.That(((List<object?>)data["overlays"]!).Count, Is.EqualTo(1));
            Assert.That(_kernel.Overlays.Layers.Select(l => l.Layer.Name + l.Layer.ViewId), Is.EqualTo(new[] { "a7", "b7" }));
        }

        [Test]
        public void ANewlyOpenedFrame_DoesNotBringBackOldOverlays()
        {
            Ok("overlay", "{\"model\":\"M\",\"name\":\"old\"," + Shape + "}");
            _session.Frame = null; // the user closed it in Revit

            Ok("overlay", "{\"model\":\"M\",\"name\":\"new\"," + Shape + "}");

            Assert.That(_kernel.Overlays.Layers.Single().Layer.Name, Is.EqualTo("new"));
        }

        [Test]
        public void Overlay_InAViewThatCannotDrawIt_IsRefusedWithoutAFrame()
        {
            _session.View!.DrawsOverlays = false;
            Refused("overlay", "{\"model\":\"M\"," + Shape + "}", VizOps.ViewUnsupported);
            Assert.That(_session.Frame, Is.Null);
        }

        [Test]
        public void Overlay_OfElementsWithoutASurface_IsRefusedWithoutAFrame()
        {
            Refused("overlay", "{\"model\":\"M\",\"ids\":[9]}", VizOps.NothingMatched);
            Assert.That(_session.Frame, Is.Null);
        }

        [Test]
        public void OverlayClear_TakesOneNameOrAll()
        {
            foreach (var name in new[] { "a", "b", "c" })
            {
                Ok("overlay", "{\"model\":\"M\",\"name\":\"" + name + "\"," + Shape + "}");
            }

            Assert.That(Ok("overlay-clear", "{\"name\":\"a\"}")["cleared"], Is.EqualTo(1L));
            Assert.That(Ok("overlay-clear", "{}")["cleared"], Is.EqualTo(2L));
        }

        [Test]
        public void Reset_RemovesEverythingTheHarnessShows()
        {
            Ok("overlay", "{\"model\":\"M\"," + Shape + "}");
            _session.HasAnalysis = true;

            var data = Ok("reset", "{}");

            Assert.That(data["removed"], Is.EqualTo(new List<object?> { "frame", "overlays", "analysis display" }));
            Assert.That(_kernel.Overlays.Layers, Is.Empty);
        }

        // ---- analysis -----------------------------------------------------------------------------------------

        [Test]
        public void Analysis_FromAParameter_TakesItsUnitAndRange()
        {
            _session.Parameter = new ParameterValues { Unit = "m²" };
            _session.Parameter.Values.Add(new ElementValue { Id = 1, Number = 4 });
            _session.Parameter.Values.Add(new ElementValue { Id = 2, Number = 12 });

            var data = Ok("analysis", "{\"ids\":[1,2],\"parameter\":\"Area\",\"model\":\"M\"}");

            var plan = _session.Plan!;
            Assert.That((plan.Title, plan.Unit, plan.Min, plan.Max, plan.Style), Is.EqualTo(("Area", "m²", 4d, 12d, "surface")));
            Assert.That(data["frame"], Is.EqualTo("RvtDevHarness - M"));
            Assert.That(data["shown"], Is.EqualTo(2L));
        }

        [Test]
        public void Analysis_ConvertsSamplePointsToFeet_AndRangesVectorsByLength()
        {
            Ok("analysis", "{\"style\":\"vectors\",\"length_unit\":\"m\",\"samples\":[{\"point\":[0.3048,0,0],\"vector\":[3,4,0]}],\"model\":\"M\"}");

            Assert.That(_session.Plan!.Samples[0].Point[0], Is.EqualTo(1).Within(1e-9));
            Assert.That(_session.Plan.Max, Is.EqualTo(5));
        }

        [Test]
        public void AFailureInsideTheFrame_TakesTheFrameBack([Values] bool refusal)
        {
            _session.AnalysisRefusal = refusal ? new VizArgumentException("too many faces") : new InvalidOperationException("boom");

            var response = Send("analysis", "{\"values\":[{\"id\":1,\"value\":2}],\"model\":\"M\"}");

            Assert.That(response is ErrorResponse || !((CoreResultResponse)response).Ok, Is.True);
            Assert.That(_session.Frame, Is.Null);
        }

        [Test]
        public void AnotherToolsAnalysis_IsRefusedBeforeAnyEdit()
        {
            _session.CannotAnalyze = new VizRefusedException("analysis-in-use", "another tool's results are shown");
            Refused("analysis", "{\"values\":[{\"id\":1,\"value\":2}],\"model\":\"M\"}", "analysis-in-use");
            Assert.That(_session.Calls, Is.Empty);
        }

        [Test]
        public void Overlay_DropsLayersWhoseFrameIsGone()
        {
            Ok("overlay", "{\"model\":\"M\"," + Shape + "}");
            _session.View = new VizView { Id = 8, Name = "Level 2", DrawsOverlays = true };
            _session.Frame = null;

            Ok("overlay", "{\"model\":\"M\"," + Shape + "}");

            Assert.That(_kernel.Overlays.Layers.Select(l => l.Layer.ViewId), Is.EqualTo(new[] { 8L }));
        }

        // ---- palette, builder and store -----------------------------------------------------------------------

        private static VizRequest Request(string spec) => VizRequest.Parse("color", "{\"spec\":" + spec + "}");

        [Test]
        public void Palette_ValuesOutsideTheRange_TakeTheEndColors_AndEqualValuesOneColor()
        {
            var ranged = Request("{\"values\":[{\"id\":1,\"value\":-50},{\"id\":2,\"value\":999}],\"min\":0,\"max\":10,\"steps\":3,\"model\":\"M\"}");
            Assert.That(VizPalette.Plan(ranged, ranged.Values).Select(g => g.Members.Count), Is.EqualTo(new[] { 1, 0, 1 }));

            var equal = Request("{\"values\":[{\"id\":1,\"value\":5},{\"id\":2,\"value\":5}],\"model\":\"M\"}");
            Assert.That(VizPalette.Plan(equal, equal.Values).Select(g => g.Label + "/" + g.Members.Count), Is.EqualTo(new[] { "5/2" }));
        }

        [Test]
        public void Palette_Diverging_IsEvenAroundItsCenter()
        {
            var request = Request("{\"values\":[{\"id\":1,\"value\":8},{\"id\":2,\"value\":13}],\"palette\":\"diverging\",\"center\":10,\"model\":\"M\"}");
            VizPalette.Range(request, request.Values.Select(v => v.Number!.Value), out var min, out var max);
            Assert.That((min, max), Is.EqualTo((7d, 13d)));
        }

        [Test]
        public void Palette_Text_CollectsRareValuesUnderOther()
        {
            var values = Enumerable.Range(0, 12).Select(i => new ElementValue { Id = i + 1, Text = "t" + i.ToString("00") }).ToList();
            var groups = VizPalette.Plan(Request("{\"ids\":[1],\"color\":\"#FF0000\",\"model\":\"M\"}"), values);
            Assert.That(groups.Count, Is.EqualTo(11));
            Assert.That(groups.Last().Label, Is.EqualTo("other (2 values)"));
            Assert.That(groups.Select(g => g.Color).Distinct().Count(), Is.EqualTo(11));
        }

        [Test]
        public void Builder_Shapes_HaveTheirSizeAndCounts()
        {
            var shapes = VizRequest.Parse("overlay", "{\"spec\":{\"model\":\"M\",\"length_unit\":\"in\",\"shapes\":[" +
                "{\"type\":\"point\",\"points\":[[12,0,0]],\"size\":24},{\"type\":\"box\",\"points\":[[0,0,0],[12,24,36]]}," +
                "{\"type\":\"line\",\"points\":[[0,0,0],[12,0,0],[24,0,0]]}]}}").Shapes;

            List<OverlayBatch> Build(VizShape shape)
            {
                var builder = new OverlayBuilder();
                builder.AddShape(shape, VizOps.Accent);
                return builder.Build(25);
            }

            var marker = Build(shapes[0]).Single();
            Assert.That(marker.Positions.Length, Is.EqualTo(8 * 9));
            Assert.That((marker.Positions.Max(), marker.Positions.Min()), Is.EqualTo((2f, -1f)), "a 2 ft marker at x = 1 ft");

            var box = Build(shapes[1]);
            Assert.That(box.Select(b => b.Kind + b.Positions.Length + "/" + b.Transparency), Is.EqualTo(new[]
            {
                OverlayBatchKinds.Triangles + "108/" + 0.25, OverlayBatchKinds.Lines + "72/0",
            }));
            Assert.That(Build(shapes[2]).Single().Positions.Length, Is.EqualTo(12));
        }

        [Test]
        public void Store_KeepsDocumentsApart_AndCopiesWhatItIsGiven()
        {
            var store = new DataOverlayStore();
            var layer = Layer("a");
            Assert.That(store.Set(1, layer, DateTime.UtcNow), Is.Null);
            Assert.That(store.Set(2, layer, DateTime.UtcNow), Is.Null);
            layer.Batches[0].Positions[0] = float.NaN;

            Assert.That(store.Layers[0].Layer.Batches[0].Positions[0], Is.Zero);
            Assert.That(store.Layers[0].DrawsIn(1, 7) && !store.Layers[0].DrawsIn(1, 8) && !store.Layers[0].DrawsIn(2, 7), Is.True);
            Assert.That(store.Clear(1, 0, null), Is.EqualTo(1));
            Assert.That(store.Describe(2).Single().Triangles, Is.EqualTo(1));
        }

        [Test]
        public void Store_RefusesWhatItCouldNotDraw()
        {
            var store = new DataOverlayStore();
            void Bad(Action<OverlayLayer> spoil)
            {
                var layer = Layer("a");
                spoil(layer);
                Assert.That(store.Set(1, layer, DateTime.UtcNow), Is.Not.Null);
            }

            Bad(l => l.Name = "");
            Bad(l => l.ViewId = 0);
            Bad(l => l.Batches.Clear());
            Bad(l => l.Batches[0].Kind = "x");
            Bad(l => l.Batches[0].Positions = new float[8]);
            Bad(l => l.Batches[0].Positions[3] = float.PositiveInfinity);
            Bad(l => l.Batches[0].Transparency = double.NaN);
            Assert.That(store.Set(1, null, DateTime.UtcNow), Is.Not.Null);
            Assert.That(store.Layers, Is.Empty);

            for (var i = 0; i < DataOverlayStore.MaxLayers; i++)
            {
                Assert.That(store.Set(1, Layer("n" + i), DateTime.UtcNow), Is.Null);
            }
            Assert.That(store.Set(1, Layer("one more"), DateTime.UtcNow), Does.Contain("already 16"));
            Assert.That(store.Set(1, Layer("n0"), DateTime.UtcNow), Is.Null, "replacing one is fine when full");
        }

        private static OverlayLayer Layer(string name) => new OverlayLayer
        {
            Name = name,
            ViewId = 7,
            Batches = new List<OverlayBatch> { new OverlayBatch { Kind = OverlayBatchKinds.Triangles, Positions = new float[9] } },
        };
    }
}
