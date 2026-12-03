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
    ///
    /// Geometry is accumulated PER ELEMENT and only folded into the overlay mesh in
    /// <see cref="Result"/>, once <see cref="CaptureBefore"/> has had its say. That is what lets the
    /// overlay drop the side-effect modifications Revit reports around a real edit — the bounded
    /// Spaces, their tags, the connected equipment, the schedule, "System Data" — instead of drawing
    /// a one-wall change as a floor of phantom volumes. <see cref="PreviewGeometryPolicy"/> holds the
    /// two rules; this type only feeds it.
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

        /// <summary>
        /// The room-like built-in categories, read from the live enum. The policy carries the same
        /// three as Revit-free numbers so the rule is unit-tested; this array is the belt to that
        /// braces, because the local API reference records the BuiltInCategory members but not their
        /// numeric values. Either source excluding a category is enough to keep it out of the mesh.
        /// </summary>
        private static readonly long[] RoomLikeCategoryIds =
        {
            (long)(int)BuiltInCategory.OST_Rooms,
            (long)(int)BuiltInCategory.OST_MEPSpaces,
            (long)(int)BuiltInCategory.OST_Areas,
        };

        private readonly List<Captured> _captured = new List<Captured>();
        private readonly List<string> _captureErrors = new List<string>();
        private readonly Stopwatch _clock = new Stopwatch();

        private long _added;
        private long _modified;
        private long _deleted;
        private List<string> _transactionNames = new List<string>();
        private bool _skipped;

        /// <summary>
        /// One touched element: its wire identity record plus whatever geometry was captured for it.
        /// Nothing Revit-shaped is retained — the mesh builder holds floats, the boxes hold doubles.
        /// </summary>
        private sealed class Captured
        {
            public long Id;
            public string Kind = string.Empty;
            public string? Category;
            public string? Name;
            public string? TypeName;

            /// <summary>Real triangles for this element, or null when none were kept.</summary>
            public PreviewMeshBuilder? Mesh;

            /// <summary>Model-extent box as [minX,minY,minZ,maxX,maxY,maxZ] in the proposed state.</summary>
            public double[]? Box;

            /// <summary>True when only the box is drawable (unreadable or over the per-element budget).</summary>
            public bool Coarse;

            /// <summary>Set when the category rule refused the element outright.</summary>
            public bool ExcludedCategory;

            /// <summary>Set when the before/after comparison found no geometric difference.</summary>
            public bool Unchanged;

            /// <summary>Triangles the proposed state produced, before any budget fallback.</summary>
            public int AfterTriangles;

            /// <summary>True for records that never carried geometry by design (deleted, before-state).</summary>
            public bool IdentityOnly;

            /// <summary>Whether this element has geometry the overlay could draw.</summary>
            public bool HasGeometry =>
                !IdentityOnly && !ExcludedCategory && (Coarse ? Box != null : Mesh != null && !Mesh.IsEmpty);

            /// <summary>Whether the overlay should actually draw it.</summary>
            public bool Draw => HasGeometry && !Unchanged;
        }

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
                    _skipped = true;
                    RecordIdentitiesOnly(doc, ids.Added, "added");
                    RecordIdentitiesOnly(doc, ids.Modified, "modified");
                    return;
                }

                CaptureGeometry(doc, ids.Added, "added");
                CaptureGeometry(doc, ids.Modified, "modified");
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

                // Geometry from the original state is measured, never kept: v1 draws the proposed
                // state only, and reports what would be deleted or changed-from in the textual
                // summary (plan delta 1). The measurement is what tells a real move apart from the
                // parameter-only side effects Revit reports alongside it.
                CompareModifiedGeometry(doc, ids.Modified);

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
                var drawn = new List<Captured>();
                if (!_skipped)
                {
                    foreach (var item in _captured)
                    {
                        if (item.Draw)
                        {
                            drawn.Add(item);
                        }
                    }
                }

                var mesh = BuildMesh(drawn, out var boxOnly);
                var overlay = mesh?.OverlayMode
                    ?? (_skipped ? PreviewOverlayModes.Skipped : PreviewOverlayModes.None);

                var elements = new List<Dictionary<string, object?>>();
                foreach (var item in _captured)
                {
                    if (elements.Count >= MaxListedElements)
                    {
                        break;
                    }

                    elements.Add(ToRecord(item, mesh != null && drawn.Contains(item), boxOnly));
                }

                var summary = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["added"] = _added,
                    ["modified"] = _modified,
                    ["deleted"] = _deleted,
                    ["transactionNames"] = _transactionNames,
                    ["overlay"] = overlay,
                    ["triangles"] = (long)(mesh?.TriangleCount ?? 0),
                    ["drawnElements"] = (long)(mesh == null ? 0 : drawn.Count),
                    ["elements"] = elements,
                    ["captureErrors"] = _captureErrors,
                    ["captureMs"] = _clock.ElapsedMilliseconds,
                };

                return new PreviewCaptureResult { Summary = summary, Mesh = mesh };
            }
        }

        /// <summary>
        /// Folds the elements that survived both rules into one mesh: their real triangles where they
        /// have them, their boxes where they do not. If the assembled total breaches the change-set
        /// budget the whole thing is rebuilt from boxes — cheaper than tracking per-element spans,
        /// and 12 triangles per element can never breach the budget again.
        /// </summary>
        private PreviewMesh? BuildMesh(List<Captured> drawn, out bool boxOnly)
        {
            boxOnly = false;

            if (_skipped || drawn.Count == 0)
            {
                return null;
            }

            var total = new PreviewMeshBuilder();
            foreach (var item in drawn)
            {
                try
                {
                    if (!item.Coarse && item.Mesh != null && !item.Mesh.IsEmpty)
                    {
                        total.Append(item.Mesh);
                    }
                    else if (item.Box != null)
                    {
                        AddBox(total, item.Box);
                    }
                }
                catch (Exception ex)
                {
                    Note("element " + Id(item.Id) + ": mesh assembly failed: " + ex.Message);
                }
            }

            if (total.TriangleCount <= MaxTrianglesTotal)
            {
                return total.IsEmpty ? null : total.ToMesh(PreviewOverlayModes.Drawn);
            }

            boxOnly = true;
            var boxes = new PreviewMeshBuilder();
            foreach (var item in drawn)
            {
                if (item.Box == null)
                {
                    continue;
                }

                try
                {
                    AddBox(boxes, item.Box);
                }
                catch (Exception ex)
                {
                    Note("bbox fallback failed: " + ex.Message);
                }
            }

            return boxes.IsEmpty ? null : boxes.ToMesh(PreviewOverlayModes.BboxOnly);
        }

        private static void AddBox(PreviewMeshBuilder builder, double[] box)
        {
            builder.AddBox(new[] { box[0], box[1], box[2] }, new[] { box[3], box[4], box[5] });
        }

        private void CaptureGeometry(Document doc, long[]? ids, string kind)
        {
            if (ids == null)
            {
                return;
            }

            foreach (var raw in ids)
            {
                var element = Find(doc, raw);
                if (element == null)
                {
                    continue;
                }

                var item = NewCaptured(element, raw, kind);

                if (IsExcluded(element, raw, item.Category))
                {
                    // Annotation, internal bookkeeping ("System Data"), analytical, or a
                    // Room/Space/Area volume: identity is still reported, geometry never is.
                    item.ExcludedCategory = true;
                    _captured.Add(item);
                    continue;
                }

                item.Box = ReadBoundingBox(element, raw);

                var perElement = new PreviewMeshBuilder();
                var read = TryTriangulate(element, raw, perElement);

                if (!read || perElement.IsEmpty || perElement.TriangleCount > MaxTrianglesPerElement)
                {
                    // Either the geometry could not be read at all or it is too heavy to draw: the box
                    // still tells the human WHERE the change lands, which is most of the value.
                    item.Coarse = item.Box != null;
                    item.AfterTriangles = perElement.TriangleCount;
                }
                else
                {
                    item.Mesh = perElement;
                    item.AfterTriangles = perElement.TriangleCount;
                }

                _captured.Add(item);
            }
        }

        /// <summary>
        /// Re-measures every modified element that came back with drawable geometry, now that the
        /// group has been rolled back and the document shows the original state. An element whose box
        /// and triangle count are unchanged was a parameter-only side effect of the real edit and is
        /// dropped from the overlay (design §4).
        /// </summary>
        private void CompareModifiedGeometry(Document doc, long[]? modified)
        {
            if (modified == null || _skipped)
            {
                return;
            }

            foreach (var raw in modified)
            {
                Captured? item = null;
                foreach (var candidate in _captured)
                {
                    if (candidate.Id == raw && !candidate.IdentityOnly && candidate.Kind == "modified")
                    {
                        item = candidate;
                        break;
                    }
                }

                // No after-record with geometry — an excluded category, an unreadable element, or
                // CaptureBefore running without CaptureAfter. Nothing to compare; nothing to draw.
                if (item == null || !item.HasGeometry)
                {
                    continue;
                }

                var element = Find(doc, raw);
                if (element == null)
                {
                    continue;
                }

                var beforeBox = ReadBoundingBox(element, raw);

                // Counting only: the original state's triangles are measured and thrown away, since
                // v1 draws the proposed state alone.
                var scratch = new PreviewMeshBuilder();
                TryTriangulate(element, raw, scratch);
                var beforeTriangles = scratch.TriangleCount;

                var changed = PreviewGeometryPolicy.GeometryChanged(
                    Min(beforeBox), Max(beforeBox),
                    Min(item.Box), Max(item.Box),
                    beforeTriangles, item.AfterTriangles);

                item.Unchanged = !changed;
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
                var element = Find(doc, raw);
                if (element != null)
                {
                    var item = NewCaptured(element, raw, kind);
                    item.IdentityOnly = true;
                    _captured.Add(item);
                }
            }
        }

        private Element? Find(Document doc, long raw)
        {
            try
            {
#if R23
                // Revit 2023's ElementId is 32-bit only (ctor(int)); ids outside the int range cannot exist there.
                if (raw < int.MinValue || raw > int.MaxValue)
                {
                    Note("element " + Id(raw) + ": id outside the 32-bit range Revit 2023 supports");
                    return null;
                }
                return doc.GetElement(new ElementId((int)raw));
#else
                return doc.GetElement(new ElementId(raw));
#endif
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": GetElement failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Asks <see cref="PreviewGeometryPolicy"/> whether this element's category may be drawn,
        /// translating the Revit <c>Category</c> into the plain arguments the policy takes. A
        /// category that cannot be read at all is excluded: a preview that draws too little is a
        /// cosmetic miss, one that draws phantom volumes is the bug the policy exists to stop.
        /// </summary>
        private bool IsExcluded(Element element, long raw, string? categoryName)
        {
            try
            {
                var category = element.Category;
                if (category == null)
                {
                    return true;
                }

                long? builtIn = null;
                try
                {
#if R23
                    // Revit 2023's ElementId has no Value (64-bit arrives in 2024); IntegerValue is its 32-bit accessor.
                    builtIn = category.Id?.IntegerValue;
#else
                    builtIn = category.Id?.Value;
#endif
                }
                catch (Exception ex)
                {
                    Note("element " + Id(raw) + ": category id failed: " + ex.Message);
                }

                if (builtIn.HasValue)
                {
                    foreach (var roomLike in RoomLikeCategoryIds)
                    {
                        if (builtIn.Value == roomLike)
                        {
                            return true;
                        }
                    }
                }

                int? ordinal = null;
                try
                {
                    ordinal = Ordinal(category.CategoryType);
                }
                catch (Exception ex)
                {
                    Note("element " + Id(raw) + ": category type failed: " + ex.Message);
                }

                return PreviewGeometryPolicy.IsExcludedCategory(categoryName, builtIn, ordinal);
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": category rule failed: " + ex.Message);
                return true;
            }
        }

        /// <summary>
        /// Maps the live CategoryType onto the policy's own ordinals with an explicit switch rather
        /// than a cast: the local API reference does not record the enum's numeric values, and the
        /// policy file must stay Revit-free.
        /// </summary>
        private static int Ordinal(CategoryType type)
        {
            switch (type)
            {
                case CategoryType.Model:
                    return PreviewGeometryPolicy.CategoryTypeModel;
                case CategoryType.Annotation:
                    return PreviewGeometryPolicy.CategoryTypeAnnotation;
                case CategoryType.Internal:
                    return PreviewGeometryPolicy.CategoryTypeInternal;
                case CategoryType.AnalyticalModel:
                    return PreviewGeometryPolicy.CategoryTypeAnalyticalModel;
                default:
                    return PreviewGeometryPolicy.CategoryTypeInvalid;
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

        private static double[]? Min(double[]? box) =>
            box == null ? null : new[] { box[0], box[1], box[2] };

        private static double[]? Max(double[]? box) =>
            box == null ? null : new[] { box[3], box[4], box[5] };

        private Captured NewCaptured(Element element, long raw, string kind)
        {
            var item = new Captured { Id = raw, Kind = kind };

            try
            {
                item.Category = element.Category?.Name;
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": category failed: " + ex.Message);
            }

            try
            {
                item.Name = element.Name;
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
                    item.TypeName = element.Document?.GetElement(typeId)?.Name;
                }
            }
            catch (Exception ex)
            {
                Note("element " + Id(raw) + ": type name failed: " + ex.Message);
            }

            return item;
        }

        private static Dictionary<string, object?> ToRecord(Captured item, bool inMesh, bool boxOnly)
        {
            string geometry;
            var coarse = item.Coarse;

            if (item.IdentityOnly)
            {
                geometry = PreviewElementGeometry.None;
            }
            else if (item.ExcludedCategory)
            {
                geometry = PreviewElementGeometry.SkippedCategory;
            }
            else if (item.Unchanged)
            {
                geometry = PreviewElementGeometry.Unchanged;
            }
            else if (!inMesh)
            {
                // Nothing drawable survived for this element, or the overlay was skipped wholesale.
                geometry = PreviewElementGeometry.None;
            }
            else if (boxOnly || item.Coarse)
            {
                geometry = PreviewElementGeometry.Bbox;
                coarse = true;
            }
            else
            {
                geometry = PreviewElementGeometry.Drawn;
            }

            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = item.Id,
                ["kind"] = item.Kind,
                ["category"] = item.Category ?? string.Empty,
                ["name"] = item.Name ?? string.Empty,
                ["typeName"] = item.TypeName ?? string.Empty,
                ["coarse"] = coarse,
                ["geometry"] = geometry,
            };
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
