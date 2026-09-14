using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Autodesk.Revit.DB;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The core's geometry and identity capture for one preview dry run (design §4).
    ///
    /// The kernel owns the sandbox: it starts and rolls back the TransactionGroup, watches
    /// DocumentChanged for the ids, and calls this type at the two capture points —
    /// <see cref="CaptureAfter"/> while the group is still open (so the document shows the proposed
    /// state) and <see cref="CaptureBefore"/> once it has been rolled back (so deleted elements exist
    /// again). This type therefore:
    ///
    /// <list type="bullet">
    /// <item>NEVER opens, commits or rolls back a transaction of any kind. Reading is all it does.</item>
    /// <item>NEVER lets an exception escape. A capture failure must not take down a dry run the kernel
    /// still has to roll back, so every Revit call is wrapped and the reason is recorded in the
    /// summary's "captureErrors" list instead.</item>
    /// <item>Retains NO Revit object in <see cref="Result"/> — only longs, strings and float arrays.
    /// The kernel keeps that result for as long as the change set is pending, and a retained Revit
    /// object would both outlive the document state it came from and pin the core's load context.</item>
    /// </list>
    /// </summary>
    public sealed class ChangeSetCapture : IPreviewCapturer
    {
        /// <summary>Above this many triangles an element is drawn as its bounding box (design §6).</summary>
        internal const int MaxTrianglesPerElement = 20000;

        /// <summary>Above this many triangles in total every element falls back to its bounding box.</summary>
        internal const int MaxTrianglesTotal = 500000;

        /// <summary>Above this many touched elements the overlay is skipped; the summary still stands.</summary>
        internal const int MaxElements = 2000;

        /// <summary>Hard cap on the per-element identity list carried on the wire.</summary>
        internal const int MaxListedElements = 200;

        private readonly List<Dictionary<string, object?>> _elements = new List<Dictionary<string, object?>>();
        private readonly List<string> _captureErrors = new List<string>();
        private readonly List<double[]> _boxes = new List<double[]>();
        private readonly PreviewMeshBuilder _total = new PreviewMeshBuilder();
        private readonly Stopwatch _clock = new Stopwatch();

        private long _added;
        private long _modified;
        private long _deleted;
        private List<string> _transactionNames = new List<string>();
        private string _overlay = PreviewOverlayModes.None;

        /// <inheritdoc />
        public void CaptureAfter(object document, PreviewChangeIds ids)
        {
            _clock.Start();
            try
            {
                var doc = document as Document;
                if (doc == null)
                {
                    Note("capture-after: no document was supplied");
                    return;
                }

                if (ids == null)
                {
                    Note("capture-after: no change ids were supplied");
                    return;
                }

                _added = ids.Added?.LongLength ?? 0;
                _modified = ids.Modified?.LongLength ?? 0;
                _deleted = ids.Deleted?.LongLength ?? 0;
                _transactionNames = ToList(ids.TransactionNames);

                var after = Concat(ids.Added, ids.Modified);

                // A change set this large is a code review, not a preview: keep the identities, draw
                // nothing at all. Bailing out here is what stops the budget from being "500 000
                // triangles, eventually".
                if (after.Count > MaxElements)
                {
                    _overlay = PreviewOverlayModes.Skipped;
                    RecordIdentitiesOnly(doc, ids.Added, "added");
                    RecordIdentitiesOnly(doc, ids.Modified, "modified");
                    return;
                }

                CaptureGeometry(doc, ids.Added, "added");
                CaptureGeometry(doc, ids.Modified, "modified");

                if (_total.IsEmpty)
                {
                    _overlay = PreviewOverlayModes.None;
                }
                else if (_total.TriangleCount > MaxTrianglesTotal)
                {
                    // Over the total budget: throw away the real geometry and redraw the whole change
                    // set as boxes. Rebuilding is cheaper than tracking per-element spans, and 12
                    // triangles per element can never breach the budget again.
                    _overlay = PreviewOverlayModes.BboxOnly;
                }
                else
                {
                    _overlay = PreviewOverlayModes.Drawn;
                }
            }
            catch (Exception ex)
            {
                Note("capture-after failed: " + ex.Message);
            }
            finally
            {
                _clock.Stop();
            }
        }

        /// <inheritdoc />
        public void CaptureBefore(object document, PreviewChangeIds ids)
        {
            _clock.Start();
            try
            {
                var doc = document as Document;
                if (doc == null)
                {
                    Note("capture-before: no document was supplied");
                    return;
                }

                if (ids == null)
                {
                    Note("capture-before: no change ids were supplied");
                    return;
                }

                // Identity only, and no geometry by design: v1 draws the proposed state, and reports
                // what would be deleted or changed-from in the textual summary (plan delta 1).
                RecordIdentitiesOnly(doc, ids.Deleted, "deleted");
                RecordIdentitiesOnly(doc, ids.Modified, "modified-before");
            }
            catch (Exception ex)
            {
                Note("capture-before failed: " + ex.Message);
            }
            finally
            {
                _clock.Stop();
            }
        }

        /// <inheritdoc />
        public PreviewCaptureResult Result
        {
            get
            {
                var mesh = BuildMesh();
                var overlay = mesh?.OverlayMode ?? (_overlay == PreviewOverlayModes.Skipped
                    ? PreviewOverlayModes.Skipped
                    : PreviewOverlayModes.None);

                var summary = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["added"] = _added,
                    ["modified"] = _modified,
                    ["deleted"] = _deleted,
                    ["transactionNames"] = _transactionNames,
                    ["overlay"] = overlay,
                    ["triangles"] = (long)(mesh?.TriangleCount ?? 0),
                    ["elements"] = _elements,
                    ["captureErrors"] = _captureErrors,
                    ["captureMs"] = _clock.ElapsedMilliseconds,
                };

                return new PreviewCaptureResult { Summary = summary, Mesh = mesh };
            }
        }

        /// <summary>
        /// Produces the overlay mesh for the mode the budgets landed on: nothing when the overlay was
        /// skipped or empty, the accumulated triangles when it was drawn, and a fresh box-only mesh
        /// rebuilt from the per-element bounding boxes when the total budget was breached.
        /// </summary>
        private PreviewMesh? BuildMesh()
        {
            if (_overlay == PreviewOverlayModes.Skipped)
            {
                return null;
            }

            if (_overlay == PreviewOverlayModes.BboxOnly)
            {
                var boxes = new PreviewMeshBuilder();
                foreach (var box in _boxes)
                {
                    try
                    {
                        boxes.AddBox(new[] { box[0], box[1], box[2] }, new[] { box[3], box[4], box[5] });
                    }
                    catch (Exception ex)
                    {
                        Note("bbox fallback failed: " + ex.Message);
                    }
                }

                return boxes.IsEmpty ? null : boxes.ToMesh(PreviewOverlayModes.BboxOnly);
            }

            return _total.IsEmpty ? null : _total.ToMesh(PreviewOverlayModes.Drawn);
        }

        private void CaptureGeometry(Document doc, long[]? ids, string kind)
        {
            if (ids == null)
            {
                return;
            }

            foreach (var raw in ids)
            {
                Element? element = null;
                try
                {
                    element = doc.GetElement(new ElementId(raw));
                }
                catch (Exception ex)
                {
                    Note("element " + Id(raw) + ": GetElement failed: " + ex.Message);
                }

                if (element == null)
                {
                    continue;
                }

                var box = ReadBoundingBox(element, raw);
                if (box != null)
                {
                    _boxes.Add(box);
                }

                var coarse = false;
                var perElement = new PreviewMeshBuilder();
                var read = TryTriangulate(element, raw, perElement);

                if (!read || perElement.IsEmpty || perElement.TriangleCount > MaxTrianglesPerElement)
                {
                    // Either the geometry could not be read at all or it is too heavy to draw: the box
                    // still tells the human WHERE the change lands, which is most of the value.
                    if (box != null)
                    {
                        coarse = true;
                        try
                        {
                            _total.AddBox(new[] { box[0], box[1], box[2] }, new[] { box[3], box[4], box[5] });
                        }
                        catch (Exception ex)
                        {
                            Note("element " + Id(raw) + ": bbox fallback failed: " + ex.Message);
                        }
                    }
                }
                else
                {
                    _total.Append(perElement);
                }

                Record(element, raw, kind, coarse);
            }
        }

        private void RecordIdentitiesOnly(Document doc, long[]? ids, string kind)
        {
            if (ids == null)
            {
                return;
            }

            foreach (var raw in ids)
            {
                Element? element = null;
                try
                {
                    element = doc.GetElement(new ElementId(raw));
                }
                catch (Exception ex)
                {
                    Note("element " + Id(raw) + ": GetElement failed: " + ex.Message);
                }

                if (element != null)
                {
                    Record(element, raw, kind, false);
                }
            }
        }

        /// <summary>
        /// Walks the element's geometry, following GeometryInstance transforms, and triangulates every
        /// solid face into <paramref name="builder"/>. Returns whether the walk completed; a false here
        /// is what sends the element to its bounding box.
        /// </summary>
        private bool TryTriangulate(Element element, long raw, PreviewMeshBuilder builder)
        {
            try
            {
                var options = new Options
                {
                    DetailLevel = ViewDetailLevel.Fine,
                    ComputeReferences = false,
                    IncludeNonVisibleObjects = false,
                };

                var geometry = element.get_Geometry(options);
                if (geometry == null)
                {
                    return false;
                }

                WalkGeometry(geometry, builder, 0);
                return true;
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": geometry read failed: " + ex.Message);
                return false;
            }
        }

        private void WalkGeometry(GeometryElement geometry, PreviewMeshBuilder builder, int depth)
        {
            // Nested families do nest, but not deeply; the guard is here so a pathological instance
            // graph cannot turn a preview into an unbounded recursion on the UI thread.
            if (depth > 8)
            {
                return;
            }

            foreach (GeometryObject item in geometry)
            {
                if (builder.TriangleCount > MaxTrianglesPerElement)
                {
                    // Already over this element's budget: it is going to be drawn as its box anyway,
                    // so there is nothing to gain by triangulating the rest of it.
                    return;
                }

                var instance = item as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement? nested = null;
                    try
                    {
                        nested = instance.GetInstanceGeometry();
                    }
                    catch (Exception ex)
                    {
                        Note("instance geometry failed: " + ex.Message);
                    }

                    if (nested != null)
                    {
                        WalkGeometry(nested, builder, depth + 1);
                    }

                    continue;
                }

                var solid = item as Solid;
                if (solid != null)
                {
                    AddSolid(solid, builder);
                }
            }
        }

        private void AddSolid(Solid solid, PreviewMeshBuilder builder)
        {
            try
            {
                if (solid.Volume <= 0)
                {
                    // Zero-volume solids come back for many elements and have no drawable surface.
                    return;
                }

                foreach (Face face in solid.Faces)
                {
                    Mesh? mesh = null;
                    try
                    {
                        mesh = face.Triangulate();
                    }
                    catch (Exception ex)
                    {
                        Note("face triangulation failed: " + ex.Message);
                    }

                    if (mesh == null)
                    {
                        continue;
                    }

                    for (var i = 0; i < mesh.NumTriangles; i++)
                    {
                        var triangle = mesh.get_Triangle(i);
                        var a = triangle.get_Vertex(0);
                        var b = triangle.get_Vertex(1);
                        var c = triangle.get_Vertex(2);
                        builder.AddTriangle(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z);
                    }

                    if (builder.TriangleCount > MaxTrianglesPerElement)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Note("solid read failed: " + ex.Message);
            }
        }

        /// <summary>Model-extent bounding box as a flat [minX,minY,minZ,maxX,maxY,maxZ]; null when unreadable.</summary>
        private double[]? ReadBoundingBox(Element element, long raw)
        {
            try
            {
                // null = the model's own extents rather than a view's cropped ones.
                var box = element.get_BoundingBox(null);
                if (box == null || box.Min == null || box.Max == null)
                {
                    return null;
                }

                return new[] { box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z };
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": bounding box failed: " + ex.Message);
                return null;
            }
        }

        private void Record(Element element, long raw, string kind, bool coarse)
        {
            if (_elements.Count >= MaxListedElements)
            {
                return;
            }

            string? category = null;
            string? name = null;
            string? typeName = null;

            try
            {
                category = element.Category?.Name;
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": category failed: " + ex.Message);
            }

            try
            {
                name = element.Name;
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": name failed: " + ex.Message);
            }

            try
            {
                var typeId = element.GetTypeId();
                if (typeId != null && typeId != ElementId.InvalidElementId)
                {
                    typeName = element.Document?.GetElement(typeId)?.Name;
                }
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": type name failed: " + ex.Message);
            }

            _elements.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = raw,
                ["kind"] = kind,
                ["category"] = category ?? string.Empty,
                ["name"] = name ?? string.Empty,
                ["typeName"] = typeName ?? string.Empty,
                ["coarse"] = coarse,
            });
        }

        private void Note(string message)
        {
            // Capped like every other wire-bound list: a change set that fails per element must not
            // turn into a megabyte of error text on the pipe.
            if (_captureErrors.Count < MaxListedElements)
            {
                _captureErrors.Add(message);
            }
        }

        private static string Id(long raw) => raw.ToString(CultureInfo.InvariantCulture);

        private static List<string> ToList(string[]? values)
        {
            var list = new List<string>();
            if (values != null)
            {
                foreach (var value in values)
                {
                    list.Add(value ?? string.Empty);
                }
            }

            return list;
        }

        private static List<long> Concat(long[]? first, long[]? second)
        {
            var all = new List<long>();
            if (first != null) all.AddRange(first);
            if (second != null) all.AddRange(second);
            return all;
        }
    }
}
