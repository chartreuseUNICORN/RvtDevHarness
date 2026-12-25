using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// How far a store has followed the extraction: a batch generation, told apart from another with the same number by its creation
    /// time, and the last delta file applied to it.
    /// </summary>
    public readonly record struct GraphPosition(long BatchGeneration, string CreatedUtc, long DeltaSeq)
    {
        public static readonly GraphPosition None = new GraphPosition(-1, "", 0);
    }

    /// <summary>Another process moved the graph file on since the caller read its position. Nothing was written; read it again.</summary>
    public sealed class GraphPositionChangedException : Exception
    {
        public GraphPositionChangedException() : base("the graph file was updated by another process")
        {
        }
    }

    /// <summary>
    /// The model graph in one SQLite file: a table of nodes, a table of edges indexed in both directions, and an R*Tree over the
    /// boxes. The tables are generic on purpose (never one per Revit category), so the file holds the same graph as the in-memory
    /// store and can be loaded into another engine edge by edge.
    ///
    /// CONCURRENCY: this store needs no lease. Writes are serialised and each is one transaction, so a failed or cancelled write
    /// changes nothing. A view or a SQL query sees the graph as it was when it began, also while a write runs (WAL mode).
    ///
    /// GENERATION: goes up by one with every successful write and is kept in the file.
    ///
    /// POSITION: the CLI and the MCP server of one Revit session share the file. <see cref="LoadAt"/> and <see cref="ApplyAt"/> write
    /// the new position in the same transaction as the data and refuse when the file is no longer at the position the caller read, so
    /// two processes catching up at once can neither apply a delta twice nor go back to an older one.
    /// </summary>
    public sealed class SqliteGraphStore : IGraphWriter, IGraphViewSource, IDisposable
    {
        /// <summary>Goes up when the tables change. A file with another version is refused; the graph is rebuilt from Revit, not migrated.</summary>
        public const int SchemaVersion = 2;

        private const string Schema = @"
create table node(
  node_id integer primary key, uid text not null, key text not null unique, document text not null, kind text not null,
  name text not null, category text, ifc_class text,
  min_x real, min_y real, min_z real, max_x real, max_y real, max_z real,
  props text not null, transform text);
create index node_kind on node(kind, category collate nocase);
create index node_uid on node(uid);
create table edge(kind text not null, from_node integer not null, to_node integer not null,
  primary key(from_node, kind, to_node)) without rowid;
create index edge_in on edge(to_node, kind, from_node);
create virtual table box using rtree(node_id, min_x, max_x, min_y, max_y, min_z, max_z);
create table stale_document(document text primary key) without rowid;
create view element as select n.node_id, n.uid, n.name, n.category, n.ifc_class,
  (select d.name from node d where d.kind = 'document' and d.document = n.document) as document,
  (select l.name from edge e join node l on l.node_id = e.to_node where e.from_node = n.node_id and e.kind = 'on-level') as level,
  (select s.name from edge e join node s on s.node_id = e.to_node where e.from_node = n.node_id and e.kind = 'in-space') as space,
  (select s.uid from edge e join node s on s.node_id = e.to_node where e.from_node = n.node_id and e.kind = 'in-space') as space_uid,
  (select h.uid from edge e join node h on h.node_id = e.to_node where e.from_node = n.node_id and e.kind = 'hosted-on') as host_uid,
  n.min_x, n.min_y, n.min_z, n.max_x, n.max_y, n.max_z, n.props
  from node n where n.kind = 'element';
-- A joint is stored in one direction or in both; the second half adds only the direction that is missing. Not a UNION, which
-- SQLite would build in full before every join with it.
create view connection as
  select a.from_node as from_node, b.from_node as to_node from edge a cross join edge c cross join edge b
    where a.kind = 'has-connector' and c.kind = 'connects-to' and c.from_node = a.to_node
      and b.kind = 'has-connector' and b.to_node = c.to_node and b.from_node <> a.from_node
  union all
  select a.from_node, b.from_node from edge a cross join edge c cross join edge b
    where a.kind = 'has-connector' and c.kind = 'connects-to' and c.to_node = a.to_node
      and b.kind = 'has-connector' and b.to_node = c.from_node and b.from_node <> a.from_node
      and not exists (select 1 from edge s where s.from_node = a.to_node and s.kind = 'connects-to' and s.to_node = c.from_node);";

        private const string DropSchema = @"
drop view if exists connection; drop view if exists element; drop table if exists stale_document; drop table if exists box;
drop table if exists edge; drop table if exists node;";

        private readonly SemaphoreSlim _write = new SemaphoreSlim(1, 1);
        private readonly SqliteConnection _writer;

        /// <summary>Opens the file, creating it when it does not exist. The folder must exist.</summary>
        public SqliteGraphStore(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path must not be empty", nameof(path));
            if (!System.IO.Path.IsPathRooted(path)) throw new ArgumentException("path must be absolute", nameof(path));
            SQLitePCL.Batteries_V2.Init();
            FilePath = path;
            _writer = Connect(SqliteOpenMode.ReadWriteCreate);
            try
            {
                Run(_writer, "pragma journal_mode = wal; pragma synchronous = normal;");
                var version = (long)Scalar(_writer, "pragma user_version")!;
                if (version == 0)
                {
                    // Looked at again inside the transaction: another process may be creating the same file.
                    using (var tx = _writer.BeginTransaction())
                    {
                        if ((long)Scalar(_writer, "pragma user_version")! == SchemaVersion) return;
                        if ((long)Scalar(_writer, "select count(*) from sqlite_master")! != 0) throw NotAGraph(path);
                        Run(_writer, "create table meta(name text primary key, value text not null) without rowid; insert into meta values('generation', '0');"
                                     + Schema + "pragma user_version = " + SchemaVersion.ToString(CultureInfo.InvariantCulture) + ";");
                        tx.Commit();
                    }
                }
                else if (version != SchemaVersion)
                {
                    throw NotAGraph(path);
                }
            }
            catch (SqliteException ex)
            {
                _writer.Dispose();
                throw new GraphStoreException("bad-store", "'" + path + "' cannot be opened as a model graph: " + ex.Message);
            }
            catch
            {
                _writer.Dispose();
                throw;
            }
        }

        private static GraphStoreException NotAGraph(string path)
        {
            return new GraphStoreException("bad-store", "'" + path + "' is not a model graph of version " + SchemaVersion.ToString(CultureInfo.InvariantCulture));
        }

        public string FilePath { get; }

        public GraphPosition ReadPosition()
        {
            using (var c = Connect(SqliteOpenMode.ReadOnly)) return ReadPosition(c);
        }

        private static GraphPosition ReadPosition(SqliteConnection c)
        {
            if (!(Scalar(c, "select value from meta where name = 'position'") is string text)) return GraphPosition.None;
            var parts = text.Split('|');
            return new GraphPosition(long.Parse(parts[0], CultureInfo.InvariantCulture), parts[2], long.Parse(parts[1], CultureInfo.InvariantCulture));
        }

        private void WritePosition(GraphPosition p)
        {
            using (var cmd = _writer.CreateCommand())
            {
                cmd.CommandText = "insert or replace into meta values('position', $0)";
                cmd.Parameters.AddWithValue("$0", p.BatchGeneration.ToString(CultureInfo.InvariantCulture) + "|"
                                                  + p.DeltaSeq.ToString(CultureInfo.InvariantCulture) + "|" + p.CreatedUtc);
                cmd.ExecuteNonQuery();
            }
        }

        public long Generation
        {
            get
            {
                using (var c = Connect(SqliteOpenMode.ReadOnly)) return ReadGeneration(c);
            }
        }

        public void Dispose()
        {
            _writer.Dispose();
            _write.Dispose();
        }

        // Unpooled: a pooled connection would keep the file open after Dispose, and opening one takes well under a millisecond.
        internal SqliteConnection Connect(SqliteOpenMode mode)
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = FilePath, Mode = mode, Pooling = false }.ToString());
            c.Open();
            return c;
        }

        private static void Run(SqliteConnection c, string sql)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        private static object? Scalar(SqliteConnection c, string sql)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                return cmd.ExecuteScalar();
            }
        }

        private static long ReadGeneration(SqliteConnection c)
        {
            return long.Parse((string)Scalar(c, "select value from meta where name = 'generation'")!, CultureInfo.InvariantCulture);
        }

        // ---- writes ----------------------------------------------------------------------------------------

        // Without a position the write leaves the file at none, so that a later catch-up starts from a full load.
        private void Write(Action<WriteSession> body, CancellationToken ct, GraphPosition? from = null, GraphPosition? to = null)
        {
            _write.Wait(ct);
            try
            {
                using (var tx = _writer.BeginTransaction())
                {
                    if (from != null && ReadPosition(_writer) != from) throw new GraphPositionChangedException();
                    WritePosition(to ?? GraphPosition.None);
                    using (var session = new WriteSession(_writer))
                    {
                        body(session);
                    }

                    Run(_writer, "update meta set value = cast(value as integer) + 1 where name = 'generation'");
                    ct.ThrowIfCancellationRequested();
                    tx.Commit();
                }
            }
            finally
            {
                _write.Release();
            }
        }

        public void BulkLoad(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, CancellationToken ct = default)
        {
            Load(nodes, edges, ct, null, null);
        }

        /// <summary><see cref="BulkLoad"/> that moves the file from one position to another.</summary>
        public void LoadAt(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, GraphPosition from, GraphPosition to, CancellationToken ct = default)
        {
            Load(nodes, edges, ct, from, to);
        }

        private void Load(IEnumerable<GraphNode> nodes, IEnumerable<GraphEdge> edges, CancellationToken ct, GraphPosition? from, GraphPosition? to)
        {
            if (nodes is null) throw new ArgumentNullException(nameof(nodes));
            if (edges is null) throw new ArgumentNullException(nameof(edges));
            Write(s =>
            {
                Run(_writer, DropSchema + Schema);
                var ids = new Dictionary<string, long>(StringComparer.Ordinal);
                var n = 0;
                foreach (var node in nodes)
                {
                    if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                    GraphStore.ValidateNode(node, "node " + n.ToString(CultureInfo.InvariantCulture));
                    if (!ids.TryAdd(node.Key, n)) throw new GraphStoreException("duplicate-key", "duplicate node key '" + node.Key + "'");
                    s.InsertNode(n, node);
                }

                var e = 0;
                foreach (var edge in edges)
                {
                    if ((++e & 1023) == 0) ct.ThrowIfCancellationRequested();
                    var where = "edge " + e.ToString(CultureInfo.InvariantCulture);
                    if (edge is null || !GraphEdgeKinds.IsValid(edge.Kind)) throw new GraphStoreException("invalid-edge", where + " has an invalid kind");
                    if (edge.From is null || !ids.TryGetValue(edge.From, out var from))
                        throw new GraphStoreException("dangling-edge", where + " starts at an unknown node '" + edge.From + "'");
                    if (edge.To is null || !ids.TryGetValue(edge.To, out var to))
                        throw new GraphStoreException("dangling-edge", where + " ends at an unknown node '" + edge.To + "'");
                    s.InsertEdge(edge.Kind, from, to);
                }

                ct.ThrowIfCancellationRequested();
                Run(_writer, "analyze;");
            }, ct, from, to);
        }

        public void Clear() => Write(_ => Run(_writer, DropSchema + Schema), CancellationToken.None);

        /// <summary>
        /// Applies the records in order. The operations and the refusals are those of <see cref="GraphStore.ApplyDelta"/>; here a
        /// refused record rolls the whole call back, so there is no separate validation pass.
        /// </summary>
        public void ApplyDelta(IEnumerable<GraphDeltaRecord> records, CancellationToken ct = default)
        {
            Apply(records, ct, null, null);
        }

        /// <summary><see cref="ApplyDelta"/> that moves the file from one position to another.</summary>
        public void ApplyAt(IEnumerable<GraphDeltaRecord> records, GraphPosition from, GraphPosition to, CancellationToken ct = default)
        {
            Apply(records, ct, from, to);
        }

        private void Apply(IEnumerable<GraphDeltaRecord> records, CancellationToken ct, GraphPosition? from, GraphPosition? to)
        {
            if (records is null) throw new ArgumentNullException(nameof(records));
            Write(s =>
            {
                var i = -1;
                foreach (var rec in records)
                {
                    if ((++i & 255) == 255) ct.ThrowIfCancellationRequested();
                    var where = "record " + i.ToString(CultureInfo.InvariantCulture) + ": ";
                    if (rec is null) throw new GraphStoreException("invalid-node", where + "record is null");
                    switch (rec.Op)
                    {
                        case GraphDeltaOps.UpsertNode:
                            GraphStore.ValidateNode(rec.Node, where + "upsert-node");
                            s.Upsert(rec.Node!);
                            break;

                        case GraphDeltaOps.ReplaceOutEdges:
                            ReplaceOutEdges(s, rec, where);
                            break;

                        case GraphDeltaOps.DeleteNode:
                            if (string.IsNullOrEmpty(rec.Key)) throw new GraphStoreException("unknown-key", where + "delete-node has no key");
                            s.DeleteWithDescendants(rec.Key!);
                            break;

                        case GraphDeltaOps.PruneChildren:
                            if (string.IsNullOrEmpty(rec.Key) || rec.Keep is null)
                                throw new GraphStoreException("invalid-node", where + "prune-children needs a key and a keep list");
                            var keep = GraphStore.ValidatedKeepSet(rec.Key!, rec.Keep, where);
                            foreach (var child in s.Descendants(rec.Key!).Where(k => !keep.Contains(k))) s.DeleteWithDescendants(child);
                            break;

                        case GraphDeltaOps.ReplaceDocument:
                            if (string.IsNullOrEmpty(rec.Document) || s.IdOf(rec.Document + GraphKeys.DocumentSeparator + GraphKeys.DocumentUid) is null)
                                throw new GraphStoreException("unknown-key", where + "replace-document of unknown document '" + rec.Document + "'");
                            s.MarkStale(rec.Document!);
                            break;

                        default:
                            throw new GraphStoreException("invalid-node", where + "unknown delta op '" + rec.Op + "'");
                    }
                }
            }, ct, from, to);
        }

        private static void ReplaceOutEdges(WriteSession s, GraphDeltaRecord rec, string where)
        {
            var from = string.IsNullOrEmpty(rec.From) ? null : s.IdOf(rec.From!);
            if (from is null) throw new GraphStoreException("unknown-key", where + "replace-out-edges from unknown node '" + rec.From + "'");
            s.DeleteOutEdges(from.Value);
            foreach (var edge in rec.Edges ?? new List<GraphEdge>())
            {
                if (edge is null || !GraphEdgeKinds.IsValid(edge.Kind))
                    throw new GraphStoreException("invalid-edge", where + "replace-out-edges has an invalid edge kind");
                if (!string.Equals(edge.From, rec.From, StringComparison.Ordinal))
                    throw new GraphStoreException("invalid-edge", where + "replace-out-edges edge does not start at '" + rec.From + "'");
                var to = edge.To is null ? null : s.IdOf(edge.To);
                if (to is null) throw new GraphStoreException("dangling-edge", where + "replace-out-edges targets unknown node '" + edge.To + "'");
                s.InsertEdge(edge.Kind, from.Value, to.Value);
            }
        }

        /// <summary>The prepared statements of one write.</summary>
        private sealed class WriteSession : IDisposable
        {
            private readonly SqliteConnection _c;
            private readonly Dictionary<string, SqliteCommand> _commands = new Dictionary<string, SqliteCommand>(StringComparer.Ordinal);

            public WriteSession(SqliteConnection c)
            {
                _c = c;
            }

            public void Dispose()
            {
                foreach (var cmd in _commands.Values) cmd.Dispose();
            }

            private SqliteCommand Bind(string sql, params object?[] values)
            {
                if (!_commands.TryGetValue(sql, out var cmd))
                {
                    cmd = _c.CreateCommand();
                    cmd.CommandText = sql;
                    for (var i = 0; i < values.Length; i++) cmd.Parameters.Add(new SqliteParameter { ParameterName = "$" + i.ToString(CultureInfo.InvariantCulture) });
                    _commands[sql] = cmd;
                }

                for (var i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
                return cmd;
            }

            public void InsertNode(long id, GraphNode n)
            {
                var b = n.Bbox;
                Bind("insert into node values($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15)",
                    id, n.Uid, n.Key, n.Document, n.Kind, n.Name ?? "", n.Category, n.IfcClass,
                    b?.MinX, b?.MinY, b?.MinZ, b?.MaxX, b?.MaxY, b?.MaxZ,
                    JsonCodec.Serialize(n.Props ?? new Dictionary<string, object?>()), n.Transform is null ? null : JsonCodec.Serialize(n.Transform)).ExecuteNonQuery();
                if (b != null)
                    Bind("insert into box values($0,$1,$2,$3,$4,$5,$6)", id, b.MinX, b.MaxX, b.MinY, b.MaxY, b.MinZ, b.MaxZ).ExecuteNonQuery();
            }

            // An existing node keeps its id and its edges.
            public void Upsert(GraphNode n)
            {
                var id = IdOf(n.Key);
                if (id is null)
                {
                    InsertNode((long)Bind("select coalesce(max(node_id), 0) + 1 from node").ExecuteScalar()!, n);
                    return;
                }

                Bind("delete from node where node_id = $0", id).ExecuteNonQuery();
                Bind("delete from box where node_id = $0", id).ExecuteNonQuery();
                InsertNode(id.Value, n);
            }

            public long? IdOf(string key) => (long?)Bind("select node_id from node where key = $0", key).ExecuteScalar();

            public void InsertEdge(string kind, long from, long to) => Bind("insert or ignore into edge values($0,$1,$2)", kind, from, to).ExecuteNonQuery();

            public void DeleteOutEdges(long from) => Bind("delete from edge where from_node = $0", from).ExecuteNonQuery();

            public void MarkStale(string document) => Bind("insert or ignore into stale_document values($0)", document).ExecuteNonQuery();

            /// <summary>The nodes a connector-style key makes children of <paramref name="key"/>: those starting with key + "#".</summary>
            public List<string> Descendants(string key)
            {
                var keys = new List<string>();
                // '$' is the character after '#', so this range is exactly the prefix and uses the key index.
                using (var r = Bind("select key from node where key > $0 and key < $1 order by key",
                           key + GraphKeys.ConnectorSeparator, key + (char)(GraphKeys.ConnectorSeparator + 1)).ExecuteReader())
                {
                    while (r.Read()) keys.Add(r.GetString(0));
                }

                return keys;
            }

            public void DeleteWithDescendants(string key)
            {
                var keys = Descendants(key);
                keys.Add(key);
                foreach (var k in keys)
                {
                    if (!(IdOf(k) is long id)) continue;
                    DeleteOutEdges(id);
                    Bind("delete from edge where to_node = $0", id).ExecuteNonQuery();
                    Bind("delete from box where node_id = $0", id).ExecuteNonQuery();
                    Bind("delete from stale_document where document || '" + GraphKeys.DocumentSeparator + GraphKeys.DocumentUid + "' = $0", k).ExecuteNonQuery();
                    Bind("delete from node where node_id = $0", id).ExecuteNonQuery();
                }
            }
        }

        // ---- reads -----------------------------------------------------------------------------------------

        /// <summary>The documents flagged by a replace-document record, ordinal-sorted.</summary>
        public IReadOnlyList<string> StaleDocuments()
        {
            using (var c = Connect(SqliteOpenMode.ReadOnly))
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "select document from stale_document order by document";
                var list = new List<string>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) list.Add(r.GetString(0));
                }

                return list;
            }
        }

        public IGraphView OpenView() => new View(Connect(SqliteOpenMode.ReadOnly));

        private sealed class View : IGraphView
        {
            private const string Columns = "node_id, key, kind, document, uid, name, category, ifc_class, min_x, min_y, min_z, max_x, max_y, max_z";

            private readonly SqliteConnection _c;
            private readonly SqliteTransaction _tx;
            private readonly Dictionary<string, SqliteCommand> _commands = new Dictionary<string, SqliteCommand>(StringComparer.Ordinal);

            // Only rows fetched one by one: they come back often (a level, a system). A scan can be the whole model.
            private readonly Dictionary<long, GraphRow> _rows = new Dictionary<long, GraphRow>();

            public View(SqliteConnection c)
            {
                _c = c;
                _tx = c.BeginTransaction(deferred: true);
            }

            public void Dispose()
            {
                foreach (var cmd in _commands.Values) cmd.Dispose();
                _tx.Dispose();
                _c.Dispose();
            }

            private SqliteCommand Bind(string sql, params object?[] values)
            {
                if (!_commands.TryGetValue(sql, out var cmd))
                {
                    cmd = _c.CreateCommand();
                    cmd.CommandText = sql;
                    for (var i = 0; i < values.Length; i++) cmd.Parameters.Add(new SqliteParameter { ParameterName = "$" + i.ToString(CultureInfo.InvariantCulture) });
                    _commands[sql] = cmd;
                }

                for (var i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
                return cmd;
            }

            private GraphRow Read(SqliteDataReader r)
            {
                var id = r.GetInt64(0);
                var box = r.IsDBNull(8)
                    ? default
                    : new Aabb(r.GetDouble(8), r.GetDouble(9), r.GetDouble(10), r.GetDouble(11), r.GetDouble(12), r.GetDouble(13));
                var props = r.FieldCount > 14 ? r.GetString(14) : null;
                return new GraphRow(id, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), box,
                    () => (IDictionary<string, object?>)JsonCodec.Parse(props ?? (string)Bind("select props from node where node_id = $0", id).ExecuteScalar()!)!);
            }

            private List<GraphRow> All(SqliteCommand cmd)
            {
                var rows = new List<GraphRow>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) rows.Add(Read(r));
                }

                return rows;
            }

            public GraphRow? Find(string key) => All(Bind("select " + Columns + " from node where key = $0", key)).FirstOrDefault();

            public IReadOnlyList<GraphRow> FindByUid(string uid) => All(Bind("select " + Columns + " from node where uid = $0 order by key limit 2", uid));

            public GraphRow Get(long id)
            {
                if (!_rows.TryGetValue(id, out var row))
                    _rows[id] = row = All(Bind("select " + Columns + " from node where node_id = $0", id)).Single();
                return row;
            }

            public IEnumerable<GraphRow> Scan(GraphScan scan, CancellationToken ct)
            {
                var sql = new StringBuilder("select " + Columns + (scan.WillReadProps ? ", props" : "") + " from node where 1");
                using (var cmd = _c.CreateCommand())
                {
                    if (scan.Kind != null)
                    {
                        sql.Append(" and kind = $kind");
                        cmd.Parameters.AddWithValue("$kind", scan.Kind);
                    }

                    if (scan.Category != null)
                    {
                        sql.Append(" and category = $category collate nocase");
                        cmd.Parameters.AddWithValue("$category", scan.Category);
                    }

                    cmd.CommandText = sql.Append(" order by node_id").ToString();
                    var n = 0;
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                            yield return Read(r);
                        }
                    }
                }
            }

            public IReadOnlyList<GraphLink> Links(long id, EdgeDirection direction)
            {
                var cmd = direction == EdgeDirection.Out
                    ? Bind("select kind, to_node from edge where from_node = $0 order by to_node, kind", id)
                    : Bind("select kind, from_node from edge where to_node = $0 order by from_node, kind", id);
                var links = new List<GraphLink>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) links.Add(new GraphLink(r.GetString(0), r.GetInt64(1)));
                }

                return links;
            }

            public IReadOnlyList<long> Joined(long id) => Ids(Bind("select distinct to_node from connection where from_node = $0 order by to_node", id));

            public IReadOnlyList<long> BoxCandidates(in Aabb box)
            {
                return Ids(Bind("select node_id from box where max_x >= $0 and min_x <= $1 and max_y >= $2 and min_y <= $3 and max_z >= $4 and min_z <= $5",
                    box.MinX, box.MaxX, box.MinY, box.MaxY, box.MinZ, box.MaxZ));
            }

            private static List<long> Ids(SqliteCommand cmd)
            {
                var ids = new List<long>();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) ids.Add(r.GetInt64(0));
                }

                return ids;
            }

            public GraphCounts Counts()
            {
                return new GraphCounts(By("node", GraphNodeKinds.All), By("edge", GraphEdgeKinds.All), ReadGeneration(_c));
            }

            public IReadOnlyDictionary<string, long> Categories(string kind)
            {
                var counts = new Dictionary<string, long>(StringComparer.Ordinal);
                using (var r = Bind("select coalesce(category, ''), count(*) from node where kind = $0 group by category collate binary", kind).ExecuteReader())
                {
                    while (r.Read()) counts[r.GetString(0)] = r.GetInt64(1);
                }

                return counts;
            }

            public IReadOnlyList<string> PropertyNames(string? kind, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                var names = new List<string>();
                using (var r = Bind("select distinct p.key from node n, json_each(n.props) p where $0 is null or n.kind = $0", kind).ExecuteReader())
                {
                    while (r.Read()) names.Add(r.GetString(0));
                }

                names.Sort(StringComparer.Ordinal);
                return names;
            }

            private Dictionary<string, long> By(string table, IReadOnlyList<string> kinds)
            {
                var counts = kinds.ToDictionary(k => k, _ => 0L, StringComparer.Ordinal);
                using (var r = Bind("select kind, count(*) from " + table + " group by kind").ExecuteReader())
                {
                    while (r.Read()) counts[r.GetString(0)] = r.GetInt64(1);
                }

                return counts;
            }
        }
    }
}
