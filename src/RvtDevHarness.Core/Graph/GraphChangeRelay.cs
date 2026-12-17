using System;
using System.Collections.Generic;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Graph
{
    // The Revit-free half of the model graph's change sink (WP-KG.6b). GraphAppEventSink (Core only, Revit-facing)
    // turns a DocumentChanged event into plain longs and calls Record; the idle slot calls Idle, which runs the
    // delta pump. Everything here is plain data, so the decisions (which events count, how undo and redo are
    // recorded, when an idle slot is wanted, how much budget the pump gets) are dogfooded from the unit tests.
    //
    // Threading: every member runs on the Revit UI thread (app events and the idle slot), but nothing here depends
    // on it: the journal and GraphOps already lock for their own state, and this class holds none.
    //
    // Never throws: a sink that throws onto the UI thread is revoked by the kernel (HarnessContract.cs), so each
    // member swallows everything and degrades to a no-op. There is no logger to hand a failure to (the relay has
    // no kernel), and a lost change event is recoverable: the user rebuilds, or the document is flagged.

    /// <summary>
    /// How a DocumentChanged event came about. <see cref="RolledBack"/> covers both a rolled-back transaction and a
    /// rolled-back transaction group: the harness's own dry runs (preview, Python without keep) let the inner
    /// transaction commit inside a kernel group and then roll the group back, so the committed change and its
    /// reversal both reach the relay, and the reversal must not be lost.
    /// </summary>
    internal enum GraphChangeKind
    {
        Committed,
        Undone,
        Redone,
        RolledBack,
    }

    internal sealed class GraphChangeRelay
    {
        private const int MaxPumpBudgetMs = 20;
        private const int IdleHeadroomMs = 5;

        private readonly GraphOps _ops;
        private long _swallowedFaults;

        public GraphChangeRelay(GraphOps ops)
        {
            _ops = ops ?? throw new ArgumentNullException(nameof(ops));
        }

        /// <summary>
        /// How many unexpected exceptions this relay (and the Revit adapter that reports through
        /// <see cref="NoteFault"/>) swallowed so far. A sink must never throw onto the UI thread, which makes a
        /// swallowed fault otherwise invisible; the count is the only trace. Status wiring is a later GraphOps WP.
        /// </summary>
        public long SwallowedFaults
        {
            get { return Interlocked.Read(ref _swallowedFaults); }
        }

        /// <summary>Counts one swallowed fault. Never throws.</summary>
        public void NoteFault()
        {
            Interlocked.Increment(ref _swallowedFaults);
        }

        /// <summary>
        /// Maps an <c>UndoOperation</c> member name (the Revit adapter passes <c>e.Operation.ToString()</c>) to a
        /// change kind; null for anything that is not a model change (an unknown or newer operation, an undefined
        /// enum value, null). Exact and case-sensitive. Revit-free so the table is unit-tested.
        /// </summary>
        public static GraphChangeKind? KindFromOperationName(string? name)
        {
            switch (name)
            {
                case "TransactionCommitted": return GraphChangeKind.Committed;
                case "TransactionUndone": return GraphChangeKind.Undone;
                case "TransactionRedone": return GraphChangeKind.Redone;
                case "TransactionRolledBack": return GraphChangeKind.RolledBack;
                case "TransactionGroupRolledBack": return GraphChangeKind.RolledBack;
                default: return null;
            }
        }

        /// <summary>
        /// Whether the document is part of the tracked graph. Lets the Revit adapter skip copying ids for an
        /// unrelated open document. Null or empty keys are untracked. Never throws (false on error).
        /// </summary>
        public bool IsTracked(string? documentKey)
        {
            try
            {
                if (string.IsNullOrEmpty(documentKey)) return false;
                return _ops.IsTrackedDocument(documentKey!);
            }
            catch (Exception)
            {
                NoteFault();
                return false;
            }
        }

        /// <summary>True when the journal records changes (a build ran). Lets the Revit adapter skip copying ids. Never throws.</summary>
        public bool Enabled
        {
            get
            {
                try { return _ops.Journal.Enabled; }
                catch (Exception)
                {
                    NoteFault();
                    return false;
                }
            }
        }

        /// <summary>
        /// Whether an idle slot is worth taking: the journal is on, something is pending, no build is running
        /// (the pump would skip) and a source is attached (a detached core must never read Revit). Never throws.
        /// </summary>
        public bool WantsIdle
        {
            get
            {
                try
                {
                    var journal = _ops.Journal;
                    return journal.Enabled
                        && journal.PendingIdCount > 0
                        && !_ops.IsBuilding
                        && _ops.Source != null;
                }
                catch (Exception)
                {
                    NoteFault();
                    return false;
                }
            }
        }

        /// <summary>
        /// Records one document's change sets. Ignored when the journal is off, the key is empty or the document
        /// is not part of the tracked graph (an unrelated open document never reaches the pump); negative ids are
        /// skipped. A committed change maps one to one. Undo, redo and rollback are RE-READS: all three sets go
        /// through "added" (none to A, A to A, M to M, D to M), so the pump re-reads each id and its existing
        /// "requested id not written back" rule turns an undone add into a delete. A rollback is a re-read, never a
        /// delete, because a dry run's inner commit is reported first and its reversal second (KG.6b audit F1).
        /// Never throws.
        /// </summary>
        public void Record(string documentKey, GraphChangeKind kind, IReadOnlyCollection<long> added, IReadOnlyCollection<long> modified, IReadOnlyCollection<long> deleted)
        {
            try
            {
                var journal = _ops.Journal;
                if (!journal.Enabled) return;
                if (string.IsNullOrEmpty(documentKey)) return;
                if (!_ops.IsTrackedDocument(documentKey)) return;

                switch (kind)
                {
                    case GraphChangeKind.Committed:
                    {
                        var a = NonNegative(added);
                        var m = NonNegative(modified);
                        var d = NonNegative(deleted);
                        if (a.Count > 0) journal.RecordAdded(documentKey, a);
                        if (m.Count > 0) journal.RecordModified(documentKey, m);
                        if (d.Count > 0) journal.RecordDeleted(documentKey, d);
                        break;
                    }
                    case GraphChangeKind.Undone:
                    case GraphChangeKind.Redone:
                    case GraphChangeKind.RolledBack:
                    {
                        var all = NonNegative(added);
                        all.AddRange(NonNegative(modified));
                        all.AddRange(NonNegative(deleted));
                        if (all.Count > 0) journal.RecordAdded(documentKey, all);
                        break;
                    }
                    default:
                        return;
                }
            }
            catch (Exception)
            {
                // see the header: a sink never throws onto the UI thread
                NoteFault();
            }
        }

        /// <summary>
        /// A tracked document is about to close: drop its pending ids and flag it for a rebuild (the generation
        /// still holds its nodes, but nothing can read the document any more). Never throws.
        /// </summary>
        public void DocumentClosing(string documentKey)
        {
            try
            {
                var journal = _ops.Journal;
                if (!journal.Enabled) return;
                if (string.IsNullOrEmpty(documentKey)) return;
                if (!_ops.IsTrackedDocument(documentKey)) return;
                journal.MarkNeedsRebuild(documentKey);
            }
            catch (Exception)
            {
                // see the header
                NoteFault();
            }
        }

        /// <summary>
        /// One idle slot: pumps the journal with a positive budget derived from the slot's. Returns the delta
        /// records written (0 when there is no pump, no source, or the pump failed or had nothing to do). Never throws.
        /// </summary>
        public int Idle(int budgetMs)
        {
            try
            {
                var pump = _ops.Pump;
                if (pump == null) return 0;
                // The pump reads its source through GraphOps.Source, which is cleared on shutdown; checking here as
                // well keeps a detached core from reaching the pump at all.
                if (_ops.Source == null) return 0;
                return pump.Pump(PumpBudget(budgetMs));
            }
            catch (Exception)
            {
                NoteFault();
                return 0;
            }
        }

        /// <summary>The pump budget for an idle slot of <paramref name="idleBudgetMs"/>: leave 5 ms of headroom, cap at 20, never below 1 (0 would make the pump read nothing).</summary>
        internal static int PumpBudget(int idleBudgetMs)
        {
            return Math.Max(1, Math.Min(MaxPumpBudgetMs, idleBudgetMs - IdleHeadroomMs));
        }

        private static List<long> NonNegative(IReadOnlyCollection<long>? ids)
        {
            var list = new List<long>();
            if (ids == null) return list;
            foreach (var id in ids)
            {
                if (id >= 0) list.Add(id);
            }
            return list;
        }
    }

    /// <summary>
    /// Forwards every app event to each child, each inside its own try/catch (a failing child never blocks the
    /// others). <see cref="WantsIdle"/> is true when any child wants it; <see cref="OnIdle"/> reaches only the
    /// children that do. Every swallowed child failure is counted in <see cref="SwallowedFaults"/> (this sink is
    /// built before any relay exists, so it keeps its own count).
    /// </summary>
    internal sealed class CompositeAppEventSink : IHarnessAppEventSink
    {
        private readonly IHarnessAppEventSink[] _children;
        private long _swallowedFaults;

        public CompositeAppEventSink(params IHarnessAppEventSink[] children)
        {
            var list = new List<IHarnessAppEventSink>();
            if (children != null)
            {
                foreach (var child in children)
                {
                    if (child != null) list.Add(child);
                }
            }
            _children = list.ToArray();
        }

        /// <summary>How many child failures this sink swallowed so far.</summary>
        public long SwallowedFaults
        {
            get { return Interlocked.Read(ref _swallowedFaults); }
        }

        public bool WantsIdle
        {
            get
            {
                foreach (var child in _children)
                {
                    try { if (child.WantsIdle) return true; }
                    catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
                }
                return false;
            }
        }

        public void OnDocumentOpened(object document)
        {
            foreach (var child in _children)
            {
                try { child.OnDocumentOpened(document); }
                catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
            }
        }

        public void OnDocumentClosing(object document)
        {
            foreach (var child in _children)
            {
                try { child.OnDocumentClosing(document); }
                catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
            }
        }

        public void OnDocumentChanged(object document, object eventArgs)
        {
            foreach (var child in _children)
            {
                try { child.OnDocumentChanged(document, eventArgs); }
                catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
            }
        }

        public void OnIdle(int budgetMs)
        {
            foreach (var child in _children)
            {
                try
                {
                    if (child.WantsIdle) child.OnIdle(budgetMs);
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _swallowedFaults);
                }
            }
        }
    }

    /// <summary>
    /// A sink whose target can be set and cleared after it was subscribed (the kernel subscribes the core's sink
    /// once at Start, while the graph sink is only attached once a graph source exists, and is cleared at Stop).
    /// A null target is a no-op that never wants idle. Every swallowed target failure is counted in
    /// <see cref="SwallowedFaults"/>.
    /// </summary>
    internal sealed class SwitchableAppEventSink : IHarnessAppEventSink
    {
        private volatile IHarnessAppEventSink? _target;
        private long _swallowedFaults;

        public IHarnessAppEventSink? Target
        {
            get { return _target; }
            set { _target = value; }
        }

        /// <summary>How many target failures this slot swallowed so far.</summary>
        public long SwallowedFaults
        {
            get { return Interlocked.Read(ref _swallowedFaults); }
        }

        public bool WantsIdle
        {
            get
            {
                try
                {
                    var target = _target;
                    return target != null && target.WantsIdle;
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _swallowedFaults);
                    return false;
                }
            }
        }

        public void OnDocumentOpened(object document)
        {
            try { _target?.OnDocumentOpened(document); }
            catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
        }

        public void OnDocumentClosing(object document)
        {
            try { _target?.OnDocumentClosing(document); }
            catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
        }

        public void OnDocumentChanged(object document, object eventArgs)
        {
            try { _target?.OnDocumentChanged(document, eventArgs); }
            catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
        }

        public void OnIdle(int budgetMs)
        {
            try { _target?.OnIdle(budgetMs); }
            catch (Exception) { Interlocked.Increment(ref _swallowedFaults); }
        }
    }
}
