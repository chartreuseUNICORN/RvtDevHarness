using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>The Revit side of the visualization ops. Lives for one work item on the UI thread.</summary>
    internal sealed class RevitVizSession : IVizSession
    {
        /// <summary>The harness's own results and display styles start with this, and nothing else is ever removed.</summary>
        private const string OwnPrefix = "RvtDevHarness ";

        /// <summary>How far overlay surfaces stand off the element, in feet, so the two do not flicker through each other.</summary>
        private const double Lift = 0.01;

        /// <summary>A sample farther than this from every face, in feet, is reported instead of painted.</summary>
        private const double SampleReach = 3;

        private const int MaxFaces = 3000;

        private const int MaxProjections = 500000;

        /// <summary>The most domain points Revit accepts in one primitive.</summary>
        private const int MaxPointsPerPrimitive = 1000;

        private readonly UIDocument? _ui;
        private readonly Document _doc;
        private readonly View _view;

        internal RevitVizSession(UIApplication app)
        {
            _ui = app.ActiveUIDocument;
            _doc = _ui?.Document!;
            _view = _ui?.ActiveGraphicalView!;
        }

        public VizView? ActiveView()
        {
            if (_ui == null || _doc == null)
            {
                return null;
            }
            if (_view == null)
            {
                throw new VizRefusedException(VizOps.ViewUnsupported, "no graphical view is active; ask the user to open a plan, section or 3D view");
            }
            return new VizView
            {
                Id = Raw(_view.Id),
                Name = _view.Name,
                DrawsOverlays = _view is View3D || _view is ViewPlan || _view is ViewSection,
            };
        }

        // --- finding elements and values ------------------------------------------------------------------------

        public VizTargets Resolve(IReadOnlyList<long> ids, IReadOnlyList<string> categories, bool wholeModel)
        {
            var targets = new VizTargets();
            var seen = new HashSet<long>();
            foreach (var id in ids)
            {
                if (Find(id) == null)
                {
                    targets.MissingIds.Add(id);
                }
                else if (seen.Add(id))
                {
                    targets.Ids.Add(id);
                }
            }

            foreach (var name in categories)
            {
                using (var collector = wholeModel ? new FilteredElementCollector(_doc) : new FilteredElementCollector(_doc, _view.Id))
                {
                    foreach (var id in collector.OfCategoryId(FindCategory(name)).WhereElementIsNotElementType().ToElementIds())
                    {
                        if (seen.Add(Raw(id)))
                        {
                            targets.Ids.Add(Raw(id));
                        }
                    }
                }
            }
            return targets;
        }

        /// <summary>By the name Revit shows, or by built-in name (OST_Walls), which does not depend on its language.</summary>
        private ElementId FindCategory(string name)
        {
            if (name.StartsWith("OST_", StringComparison.Ordinal) && Enum.TryParse<BuiltInCategory>(name, out var builtIn))
            {
                return new ElementId(builtIn);
            }
            foreach (Category category in _doc.Settings.Categories)
            {
                if (string.Equals(category.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return category.Id;
                }
            }
            throw new VizArgumentException("this document has no category called '" + name +
                "'; use the name Revit shows, or a built-in name such as OST_Walls");
        }

        public ParameterValues ReadParameter(IReadOnlyList<long> ids, string name)
        {
            var result = new ParameterValues();
            foreach (var id in ids)
            {
                var element = Find(id);
                var parameter = element?.LookupParameter(name);
                if (element != null && (parameter == null || !parameter.HasValue))
                {
                    parameter = _doc.GetElement(element.GetTypeId())?.LookupParameter(name);
                }

                var value = parameter != null && parameter.HasValue ? Read(id, parameter, result) : null;
                if (value == null)
                {
                    result.Without.Add(id);
                }
                else
                {
                    result.Values.Add(value);
                }
            }
            return result;
        }

        private static ElementValue? Read(long id, Parameter parameter, ParameterValues result)
        {
            switch (parameter.StorageType)
            {
                case StorageType.Double:
                    var number = parameter.AsDouble();
                    try
                    {
                        var unit = parameter.GetUnitTypeId();
                        number = UnitUtils.ConvertFromInternalUnits(number, unit);
                        if (result.Unit.Length == 0)
                        {
                            result.Unit = LabelUtils.GetLabelForUnit(unit);
                        }
                    }
                    catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.InvalidOperationException ||
                        ex is Autodesk.Revit.Exceptions.ArgumentException)
                    {
                        // A plain number has no unit to convert to.
                    }
                    return new ElementValue { Id = id, Number = number };

                case StorageType.Integer:
                    // Yes/No and enumerations are stored as integers too, and there only the text means something.
                    var shown = parameter.AsValueString();
                    return shown != null && !double.TryParse(shown, NumberStyles.Any, CultureInfo.CurrentCulture, out _)
                        ? new ElementValue { Id = id, Text = shown }
                        : new ElementValue { Id = id, Number = parameter.AsInteger() };

                default:
                    var text = parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString();
                    return string.IsNullOrEmpty(text) ? null : new ElementValue { Id = id, Text = text };
            }
        }

        // --- temporary view modes -------------------------------------------------------------------------------

        public void Isolate(IReadOnlyList<long> ids) =>
            Change("Isolate elements", () => _view.IsolateElementsTemporary(WithGroupMembers(ids)));

        public void Hide(IReadOnlyList<long> ids) =>
            Change("Hide elements", () => _view.HideElementsTemporary(WithGroupMembers(ids)));

        public void Select(IReadOnlyList<long> ids) => _ui!.Selection.SetElementIds(Ids(ids));

        public void Zoom(IReadOnlyList<long> ids)
        {
            // Not UIDocument.ShowElements: it can open a dialog when no view shows the element.
            // Extents along the screen's own axes, because the window is zoomed to two corners of the screen rectangle.
            var right = _view.RightDirection;
            var up = _view.UpDirection;
            var toward = _view.ViewDirection;
            XYZ? min = null;
            XYZ? max = null;
            foreach (var id in ids)
            {
                var element = Find(id);
                var box = element?.get_BoundingBox(_view) ?? element?.get_BoundingBox(null);
                if (box == null)
                {
                    continue;
                }
                for (var i = 0; i < 8; i++)
                {
                    var corner = box.Transform.OfPoint(new XYZ(
                        (i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z));
                    corner = new XYZ(corner.DotProduct(right), corner.DotProduct(up), corner.DotProduct(toward));
                    min = min == null ? corner : new XYZ(Math.Min(min.X, corner.X), Math.Min(min.Y, corner.Y), Math.Min(min.Z, corner.Z));
                    max = max == null ? corner : new XYZ(Math.Max(max.X, corner.X), Math.Max(max.Y, corner.Y), Math.Max(max.Z, corner.Z));
                }
            }
            if (min == null || max == null)
            {
                throw new VizRefusedException(VizOps.NothingMatched, "none of these elements has a place in the model to zoom to");
            }

            foreach (var open in _ui!.GetOpenUIViews())
            {
                if (open.ViewId == _view.Id)
                {
                    var margin = (max - min) * 0.1 + new XYZ(1, 1, 1);
                    var depth = toward * ((min.Z + max.Z) / 2);
                    XYZ OnScreen(XYZ p) => (right * p.X) + (up * p.Y) + depth;
                    open.ZoomAndCenterRectangle(OnScreen(min - margin), OnScreen(max + margin));
                    return;
                }
            }
            throw new VizRefusedException(VizOps.ViewUnsupported, "the active view has no window to zoom");
        }

        public bool OpenFrame(string title)
        {
            if (_view.IsTemporaryViewPropertiesModeEnabled())
            {
                if (!OwnsFrame(_view))
                {
                    throw new VizRefusedException("frame-in-use",
                        "this view already has Temporary View Properties on, set by the user or another add-in; ask the user to turn it off, or to switch views");
                }
                if (_view.TemporaryViewModes.CustomTitle != title)
                {
                    Change("Name visualization frame", () => _view.TemporaryViewModes.CustomTitle = title);
                }
                return false;
            }

            Change("Open visualization frame", () => EnableFrame(title));
            return true;
        }

        private void EnableFrame(string title)
        {
            var modes = _view.TemporaryViewModes;
            if (modes == null || !_view.CanEnableTemporaryViewPropertiesMode() || !_view.EnableTemporaryViewPropertiesMode(_view.Id))
            {
                throw new VizRefusedException(VizOps.ViewUnsupported, "'" + _view.Name + "' cannot show temporary view properties");
            }
            modes.CustomTitle = title;
            modes.CustomColor = Revit(VizOps.Accent);
        }

        public bool ShowsFrame(long viewId) => Find(viewId) is View view && OwnsFrame(view);

        public void AsOne(string name, Action body)
        {
            // Disposing a group that was not assimilated rolls it back.
            using (var group = new TransactionGroup(_doc, "RvtDevHarness: " + name))
            {
                group.Start();
                body();
                group.Assimilate();
            }
        }

        private static bool OwnsFrame(View view) =>
            view.IsTemporaryViewPropertiesModeEnabled() &&
            (view.TemporaryViewModes?.CustomTitle ?? string.Empty).StartsWith(VisualizationFrame.TitlePrefix, StringComparison.Ordinal);

        private void CloseFrame()
        {
            _view.EnableTemporaryViewPropertiesMode(ElementId.InvalidElementId);
            _view.TemporaryViewModes?.RemoveCustomization();
        }

        public void CheckCanColor()
        {
            if (!_view.AreGraphicsOverridesAllowed())
            {
                throw new VizRefusedException(VizOps.ViewUnsupported, "'" + _view.Name + "' does not take graphic overrides");
            }
        }

        public void Color(string title, IReadOnlyList<ColorOverride> overrides, bool add)
        {
            if (!add)
            {
                // Ending the mode discards every change made in it, which is how earlier colors go.
                Change("Close visualization frame", CloseFrame);
                Change("Open visualization frame", () => EnableFrame(title));
            }
            Change("Color elements", () =>
            {
                var solid = SolidFill();
                foreach (var item in overrides)
                {
                    var color = Revit(item.Color);
                    using (var graphics = new OverrideGraphicSettings())
                    {
                        graphics.SetSurfaceForegroundPatternColor(color);
                        graphics.SetCutForegroundPatternColor(color);
                        graphics.SetProjectionLineColor(color);
                        graphics.SetCutLineColor(color);
                        if (item.Transparency > 0)
                        {
                            graphics.SetSurfaceTransparency(item.Transparency);
                        }
                        if (solid != null)
                        {
                            graphics.SetSurfaceForegroundPatternId(solid);
                            graphics.SetCutForegroundPatternId(solid);
                        }
                        foreach (var id in item.Ids)
                        {
                            _view.SetElementOverrides(Id(id), graphics);
                        }
                    }
                }
            });
        }

        private ElementId? SolidFill()
        {
            using (var collector = new FilteredElementCollector(_doc))
            {
                foreach (var element in collector.OfClass(typeof(FillPatternElement)))
                {
                    if (((FillPatternElement)element).GetFillPattern().IsSolidFill)
                    {
                        return element.Id;
                    }
                }
            }
            return null;
        }

        public List<string> ResetView()
        {
            var ended = new List<string>();
            var hiding = _view.IsTemporaryHideIsolateActive();
            var framed = OwnsFrame(_view);
            if (hiding || framed)
            {
                Change("Reset view", () =>
                {
                    if (framed)
                    {
                        CloseFrame();
                        ended.Add("frame and colors");
                    }
                    // Second and asked again: closing the frame discards what was done in it, and may bring back an
                    // isolate from before it.
                    if (_view.IsTemporaryHideIsolateActive())
                    {
                        _view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                    }
                    if (hiding)
                    {
                        ended.Add("temporary hide/isolate");
                    }
                });
            }
            return ended;
        }

        // --- geometry -------------------------------------------------------------------------------------------

        public List<float> Triangles(long id)
        {
            var positions = new List<float>();
            foreach (var placed in Faces(Find(id)))
            {
                // A mirrored instance turns the triangles' winding around, and with it the computed normal.
                var offset = placed.Transform.Determinant < 0 ? -Lift : Lift;
                var mesh = placed.Face.Triangulate();
                if (mesh == null)
                {
                    continue;
                }
                for (var i = 0; i < mesh.NumTriangles; i++)
                {
                    var triangle = mesh.get_Triangle(i);
                    var a = placed.Transform.OfPoint(triangle.get_Vertex(0));
                    var b = placed.Transform.OfPoint(triangle.get_Vertex(1));
                    var c = placed.Transform.OfPoint(triangle.get_Vertex(2));
                    var normal = (b - a).CrossProduct(c - a);
                    var lift = normal.IsZeroLength() ? XYZ.Zero : normal.Normalize() * offset;
                    foreach (var point in new[] { a, b, c })
                    {
                        positions.Add((float)(point.X + lift.X));
                        positions.Add((float)(point.Y + lift.Y));
                        positions.Add((float)(point.Z + lift.Z));
                    }
                }
            }
            return positions;
        }

        /// <summary>A face where it sits in the model; <see cref="Transform"/> is not identity for a face of a family symbol.</summary>
        private sealed class PlacedFace
        {
            internal PlacedFace(Face face, Transform transform)
            {
                Face = face;
                Transform = transform;
            }

            internal Face Face { get; }

            internal Transform Transform { get; }

            /// <summary>The outward direction at the middle of the face.</summary>
            internal XYZ Normal()
            {
                var box = Face.GetBoundingBox();
                return Transform.OfVector(Face.ComputeNormal((box.Min + box.Max) * 0.5)).Normalize();
            }
        }

        private static List<PlacedFace> Faces(Element? element)
        {
            var faces = new List<PlacedFace>();
            GeometryElement? geometry;
            if (element is Room room)
            {
                geometry = room.ClosedShell;
            }
            else if (element is Space space)
            {
                geometry = space.ClosedShell;
            }
            else
            {
                geometry = element?.get_Geometry(new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Medium });
            }
            Collect(geometry, Transform.Identity, faces, 0);
            return faces;
        }

        private static void Collect(GeometryElement? geometry, Transform transform, List<PlacedFace> into, int depth)
        {
            if (geometry == null || depth > 8)
            {
                return;
            }
            foreach (var item in geometry)
            {
                if (item is GeometryInstance instance)
                {
                    Collect(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), into, depth + 1);
                }
                else if (item is Solid solid && solid.Volume > 0)
                {
                    foreach (Face face in solid.Faces)
                    {
                        into.Add(new PlacedFace(face, transform));
                    }
                }
            }
        }

        // --- analysis display -----------------------------------------------------------------------------------

        public void CheckCanAnalyze()
        {
            var manager = SpatialFieldManager.GetSpatialFieldManager(_view);
            if (manager != null && Results(manager, own: false).Count > 0)
            {
                throw new VizRefusedException("analysis-in-use",
                    "this view shows analysis results from another tool; ask the user to remove them, or to switch views");
            }
        }

        public AnalysisOutcome ShowAnalysis(AnalysisPlan plan)
        {
            var outcome = new AnalysisOutcome();
            Change("Show analysis display", () =>
            {
                var manager = SpatialFieldManager.GetSpatialFieldManager(_view);
                try
                {
                    manager = manager ?? SpatialFieldManager.CreateSpatialFieldManager(_view, 1);
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    throw new VizRefusedException(VizOps.ViewUnsupported, "'" + _view.Name + "' cannot show analysis results");
                }
                manager.Clear();
                DeleteOwnStyles();

                var style = CreateStyle(plan);
                outcome.StyleName = style.Name;

                var schema = new AnalysisResultSchema(OwnPrefix + plan.Title, plan.Title);
                if (plan.Unit.Length > 0)
                {
                    schema.SetUnits(new List<string> { plan.Unit }, new List<double> { 1 });
                }
                schema.AnalysisDisplayStyleId = style.Id;
                if (plan.Style == "vectors" && plan.Max > 0)
                {
                    // The longest arrow is drawn a tenth of a foot long on the sheet-scaled view.
                    schema.Scale = 0.1 / plan.Max;
                }

                var result = Register(manager, schema);
                Fill(manager, result, plan, outcome);
                if (outcome.Shown == 0)
                {
                    throw new VizRefusedException(VizOps.NothingMatched, "there is no face or point to show the values on");
                }
                manager.ResultsVisibleInView = true;
            });
            return outcome;
        }

        public bool ClearAnalysis()
        {
            var manager = SpatialFieldManager.GetSpatialFieldManager(_view);
            var results = manager != null && Results(manager, own: true).Count > 0;
            if (results)
            {
                // Clearing takes every tool's results.
                CheckCanAnalyze();
            }
            var styles = OwnStyles();
            if (!results && styles.Count == 0)
            {
                return false;
            }

            Change("Clear analysis display", () =>
            {
                if (results)
                {
                    manager!.Clear();
                }
                DeleteOwnStyles();
            });
            return true;
        }

        /// <summary>The registered results that are the harness's own, or those that are not.</summary>
        private static List<int> Results(SpatialFieldManager manager, bool own)
        {
            var found = new List<int>();
            foreach (var index in manager.GetRegisteredResults())
            {
                if (manager.GetResultSchema(index).Name.StartsWith(OwnPrefix, StringComparison.Ordinal) == own)
                {
                    found.Add(index);
                }
            }
            return found;
        }

        /// <summary>Clearing a manager may leave its result registered, so the harness's earlier one is replaced.</summary>
        private static int Register(SpatialFieldManager manager, AnalysisResultSchema schema)
        {
            var own = Results(manager, own: true);
            if (own.Count == 0)
            {
                return manager.RegisterResult(schema);
            }
            manager.SetResultSchema(own[0], schema);
            return own[0];
        }

        /// <summary>One style per view, so that a new display never changes the colors of another view's.</summary>
        private string StyleSuffix => " (view " + Raw(_view.Id).ToString(CultureInfo.InvariantCulture) + ")";

        private List<ElementId> OwnStyles()
        {
            var ids = new List<ElementId>();
            using (var collector = new FilteredElementCollector(_doc))
            {
                foreach (var element in collector.OfClass(typeof(AnalysisDisplayStyle)))
                {
                    if (element.Name.StartsWith(OwnPrefix, StringComparison.Ordinal) && element.Name.EndsWith(StyleSuffix, StringComparison.Ordinal))
                    {
                        ids.Add(element.Id);
                    }
                }
            }
            return ids;
        }

        private void DeleteOwnStyles()
        {
            var ids = OwnStyles();
            if (ids.Count > 0)
            {
                _doc.Delete(ids);
            }
        }

        private AnalysisDisplayStyle CreateStyle(AnalysisPlan plan)
        {
            var name = OwnPrefix + plan.Style + StyleSuffix;
            using (var colors = Colors(plan))
            using (var legend = new AnalysisDisplayLegendSettings())
            {
                legend.ShowLegend = true;
                legend.ShowDataName = true;
                legend.ShowDataDescription = false;
                legend.ShowUnits = plan.Unit.Length > 0;
                legend.NumberOfSteps = plan.Steps;
                var rounding = Rounding(plan);
                legend.Rounding = rounding;

                switch (plan.Style)
                {
                    case "markers":
                        using (var markers = new AnalysisDisplayMarkersAndTextSettings())
                        {
                            markers.TextLabelType = AnalysisDisplayStyleMarkerTextLabelType.ShowAll;
                            markers.Rounding = rounding;
                            return AnalysisDisplayStyle.CreateAnalysisDisplayStyle(_doc, name, markers, colors, legend);
                        }
                    case "vectors":
                        using (var vectors = new AnalysisDisplayVectorSettings())
                        {
                            vectors.VectorTextType = AnalysisDisplayStyleVectorTextType.ShowNone;
                            vectors.Rounding = rounding;
                            return AnalysisDisplayStyle.CreateAnalysisDisplayStyle(_doc, name, vectors, colors, legend);
                        }
                    default:
                        using (var surface = new AnalysisDisplayColoredSurfaceSettings())
                        {
                            surface.ShowGridLines = false;
                            surface.ShowContourLines = plan.Style == "bands";
                            surface.Transparency = plan.Transparency;
                            return AnalysisDisplayStyle.CreateAnalysisDisplayStyle(_doc, name, surface, colors, legend);
                        }
                }
            }
        }

        /// <summary>Three significant figures of the range, as the power of ten below it.</summary>
        private static double Rounding(AnalysisPlan plan)
        {
            var size = plan.Max - plan.Min;
            size = size > 0 ? size : Math.Abs(plan.Max);
            return size > 0 ? Math.Pow(10, Math.Floor(Math.Log10(size)) - 2) : 0.01;
        }

        private static AnalysisDisplayColorSettings Colors(AnalysisPlan plan)
        {
            var bands = plan.Style == "bands";
            var count = bands ? plan.Steps : VizPalette.Stops(plan.Palette).Count;
            var settings = new AnalysisDisplayColorSettings
            {
                ColorSettingsType = bands ? AnalysisDisplayStyleColorSettingsType.SolidColorRanges : AnalysisDisplayStyleColorSettingsType.GradientColor,
                MinColor = Revit(VizPalette.At(plan.Palette, 0)),
                MaxColor = Revit(VizPalette.At(plan.Palette, 1)),
            };
            if (plan.Max > plan.Min)
            {
                // With their values, so that the colors follow the scale that was asked for and not the data's own ends.
                var between = new List<AnalysisDisplayColorEntry>();
                // The end colors carry no value of their own, so a gradient gets entries for the ends as well.
                var skip = bands ? 1 : 0;
                for (var i = skip; i < count - skip; i++)
                {
                    var t = i / (double)(count - 1);
                    between.Add(new AnalysisDisplayColorEntry(Revit(VizPalette.At(plan.Palette, t)), plan.Min + (t * (plan.Max - plan.Min))));
                }
                settings.SetIntermediateColors(between);
            }
            return settings;
        }

        private void Fill(SpatialFieldManager manager, int result, AnalysisPlan plan, AnalysisOutcome outcome)
        {
            if (plan.Style == "markers" || plan.Style == "vectors")
            {
                var samples = plan.Samples.Count > 0 ? plan.Samples : Centers(plan, outcome);
                for (var first = 0; first < samples.Count; first += MaxPointsPerPrimitive)
                {
                    AddPoints(manager, result, samples.GetRange(first, Math.Min(MaxPointsPerPrimitive, samples.Count - first)));
                }
                outcome.Shown = samples.Count;
                return;
            }

            if (plan.SurfaceIds.Count > 0)
            {
                PaintSamples(manager, result, plan, outcome);
                return;
            }

            foreach (var value in plan.Values)
            {
                var faces = PickFaces(value.Id, plan.Faces);
                if (faces.Count == 0)
                {
                    outcome.Without.Add(value.Id);
                    continue;
                }
                CheckFaces(outcome.Shown + faces.Count);
                foreach (var placed in faces)
                {
                    var box = placed.Face.GetBoundingBox();
                    var points = new List<UV>
                    {
                        box.Min, new UV(box.Max.U, box.Min.V), (box.Min + box.Max) * 0.5, new UV(box.Min.U, box.Max.V), box.Max,
                    };
                    Paint(manager, result, placed, points, points.ConvertAll(_ => value.Number!.Value));
                    outcome.Shown++;
                }
            }
        }

        private List<VizSample> Centers(AnalysisPlan plan, AnalysisOutcome outcome)
        {
            var samples = new List<VizSample>();
            foreach (var value in plan.Values)
            {
                var box = Find(value.Id)?.get_BoundingBox(null);
                if (box == null)
                {
                    outcome.Without.Add(value.Id);
                    continue;
                }
                var center = box.Transform.OfPoint((box.Min + box.Max) * 0.5);
                samples.Add(new VizSample { Point = new[] { center.X, center.Y, center.Z }, Value = value.Number });
            }
            return samples;
        }

        private void PaintSamples(SpatialFieldManager manager, int result, AnalysisPlan plan, AnalysisOutcome outcome)
        {
            var faces = new List<PlacedFace>();
            foreach (var id in plan.SurfaceIds)
            {
                var picked = PickFaces(id, plan.Faces);
                if (picked.Count == 0)
                {
                    outcome.Without.Add(id);
                }
                faces.AddRange(picked);
                CheckFaces(faces.Count);
            }
            if ((long)faces.Count * plan.Samples.Count > MaxProjections)
            {
                throw new VizArgumentException("too many samples for this many faces (" + plan.Samples.Count.ToString(CultureInfo.InvariantCulture) +
                    " on " + faces.Count.ToString(CultureInfo.InvariantCulture) + "); name fewer elements, or use faces 'top' or 'bottom'");
            }

            var points = new List<UV>[faces.Count];
            var values = new List<double>[faces.Count];
            var inverses = faces.ConvertAll(f => f.Transform.Inverse);
            foreach (var sample in plan.Samples)
            {
                var point = Point(sample.Point);
                var best = -1;
                var distance = SampleReach;
                UV? at = null;
                for (var i = 0; i < faces.Count; i++)
                {
                    var hit = faces[i].Face.Project(inverses[i].OfPoint(point));
                    if (hit != null && hit.Distance * faces[i].Transform.Scale < distance)
                    {
                        best = i;
                        distance = hit.Distance * faces[i].Transform.Scale;
                        at = hit.UVPoint;
                    }
                }
                if (best < 0)
                {
                    outcome.SamplesOff++;
                    continue;
                }
                (points[best] = points[best] ?? new List<UV>()).Add(at!);
                (values[best] = values[best] ?? new List<double>()).Add(sample.Value!.Value);
            }

            for (var i = 0; i < faces.Count; i++)
            {
                if (points[i] != null)
                {
                    Paint(manager, result, faces[i], points[i], values[i]);
                    outcome.Shown++;
                }
            }
        }

        private static void CheckFaces(int count)
        {
            if (count > MaxFaces)
            {
                throw new VizArgumentException("these elements have more than " + MaxFaces.ToString(CultureInfo.InvariantCulture) +
                    " faces to paint; name fewer elements, or use faces 'top' or 'bottom'");
            }
        }

        /// <summary>
        /// "auto" paints what a person reads the value on: the floor of a room or space, the top of a floor, roof or
        /// ceiling, and every side of anything else.
        /// </summary>
        private List<PlacedFace> PickFaces(long id, string which)
        {
            var element = Find(id);
            if (which == "auto")
            {
                which = element is SpatialElement ? "bottom" : element is CeilingAndFloor || element is RoofBase ? "top" : "all";
            }

            var faces = Faces(element);
            return which == "all" ? faces : faces.FindAll(f => which == "top" ? f.Normal().Z > 0.3 : f.Normal().Z < -0.3);
        }

        private static void Paint(SpatialFieldManager manager, int result, PlacedFace placed, List<UV> points, List<double> values)
        {
            // Revit asks for the reference overload whenever the face is the model's own.
            var reference = placed.Transform.IsIdentity ? placed.Face.Reference : null;
            var primitive = reference != null
                ? manager.AddSpatialFieldPrimitive(reference)
                : manager.AddSpatialFieldPrimitive(placed.Face, placed.Transform);
            var measurements = manager.NumberOfMeasurements;
            using (var domain = new FieldDomainPointsByUV(points))
            using (var field = new FieldValues(values.ConvertAll(v => new ValueAtPoint(Repeat(v, measurements)))))
            {
                manager.UpdateSpatialFieldPrimitive(primitive, domain, field, result);
            }
        }

        private static void AddPoints(SpatialFieldManager manager, int result, List<VizSample> samples)
        {
            var measurements = manager.NumberOfMeasurements;
            var primitive = manager.AddSpatialFieldPrimitive();
            using (var domain = new FieldDomainPointsByXYZ(samples.ConvertAll(s => Point(s.Point))))
            using (var field = samples[0].Vector != null
                       ? new FieldValues(samples.ConvertAll(s => new VectorAtPoint(Repeat(Point(s.Vector!), measurements))))
                       : new FieldValues(samples.ConvertAll(s => new ValueAtPoint(Repeat(s.Value!.Value, measurements)))))
            {
                manager.UpdateSpatialFieldPrimitive(primitive, domain, field, result);
            }
        }

        private static List<T> Repeat<T>(T value, int count)
        {
            var list = new List<T>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(value);
            }
            return list;
        }

        // --- helpers --------------------------------------------------------------------------------------------

        /// <summary>Runs one edit of the view in its own transaction. No dialog can open: an error rolls it back.</summary>
        private void Change(string name, Action body)
        {
            using (var transaction = new Transaction(_doc, "RvtDevHarness: " + name))
            {
                transaction.Start();
                var failures = new RollBackOnError();
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetForcedModalHandling(false)
                    .SetClearAfterRollback(true)
                    .SetFailuresPreprocessor(failures));
                body();
                if (transaction.Commit() != TransactionStatus.Committed)
                {
                    throw new VizRefusedException("revit-refused", "Revit did not keep the change" +
                        (failures.First == null ? string.Empty : ": " + failures.First));
                }
            }
        }

        private sealed class RollBackOnError : IFailuresPreprocessor
        {
            internal string? First { get; private set; }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() != FailureSeverity.Warning)
                    {
                        First = First ?? failure.GetDescriptionText();
                    }
                }
                return First == null ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
            }
        }

        /// <summary>Revit hides or isolates a group completely only when its members are named too.</summary>
        private List<ElementId> WithGroupMembers(IReadOnlyList<long> ids)
        {
            var all = Ids(ids);
            var seen = new HashSet<ElementId>(all);
            for (var i = 0; i < all.Count; i++)
            {
                if (_doc.GetElement(all[i]) is Group group)
                {
                    foreach (var member in group.GetMemberIds())
                    {
                        if (seen.Add(member))
                        {
                            all.Add(member);
                        }
                    }
                }
            }
            return all;
        }

        private Element? Find(long id)
        {
#if R23
            return id > int.MaxValue ? null : _doc.GetElement(Id(id));
#else
            return _doc.GetElement(Id(id));
#endif
        }

        private static List<ElementId> Ids(IReadOnlyList<long> ids)
        {
            var list = new List<ElementId>(ids.Count);
            foreach (var id in ids)
            {
                list.Add(Id(id));
            }
            return list;
        }

#if R23
        private static ElementId Id(long id) => new ElementId((int)id);

        private static long Raw(ElementId id) => id.IntegerValue;
#else
        private static ElementId Id(long id) => new ElementId(id);

        private static long Raw(ElementId id) => id.Value;
#endif

        private static XYZ Point(double[] p) => new XYZ(p[0], p[1], p[2]);

        private static Color Revit(Rgb color) => new Color(color.R, color.G, color.B);
    }
}
