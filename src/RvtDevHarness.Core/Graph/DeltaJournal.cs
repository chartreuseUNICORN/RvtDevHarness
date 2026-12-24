using System;
using System.Collections.Generic;

namespace RvtDevHarness.Core.Graph
{
    // The pending-change journal of the model graph (WP-KG.5a). The UI thread records element ids as Revit
    // reports them added / modified / deleted; the delta pump later drains them, reads the elements and writes
    // a delta file. Revit-free on purpose: ids are plain longs and uids plain strings, so the whole thing is
    // dogfooded from the unit tests.
    //
    // Threading: ONE private lock guards all state. Record*/Drain run on the UI thread, while
    // core.graph.status reads PendingIdCount / NeedsRebuild from a transport thread. Every member takes the
    // lock, holds it only for in-memory work, and calls nothing outside while held (no I/O, no callbacks).

    internal sealed class JournalDocBatch
    {
        public string DocumentKey = "";

        /// <summary>True when the document's pending set overflowed the bound: the consumer must replace the whole document.</summary>
        public bool ReplaceDocument;

        public List<long> Upserts = new List<long>();

        /// <summary>Deleted raw id and the uid the map knew for it (null when unknown).</summary>
        public List<KeyValuePair<long, string?>> Deletes = new List<KeyValuePair<long, string?>>();
    }

    internal sealed class JournalBatch
    {
        public List<JournalDocBatch> Documents = new List<JournalDocBatch>();
    }

    internal sealed class DeltaJournal
    {
        /// <summary>Above this many pending ids a document collapses to a single "replace the document" marker.</summary>
        public const int MaxPendingPerDocument = 50000;

        private enum Pending
        {
            Added,
            Modified,
            Deleted,
        }

        private enum Event
        {
            Added,
            Modified,
            Deleted,
        }

        private sealed class DocState
        {
            public readonly Dictionary<long, Pending> Ids = new Dictionary<long, Pending>();
            public bool Replace;
        }

        private readonly object _sync = new object();
        private readonly Dictionary<string, DocState> _docs = new Dictionary<string, DocState>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<long, string>> _uids = new Dictionary<string, Dictionary<long, string>>(StringComparer.Ordinal);
        private readonly HashSet<string> _needsRebuild = new HashSet<string>(StringComparer.Ordinal);
        private bool _enabled;

        /// <summary>False until a build has completed: <c>Record*</c> are no-ops while false.</summary>
        public bool Enabled
        {
            get { lock (_sync) { return _enabled; } }
            set { lock (_sync) { _enabled = value; } }
        }

        public void RecordAdded(string documentKey, IEnumerable<long> ids)
        {
            Record(documentKey, ids, Event.Added);
        }

        public void RecordModified(string documentKey, IEnumerable<long> ids)
        {
            Record(documentKey, ids, Event.Modified);
        }

        public void RecordDeleted(string documentKey, IEnumerable<long> ids)
        {
            Record(documentKey, ids, Event.Deleted);
        }

        public void SetUid(string documentKey, long rawId, string uid)
        {
            RequireKey(documentKey);
            if (string.IsNullOrEmpty(uid)) throw new ArgumentException("uid must not be empty", nameof(uid));
            lock (_sync)
            {
                Dictionary<long, string>? map;
                if (!_uids.TryGetValue(documentKey, out map))
                {
                    map = new Dictionary<long, string>();
                    _uids[documentKey] = map;
                }
                map[rawId] = uid;
            }
        }

        public bool TryGetUid(string documentKey, long rawId, out string uid)
        {
            RequireKey(documentKey);
            lock (_sync)
            {
                Dictionary<long, string>? map;
                string? found;
                if (_uids.TryGetValue(documentKey, out map) && map.TryGetValue(rawId, out found))
                {
                    uid = found!;
                    return true;
                }
            }
            uid = "";
            return false;
        }

        /// <summary>
        /// Destructive: removes and returns up to <paramref name="maxIds"/> pending ids (a collapsed document
        /// costs 1), documents in ordinal key order, ids ascending within a document.
        /// </summary>
        public JournalBatch Drain(int maxIds)
        {
            if (maxIds <= 0) throw new ArgumentOutOfRangeException(nameof(maxIds));
            var batch = new JournalBatch();
            lock (_sync)
            {
                var keys = new List<string>(_docs.Keys);
                keys.Sort(StringComparer.Ordinal);
                var budget = maxIds;
                foreach (var key in keys)
                {
                    if (budget <= 0) break;
                    var state = _docs[key];
                    var doc = new JournalDocBatch { DocumentKey = key };

                    if (state.Replace)
                    {
                        doc.ReplaceDocument = true;
                        state.Replace = false;
                        budget--;
                    }
                    else
                    {
                        var ids = new List<long>(state.Ids.Keys);
                        ids.Sort();
                        Dictionary<long, string>? map;
                        _uids.TryGetValue(key, out map);
                        var take = Math.Min(budget, ids.Count);
                        for (var i = 0; i < take; i++)
                        {
                            var id = ids[i];
                            if (state.Ids[id] == Pending.Deleted)
                            {
                                string? uid = null;
                                string? found;
                                if (map != null && map.TryGetValue(id, out found)) uid = found;
                                doc.Deletes.Add(new KeyValuePair<long, string?>(id, uid));
                            }
                            else
                            {
                                doc.Upserts.Add(id);
                            }
                            state.Ids.Remove(id);
                        }
                        budget -= take;
                    }

                    if (state.Ids.Count == 0 && !state.Replace) _docs.Remove(key);
                    batch.Documents.Add(doc);
                }
            }
            return batch;
        }

        /// <summary>
        /// Failure path: puts a drained batch back (upserts as modified, deletes as deleted, a collapse
        /// marker as a collapse). An id that has a NEWER pending event since the drain keeps that newer
        /// event; the older one is dropped, so a requeue can never resurrect or kill an element.
        /// </summary>
        public void Requeue(JournalBatch batch)
        {
            if (batch is null) throw new ArgumentNullException(nameof(batch));
            lock (_sync)
            {
                if (!_enabled) return;
                foreach (var doc in batch.Documents)
                {
                    RequireKey(doc.DocumentKey);
                    var state = GetOrCreate(doc.DocumentKey);
                    if (doc.ReplaceDocument)
                    {
                        Collapse(state);
                        continue;
                    }
                    if (state.Replace) continue;
                    foreach (var id in doc.Upserts)
                    {
                        if (!state.Ids.ContainsKey(id) && !AddNew(state, id, Pending.Modified)) break;
                    }
                    if (state.Replace) continue;
                    foreach (var del in doc.Deletes)
                    {
                        if (!state.Ids.ContainsKey(del.Key) && !AddNew(state, del.Key, Pending.Deleted)) break;
                    }
                    Cleanup(doc.DocumentKey, state);
                }
            }
        }

        /// <summary>Drops uid-map entries (called after a delete was written).</summary>
        public void ForgetIds(string documentKey, IEnumerable<long> ids)
        {
            RequireKey(documentKey);
            if (ids is null) throw new ArgumentNullException(nameof(ids));
            var copy = new List<long>(ids); // enumerate the caller's sequence BEFORE taking the lock (audit F2)
            lock (_sync)
            {
                Dictionary<long, string>? map;
                if (!_uids.TryGetValue(documentKey, out map)) return;
                foreach (var id in copy) map.Remove(id);
                if (map.Count == 0) _uids.Remove(documentKey);
            }
        }

        /// <summary>Drops that document's pending ids (including a collapse marker) and flags it for a full rebuild.</summary>
        public void MarkNeedsRebuild(string documentKey)
        {
            RequireKey(documentKey);
            lock (_sync)
            {
                _docs.Remove(documentKey);
                _needsRebuild.Add(documentKey);
            }
        }

        /// <summary>A snapshot copy, ordinal key order.</summary>
        public IReadOnlyList<string> NeedsRebuild
        {
            get
            {
                lock (_sync)
                {
                    var list = new List<string>(_needsRebuild);
                    list.Sort(StringComparer.Ordinal);
                    return list;
                }
            }
        }

        public void ForgetDocument(string documentKey)
        {
            RequireKey(documentKey);
            lock (_sync)
            {
                _docs.Remove(documentKey);
                _uids.Remove(documentKey);
                _needsRebuild.Remove(documentKey);
            }
        }

        /// <summary>Pending + needs-rebuild + the uid map. Leaves <see cref="Enabled"/> alone.</summary>
        public void Clear()
        {
            lock (_sync)
            {
                _docs.Clear();
                _uids.Clear();
                _needsRebuild.Clear();
            }
        }

        /// <summary>Sum of pending ids; a document in collapse state counts 1.</summary>
        public int PendingIdCount
        {
            get
            {
                lock (_sync)
                {
                    var total = 0;
                    foreach (var state in _docs.Values)
                    {
                        total += state.Replace ? 1 : state.Ids.Count;
                    }
                    return total;
                }
            }
        }

        // ---- internals (all callers hold _sync) ---------------------------------------------------------

        private void Record(string documentKey, IEnumerable<long> ids, Event evt)
        {
            RequireKey(documentKey);
            if (ids is null) throw new ArgumentNullException(nameof(ids));
            var copy = new List<long>(ids); // enumerate the caller's sequence BEFORE taking the lock (audit F2)
            lock (_sync)
            {
                if (!_enabled) return;
                var state = GetOrCreate(documentKey);
                if (!state.Replace)
                {
                    foreach (var id in copy)
                    {
                        Pending current;
                        if (state.Ids.TryGetValue(id, out current))
                        {
                            Pending next;
                            if (Coalesce(current, evt, out next)) state.Ids[id] = next;
                            else state.Ids.Remove(id);
                        }
                        else
                        {
                            // no current state: A, M or D according to the event
                            var first = evt == Event.Added ? Pending.Added : evt == Event.Modified ? Pending.Modified : Pending.Deleted;
                            if (!AddNew(state, id, first)) break;
                        }
                    }
                }
                Cleanup(documentKey, state);
            }
        }

        /// <summary>The coalescing table; false = the pair cancels out (added then deleted).</summary>
        private static bool Coalesce(Pending current, Event evt, out Pending next)
        {
            switch (current)
            {
                case Pending.Added:
                    next = Pending.Added;
                    return evt != Event.Deleted;
                case Pending.Modified:
                    next = evt == Event.Deleted ? Pending.Deleted : Pending.Modified;
                    return true;
                default: // Deleted
                    next = evt == Event.Added ? Pending.Modified : Pending.Deleted;
                    return true;
            }
        }

        /// <summary>Adds a new id; returns false after collapsing the document because the bound would be exceeded.</summary>
        private static bool AddNew(DocState state, long id, Pending value)
        {
            if (state.Ids.Count >= MaxPendingPerDocument)
            {
                Collapse(state);
                return false;
            }
            state.Ids[id] = value;
            return true;
        }

        private static void Collapse(DocState state)
        {
            state.Ids.Clear();
            state.Replace = true;
        }

        private DocState GetOrCreate(string documentKey)
        {
            DocState? state;
            if (!_docs.TryGetValue(documentKey, out state))
            {
                state = new DocState();
                _docs[documentKey] = state;
            }
            return state;
        }

        private void Cleanup(string documentKey, DocState state)
        {
            if (state.Ids.Count == 0 && !state.Replace) _docs.Remove(documentKey);
        }

        private static void RequireKey(string documentKey)
        {
            if (string.IsNullOrEmpty(documentKey)) throw new ArgumentException("documentKey must not be empty", nameof(documentKey));
        }
    }
}
