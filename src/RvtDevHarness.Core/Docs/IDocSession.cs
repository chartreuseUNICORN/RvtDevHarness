using System;
using System.Collections.Generic;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>
    /// The Revit-free seam behind the <c>core.doc.*</c> ops (WP-DOC). <see cref="DocOps"/> decides everything
    /// (arguments, gate, targeting, policy, response shape) against this interface; the one Revit adapter,
    /// <c>RevitDocSession</c>, only reads document state and performs the three Revit calls.
    ///
    /// LIFETIME (WP-DOC rail 4): an instance is created by <c>DocSessionFactory.Create</c> INSIDE one dispatched
    /// UI-thread work item and is dropped when that work item returns. It is never stored in a static or a field of
    /// a longer-lived object, so no <c>Document</c>/<c>UIApplication</c> reference outlives the work item.
    ///
    /// Every member may throw <see cref="DocSessionRefusedException"/> when Revit itself refused the call (an
    /// <c>Autodesk.Revit.Exceptions.*</c> exception, mapped by the adapter); any other exception is a bug or an
    /// unexpected state and surfaces as an <c>exception</c> error.
    /// </summary>
    internal interface IDocSession
    {
        /// <summary>Every document in <c>Application.Documents</c>, in that order, linked ones included. Read-only.</summary>
        IList<DocInfo> ListDocuments();

        /// <summary><c>BasicFileInfo.Extract(path)</c> without opening the file. Read-only.</summary>
        DocFileProbe ProbeFile(string path);

        /// <summary>
        /// Activates an ALREADY-OPEN, non-linked document by calling <c>OpenAndActivateDocument(target.PathName)</c>,
        /// and reports the document count before/after and whether the active document now <c>Equals</c> the target.
        /// <paramref name="target"/> must come from <see cref="ListDocuments"/> in the same work item.
        /// </summary>
        DocActivateOutcome Activate(DocInfo target);

        /// <summary><c>OpenAndActivateDocument(path)</c> for a file that is not open yet.</summary>
        DocOpenOutcome OpenFile(string path);

        /// <summary>
        /// Closes a document WITHOUT saving (<c>Document.Close(false)</c>). The adapter re-reads <c>IsModified</c>,
        /// <c>IsLinked</c> and the active state immediately before the call and refuses instead of closing when any
        /// of them disqualifies the document, so the rail holds even if a caller's policy check were wrong.
        /// <paramref name="target"/> must come from <see cref="ListDocuments"/> in the same work item.
        /// </summary>
        DocCloseOutcome CloseUnmodified(DocInfo target);
    }

    /// <summary>Plain snapshot of one open document; every field maps to a key of the wire "doc" object.</summary>
    internal sealed class DocInfo
    {
        /// <summary>Position in the <c>Application.Documents</c> enumeration of the listing that produced this.</summary>
        public int Handle { get; set; }

        public string Title { get; set; } = string.Empty;

        /// <summary><c>Document.PathName</c>; empty for a never-saved document.</summary>
        public string Path { get; set; } = string.Empty;

        public bool Active { get; set; }
        public bool Workshared { get; set; }
        public bool Detached { get; set; }

        /// <summary>User-visible central path; null unless workshared and Revit returned one.</summary>
        public string? CentralPath { get; set; }

        public bool Modified { get; set; }
        public bool Linked { get; set; }
        public bool Family { get; set; }
        public bool ReadOnlyFile { get; set; }
    }

    /// <summary>The <c>BasicFileInfo</c> facts the open pre-checks use.</summary>
    internal sealed class DocFileProbe
    {
        /// <summary><c>BasicFileInfo.IsWorkshared</c>.</summary>
        public bool IsWorkshared { get; set; }

        /// <summary>
        /// <c>BasicFileInfo.CentralPath</c>; null/empty when Revit gives none. <c>BasicFileInfo.IsCentral</c> is
        /// deliberately not carried: live on Revit 2024 it reports true for a workshared LOCAL copy, so "central"
        /// is decided from this path and <see cref="CentralIdentity"/> (see <c>PathRules.ClassifyCentral</c>).
        /// </summary>
        public string? CentralPath { get; set; }

        /// <summary>
        /// <see cref="FileIdentity.Compare"/> of <see cref="CentralPath"/> against the probed file. Computed only when
        /// the file is workshared and CentralPath is non-empty and not textually the same path; otherwise left
        /// <see cref="FileIdentityResult.Unknown"/> (not needed: those cases are decided without it).
        /// </summary>
        public FileIdentityResult CentralIdentity { get; set; }
        public bool IsSavedInLaterVersion { get; set; }
        public bool IsSavedInCurrentVersion { get; set; }

        /// <summary><c>BasicFileInfo.Format</c>: the release the file was saved in, e.g. "2023".</summary>
        public string Format { get; set; } = string.Empty;
    }

    internal sealed class DocActivateOutcome
    {
        public int CountBefore { get; set; }
        public int CountAfter { get; set; }

        /// <summary>Whether <c>ActiveUIDocument.Document.Equals(target)</c> after the call.</summary>
        public bool ActiveIsTarget { get; set; }
    }

    internal sealed class DocOpenOutcome
    {
        public int CountBefore { get; set; }
        public int CountAfter { get; set; }
    }

    internal enum DocCloseOutcome
    {
        /// <summary><c>Close(false)</c> returned true.</summary>
        Closed,

        /// <summary><c>Close(false)</c> returned false: a DocumentClosing handler cancelled.</summary>
        Cancelled,

        /// <summary>Not attempted: the document was the active one at the moment of the call.</summary>
        RefusedActive,

        /// <summary>Not attempted: <c>IsModified</c> was true at the moment of the call.</summary>
        RefusedModified,

        /// <summary>Not attempted: the document is a linked document.</summary>
        RefusedLinked,
    }

    /// <summary>
    /// Revit refused a call with one of its own API exceptions. The adapter wraps those (and only those) in this
    /// type; <see cref="DocOps"/> maps it to the <c>revit-refused</c> policy refusal carrying <see cref="Exception.Message"/>.
    /// </summary>
    internal sealed class DocSessionRefusedException : Exception
    {
        public DocSessionRefusedException(string message, Exception? inner)
            : base(message, inner)
        {
        }
    }

    /// <summary>Revit-free classification of a Revit API exception, used by the adapter's mapping.</summary>
    internal static class RevitExceptionClassifier
    {
        /// <summary>The namespace every Revit API exception type lives in (Revit 2024 XML docs, <c>T:Autodesk.Revit.Exceptions.*</c>).</summary>
        internal const string RevitExceptionNamespace = "Autodesk.Revit.Exceptions";

        /// <summary>
        /// True when the exception's type, or any of its base types, is declared in
        /// <see cref="RevitExceptionNamespace"/>. Matched by namespace rather than by a base class because the local
        /// API reference records no base types, so the Revit exception hierarchy is not verified here.
        /// </summary>
        internal static bool IsRevitApiException(Exception? ex)
        {
            for (var type = ex?.GetType(); type != null; type = type.BaseType)
            {
                if (string.Equals(type.Namespace, RevitExceptionNamespace, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
