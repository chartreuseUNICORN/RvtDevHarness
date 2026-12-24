using System;
using System.Collections.Generic;

namespace RvtDevHarness.Core.Graph
{
    // The seam between the Revit-free graph pipeline (journal, writers, pump, build loop) and the code that
    // actually reads a Revit document (WP-KG.5b). KG.6 implements IGraphSource with Revit calls; everything in
    // this file is Revit-free so the pipeline is dogfooded from the unit tests with a fake source.
    //
    // Rules for every implementation: UI thread only, NEVER start a transaction (extraction is read-only),
    // never show a dialog.

    /// <summary>Reads Revit documents into graph records. All members run on the Revit UI thread.</summary>
    internal interface IGraphSource
    {
        /// <summary>
        /// Called first inside every UI work item with the UIApplication the kernel hands to that item (typed
        /// as <c>object</c> so this file stays Revit-free; the implementation casts it). Replaces any earlier one.
        /// </summary>
        void Attach(object uiApplication);

        /// <summary>
        /// Drops the reference given to <see cref="Attach"/>, so a stopped core holds nothing from Revit.
        /// Idempotent; called by core shutdown.
        /// </summary>
        void Detach();

        /// <summary>The open documents, host first, then its links.</summary>
        IReadOnlyList<GraphDocumentInfo> Documents();

        /// <summary>
        /// Extracts one slice of <c>cursor.CurrentDocumentKey</c>'s <c>cursor.Phase</c> into <paramref name="sink"/>
        /// and returns the number of records written. MUST stop near <paramref name="budgetMs"/>, advance the
        /// cursor itself (<see cref="ExtractionCursor.Position"/> / <see cref="ExtractionCursor.AdvancePhase"/>)
        /// and never start a transaction.
        /// </summary>
        int ExtractChunk(ExtractionCursor cursor, IGraphBatchSink sink, int budgetMs);

        /// <summary>
        /// Writes node (and edge) records for the given raw element ids of one document. An id that no longer
        /// exists is simply not written. Ids arrive as <c>long</c>; the implementation converts them (an
        /// <c>#if R23</c> int conversion for Revit 2023's 32-bit ElementId).
        /// For every node written, also write its COMPLETE set of out-edges: the pump replaces that node's
        /// out-edges with exactly what is written in this call. Write only nodes this element owns (the
        /// element itself and its connectors).
        /// </summary>
        void ReadElements(string documentKey, IReadOnlyCollection<long> elementIds, IGraphBatchSink sink);
    }

    /// <summary>The slices of one document in extraction order; <see cref="Done"/> follows the last document.</summary>
    internal enum ExtractionPhase
    {
        Document,
        Levels,
        Spaces,
        Systems,
        Types,
        Elements,
        Connectors,
        Links,
        Done,
    }

    /// <summary>
    /// Where an extraction is: which document, which phase of it, and an opaque position inside the phase.
    /// In-memory only, never serialized. Not thread-safe: one UI chunk touches it at a time and the build loop
    /// hands it over through the blocking dispatch.
    /// </summary>
    internal sealed class ExtractionCursor
    {
        private readonly List<GraphDocumentInfo> _documents;
        private int _documentIndex;
        private ExtractionPhase _phase;

        /// <param name="documents">An empty list means the cursor is <see cref="Done"/> at once. The list is copied.</param>
        public ExtractionCursor(IReadOnlyList<GraphDocumentInfo> documents)
        {
            if (documents is null) throw new ArgumentNullException(nameof(documents));
            _documents = new List<GraphDocumentInfo>(documents);
            _phase = _documents.Count == 0 ? ExtractionPhase.Done : ExtractionPhase.Document;
        }

        public IReadOnlyList<GraphDocumentInfo> Documents
        {
            get { return _documents; }
        }

        /// <summary>Index into <see cref="Documents"/>; equals its count once <see cref="Done"/>.</summary>
        public int DocumentIndex
        {
            get { return _documentIndex; }
        }

        public ExtractionPhase Phase
        {
            get { return _phase; }
        }

        /// <summary>Opaque to the cursor: the source stores whatever it needs to resume inside the current phase. Reset to 0 by <see cref="AdvancePhase"/>.</summary>
        public long Position { get; set; }

        public bool Done
        {
            get { return _phase == ExtractionPhase.Done; }
        }

        /// <summary>The key of the document being extracted; null when <see cref="Done"/>.</summary>
        public string? CurrentDocumentKey
        {
            get { return Done ? null : _documents[_documentIndex].Key; }
        }

        /// <summary>Next phase with Position = 0; after Links the next document starts at Document; after the last document the cursor is Done. A no-op once Done.</summary>
        public void AdvancePhase()
        {
            Position = 0;
            if (_phase == ExtractionPhase.Done) return;
            if (_phase == ExtractionPhase.Links)
            {
                _documentIndex++;
                _phase = _documentIndex >= _documents.Count ? ExtractionPhase.Done : ExtractionPhase.Document;
                return;
            }
            _phase = (ExtractionPhase)((int)_phase + 1);
        }

        /// <summary>"&lt;docKey&gt;/&lt;phase&gt;/&lt;position&gt;" for logs and the stall message, or "done".</summary>
        public string Describe()
        {
            if (Done) return "done";
            return _documents[_documentIndex].Key + "/" + _phase + "/" + Position.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
