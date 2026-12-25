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
    /// <c>uid</c>, <c>ifc_class</c>, <c>document</c>, <c>min_x</c> .. <c>max_z</c> (metres), <c>connections</c> (how many other
    /// elements the node is directly joined to) and any other name as a property (<c>prop:&lt;name&gt;</c> forces that reading).
    /// A grouping may also use the relations <c>level</c>, <c>space</c>, <c>system</c>, <c>host</c> and <c>type</c>.
    /// </summary>
    public static class GraphFields
    {
        public const string PropPrefix = "prop:";
        public const string Connections = "connections";

        public static readonly IReadOnlyList<string> BuiltIn = Array.AsReadOnly(new[]
        {
            "name", "category", "kind", "uid", "ifc_class", "document", "min_x", "min_y", "min_z", "max_x", "max_y", "max_z", Connections,
        });

        public static readonly IReadOnlyList<string> Relations = Array.AsReadOnly(new[] { "level", "space", "system", "host", "type" });
    }

    /// <summary>
    /// Which nodes a query is about. All members are optional and combined with AND. Text members match the whole value ignoring
    /// case, and a <c>*</c> stands for any run of characters. Level, Space and System match the related node by name, key or uid.
    /// </summary>
    public sealed class GraphFilter
    {
        public string? Kind { get; set; }

        public string? Document { get; set; }

        public string? Category { get; set; }

        public string? Name { get; set; }

        /// <summary>The level the node is on.</summary>
        public string? Level { get; set; }

        /// <summary>The space the node is in.</summary>
        public string? Space { get; set; }

        /// <summary>A system the node is a member of.</summary>
        public string? System { get; set; }

        /// <summary>True: joined to at least one other element through connectors. False: joined to none.</summary>
        public bool? Connected { get; set; }

        /// <summary>Only these nodes, by key or uid.</summary>
        public IReadOnlyList<string>? Ids { get; set; }

        public IReadOnlyList<GraphFieldCondition>? Where { get; set; }

        public IReadOnlyList<GraphRelatedCondition>? Related { get; set; }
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
        public GraphFilter? Filter { get; set; }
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
        public GraphFilter? Filter { get; set; }

        public IReadOnlyList<string>? GroupBy { get; set; }

        public IReadOnlyList<GraphMeasure>? Measures { get; set; }

        /// <summary>The index of the measure to order by; null orders by count.</summary>
        public int? OrderByMeasure { get; set; }

        public bool Ascending { get; set; }

        public int Limit { get; set; } = GraphQueries.DefaultLimit;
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
        public GraphNearPair(GraphRow a, GraphRow b, double distance)
        {
            A = a;
            B = b;
            Distance = distance;
        }

        public GraphRow A { get; }

        public GraphRow B { get; }

        /// <summary>The shortest distance between the two boxes in metres; 0 when they touch or intersect.</summary>
        public double Distance { get; }
    }

    public sealed class GraphReachRequest
    {
        /// <summary>The element to start from, by key or uid. It is never part of the result.</summary>
        public string Start { get; set; } = "";

        /// <summary>Only elements matching this are walked through or returned. The start element is exempt.</summary>
        public GraphFilter? Within { get; set; }

        /// <summary>An element matching this is returned but not walked past.</summary>
        public GraphFilter? StopAt { get; set; }

        /// <summary>Elements treated as removed, by key or uid.</summary>
        public IReadOnlyList<string>? Without { get; set; }

        /// <summary>
        /// Return what is lost instead of what is left: the elements reachable now that are no longer reachable once
        /// <see cref="Without"/> is removed (the removed elements themselves are not listed).
        /// </summary>
        public bool LostOnly { get; set; }

        /// <summary>The most connections to walk; null for the whole network.</summary>
        public int? MaxHops { get; set; }

        /// <summary>Which of the reached elements to return. It does not restrict the walk.</summary>
        public GraphFilter? Match { get; set; }

        public bool FarthestFirst { get; set; }
    }

    public sealed class GraphReachHit
    {
        public GraphReachHit(GraphRow row, int hops, GraphRow previous)
        {
            Row = row;
            Hops = hops;
            Previous = previous;
        }

        public GraphRow Row { get; }

        /// <summary>Connections from the start.</summary>
        public int Hops { get; }

        /// <summary>The element before it on a shortest route from the start.</summary>
        public GraphRow Previous { get; }
    }

    /// <summary>What two nodes have in common through one relationship.</summary>
    public sealed class GraphShared
    {
        public GraphShared(string edgeKind, GraphRow node)
        {
            EdgeKind = edgeKind;
            Node = node;
        }

        public string EdgeKind { get; }

        public GraphRow Node { get; }
    }

    /// <summary>One step of a chain: the relationship followed and the node it leads to.</summary>
    public sealed class GraphStep
    {
        public GraphStep(string? edgeKind, bool forward, GraphRow node)
        {
            EdgeKind = edgeKind;
            Forward = forward;
            Node = node;
        }

        /// <summary>Null for the first node; <c>connected</c> for a connector joint.</summary>
        public string? EdgeKind { get; }

        /// <summary>True when the relationship points from the previous node to this one.</summary>
        public bool Forward { get; }

        public GraphRow Node { get; }
    }

    public sealed class GraphRelation
    {
        public GraphRelation(IReadOnlyList<GraphShared> shared, IReadOnlyList<GraphRow>? route, IReadOnlyList<GraphStep>? chain)
        {
            Shared = shared;
            Route = route;
            Chain = chain;
        }

        public IReadOnlyList<GraphShared> Shared { get; }

        /// <summary>The shortest route through connectors, both ends included; null when the two are not connected.</summary>
        public IReadOnlyList<GraphRow>? Route { get; }

        /// <summary>The shortest chain over the relationships that were allowed; null when there is none within the hop limit.</summary>
        public IReadOnlyList<GraphStep>? Chain { get; }
    }

    public sealed class GraphReachResult
    {
        public GraphReachResult(int reached, IReadOnlyList<GraphReachHit> hits)
        {
            Reached = reached;
            Hits = hits;
        }

        /// <summary>All reached (or lost) elements, before <see cref="GraphReachRequest.Match"/>.</summary>
        public int Reached { get; }

        /// <summary>The matching elements, nearest first unless farthest first was asked for.</summary>
        public IReadOnlyList<GraphReachHit> Hits { get; }
    }
}
