using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace RvtDevHarness.Graph
{
    public sealed class GraphSqlResult
    {
        public GraphSqlResult(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<object?>> rows, bool more)
        {
            Columns = columns;
            Rows = rows;
            More = more;
        }

        public IReadOnlyList<string> Columns { get; }

        public IReadOnlyList<IReadOnlyList<object?>> Rows { get; }

        /// <summary>True when the query had more rows than were asked for.</summary>
        public bool More { get; }
    }

    /// <summary>
    /// One read-only SELECT over the graph file. The text comes from an agent, so it is not trusted: the connection is opened
    /// read-only, and SQLite's authorizer refuses everything but reading (no ATTACH, which could open any other file; no VACUUM INTO,
    /// which writes one; no PRAGMA; no writes). One statement per call, with a time limit.
    /// </summary>
    public static class GraphSql
    {
        public const int MaxRows = 500;
        public static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

        private const int MaxQueryLength = 20_000;

        // SQLite calls the progress handler after about this many virtual-machine steps.
        private const int StepsPerCheck = 10_000;

        public static GraphSqlResult Query(SqliteGraphStore store, string sql, int maxRows = MaxRows, CancellationToken ct = default)
        {
            return Query(store, sql, maxRows, MaxTime, ct);
        }

        internal static GraphSqlResult Query(SqliteGraphStore store, string sql, int maxRows, TimeSpan maxTime, CancellationToken ct)
        {
            if (store is null) throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrWhiteSpace(sql)) throw new GraphStoreException("bad-query", "the query is empty");
            if (sql.Length > MaxQueryLength)
                throw new GraphStoreException("bad-query", "the query is longer than " + MaxQueryLength.ToString(CultureInfo.InvariantCulture) + " characters");
            if (maxRows < 1 || maxRows > MaxRows)
                throw new GraphStoreException("bad-limit", "limit must be between 1 and " + MaxRows.ToString(CultureInfo.InvariantCulture));
            ct.ThrowIfCancellationRequested();

            using (var c = store.Connect(SqliteOpenMode.ReadOnly))
            {
                // The R*Tree module prepares its own write statements when it is first used, which the authorizer would refuse.
                using (var warm = c.CreateCommand())
                {
                    warm.CommandText = "select 1 from box limit 0";
                    warm.ExecuteScalar();
                }

                var db = c.Handle!;
                raw.sqlite3_limit(db, raw.SQLITE_LIMIT_LENGTH, 10_000_000);
                var clock = Stopwatch.StartNew();
                raw.sqlite3_progress_handler(db, StepsPerCheck, _ => clock.Elapsed > maxTime || ct.IsCancellationRequested ? 1 : 0, null);
                raw.sqlite3_set_authorizer(db, Authorize, null);
                sqlite3_stmt? statement = null;
                try
                {
                    var rc = raw.sqlite3_prepare_v2(db, sql, out statement, out var tail);
                    if (rc != raw.SQLITE_OK) throw Failure(db, rc, clock, maxTime, ct);
                    if (statement is null || statement.IsInvalid) throw new GraphStoreException("bad-query", "the query has no statement");
                    if (HasStatement(db, tail)) throw new GraphStoreException("bad-query", "send one statement at a time");

                    var count = raw.sqlite3_column_count(statement);
                    if (count == 0) throw new GraphStoreException("bad-query", "only a SELECT that returns rows is allowed");
                    var columns = new List<string>();
                    for (var i = 0; i < count; i++) columns.Add(raw.sqlite3_column_name(statement, i).utf8_to_string());
                    var rows = new List<IReadOnlyList<object?>>();
                    while ((rc = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
                    {
                        if (rows.Count == maxRows) return new GraphSqlResult(columns, rows, true);
                        var row = new object?[count];
                        for (var i = 0; i < count; i++) row[i] = Value(statement, i);
                        rows.Add(row);
                    }

                    if (rc != raw.SQLITE_DONE) throw Failure(db, rc, clock, maxTime, ct);
                    return new GraphSqlResult(columns, rows, false);
                }
                finally
                {
                    statement?.Dispose();
                }
            }
        }

        private static int Authorize(object user, int action, string p0, string p1, string dbName, string inner)
        {
            switch (action)
            {
                case raw.SQLITE_SELECT:
                case raw.SQLITE_READ:
                case raw.SQLITE_RECURSIVE:
                    return raw.SQLITE_OK;
                case raw.SQLITE_FUNCTION:
                    return string.Equals(p1, "load_extension", StringComparison.OrdinalIgnoreCase) ? raw.SQLITE_DENY : raw.SQLITE_OK;
                default:
                    return raw.SQLITE_DENY;
            }
        }

        // A trailing semicolon, white space or comment after the statement is fine; SQLite itself says whether anything is left.
        private static bool HasStatement(sqlite3 db, string? tail)
        {
            if (string.IsNullOrWhiteSpace(tail)) return false;
            var rc = raw.sqlite3_prepare_v2(db, tail, out var next);
            var any = rc != raw.SQLITE_OK || (next != null && !next.IsInvalid);
            next?.Dispose();
            return any;
        }

        private static Exception Failure(sqlite3 db, int rc, Stopwatch clock, TimeSpan maxTime, CancellationToken ct)
        {
            if ((rc & 0xff) == raw.SQLITE_INTERRUPT)
            {
                if (ct.IsCancellationRequested) return new OperationCanceledException(ct);
                return new GraphStoreException("too-much-work", "the query ran longer than "
                    + maxTime.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s and was stopped");
            }

            var message = raw.sqlite3_errmsg(db).utf8_to_string();
            return new GraphStoreException("bad-query", (rc & 0xff) == raw.SQLITE_AUTH ? "only reading the graph is allowed: " + message : message);
        }

        private static object? Value(sqlite3_stmt s, int i)
        {
            switch (raw.sqlite3_column_type(s, i))
            {
                case raw.SQLITE_INTEGER: return raw.sqlite3_column_int64(s, i);
                case raw.SQLITE_FLOAT: return raw.sqlite3_column_double(s, i);
                case raw.SQLITE_TEXT: return raw.sqlite3_column_text(s, i).utf8_to_string();
                case raw.SQLITE_BLOB: return "(blob of " + raw.sqlite3_column_bytes(s, i).ToString(CultureInfo.InvariantCulture) + " bytes)";
                default: return null;
            }
        }
    }
}
