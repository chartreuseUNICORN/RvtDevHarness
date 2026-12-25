using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// The in-memory store behind <see cref="IGraphView"/>. The caller holds a lease from <see cref="Lease"/> for as long as it uses
    /// the view, as for every other read of this store.
    /// </summary>
    public sealed partial class GraphStore : IGraphViewSource
    {
        public IGraphView OpenView()
        {
            RequireRead();
            return new View(this, _state);
        }

        private sealed class View : IGraphView
        {
            private static readonly int HasConnector = EdgeKindIndex[GraphEdgeKinds.HasConnector];
            private static readonly int ConnectsTo = EdgeKindIndex[GraphEdgeKinds.ConnectsTo];

            private readonly GraphStore _store;
            private readonly State _st;

            public View(GraphStore store, State st)
            {
                _store = store;
                _st = st;
            }

            public void Dispose()
            {
            }

            private GraphRow Row(int slot)
            {
                var n = _st.Nodes[slot]!;
                return new GraphRow(slot, n.Key, n.Kind, n.Document, n.Uid, n.Name, n.Category, n.IfcClass, _st.Boxes[slot], () => n.Props);
            }

            public GraphRow? Find(string key) => _st.Index.TryGetValue(key, out var slot) ? Row(slot) : null;

            public IReadOnlyList<GraphRow> FindByUid(string uid)
            {
                var documents = _st.DocumentSlots.Select(s => _st.Nodes[s]!.Document).OrderBy(d => d, StringComparer.Ordinal);
                return documents.Select(d => Find(d + GraphKeys.DocumentSeparator + uid)).Where(r => r != null).Take(2).ToList()!;
            }

            public GraphRow Get(long id) => Row((int)id);

            public IEnumerable<GraphRow> Scan(GraphScan scan, CancellationToken ct)
            {
                for (var slot = 0; slot < _st.SlotCount; slot++)
                {
                    if ((slot & 1023) == 1023) ct.ThrowIfCancellationRequested();
                    if (!_st.Alive[slot]) continue;
                    var n = _st.Nodes[slot]!;
                    if (scan.Kind != null && !string.Equals(n.Kind, scan.Kind, StringComparison.Ordinal)) continue;
                    if (scan.Category != null && !string.Equals(n.Category, scan.Category, StringComparison.OrdinalIgnoreCase)) continue;
                    yield return Row(slot);
                }
            }

            public IReadOnlyList<GraphLink> Links(long id, EdgeDirection direction)
            {
                var list = direction == EdgeDirection.Out ? _st.Out[id] : _st.In[id];
                if (list is null) return Array.Empty<GraphLink>();
                return list.Select(a => new GraphLink(GraphEdgeKinds.All[a.Rel], a.Nbr)).ToList();
            }

            public IReadOnlyList<long> Joined(long id)
            {
                var found = new SortedSet<long>();
                foreach (var own in Of(_st.Out[id], HasConnector))
                {
                    foreach (var peer in Of(_st.Out[own], ConnectsTo).Concat(Of(_st.In[own], ConnectsTo)))
                    {
                        foreach (var owner in Of(_st.In[peer], HasConnector))
                        {
                            if (owner != id) found.Add(owner);
                        }
                    }
                }

                return found.ToList();
            }

            private static IEnumerable<int> Of(List<Adj>? list, int rel)
            {
                return list is null ? Enumerable.Empty<int>() : list.Where(a => a.Rel == rel).Select(a => a.Nbr);
            }

            public IReadOnlyList<long> BoxCandidates(in Aabb box)
            {
                var found = new List<int>();
                var epoch = 0;
                var budget = long.MaxValue;
                _st.Grid.Query(box, found, new int[_st.SlotCount], ref epoch, ref budget);
                return found.Select(s => (long)s).ToList();
            }

            public GraphCounts Counts() => _store.CountsByKind();

            public IReadOnlyDictionary<string, long> Categories(string kind)
            {
                return Scan(new GraphScan(kind, null), default).GroupBy(r => r.Category ?? "", StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (long)g.Count(), StringComparer.Ordinal);
            }

            public IReadOnlyList<string> PropertyNames(string? kind, CancellationToken ct)
            {
                return Scan(new GraphScan(kind, null), ct).SelectMany(r => r.Props.Keys).GroupBy(n => n, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();
            }
        }
    }
}
