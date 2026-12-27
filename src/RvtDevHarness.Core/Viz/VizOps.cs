using System;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Core.Docs;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>
    /// The <c>core.viz.*</c> ops: temporary graphics on the active view, so that common visual steps need no generated
    /// code. This half is Revit-free; Revit is reached through <see cref="IVizSession"/>, created inside the dispatched
    /// work item and never kept.
    ///
    /// Every op that edits the view, or draws in the harness frame, checks the human-opened gate as the first statement
    /// of its work item. Selecting, zooming, and listing or clearing overlays edit nothing and are not gated.
    /// </summary>
    internal static class VizOps
    {
        internal const string BadArguments = "bad-arguments";
        internal const string NoDocument = "no-document";
        internal const string ViewUnsupported = "view-unsupported";
        internal const string NothingMatched = "nothing-matched";
        internal const string OverlayRefused = "overlay-refused";

        internal const int MaxOverlayTriangles = 300000;
        internal const int MaxOverlayElements = 5000;
        internal const int MaxAnalysisElements = 2000;
        internal const int DefaultOverlayTransparency = 50;
        internal const string DefaultLayerName = "overlay";

        /// <summary>#71EDA9, the harness's own color.</summary>
        internal static readonly Rgb Accent = new Rgb(0x71, 0xED, 0xA9);

        private const int MaxListed = 50;

        private static readonly HashSet<string> Ungated = new HashSet<string>(StringComparer.Ordinal)
        {
            "select", "zoom", "overlay-list", "overlay-clear",
        };

        internal static IEnumerable<string> Verbs => VizRequest.Fields.Keys;

        internal static PipeResponse Handle(IHarnessKernel kernel, string verb, string op, string requestJson, Action? onQueued,
            Func<object, IVizSession> sessionFactory)
        {
            VizRequest request;
            try
            {
                request = VizRequest.Parse(verb, requestJson);
            }
            catch (VizArgumentException ex)
            {
                return DocOps.Refusal(op, BadArguments, ex.Message);
            }

            return kernel.Dispatch(op, request.Id, request.TimeoutMs, app =>
            {
                if (!Ungated.Contains(verb) && !kernel.GateOpen)
                {
                    return DocOps.GateClosed();
                }

                try
                {
                    return new Work(kernel, app, sessionFactory(app), request, op).Run(verb);
                }
                catch (VizArgumentException ex)
                {
                    return DocOps.Refusal(op, BadArguments, ex.Message);
                }
                catch (VizRefusedException ex)
                {
                    return DocOps.Refusal(op, ex.Code, ex.Message);
                }
                catch (Exception ex)
                {
                    kernel.Log("ERROR", "'" + op + "' failed.", ex);
                    return new ErrorResponse { Code = ErrorCodes.Exception, Message = ex.Message, Stack = ex.ToString() };
                }
            }, onQueued);
        }

        /// <summary>One work item.</summary>
        private sealed class Work
        {
            private readonly IHarnessKernel _kernel;
            private readonly object _app;
            private readonly IVizSession _session;
            private readonly VizRequest _request;
            private readonly string _op;
            private readonly VizView _view;
            private readonly Dictionary<string, object?> _data;

            internal Work(IHarnessKernel kernel, object app, IVizSession session, VizRequest request, string op)
            {
                _kernel = kernel;
                _app = app;
                _session = session;
                _request = request;
                _op = op;
                _view = session.ActiveView() ?? throw new VizRefusedException(NoDocument, "no document is open in Revit");
                _data = new Dictionary<string, object?>
                {
                    ["view"] = new Dictionary<string, object?> { ["id"] = _view.Id, ["name"] = _view.Name },
                };
            }

            internal PipeResponse Run(string verb)
            {
                switch (verb)
                {
                    case "isolate":
                        // The whole model: what an earlier isolate hid would otherwise not be found.
                        _session.Isolate(Targets(wholeModel: true));
                        break;
                    case "hide":
                        _session.Hide(Targets());
                        break;
                    case "select":
                        _session.Select(Targets());
                        break;
                    case "zoom":
                        _session.Zoom(Targets());
                        break;
                    case "reset":
                        Reset();
                        break;
                    case "color":
                        Color();
                        break;
                    case "overlay":
                        Overlay();
                        break;
                    case "overlay-list":
                        ListOverlays();
                        break;
                    case "overlay-clear":
                        _data["cleared"] = (long)_kernel.ClearOverlayLayers(_app, _view.Id, _request.Name);
                        ListOverlays();
                        break;
                    case "analysis":
                        Analysis();
                        break;
                    case "analysis-clear":
                        _data["cleared"] = _session.ClearAnalysis();
                        break;
                    default:
                        throw new InvalidOperationException("unknown visualization op '" + verb + "'");
                }
                return DocOps.Success(_op, _data);
            }

            private void Reset()
            {
                var ended = _session.ResetView();
                if (_kernel.ClearOverlayLayers(_app, _view.Id, null) > 0)
                {
                    ended.Add("overlays");
                }
                try
                {
                    if (_session.ClearAnalysis())
                    {
                        ended.Add("analysis display");
                    }
                }
                catch (VizRefusedException ex)
                {
                    _data["not_removed"] = ex.Message;
                }
                _data["removed"] = ended.ConvertAll(e => (object?)e);
            }

            private void Color()
            {
                var overrides = new List<ColorOverride>();
                if (_request.HasData)
                {
                    var values = Values();
                    var groups = VizPalette.Plan(_request, values);
                    foreach (var group in groups)
                    {
                        if (group.Members.Count > 0)
                        {
                            overrides.Add(Override(group.Color, group.Members.ConvertAll(i => values[i].Id)));
                        }
                    }
                    _data["legend"] = VizPalette.Legend(groups);
                }
                else
                {
                    overrides.Add(Override(_request.Color!.Value, Targets()));
                }

                _session.CheckCanColor();
                InFrame(opened => _session.Color(_request.FrameTitle, overrides, _request.Add || opened));
            }

            private ColorOverride Override(Rgb color, IEnumerable<long> ids)
            {
                var item = new ColorOverride { Color = color, Transparency = _request.Transparency ?? 0 };
                item.Ids.AddRange(ids);
                return item;
            }

            private void Overlay()
            {
                if (!_view.DrawsOverlays)
                {
                    throw new VizRefusedException(ViewUnsupported,
                        "overlays draw only in 3D, plan and section views; '" + _view.Name + "' is none of these");
                }

                var builder = new OverlayBuilder();
                var without = new List<long>();
                if (_request.HasData)
                {
                    var values = Values();
                    CheckCount(values.Count, MaxOverlayElements);
                    var groups = VizPalette.Plan(_request, values);
                    foreach (var group in groups)
                    {
                        foreach (var member in group.Members)
                        {
                            AddElement(builder, group.Color, values[member].Id, without);
                        }
                    }
                    _data["legend"] = VizPalette.Legend(groups);
                }
                else if (_request.HasTargets)
                {
                    var ids = Targets();
                    CheckCount(ids.Count, MaxOverlayElements);
                    foreach (var id in ids)
                    {
                        AddElement(builder, _request.Color ?? Accent, id, without);
                    }
                }
                AddShapes(builder);
                ListIds("without_geometry", without);

                var batches = builder.Build(_request.Transparency ?? DefaultOverlayTransparency);
                if (batches.Count == 0)
                {
                    throw new VizRefusedException(NothingMatched, "none of the elements has a surface to draw");
                }

                var layer = new OverlayLayer
                {
                    Name = _request.Name ?? DefaultLayerName,
                    Title = _request.Title,
                    ViewId = _view.Id,
                    Batches = batches,
                };
                InFrame(_ =>
                {
                    DropUnframedLayers();
                    var problem = _kernel.SetOverlayLayer(_app, layer);
                    if (problem != null)
                    {
                        throw new VizRefusedException(OverlayRefused, problem);
                    }
                });
                ListOverlays();
            }

            private void AddElement(OverlayBuilder builder, Rgb color, long id, List<long> without)
            {
                var triangles = _session.Triangles(id);
                if (triangles.Count == 0)
                {
                    without.Add(id);
                    return;
                }
                builder.AddTriangles(color, triangles);
                CheckSize(builder);
            }

            private void AddShapes(OverlayBuilder builder)
            {
                var valued = new List<VizShape>();
                foreach (var shape in _request.Shapes)
                {
                    if (shape.Value.HasValue && !shape.Color.HasValue)
                    {
                        valued.Add(shape);
                    }
                    else
                    {
                        builder.AddShape(shape, shape.Color ?? _request.Color ?? Accent);
                    }
                }

                if (valued.Count > 0)
                {
                    var groups = VizPalette.Plan(_request, valued.ConvertAll(s => new ElementValue { Number = s.Value }));
                    foreach (var group in groups)
                    {
                        foreach (var member in group.Members)
                        {
                            builder.AddShape(valued[member], group.Color);
                        }
                    }
                    _data["legend"] = VizPalette.Legend(groups);
                }
                CheckSize(builder);
            }

            private static void CheckSize(OverlayBuilder builder)
            {
                if (builder.TriangleCount > MaxOverlayTriangles)
                {
                    throw new VizRefusedException(OverlayRefused, "that is more than " + Text(MaxOverlayTriangles) +
                        " triangles; draw fewer elements, or use revit_show color, which has no such limit");
                }
            }

            private void Analysis()
            {
                var plan = new AnalysisPlan
                {
                    Style = _request.Style,
                    Title = _request.Title.Length > 0 ? _request.Title : _request.Parameter ?? "Values",
                    Unit = _request.Unit,
                    Faces = _request.Faces,
                    Palette = _request.Palette,
                    Steps = _request.Steps ?? VizPalette.DefaultSteps,
                    Transparency = _request.Transparency ?? 0,
                    Samples = _request.Samples,
                };

                var numbers = new List<double>();
                if (_request.HasData)
                {
                    plan.Values = Values();
                    CheckCount(plan.Values.Count, MaxAnalysisElements);
                    if (!plan.Values.TrueForAll(v => v.Number.HasValue))
                    {
                        throw new VizArgumentException("'" + _request.Parameter +
                            "' holds text, and an analysis display shows numbers only; use revit_show color");
                    }
                    numbers.AddRange(plan.Values.ConvertAll(v => v.Number!.Value));
                    if (plan.Unit.Length == 0 && _data.TryGetValue("unit", out var unit))
                    {
                        plan.Unit = unit as string ?? string.Empty;
                    }
                }
                else
                {
                    if (_request.HasTargets)
                    {
                        plan.SurfaceIds = Targets();
                        CheckCount(plan.SurfaceIds.Count, MaxAnalysisElements);
                    }
                    numbers.AddRange(plan.Samples.ConvertAll(s => s.Value ?? Length(s.Vector!)));
                }

                VizPalette.Range(_request, numbers, out var min, out var max);
                plan.Min = min;
                plan.Max = max;

                _session.CheckCanAnalyze();
                InFrame(_ =>
                {
                    var outcome = _session.ShowAnalysis(plan);
                    _data["shown"] = (long)outcome.Shown;
                    _data["range"] = new List<object?> { min, max };
                    _data["display_style"] = outcome.StyleName;
                    ListIds("without_geometry", outcome.Without);
                    if (outcome.SamplesOff > 0)
                    {
                        _data["samples_not_on_a_face"] = (long)outcome.SamplesOff;
                    }
                });
            }

            /// <summary>
            /// Opens the frame and does the work in it, as one step: when the work is refused or fails, a frame that this
            /// request opened goes with it. Layers left from a frame a person closed must not come back with a new one.
            /// </summary>
            private void InFrame(Action<bool> work)
            {
                _session.AsOne("visualization", () =>
                {
                    var opened = _session.OpenFrame(_request.FrameTitle);
                    if (opened)
                    {
                        _kernel.ClearOverlayLayers(_app, _view.Id, null);
                    }
                    work(opened);
                });
                _data["frame"] = _request.FrameTitle;
            }

            /// <summary>Layers whose frame a person closed are invisible for good, and would only use up the limit.</summary>
            private void DropUnframedLayers()
            {
                foreach (var info in _kernel.DescribeOverlayLayers(_app))
                {
                    if (!_session.ShowsFrame(info.ViewId))
                    {
                        _kernel.ClearOverlayLayers(_app, info.ViewId, info.Name);
                    }
                }
            }

            private void ListOverlays()
            {
                var list = new List<object?>();
                foreach (var info in _kernel.DescribeOverlayLayers(_app))
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["name"] = info.Name,
                        ["title"] = info.Title,
                        ["view_id"] = info.ViewId,
                        ["triangles"] = (long)info.Triangles,
                        ["lines"] = (long)info.Segments,
                    });
                }
                _data["overlays"] = list;
            }

            private List<long> Targets(bool wholeModel = false)
            {
                var targets = _session.Resolve(_request.Ids, _request.Categories, wholeModel);
                ListIds("not_found", targets.MissingIds);
                if (targets.Ids.Count == 0)
                {
                    throw new VizRefusedException(NothingMatched, _request.Categories.Count > 0
                        ? "no element of " + string.Join(", ", _request.Categories) + (wholeModel ? " is in the model" : " is visible in '" + _view.Name + "'")
                        : "none of these ids is an element of the active document");
                }
                CheckCount(targets.Ids.Count, VizRequest.MaxIds);
                _data["elements"] = (long)targets.Ids.Count;
                return targets.Ids;
            }

            private List<ElementValue> Values()
            {
                List<ElementValue> values;
                if (_request.Parameter != null)
                {
                    var read = _session.ReadParameter(Targets(), _request.Parameter);
                    values = read.Values;
                    _data["unit"] = read.Unit;
                    ListIds("without_value", read.Without);
                    if (values.Count == 0)
                    {
                        throw new VizRefusedException(NothingMatched, "none of these elements, or their types, has a value for a parameter called '" +
                            _request.Parameter + "'");
                    }
                }
                else
                {
                    var missing = new HashSet<long>(_session.Resolve(_request.Values.ConvertAll(v => v.Id), new string[0], false).MissingIds);
                    values = _request.Values.FindAll(v => !missing.Contains(v.Id));
                    ListIds("not_found", new List<long>(missing));
                    if (values.Count == 0)
                    {
                        throw new VizRefusedException(NothingMatched, "none of these ids is an element of the active document");
                    }
                }
                _data["elements"] = (long)values.Count;
                return values;
            }

            private static void CheckCount(int count, int max)
            {
                if (count > max)
                {
                    throw new VizRefusedException(BadArguments,
                        "that is " + Text(count) + " elements; the limit here is " + Text(max));
                }
            }

            /// <summary>Reports ids that dropped out: how many, and the first of them.</summary>
            private void ListIds(string key, List<long> ids)
            {
                if (ids.Count == 0)
                {
                    return;
                }
                var listed = new List<object?>();
                foreach (var id in ids.GetRange(0, Math.Min(ids.Count, MaxListed)))
                {
                    listed.Add(id);
                }
                _data[key] = new Dictionary<string, object?> { ["count"] = (long)ids.Count, ["ids"] = listed };
            }

            private static double Length(double[] v) => Math.Sqrt((v[0] * v[0]) + (v[1] * v[1]) + (v[2] * v[2]));

            private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
