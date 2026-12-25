using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Arch = Autodesk.Revit.DB.Architecture;
using Elec = Autodesk.Revit.DB.Electrical;
using Mech = Autodesk.Revit.DB.Mechanical;
using Plumb = Autodesk.Revit.DB.Plumbing;

namespace RvtDevHarness.Core.Graph
{
    // The Revit side of the model graph (WP-KG.6a): IGraphSource over the Revit API. Compiled ONLY into Core (it
    // names Autodesk types, so it is not link-compiled into the unit tests; the Revit-free rules it uses live in
    // GraphExtractionMath).
    //
    // HARD RULES (CLAUDE.md rails): extraction is READ-ONLY. Nothing here opens a write scope of any kind, shows
    // a dialog, saves, or synchronises. Everything runs on the Revit UI thread; Attach/Detach may arrive from a
    // transport thread, so the only shared state is the volatile application slot and three immutable-snapshot
    // caches (link frames, the id cache, the listed-document keys) that hold plain data (no Revit object survives a
    // call except in a local).
    //
    // Frames and units (v1): boxes and lengths are metres. Host elements are in the host model frame; link
    // elements are carried into the host frame with the link instance's total transform. Shared coordinates
    // (ProjectLocation) are NOT applied. Lengths keep their name; the other quantities in Units carry the unit
    // as a suffix ("Area_m2"); any other double keeps its raw internal value under "<name>@internal".

    internal sealed class GraphExtractor : IGraphSource
    {
        private const int MaxParameterEntries = GraphLimits.MaxProps;

        private volatile UIApplication? _app;

        // Immutable snapshots, replaced wholesale (never mutated after publication).
        private volatile Dictionary<string, double[]> _frames = new Dictionary<string, double[]>(StringComparer.Ordinal);
        private IdCache? _idCache;

        // The keys of every document the LAST COMPLETED build listed (host and every listed link, with or without a
        // frame): the documents that have a document node in the published generation. A delta may point a links-to
        // edge only at one of these. Replaced when a build's cursor reaches Done, never by a mere Documents() call
        // (a build that fails or is cancelled must not change what the published generation holds).
        private volatile HashSet<string> _listedKeys = new HashSet<string>(StringComparer.Ordinal);

        private long _skipped;

        public GraphExtractor()
        {
        }

        /// <summary>Elements (or connectors) left out because a Revit read failed in a way that prevented the node.</summary>
        internal long Skipped
        {
            get { return Interlocked.Read(ref _skipped); }
        }

        // ---- IGraphSource ------------------------------------------------------------------------------

        public void Attach(object uiApplication)
        {
            var app = uiApplication as UIApplication;
            if (app == null) throw new ArgumentException("expected an Autodesk.Revit.UI.UIApplication", nameof(uiApplication));
            _app = app;
        }

        public void Detach()
        {
            _app = null;
            Interlocked.Exchange(ref _idCache, null);
            _frames = new Dictionary<string, double[]>(StringComparer.Ordinal);
            _listedKeys = new HashSet<string>(StringComparer.Ordinal);
        }

        public IReadOnlyList<GraphDocumentInfo> Documents()
        {
            var app = _app;
            if (app == null) throw new InvalidOperationException("graph source is not attached");

            var host = HostDocument(app);
            if (host == null) throw new InvalidOperationException("no document is open");

            var list = new List<GraphDocumentInfo>();
            var hostKey = DocumentKey(host);
            list.Add(new GraphDocumentInfo(hostKey, SafeTitle(host), false));

            var frames = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (var link in EnumerateLinks(host))
            {
                list.Add(new GraphDocumentInfo(link.Key, link.Title, true));
                if (link.Frame != null) frames[link.Key] = link.Frame;
            }

            _frames = frames;
            return list;
        }

        public int ExtractChunk(ExtractionCursor cursor, IGraphBatchSink sink, int budgetMs)
        {
            if (cursor == null) throw new ArgumentNullException(nameof(cursor));
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            if (cursor.Done) return 0;

            var watch = Stopwatch.StartNew();
            var app = _app;
            if (app == null) throw new InvalidOperationException("graph source is not attached");

            var documentKey = cursor.CurrentDocumentKey;
            if (documentKey == null) return 0;
            var info = cursor.Documents[cursor.DocumentIndex];
            var rd = Resolve(app, documentKey);

            int written;
            switch (cursor.Phase)
            {
                case ExtractionPhase.Document:
                    written = ExtractDocument(cursor, rd, info, sink);
                    break;

                case ExtractionPhase.Levels:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.Level);
                    break;

                case ExtractionPhase.Spaces:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.Space);
                    break;

                case ExtractionPhase.Systems:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.System);
                    break;

                case ExtractionPhase.Types:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.ElementType);
                    break;

                case ExtractionPhase.Elements:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.Element);
                    break;

                case ExtractionPhase.Connectors:
                    written = ExtractIdPhase(cursor, rd, sink, budgetMs, watch, GraphNodeKinds.Connector);
                    break;

                case ExtractionPhase.Links:
                    written = ExtractLinks(cursor, rd, sink);
                    break;

                default:
                    cursor.AdvancePhase();
                    written = 0;
                    break;
            }

            // The build is complete: its listed documents are now the ones the published generation holds.
            if (cursor.Done) _listedKeys = ListedKeysOf(cursor);
            return written;
        }

        private static HashSet<string> ListedKeysOf(ExtractionCursor cursor)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var info in cursor.Documents) keys.Add(info.Key);
            return keys;
        }

        public void ReadElements(string documentKey, IReadOnlyCollection<long> elementIds, IGraphBatchSink sink)
        {
            if (documentKey == null) throw new ArgumentNullException(nameof(documentKey));
            if (elementIds == null) throw new ArgumentNullException(nameof(elementIds));
            if (sink == null) throw new ArgumentNullException(nameof(sink));

            var app = _app;
            if (app == null) throw new InvalidOperationException("graph source is not attached");
            var rd = Resolve(app, documentKey);
            rd.ListedKeys = _listedKeys; // a delta never points at a document outside the published generation
            var targets = new TargetCache(rd.Doc);

            foreach (var raw in elementIds)
            {
                var element = GetElementOrNull(rd.Doc, raw);
                var kind = KindOf(element);
                if (element == null || kind == null) continue; // the pump turns a requested-but-unwritten id into a delete

                var built = BuildNode(rd, element, kind, targets);
                if (built == null) continue;
                WriteBuilt(sink, built, raw);

                if (kind == GraphNodeKinds.Element)
                {
                    // An element's connectors are owned by it: write ALL of them and their edges every time (the
                    // pump prunes any connector of this element that is not written back).
                    var ownerEdges = new List<EdgeOut>();
                    var connectors = BuildConnectors(rd, element, built.Node.Uid, built.Node.Key, targets, ownerEdges);
                    foreach (var edge in ownerEdges) sink.WriteEdge(edge.Edge, edge.FromKind, edge.ToKind);
                    foreach (var connector in connectors) WriteBuilt(sink, connector, -1);
                }
            }
        }

        // ---- ElementId helpers (the ONLY places that touch the raw id of an ElementId) ------------------

        internal static long RawId(ElementId id)
        {
#if R23
            // Revit 2023's ElementId is 32-bit; the long accessor arrives in 2024.
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }

        internal static ElementId ToElementId(long raw)
        {
#if R23
            // Revit 2023's ElementId has only the int constructor; an id outside the int range cannot exist there.
            if (raw < int.MinValue || raw > int.MaxValue) return ElementId.InvalidElementId;
            return new ElementId((int)raw);
#else
            return new ElementId(raw);
#endif
        }

        // ---- document identity -------------------------------------------------------------------------

        /// <summary>
        /// The stable key of a document: the creation GUID where Revit has one (2024+, saved), else a hash of the
        /// path (or, unsaved, the title). Never contains the '|' document separator. A failed read falls through
        /// to the next rule.
        /// </summary>
        internal static string DocumentKey(Document doc)
        {
            string? path = null;
            string? title = null;
            try { path = doc.PathName; } catch (Exception) { }
            try { title = doc.Title; } catch (Exception) { }

            if (string.IsNullOrWhiteSpace(path))
                return GraphExtractionMath.DocumentKeyFromPath(null, title);

#if R23
            return GraphExtractionMath.DocumentKeyFromPath(path, title);
#else
            string? byGuid = null;
            try { byGuid = GraphExtractionMath.DocumentKeyFromGuid(doc.CreationGUID); } catch (Exception) { }
            return byGuid ?? GraphExtractionMath.DocumentKeyFromPath(path, title);
#endif
        }

        private static string SafeTitle(Document doc)
        {
            try { return doc.Title ?? ""; } catch (Exception) { return ""; }
        }

        private static Document? HostDocument(UIApplication app)
        {
            try
            {
                var ui = app.ActiveUIDocument;
                var doc = ui == null ? null : ui.Document;
                if (doc == null || !doc.IsValidObject) return null;
                return doc;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- document resolution (per chunk, never cached across chunks) ------------------------------

        private sealed class ResolvedDoc
        {
            public Document Doc = null!;
            public string Key = "";
            public double[]? Frame;       // null = host model frame
            public bool IsHost;
            public HashSet<string>? ListedKeys; // documents that have a document node in the generation being written or patched
        }

        private sealed class LinkEntry
        {
            public Document Doc = null!;
            public string Key = "";
            public string Title = "";
            public double[]? Frame;
        }

        private ResolvedDoc Resolve(UIApplication app, string key)
        {
            var host = HostDocument(app);
            var hostKey = host == null ? null : DocumentKey(host);
            if (host != null && string.Equals(hostKey, key, StringComparison.Ordinal))
                return new ResolvedDoc { Doc = host, Key = key, Frame = null, IsHost = true };

            Document? found = null;
            try
            {
                foreach (Document d in app.Application.Documents)
                {
                    if (d == null || !d.IsValidObject) continue;
                    if (string.Equals(DocumentKey(d), key, StringComparison.Ordinal))
                    {
                        found = d;
                        break;
                    }
                }
            }
            catch (Exception) { }

            double[]? frame = null;
            if (host != null && (found == null || IsLinkDocument(found)))
            {
                foreach (var link in EnumerateLinks(host))
                {
                    if (!string.Equals(link.Key, key, StringComparison.Ordinal)) continue;
                    if (found == null) found = link.Doc;
                    frame = link.Frame;
                    break;
                }
            }

            if (found == null) throw new InvalidOperationException("document " + key + " is no longer open");

            if (frame == null)
            {
                double[]? known;
                if (_frames.TryGetValue(key, out known)) frame = known;
            }

            return new ResolvedDoc { Doc = found, Key = key, Frame = frame, IsHost = false };
        }

        private static bool IsLinkDocument(Document d)
        {
            try { return d.IsLinked; } catch (Exception) { return false; }
        }

        /// <summary>The distinct loaded link documents of <paramref name="host"/> with the FIRST instance's frame.</summary>
        private static List<LinkEntry> EnumerateLinks(Document host)
        {
            var result = new List<LinkEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            seen.Add(DocumentKey(host));

            using (var collector = new FilteredElementCollector(host))
            {
                foreach (Element el in collector.OfClass(typeof(RevitLinkInstance)))
                {
                    try
                    {
                        var instance = el as RevitLinkInstance;
                        if (instance == null) continue;
                        var linkDoc = instance.GetLinkDocument();
                        if (linkDoc == null || !linkDoc.IsValidObject) continue;
                        var key = DocumentKey(linkDoc);
                        if (!seen.Add(key)) continue; // a second instance of the same link is not a second document
                        result.Add(new LinkEntry
                        {
                            Doc = linkDoc,
                            Key = key,
                            Title = SafeTitle(linkDoc),
                            Frame = FrameOf(instance),
                        });
                    }
                    catch (Exception)
                    {
                        // one unreadable link must not hide the others
                    }
                }
            }
            return result;
        }

        private static double[]? FrameOf(RevitLinkInstance instance)
        {
            try
            {
                // GetTotalTransform (not GetTransform) per the orchestrator; whether they differ is UNVERIFIED (RS-25 #5).
                var t = instance.GetTotalTransform();
                if (t == null) return null;
                return GraphExtractionMath.RowMajor(
                    new[] { t.BasisX.X, t.BasisX.Y, t.BasisX.Z },
                    new[] { t.BasisY.X, t.BasisY.Y, t.BasisY.Z },
                    new[] { t.BasisZ.X, t.BasisZ.Y, t.BasisZ.Z },
                    new[] { t.Origin.X, t.Origin.Y, t.Origin.Z });
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- classification ----------------------------------------------------------------------------

        /// <summary>
        /// The node kind an element is emitted as, or null when it is not emitted (null, invalid, no UniqueId, a
        /// failed read, or no category). The SAME function decides what is written and what an edge may point at,
        /// in build and in delta mode, so no edge dangles.
        /// </summary>
        internal static string? KindOf(Element? element)
        {
            try
            {
                if (element == null || !element.IsValidObject) return null;
                if (string.IsNullOrEmpty(element.UniqueId)) return null;
                if (element is Level) return GraphNodeKinds.Level;
                if (element is Arch.Room || element is Mech.Space || element is Area) return GraphNodeKinds.Space;
                if (element is Plumb.PipingSystem || element is Mech.MechanicalSystem || element is Elec.ElectricalSystem)
                    return GraphNodeKinds.System;
                if (element is RevitLinkInstance) return GraphNodeKinds.LinkInstance;
                if (element is ElementType) return GraphNodeKinds.ElementType;
                if (element.Category == null) return null;
                return GraphNodeKinds.Element;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class Target
        {
            public string Kind = "";
            public string Uid = "";
        }

        /// <summary>The connectors one element owns (see <see cref="ConnectorsOf"/>) and the ids of exactly those.</summary>
        private sealed class OwnerConnectors
        {
            public readonly List<Connector> List = new List<Connector>();
            public readonly HashSet<long> Ids = new HashSet<long>();
        }

        /// <summary>
        /// Per-call cache of (kind, uid) by raw id (types and levels are hit by thousands of elements) and of each
        /// owner's connectors (read once per call, KG.6a audit m6). Lives for one chunk or one ReadElements call
        /// and is a local of it, so no Revit object outlives the call.
        /// </summary>
        private sealed class TargetCache
        {
            private readonly Document _doc;
            private readonly Dictionary<long, Target?> _byId = new Dictionary<long, Target?>();
            private readonly Dictionary<long, OwnerConnectors> _connectors = new Dictionary<long, OwnerConnectors>();

            public TargetCache(Document doc)
            {
                _doc = doc;
            }

            /// <summary>
            /// The connectors <paramref name="owner"/> emits, read once per call. <c>Ids</c> is the id set of exactly
            /// those: an edge toward one of an owner's connectors is written only when its id is in this set (KG.6a
            /// audit m1), so a connector the owner's own emission leaves out is never an edge target.
            /// </summary>
            public OwnerConnectors ConnectorsOf(Element? owner)
            {
                var found = new OwnerConnectors();
                if (owner == null) return found;
                long raw;
                try { raw = RawId(owner.Id); } catch (Exception) { return found; }

                OwnerConnectors? cached;
                if (_connectors.TryGetValue(raw, out cached)) return cached;

                foreach (var c in ReadConnectors(owner))
                {
                    try
                    {
                        found.List.Add(c);
                        found.Ids.Add(c.Id);
                    }
                    catch (Exception)
                    {
                        // an unreadable id: the connector is not an edge target
                    }
                }
                _connectors[raw] = found;
                return found;
            }

            public Target? For(ElementId? id)
            {
                if (id == null) return null;
                long raw;
                try { raw = RawId(id); } catch (Exception) { return null; }
                if (raw < 0) return null; // ElementId.InvalidElementId = none

                Target? cached;
                if (_byId.TryGetValue(raw, out cached)) return cached;

                Element? element = null;
                try { element = _doc.GetElement(id); } catch (Exception) { }
                var described = Describe(element);
                _byId[raw] = described;
                return described;
            }

            public Target? For(Element? element)
            {
                if (element == null) return null;
                long raw;
                try { raw = RawId(element.Id); } catch (Exception) { return null; }

                Target? cached;
                if (_byId.TryGetValue(raw, out cached)) return cached;

                var described = Describe(element);
                _byId[raw] = described;
                return described;
            }

            private static Target? Describe(Element? element)
            {
                var kind = KindOf(element);
                if (kind == null || element == null) return null;
                try
                {
                    return new Target { Kind = kind, Uid = element.UniqueId };
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        // ---- node construction -------------------------------------------------------------------------

        private sealed class EdgeOut
        {
            public GraphEdge Edge = null!;
            public string FromKind = "";
            public string ToKind = "";
        }

        private sealed class NodeBuild
        {
            public GraphNode Node = null!;
            public readonly List<EdgeOut> Edges = new List<EdgeOut>();
        }

        private static void AddEdge(NodeBuild nb, string edgeKind, string fromKind, string toKey, string toKind)
        {
            nb.Edges.Add(new EdgeOut
            {
                Edge = new GraphEdge(edgeKind, nb.Node.Key, toKey),
                FromKind = fromKind,
                ToKind = toKind,
            });
        }

        private static void Put(IDictionary<string, object?> props, string name, object? value)
        {
            if (value == null) return;
            var d = value as double?;
            if (d.HasValue && (double.IsNaN(d.GetValueOrDefault()) || double.IsInfinity(d.GetValueOrDefault()))) return;
            props[name] = value;
        }

        private static string SafeName(Element element)
        {
            try { return element.Name ?? ""; } catch (Exception) { return ""; }
        }

        /// <summary>
        /// Builds the node of <paramref name="element"/> (already classified as <paramref name="kind"/>) with its
        /// out-edges; touches NO sink. A Revit read failure inside degrades that field; a failure that prevents the
        /// node (uid) returns null and counts as skipped.
        /// </summary>
        private NodeBuild? BuildNode(ResolvedDoc rd, Element element, string kind, TargetCache targets)
        {
            string uid;
            try
            {
                uid = element.UniqueId;
                if (string.IsNullOrEmpty(uid)) { Skip(); return null; }
            }
            catch (Exception)
            {
                Skip();
                return null;
            }

            var nb = new NodeBuild();
            nb.Node = new GraphNode
            {
                Key = GraphKeys.NodeKey(rd.Key, uid),
                Kind = kind,
                Document = rd.Key,
                Uid = uid,
                Name = SafeName(element),
            };

            try
            {
                switch (kind)
                {
                    case GraphNodeKinds.Level:
                        FillLevel(nb, element);
                        break;
                    case GraphNodeKinds.Space:
                        FillSpace(nb, element, rd, targets);
                        break;
                    case GraphNodeKinds.System:
                        FillSystem(nb, element);
                        break;
                    case GraphNodeKinds.ElementType:
                        FillElementType(nb, element);
                        break;
                    case GraphNodeKinds.LinkInstance:
                        FillLinkInstance(nb, element, rd);
                        break;
                    case GraphNodeKinds.Element:
                        FillElement(nb, element, rd, targets);
                        break;
                    default:
                        Skip();
                        return null;
                }
            }
            catch (Exception)
            {
                // a field-level failure degrades the node; the node itself (key, uid) is already valid
            }

            return nb;
        }

        private void Skip()
        {
            Interlocked.Increment(ref _skipped);
        }

        private static void FillLevel(NodeBuild nb, Element element)
        {
            var level = element as Level;
            if (level == null) return;
            ReadParameters(element, nb.Node.Props);
            try { Put(nb.Node.Props, "elevation", GraphExtractionMath.ToMetres(level.Elevation)); } catch (Exception) { }
        }

        private static void FillSpace(NodeBuild nb, Element element, ResolvedDoc rd, TargetCache targets)
        {
            // First, so that this method's own names win.
            ReadParameters(element, nb.Node.Props);

            string spatialKind = "area";
            if (element is Arch.Room) spatialKind = "room";
            else if (element is Mech.Space) spatialKind = "space";
            Put(nb.Node.Props, "spatialKind", spatialKind);

            try
            {
                var spatial = element as SpatialElement;
                if (spatial != null) Put(nb.Node.Props, "number", spatial.Number);
            }
            catch (Exception) { }

            AddOnLevelEdge(nb, element, GraphNodeKinds.Space, rd, targets);
        }

        private static void FillSystem(NodeBuild nb, Element element)
        {
            ReadParameters(element, nb.Node.Props);
            Put(nb.Node.Props, "systemClass", element.GetType().Name);

            string? domain = null;
            if (element is Plumb.PipingSystem) domain = "piping";
            else if (element is Mech.MechanicalSystem) domain = "hvac";
            else if (element is Elec.ElectricalSystem) domain = "electrical";
            Put(nb.Node.Props, "domain", domain);

            try
            {
                var typeElement = element.Document.GetElement(element.GetTypeId());
                if (typeElement != null) Put(nb.Node.Props, "systemType", typeElement.Name);
            }
            catch (Exception) { }
        }

        private static void FillElementType(NodeBuild nb, Element element)
        {
            ReadParameters(element, nb.Node.Props);
            try
            {
                var type = element as ElementType;
                if (type != null) Put(nb.Node.Props, "familyName", type.FamilyName);
            }
            catch (Exception) { }

            Put(nb.Node.Props, "typeName", nb.Node.Name);

            FillCategory(nb, element);
        }

        private void FillLinkInstance(NodeBuild nb, Element element, ResolvedDoc rd)
        {
            var instance = element as RevitLinkInstance;
            if (instance == null) return;

            nb.Node.Transform = FrameOf(instance);

            Document? linkDoc = null;
            try
            {
                // UNVERIFIED (RS-25 #4): GetLinkDocument() is expected to return null for an unloaded link.
                linkDoc = instance.GetLinkDocument();
                if (linkDoc != null && !linkDoc.IsValidObject) linkDoc = null;
            }
            catch (Exception) { }

            Put(nb.Node.Props, "loaded", linkDoc != null);

            try
            {
                var linkType = element.Document.GetElement(element.GetTypeId()) as RevitLinkType;
                if (linkType != null) Put(nb.Node.Props, "loadStatus", linkType.GetLinkedFileStatus().ToString());
            }
            catch (Exception) { }

            if (linkDoc == null) return;

            string linkedKey;
            try { linkedKey = DocumentKey(linkDoc); } catch (Exception) { return; }
            Put(nb.Node.Props, "linkedDocument", linkedKey);

            // The target document node exists only for a document the generation listed (a link found at build time),
            // whether or not its frame could be read.
            if (rd.ListedKeys != null && rd.ListedKeys.Contains(linkedKey))
            {
                AddEdge(nb, GraphEdgeKinds.LinksTo, GraphNodeKinds.LinkInstance,
                    GraphKeys.NodeKey(linkedKey, GraphKeys.DocumentUid), GraphNodeKinds.Document);
            }
        }

        private static void AddOnLevelEdge(NodeBuild nb, Element element, string fromKind, ResolvedDoc rd, TargetCache targets)
        {
            try
            {
                var level = targets.For(element.LevelId);
                if (level != null && level.Kind == GraphNodeKinds.Level)
                    AddEdge(nb, GraphEdgeKinds.OnLevel, fromKind, GraphKeys.NodeKey(rd.Key, level.Uid), GraphNodeKinds.Level);
            }
            catch (Exception) { }
        }

        // The name people and agents use ("Ducts"), in Revit's language. The categories that an import made are left out.
        private static void FillCategory(NodeBuild nb, Element element)
        {
            try
            {
                var category = element.Category;
                if (category != null && category.BuiltInCategory.ToString().StartsWith("OST_", StringComparison.Ordinal))
                    nb.Node.Category = category.Name;
            }
            catch (Exception) { }
        }

        private void FillElement(NodeBuild nb, Element element, ResolvedDoc rd, TargetCache targets)
        {
            FillCategory(nb, element);
            nb.Node.IfcClass = ReadIfcClass(element);
            // A link element whose frame could not be read would be written in the LINK's own coordinates: no box then.
            nb.Node.Bbox = (!rd.IsHost && rd.Frame == null) ? null : ReadBox(element, rd.Frame);
            ReadParameters(element, nb.Node.Props);

            // in-model: element -> its document node
            AddEdge(nb, GraphEdgeKinds.InModel, GraphNodeKinds.Element,
                GraphKeys.NodeKey(rd.Key, GraphKeys.DocumentUid), GraphNodeKinds.Document);

            // instance-of: element -> its type
            try
            {
                var type = targets.For(element.GetTypeId());
                if (type != null && type.Kind == GraphNodeKinds.ElementType)
                    AddEdge(nb, GraphEdgeKinds.InstanceOf, GraphNodeKinds.Element, GraphKeys.NodeKey(rd.Key, type.Uid), GraphNodeKinds.ElementType);
            }
            catch (Exception) { }

            AddOnLevelEdge(nb, element, GraphNodeKinds.Element, rd, targets);

            var familyInstance = element as FamilyInstance;
            if (familyInstance != null)
            {
                AddHostedOnEdge(nb, familyInstance, rd, targets);
                AddInSpaceEdges(nb, familyInstance, rd, targets);
            }

            AddInSystemEdges(nb, element, rd, targets);
        }

        private static void AddHostedOnEdge(NodeBuild nb, FamilyInstance fi, ResolvedDoc rd, TargetCache targets)
        {
            try
            {
                var host = targets.For(fi.Host);
                if (host != null && IsWrittenFor(rd, host.Kind))
                    AddEdge(nb, GraphEdgeKinds.HostedOn, GraphNodeKinds.Element, GraphKeys.NodeKey(rd.Key, host.Uid), host.Kind);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Whether nodes of <paramref name="kind"/> are written for THIS document. Every kind is, except the link
        /// instance, which is written for the host only (ExtractLinks); an edge to a link instance of a LINK document
        /// would dangle and refuse the whole generation (KG.6a audit M1).
        /// </summary>
        private static bool IsWrittenFor(ResolvedDoc rd, string kind)
        {
            return rd.IsHost || kind != GraphNodeKinds.LinkInstance;
        }

        private static bool IsDoorOrWindow(FamilyInstance fi)
        {
            try
            {
                var category = fi.Category;
                if (category == null) return false;
                var bic = category.BuiltInCategory;
                return bic == BuiltInCategory.OST_Doors || bic == BuiltInCategory.OST_Windows;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void AddInSpaceEdges(NodeBuild nb, FamilyInstance fi, ResolvedDoc rd, TargetCache targets)
        {
            var written = new HashSet<string>(StringComparer.Ordinal);

            Action<Element?> add = spatial =>
            {
                var target = targets.For(spatial);
                if (target == null || target.Kind != GraphNodeKinds.Space) return;
                if (!written.Add(target.Uid)) return;
                AddEdge(nb, GraphEdgeKinds.InSpace, GraphNodeKinds.Element, GraphKeys.NodeKey(rd.Key, target.Uid), GraphNodeKinds.Space);
            };

            // FromRoom/ToRoom are defined for doors and windows only (the other instances are not probed: a throw per
            // instance is expensive on a large model). Each read has its own try/catch. A door or window with neither
            // side set gets NO in-space edge: the API says not to use Room/Space for doors and windows (KG.6a audit m2).
            if (IsDoorOrWindow(fi))
            {
                try { add(fi.FromRoom); } catch (Exception) { }
                try { add(fi.ToRoom); } catch (Exception) { }
                return;
            }

            // Everything else: the room, then the space, the instance is in during the last phase of the project (the
            // property form of get_Room(phase) / get_Space(phase)).
            try { add(fi.Room); } catch (Exception) { }
            if (written.Count > 0) return;
            try { add(fi.Space); } catch (Exception) { }
        }

        private static void AddInSystemEdges(NodeBuild nb, Element element, ResolvedDoc rd, TargetCache targets)
        {
            var written = new HashSet<string>(StringComparer.Ordinal);

            Action<Element?> add = system =>
            {
                var target = targets.For(system);
                if (target == null || target.Kind != GraphNodeKinds.System) return;
                if (!written.Add(target.Uid)) return;
                AddEdge(nb, GraphEdgeKinds.InSystem, GraphNodeKinds.Element, GraphKeys.NodeKey(rd.Key, target.Uid), GraphNodeKinds.System);
            };

            var curve = element as MEPCurve;
            if (curve != null)
            {
                try { add(curve.MEPSystem); } catch (Exception) { }
                return;
            }

            var familyInstance = element as FamilyInstance;
            if (familyInstance == null) return;
            foreach (var connector in targets.ConnectorsOf(familyInstance).List)
            {
                try { add(connector.MEPSystem); } catch (Exception) { }
            }
        }

        // ---- element field readers ---------------------------------------------------------------------

        private static string? ReadIfcClass(Element element)
        {
            try
            {
                // UNVERIFIED (RS-25 #12): the storage type of this parameter; handled for String and for the rest.
                var p = element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS);
                if (p == null || !p.HasValue) return null;
                var text = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static GraphBbox? ReadBox(Element element, double[]? frame)
        {
            try
            {
                var box = element.get_BoundingBox(null);
                if (box == null || box.Min == null || box.Max == null) return null;
                GraphBbox? result;
                var ok = GraphExtractionMath.TryTransformBox(
                    frame,
                    GraphExtractionMath.ToMetres(box.Min.X), GraphExtractionMath.ToMetres(box.Min.Y), GraphExtractionMath.ToMetres(box.Min.Z),
                    GraphExtractionMath.ToMetres(box.Max.X), GraphExtractionMath.ToMetres(box.Max.Y), GraphExtractionMath.ToMetres(box.Max.Z),
                    out result);
                return ok ? result : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ReadParameters(Element element, IDictionary<string, object?> props)
        {
            try
            {
                var set = element.Parameters;
                if (set == null) return;

                var seen = new HashSet<string>(StringComparer.Ordinal);
                var collected = 0;
                foreach (Parameter p in set)
                {
                    if (collected >= MaxParameterEntries) break;
                    try
                    {
                        if (p == null || !p.HasValue) continue;
                        var storage = p.StorageType;
                        if (storage == StorageType.None) continue;
                        var definition = p.Definition;
                        if (definition == null) continue;
                        var name = definition.Name;
                        if (string.IsNullOrEmpty(name)) continue;
                        if (!seen.Add(name)) continue; // the first occurrence of a name wins

                        switch (storage)
                        {
                            case StorageType.String:
                            {
                                var s = p.AsString();
                                if (s == null) break;
                                props[name] = s;
                                collected++;
                                break;
                            }
                            case StorageType.Integer:
                                props[name] = (long)p.AsInteger();
                                collected++;
                                break;
                            case StorageType.ElementId:
                            {
                                var id = p.AsElementId();
                                if (id == null) break;
                                props[name] = RawId(id);
                                collected++;
                                break;
                            }
                            case StorageType.Double:
                            {
                                var v = p.AsDouble();
                                if (double.IsNaN(v) || double.IsInfinity(v)) break;
                                var unit = UnitOf(definition);
                                var converted = unit?.Id == null ? v : UnitUtils.ConvertFromInternalUnits(v, unit.Id);
                                if (double.IsNaN(converted) || double.IsInfinity(converted)) break;
                                props[name + (unit == null ? "@internal" : unit.Suffix)] = converted;
                                collected++;
                                break;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // one unreadable parameter must not lose the others
                    }
                }
            }
            catch (Exception)
            {
                // the parameter set itself was unreadable: the node keeps whatever was collected
            }
        }

        private sealed class PropertyUnit
        {
            public PropertyUnit(ForgeTypeId? id, string suffix)
            {
                Id = id;
                Suffix = suffix;
            }

            /// <summary>Null for a number without a unit, which is written as it is.</summary>
            public ForgeTypeId? Id { get; }

            public string Suffix { get; }
        }

        // The unit a quantity is written in, by the TypeId of its spec. Built on first use, because constructing this class
        // must not touch the Revit API.
        private static readonly Lazy<Dictionary<string, PropertyUnit>> Units = new Lazy<Dictionary<string, PropertyUnit>>(() =>
        {
            var units = new Dictionary<string, PropertyUnit>(StringComparer.Ordinal);
            void Add(ForgeTypeId? unit, string suffix, params ForgeTypeId[] specs)
            {
                foreach (var spec in specs) units[spec.TypeId] = new PropertyUnit(unit, suffix);
            }

            // Lengths have no suffix: they are metres like every box.
            Add(UnitTypeId.Meters, "", SpecTypeId.Length, SpecTypeId.Distance, SpecTypeId.DuctSize, SpecTypeId.DuctInsulationThickness,
                SpecTypeId.DuctLiningThickness, SpecTypeId.PipeSize, SpecTypeId.PipeDimension, SpecTypeId.PipeInsulationThickness,
                SpecTypeId.ConduitSize, SpecTypeId.CableTraySize, SpecTypeId.SectionDimension, SpecTypeId.BarDiameter,
                SpecTypeId.ReinforcementLength, SpecTypeId.ReinforcementCover, SpecTypeId.HvacRoughness, SpecTypeId.PipingRoughness);
            Add(null, "", SpecTypeId.Number, SpecTypeId.Factor);
            Add(UnitTypeId.SquareMeters, "_m2", SpecTypeId.Area);
            Add(UnitTypeId.CubicMeters, "_m3", SpecTypeId.Volume);
            Add(UnitTypeId.Degrees, "_deg", SpecTypeId.Angle, SpecTypeId.RotationAngle);
            Add(UnitTypeId.SlopeDegrees, "_deg", SpecTypeId.Slope, SpecTypeId.HvacSlope, SpecTypeId.PipingSlope);
            Add(UnitTypeId.LitersPerSecond, "_L_per_s", SpecTypeId.AirFlow, SpecTypeId.Flow);
            Add(UnitTypeId.MetersPerSecond, "_m_per_s", SpecTypeId.HvacVelocity, SpecTypeId.PipingVelocity);
            Add(UnitTypeId.Pascals, "_Pa", SpecTypeId.HvacPressure, SpecTypeId.PipingPressure);
            Add(UnitTypeId.PascalsPerMeter, "_Pa_per_m", SpecTypeId.HvacFriction, SpecTypeId.PipingFriction);
            Add(UnitTypeId.LitersPerSecondSquareMeter, "_L_per_s_m2", SpecTypeId.AirFlowDensity);
            Add(UnitTypeId.WattsPerSquareMeter, "_W_per_m2", SpecTypeId.HvacPowerDensity);
            Add(UnitTypeId.Celsius, "_C", SpecTypeId.HvacTemperature, SpecTypeId.PipingTemperature);
            Add(UnitTypeId.Watts, "_W", SpecTypeId.HvacPower, SpecTypeId.ElectricalPower, SpecTypeId.Wattage, SpecTypeId.CoolingLoad, SpecTypeId.HeatingLoad);
            Add(UnitTypeId.VoltAmperes, "_VA", SpecTypeId.ApparentPower);
            Add(UnitTypeId.Amperes, "_A", SpecTypeId.Current);
            Add(UnitTypeId.Volts, "_V", SpecTypeId.ElectricalPotential);
            return units;
        });

        /// <summary>Null for a quantity that is not in the table; it is written in Revit's internal units.</summary>
        private static PropertyUnit? UnitOf(Definition definition)
        {
            try
            {
                var dataType = definition.GetDataType();
                return dataType != null && Units.Value.TryGetValue(dataType.TypeId, out var unit) ? unit : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- connectors --------------------------------------------------------------------------------

        /// <summary>
        /// The connectors an element OWNS, in manager order: non-null, non-Logical, one per Id (a duplicate Id within
        /// one owner is dropped, RS-25 #9). Only MEPCurve and FamilyInstance own connectors here; a read failure
        /// means none.
        /// </summary>
        private static List<Connector> ReadConnectors(Element element)
        {
            var list = new List<Connector>();
            try
            {
                ConnectorManager? manager = null;
                var curve = element as MEPCurve;
                if (curve != null)
                {
                    manager = curve.ConnectorManager;
                }
                else
                {
                    var familyInstance = element as FamilyInstance;
                    if (familyInstance != null)
                    {
                        // UNVERIFIED (RS-25 #10): MEPModel is null for a non-MEP family.
                        var model = familyInstance.MEPModel;
                        if (model != null) manager = model.ConnectorManager;
                    }
                }
                if (manager == null) return list;

                var set = manager.Connectors;
                if (set == null) return list;

                var ids = new HashSet<long>();
                foreach (Connector c in set)
                {
                    try
                    {
                        if (c == null) continue;
                        if (c.ConnectorType == ConnectorType.Logical) continue;
                        if (!ids.Add(c.Id)) continue;
                        list.Add(c);
                    }
                    catch (Exception)
                    {
                        // an unreadable connector is skipped alone
                    }
                }
            }
            catch (Exception)
            {
                list.Clear();
            }
            return list;
        }

        private static bool OwnsConnectors(Element? element)
        {
            return element is MEPCurve || element is FamilyInstance;
        }

        /// <summary>
        /// Builds the connector nodes of <paramref name="owner"/> (already classified as an element) and their
        /// connects-to edges; the has-connector edges from the owner go to <paramref name="ownerEdges"/> (the owner
        /// node is written elsewhere).
        /// </summary>
        private List<NodeBuild> BuildConnectors(
            ResolvedDoc rd, Element owner, string ownerUid, string ownerKey, TargetCache targets, List<EdgeOut> ownerEdges)
        {
            var result = new List<NodeBuild>();
            long ownerRaw;
            try { ownerRaw = RawId(owner.Id); } catch (Exception) { return result; }

            foreach (var c in targets.ConnectorsOf(owner).List)
            {
                try
                {
                    long connectorId = c.Id;
                    var uid = GraphKeys.ConnectorUid(ownerUid, connectorId);
                    var nb = new NodeBuild();
                    nb.Node = new GraphNode
                    {
                        Key = GraphKeys.ConnectorKey(ownerKey, connectorId),
                        Kind = GraphNodeKinds.Connector,
                        Document = rd.Key,
                        Uid = uid,
                        Name = "connector " + connectorId.ToString(CultureInfo.InvariantCulture),
                    };

                    try { Put(nb.Node.Props, "domain", c.Domain.ToString()); } catch (Exception) { }
                    try { Put(nb.Node.Props, "connectorType", c.ConnectorType.ToString()); } catch (Exception) { }
                    Put(nb.Node.Props, "ownerKey", ownerKey);

                    ownerEdges.Add(new EdgeOut
                    {
                        Edge = new GraphEdge(GraphEdgeKinds.HasConnector, ownerKey, nb.Node.Key),
                        FromKind = GraphNodeKinds.Element,
                        ToKind = GraphNodeKinds.Connector,
                    });

                    AddConnectsToEdges(nb, c, ownerRaw, rd, targets);
                    result.Add(nb);
                }
                catch (Exception)
                {
                    Skip();
                }
            }
            return result;
        }

        private static void AddConnectsToEdges(NodeBuild nb, Connector c, long ownerRaw, ResolvedDoc rd, TargetCache targets)
        {
            try
            {
                // IsConnected throws for a Logical connector; those were skipped before this point.
                if (!c.IsConnected) return;

                var written = new HashSet<string>(StringComparer.Ordinal);
                foreach (Connector r in c.AllRefs)
                {
                    try
                    {
                        if (r == null) continue;
                        if (r.ConnectorType == ConnectorType.Logical) continue;
                        var otherOwner = r.Owner;
                        if (otherOwner == null) continue;
                        if (RawId(otherOwner.Id) == ownerRaw) continue;
                        if (!OwnsConnectors(otherOwner)) continue; // only owners whose connectors this extractor emits

                        var target = targets.For(otherOwner);
                        if (target == null || target.Kind != GraphNodeKinds.Element) continue;

                        long otherId = r.Id;
                        // The same predicate as the other owner's own emission: only a connector it WRITES is a target.
                        if (!targets.ConnectorsOf(otherOwner).Ids.Contains(otherId)) continue;
                        var toKey = GraphKeys.ConnectorKey(GraphKeys.NodeKey(rd.Key, target.Uid), otherId);
                        if (!written.Add(toKey)) continue;
                        AddEdge(nb, GraphEdgeKinds.ConnectsTo, GraphNodeKinds.Connector, toKey, GraphNodeKinds.Connector);
                    }
                    catch (Exception)
                    {
                        // one unreadable reference is skipped alone
                    }
                }
            }
            catch (Exception)
            {
                // connection state unreadable: no connects-to edges for this connector
            }
        }

        // ---- writing -----------------------------------------------------------------------------------

        private static void WriteBuilt(IGraphBatchSink sink, NodeBuild built, long rawId)
        {
            WriteSafe(sink, built.Node, rawId);
            foreach (var edge in built.Edges) sink.WriteEdge(edge.Edge, edge.FromKind, edge.ToKind);
        }

        /// <summary>
        /// Writes the node; on a <see cref="GraphFormatException"/> (a prop or field the encoder refuses) retries once
        /// with a minimal node, so a node an edge predicate admitted always exists. A second failure, or any other
        /// exception (an I/O one), propagates.
        /// </summary>
        private static void WriteSafe(IGraphBatchSink sink, GraphNode node, long rawId)
        {
            try
            {
                sink.WriteNode(node, rawId);
            }
            catch (GraphFormatException)
            {
                var minimal = new GraphNode
                {
                    Key = node.Key,
                    Kind = node.Kind,
                    Document = node.Document,
                    Uid = node.Uid,
                    Name = "",
                };
                sink.WriteNode(minimal, rawId);
            }
        }

        private static int CountOf(NodeBuild built)
        {
            return 1 + built.Edges.Count;
        }

        private static Element? GetElementOrNull(Document doc, long raw)
        {
            try
            {
                var id = ToElementId(raw);
                if (RawId(id) < 0) return null;
                return doc.GetElement(id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- chunked extraction ------------------------------------------------------------------------

        private int ExtractDocument(ExtractionCursor cursor, ResolvedDoc rd, GraphDocumentInfo info, IGraphBatchSink sink)
        {
            var node = new GraphNode
            {
                Key = GraphKeys.NodeKey(rd.Key, GraphKeys.DocumentUid),
                Kind = GraphNodeKinds.Document,
                Document = rd.Key,
                Uid = GraphKeys.DocumentUid,
                Name = info.Title ?? "",
            };

            Put(node.Props, "title", info.Title);
            try { Put(node.Props, "path", rd.Doc.PathName); } catch (Exception) { }
            Put(node.Props, "isLink", info.IsLink);
            try
            {
                var version = Document.GetDocumentVersion(rd.Doc);
                if (version != null)
                {
                    Put(node.Props, "versionGuid", version.VersionGUID.ToString("D"));
                    Put(node.Props, "numberOfSaves", (long)version.NumberOfSaves);
                }
            }
            catch (Exception) { }

            WriteSafe(sink, node, -1);
            cursor.AdvancePhase();
            return 1;
        }

        private sealed class IdCache
        {
            public string Key = "";
            public long[] Ids = new long[0];
        }

        private long[] IdsFor(ResolvedDoc rd, string cacheKey, string kind, bool rebuild)
        {
            var cache = Volatile.Read(ref _idCache);
            if (!rebuild && cache != null && string.Equals(cache.Key, cacheKey, StringComparison.Ordinal)) return cache.Ids;

            var fresh = new IdCache { Key = cacheKey, Ids = CollectIds(rd.Doc, kind) };
            Volatile.Write(ref _idCache, fresh);
            return fresh.Ids;
        }

        private static long[] CollectIds(Document doc, string kind)
        {
            var ids = new HashSet<long>();

            switch (kind)
            {
                case GraphNodeKinds.Level:
                    using (var collector = new FilteredElementCollector(doc))
                        AddIds(ids, collector.OfClass(typeof(Level)));
                    break;
                case GraphNodeKinds.Space:
                    // Room, Space and Area are on ElementClassFilter's unsupported list (OfClass would throw), so the
                    // common base class is collected and KindOf narrows it (KG.6a audit B1).
                    using (var collector = new FilteredElementCollector(doc))
                        AddIds(ids, collector.OfClass(typeof(SpatialElement)));
                    break;
                case GraphNodeKinds.System:
                    using (var piping = new FilteredElementCollector(doc))
                        AddIds(ids, piping.OfClass(typeof(Plumb.PipingSystem)));
                    using (var mechanical = new FilteredElementCollector(doc))
                        AddIds(ids, mechanical.OfClass(typeof(Mech.MechanicalSystem)));
                    using (var electrical = new FilteredElementCollector(doc))
                        AddIds(ids, electrical.OfClass(typeof(Elec.ElectricalSystem)));
                    break;
                case GraphNodeKinds.ElementType:
                    using (var collector = new FilteredElementCollector(doc))
                        AddIds(ids, collector.WhereElementIsElementType());
                    break;
                default: // element and connector phases
                    using (var collector = new FilteredElementCollector(doc))
                        AddIds(ids, collector.WhereElementIsNotElementType());
                    break;
            }

            var array = new long[ids.Count];
            ids.CopyTo(array);
            Array.Sort(array);
            return array;
        }

        private static void AddIds(HashSet<long> into, FilteredElementCollector collector)
        {
            foreach (var id in collector.ToElementIds())
            {
                if (id == null) continue;
                var raw = RawId(id);
                if (raw >= 0) into.Add(raw);
            }
        }

        /// <summary>Index of the first id &gt;= <paramref name="position"/> (the smallest raw id still to read).</summary>
        private static int FirstAtOrAfter(long[] ids, long position)
        {
            var lo = 0;
            var hi = ids.Length;
            while (lo < hi)
            {
                var mid = lo + ((hi - lo) / 2);
                if (ids[mid] < position) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private int ExtractIdPhase(
            ExtractionCursor cursor, ResolvedDoc rd, IGraphBatchSink sink, int budgetMs, Stopwatch watch, string phaseKind)
        {
            var cacheKey = rd.Key + "/" + cursor.Phase.ToString();
            var ids = IdsFor(rd, cacheKey, phaseKind, cursor.Position == 0);
            var targets = new TargetCache(rd.Doc);

            var written = 0;
            var first = true;
            var i = FirstAtOrAfter(ids, cursor.Position);
            for (; i < ids.Length; i++)
            {
                if (!first && watch.ElapsedMilliseconds >= budgetMs) break; // at least one id per chunk = progress
                first = false;

                var id = ids[i];
                written += ExtractOne(rd, id, phaseKind, targets, sink);
                cursor.Position = id + 1;
            }

            if (i >= ids.Length)
            {
                Interlocked.Exchange(ref _idCache, null);
                cursor.AdvancePhase();
            }
            return written;
        }

        private int ExtractOne(ResolvedDoc rd, long raw, string phaseKind, TargetCache targets, IGraphBatchSink sink)
        {
            var element = GetElementOrNull(rd.Doc, raw);
            if (element == null) return 0;
            // levels, rooms, systems and link instances also appear among the non-type elements: only the phase's kind
            var kind = KindOf(element);
            if (kind == null) return 0;

            if (phaseKind == GraphNodeKinds.Connector)
            {
                if (kind != GraphNodeKinds.Element) return 0;
                string uid;
                try { uid = element.UniqueId; } catch (Exception) { Skip(); return 0; }
                var ownerKey = GraphKeys.NodeKey(rd.Key, uid);

                var ownerEdges = new List<EdgeOut>();
                var connectors = BuildConnectors(rd, element, uid, ownerKey, targets, ownerEdges);
                var count = 0;
                foreach (var connector in connectors)
                {
                    WriteBuilt(sink, connector, -1);
                    count += CountOf(connector);
                }
                foreach (var edge in ownerEdges)
                {
                    sink.WriteEdge(edge.Edge, edge.FromKind, edge.ToKind);
                    count++;
                }
                return count;
            }

            if (kind != phaseKind) return 0;
            var built = BuildNode(rd, element, kind, targets);
            if (built == null) return 0;
            WriteBuilt(sink, built, raw);
            return CountOf(built);
        }

        private int ExtractLinks(ExtractionCursor cursor, ResolvedDoc rd, IGraphBatchSink sink)
        {
            var written = 0;
            if (cursor.DocumentIndex == 0)
            {
                // links-to targets the document nodes of THIS build's listed documents, framed or not.
                rd.ListedKeys = ListedKeysOf(cursor);
                var targets = new TargetCache(rd.Doc);
                using (var collector = new FilteredElementCollector(rd.Doc))
                {
                    foreach (Element el in collector.OfClass(typeof(RevitLinkInstance)))
                    {
                        if (KindOf(el) != GraphNodeKinds.LinkInstance) continue;
                        var built = BuildNode(rd, el, GraphNodeKinds.LinkInstance, targets);
                        if (built == null) continue;
                        // A link instance is a real element: its id lets the delta pump map it to its uid for a later delete.
                        long raw;
                        try { raw = RawId(el.Id); } catch (Exception) { raw = -1; }
                        WriteBuilt(sink, built, raw);
                        written += CountOf(built);
                    }
                }
            }
            cursor.AdvancePhase();
            return written;
        }
    }
}
