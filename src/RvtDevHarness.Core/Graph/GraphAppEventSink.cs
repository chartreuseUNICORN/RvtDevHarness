using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Graph
{
    // The Revit adapter of the model graph's change sink (WP-KG.6b). Compiled ONLY into Core (it names Autodesk
    // types; the decisions live in the Revit-free GraphChangeRelay). It is a child of the core's composite app-event
    // sink, reached through a SwitchableAppEventSink slot that HarnessCore fills at Start and clears at Stop.
    //
    // Contract (HarnessContract.cs, IHarnessAppEventSink): every member runs on the Revit UI thread inside the
    // kernel's rail bracket, MUST NOT throw out and MUST NOT retain its arguments. So: the event args, the document
    // and every ElementId are used inside one call and never stored (ids are copied to plain longs at once), and
    // every body is a try/catch that swallows (and counts the fault on the relay). This sink never opens a write
    // scope, never calls the kernel work-item dispatcher or the Python bridge, and never asks for a
    // raise-without-delay.
    //
    // Which events count is decided by GraphChangeRelay.KindFromOperationName (Revit-free, table-tested): a
    // committed, undone or redone change, and a rolled-back change or group. A rollback is NOT dropped: the
    // harness's own preview and Python dry runs let the inner change commit inside a kernel group and then roll the
    // group back, so the commit is reported first and the reversal second. The relay treats a rollback as a
    // re-read of the ids it names, so the graph ends equal to the model (KG.6b audit F1).
    internal sealed class GraphAppEventSink : IHarnessAppEventSink
    {
        private readonly GraphChangeRelay _relay;

        public GraphAppEventSink(GraphChangeRelay relay)
        {
            _relay = relay ?? throw new ArgumentNullException(nameof(relay));
        }

        public bool WantsIdle
        {
            get
            {
                try { return _relay.WantsIdle; }
                catch (Exception)
                {
                    _relay.NoteFault();
                    return false;
                }
            }
        }

        /// <summary>Building is explicit (core.graph.build); nothing builds automatically when a document opens.</summary>
        public void OnDocumentOpened(object document)
        {
        }

        public void OnDocumentClosing(object document)
        {
            try
            {
                var d = document as Document;
                if (d == null || !d.IsValidObject) return;
                _relay.DocumentClosing(GraphExtractor.DocumentKey(d));
            }
            catch (Exception)
            {
                // never throw onto the UI thread
                _relay.NoteFault();
            }
        }

        public void OnDocumentChanged(object document, object eventArgs)
        {
            try
            {
                var e = eventArgs as DocumentChangedEventArgs;
                if (e == null) return;

                var kind = GraphChangeRelay.KindFromOperationName(e.Operation.ToString());
                if (kind == null) return;

                if (!_relay.Enabled) return;

                var d = e.GetDocument();
                // A linked document cannot hold a write scope; an event for one is not a change of the host graph.
                if (d == null || !d.IsValidObject || d.IsLinked) return;

                // Untracked (an unrelated open document, or no build yet): decided before any id is copied.
                var key = GraphExtractor.DocumentKey(d);
                if (!_relay.IsTracked(key)) return;

                var added = Copy(e.GetAddedElementIds());
                var modified = Copy(e.GetModifiedElementIds());
                var deleted = Copy(e.GetDeletedElementIds());
                _relay.Record(key, kind.GetValueOrDefault(), added, modified, deleted);
            }
            catch (Exception)
            {
                // never throw onto the UI thread
                _relay.NoteFault();
            }
        }

        public void OnIdle(int budgetMs)
        {
            try
            {
                _relay.Idle(budgetMs);
            }
            catch (Exception)
            {
                // never throw onto the UI thread (the kernel revokes a sink that does)
                _relay.NoteFault();
            }
        }

        /// <summary>Copies the ids into plain longs now; a null set or a null id is tolerated. The only ElementId read is GraphExtractor.RawId.</summary>
        private List<long> Copy(ICollection<ElementId>? ids)
        {
            var list = new List<long>();
            if (ids == null) return list;
            foreach (var id in ids)
            {
                if (id == null) continue;
                try { list.Add(GraphExtractor.RawId(id)); }
                catch (Exception) { _relay.NoteFault(); }
            }
            return list;
        }
    }
}
