using System;
using System.Collections.Generic;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// One node as a query sees it. <see cref="Id"/> is the storage's own handle: it is only meaningful to the view that returned
    /// it and is never shown to an agent.
    /// </summary>
    public sealed class GraphRow
    {
        private readonly Func<IDictionary<string, object?>> _readProps;
        private IDictionary<string, object?>? _props;

        public GraphRow(long id, string key, string kind, string document, string uid, string name, string? category, string? ifcClass,
            Aabb box, Func<IDictionary<string, object?>> readProps)
        {
            Id = id;
            Key = key;
            Kind = kind;
            Document = document;
            Uid = uid;
            Name = name;
            Category = category;
            IfcClass = ifcClass;
            Box = box;
            _readProps = readProps;
        }

        public long Id { get; }

        public string Key { get; }

        public string Kind { get; }

        public string Document { get; }

        public string Uid { get; }

        public string Name { get; }

        public string? Category { get; }

        public string? IfcClass { get; }

        public Aabb Box { get; }

        /// <summary>Read on first use, because most queries never look at them.</summary>
        public IDictionary<string, object?> Props => _props ??= _readProps();
    }

    public readonly struct GraphLink
    {
        public GraphLink(string edgeKind, long other)
        {
            EdgeKind = edgeKind;
            Other = other;
        }

        public string EdgeKind { get; }

        public long Other { get; }
    }

    /// <summary>Exact-match conditions a storage engine can answer from an index. Null members do not restrict.</summary>
    public readonly struct GraphScan
    {
        public GraphScan(string? kind, string? category, bool willReadProps = false)
        {
            Kind = kind;
            Category = category;
            WillReadProps = willReadProps;
        }

        public string? Kind { get; }

        public string? Category { get; }

        /// <summary>
        /// A hint: the caller is about to look at the properties of most rows, so fetch them along. Without it a scan of a whole
        /// model does not hold every property in memory.
        /// </summary>
        public bool WillReadProps { get; }
    }

    /// <summary>
    /// Everything the query layer (<see cref="GraphQueries"/>) needs from a storage engine: a consistent, read-only view of typed
    /// nodes and typed, directed edges. The model stays a graph whatever is behind this interface, and an engine is replaced by
    /// implementing these members. A view belongs to one request at a time and is disposed with it.
    /// </summary>
    public interface IGraphView : IDisposable
    {
        /// <summary>The node with this key, or null.</summary>
        GraphRow? Find(string key);

        /// <summary>The nodes with this uid in any document, at most two (enough to tell a unique uid from an ambiguous one).</summary>
        IReadOnlyList<GraphRow> FindByUid(string uid);

        /// <summary>A node by the handle this view gave out.</summary>
        GraphRow Get(long id);

        /// <summary>Matching nodes in ascending handle order. The category match ignores ASCII case.</summary>
        IEnumerable<GraphRow> Scan(GraphScan scan, CancellationToken ct);

        /// <summary>The edges leaving (or entering) a node, ordered by handle of the other end, then edge kind.</summary>
        IReadOnlyList<GraphLink> Links(long id, EdgeDirection direction);

        /// <summary>
        /// The elements joined to an element through connectors: has-connector, connects-to in either direction, then the owner.
        /// Distinct, without the element itself, ascending.
        /// </summary>
        IReadOnlyList<long> Joined(long id);

        /// <summary>
        /// Handles of the nodes whose box may intersect <paramref name="box"/>: every one that does, and possibly a few that do not.
        /// </summary>
        IReadOnlyList<long> BoxCandidates(in Aabb box);

        GraphCounts Counts();

        /// <summary>How many nodes of a kind each category has; nodes without one are counted under "".</summary>
        IReadOnlyDictionary<string, long> Categories(string kind);

        /// <summary>Every property name used by a kind (null: by any node), ordinal-sorted.</summary>
        /// <summary>The names in use, those on the most nodes first.</summary>
        IReadOnlyList<string> PropertyNames(string? kind, CancellationToken ct);
    }

    /// <summary>A store that can hand out views.</summary>
    public interface IGraphViewSource
    {
        IGraphView OpenView();
    }
}
