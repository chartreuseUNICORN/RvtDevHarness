using System;
using System.Collections.Generic;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    public enum GraphCompare
    {
        Eq,
        Ne,
        Gt,
        Ge,
        Lt,
        Le,
        Contains,
        Exists,
        Missing,
    }

    /// <summary>
    /// The field names a condition, an ordering, a measure or a grouping may use: <c>name</c>, <c>category</c>, <c>kind</c>,
    /// <c>uid</c>, <c>ifcClass</c>, <c>document</c>, <c>minX</c> .. <c>maxZ</c> (metres), <c>connections</c> (how many other
    /// elements the node is directly joined to) and <c>prop:&lt;property name&gt;</c>. A grouping may also use the relations
    /// <c>level</c>, <c>space</c>, <c>system</c>, <c>host</c> and <c>type</c>.
    /// </summary>
    public static class GraphFields
    {
        public const string PropPrefix = "prop:";
        public const string Connections = "connections";

        public static readonly IReadOnlyList<string> BuiltIn = Array.AsReadOnly(new[]
        {
            "name", "category", "kind", "uid", "ifcClass", "document", "minX", "minY", "minZ", "maxX", "maxY", "maxZ", Connections,
        });

        public static readonly IReadOnlyList<string> Relations = Array.AsReadOnly(new[] { "level", "space", "system", "host", "type" });
    }

    /// <summary>One comparison on a field. Numbers compare as numbers when both sides are numeric, otherwise as text.</summary>
    public sealed class GraphFieldCondition
    {
        public string Field { get; set; } = "";

        public GraphCompare Op { get; set; }

        /// <summary>Not used by Exists and Missing; required by the others.</summary>
        public string? Value { get; set; }
    }

    /// <summary>At least one (or, with <see cref="None"/>, no) neighbour over an edge kind matches a filter.</summary>
    public sealed class GraphRelatedCondition
    {
        public string EdgeKind { get; set; } = "";

        public EdgeDirection Direction { get; set; }

        public bool None { get; set; }

        /// <summary>Null matches any neighbour.</summary>
        public GraphNodeFilter? Filter { get; set; }
    }

    public enum GraphMeasureOp
    {
        Sum,
        Avg,
        Min,
        Max,
    }

    public sealed class GraphMeasure
    {
        public GraphMeasure(GraphMeasureOp op, string field)
        {
            Op = op;
            Field = field;
        }

        public GraphMeasureOp Op { get; }

        public string Field { get; }
    }

    public sealed class GraphAggregateRequest
    {
        public GraphNodeFilter? Filter { get; set; }

        public IReadOnlyList<string>? GroupBy { get; set; }

        public IReadOnlyList<GraphMeasure>? Measures { get; set; }

        /// <summary>The index of the measure to order by; null orders by count.</summary>
        public int? OrderByMeasure { get; set; }

        public bool Ascending { get; set; }

        public int Limit { get; set; } = GraphStore.DefaultLimit;
    }

    /// <summary>One part of a group's key. <see cref="NodeKey"/> tells two related nodes with the same name apart.</summary>
    public sealed class GraphGroupKey
    {
        public GraphGroupKey(string field, string? value, string? nodeKey)
        {
            Field = field;
            Value = value;
            NodeKey = nodeKey;
        }

        public string Field { get; }

        /// <summary>Null when the node has no such property or relation.</summary>
        public string? Value { get; }

        public string? NodeKey { get; }
    }

    public sealed class GraphMeasureValue
    {
        public GraphMeasureValue(GraphMeasure measure, double? value, int valueCount)
        {
            Measure = measure;
            Value = value;
            ValueCount = valueCount;
        }

        public GraphMeasure Measure { get; }

        /// <summary>Null when no node of the group has a numeric value.</summary>
        public double? Value { get; }

        /// <summary>How many nodes had a numeric value.</summary>
        public int ValueCount { get; }
    }

    public sealed class GraphGroup
    {
        public GraphGroup(IReadOnlyList<GraphGroupKey> keys, int count, IReadOnlyList<GraphMeasureValue> measures)
        {
            Keys = keys;
            Count = count;
            Measures = measures;
        }

        public IReadOnlyList<GraphGroupKey> Keys { get; }

        public int Count { get; }

        public IReadOnlyList<GraphMeasureValue> Measures { get; }
    }

    public sealed class GraphAggregateResult
    {
        public GraphAggregateResult(int nodeCount, int groupCount, IReadOnlyList<GraphGroup> groups)
        {
            NodeCount = nodeCount;
            GroupCount = groupCount;
            Groups = groups;
        }

        /// <summary>The matching nodes, each counted once (a node in two systems is in two groups but counts once here).</summary>
        public int NodeCount { get; }

        /// <summary>All groups, including those past the limit.</summary>
        public int GroupCount { get; }

        public IReadOnlyList<GraphGroup> Groups { get; }
    }

    public sealed class GraphNearPair
    {
        public GraphNearPair(GraphNode a, GraphNode b, double distance)
        {
            A = a;
            B = b;
            Distance = distance;
        }

        public GraphNode A { get; }

        public GraphNode B { get; }

        /// <summary>The shortest distance between the two boxes in metres; 0 when they touch or intersect.</summary>
        public double Distance { get; }
    }

    public sealed class GraphReachRequest
    {
        /// <summary>The element to start from, by key or uid. It is never part of the result.</summary>
        public string Start { get; set; } = "";

        /// <summary>Only elements matching this are walked through or returned. The start element is exempt.</summary>
        public GraphNodeFilter? Within { get; set; }

        /// <summary>An element matching this is returned but not walked past.</summary>
        public GraphNodeFilter? StopAt { get; set; }

        /// <summary>Elements treated as removed, by key or uid.</summary>
        public IReadOnlyList<string>? Without { get; set; }

        /// <summary>
        /// Return what is lost instead of what is left: the elements reachable now that are no longer reachable once
        /// <see cref="Without"/> is removed (the removed elements themselves are not listed).
        /// </summary>
        public bool LostOnly { get; set; }

        /// <summary>Which of the reached elements to return. It does not restrict the walk.</summary>
        public GraphNodeFilter? Match { get; set; }

        public bool FarthestFirst { get; set; }

        public string? Cursor { get; set; }

        public int Limit { get; set; } = GraphStore.DefaultLimit;
    }

    public sealed class GraphReachResult
    {
        public GraphReachResult(int reached, GraphPage<GraphTraceHit> page)
        {
            Reached = reached;
            Page = page;
        }

        /// <summary>All reached (or lost) elements, before <see cref="GraphReachRequest.Match"/>.</summary>
        public int Reached { get; }

        /// <summary>The matching elements; TotalCount is the number of matches.</summary>
        public GraphPage<GraphTraceHit> Page { get; }
    }
}
