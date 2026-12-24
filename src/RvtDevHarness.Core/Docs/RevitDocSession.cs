using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>
    /// The thin Revit adapter behind <see cref="IDocSession"/>. Reads document state and performs exactly three
    /// Revit calls: <c>UIApplication.OpenAndActivateDocument(string)</c>, <c>BasicFileInfo.Extract(string)</c> and
    /// <c>Document.Close(false)</c>. It decides nothing beyond the last-moment re-checks in <see cref="CloseUnmodified"/>.
    ///
    /// LIFETIME (WP-DOC rail 4): constructed by <see cref="DocSessionFactory"/> inside one dispatched UI-thread work
    /// item and dropped when it returns. <see cref="_uiApp"/> is the only field and lives exactly as long as this
    /// instance; <c>Document</c> references are locals of a single method call and are never stored.
    ///
    /// No dialogs, no event subscriptions, no save of any kind (WP-DOC rails 2-3).
    ///
    /// Revit facts (Revit 2024 RevitAPI/RevitAPIUI XML docs, per the WP-DOC research):
    /// <list type="bullet">
    /// <item><c>OpenAndActivateDocument(string)</c>: no open transaction may exist in the active document; may not be
    /// called from inside an API event handler; throws InvalidOperationException when the active document is
    /// modifiable. The kernel's work item holds no transaction (the core opens no QuerySandbox).</item>
    /// <item><c>Document.Close(bool)</c>: cannot close the active document (InvalidOperationException), throws for a
    /// linked document, and returns false when a DocumentClosing handler cancels.</item>
    /// <item><c>Application.Documents</c> includes linked documents (<c>IsLinked</c>).</item>
    /// </list>
    /// Every <c>Autodesk.Revit.Exceptions.*</c> exception is rethrown as <see cref="DocSessionRefusedException"/>;
    /// anything else propagates unchanged.
    /// </summary>
    internal sealed class RevitDocSession : IDocSession
    {
        private readonly UIApplication _uiApp;

        internal RevitDocSession(UIApplication uiApp)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));
        }

        public IList<DocInfo> ListDocuments() => Mapped(() =>
        {
            var active = ActiveDocument();
            var result = new List<DocInfo>();
            var handle = 0;
            foreach (Document doc in _uiApp.Application.Documents)
            {
                result.Add(Describe(doc, handle, active));
                handle++;
            }
            return result;
        });

        public DocFileProbe ProbeFile(string path) => Mapped(() =>
        {
            var info = BasicFileInfo.Extract(path);
            var centralPath = info.CentralPath;
            var identity = info.IsWorkshared && !string.IsNullOrEmpty(centralPath) && !PathRules.SamePath(centralPath, path)
                ? FileIdentity.Compare(centralPath, path)
                : FileIdentityResult.Unknown;
            return new DocFileProbe
            {
                IsWorkshared = info.IsWorkshared,
                CentralPath = centralPath,
                CentralIdentity = identity,
                IsSavedInLaterVersion = info.IsSavedInLaterVersion,
                IsSavedInCurrentVersion = info.IsSavedInCurrentVersion,
                Format = info.Format ?? string.Empty,
            };
        });

        public DocActivateOutcome Activate(DocInfo target) => Mapped(() =>
        {
            var doc = Resolve(target);
            if (doc.IsLinked)
            {
                throw new InvalidOperationException("refusing to activate a linked document");
            }

            var before = DocumentCount();
            // On an already-open document this is the only API that switches the active DOCUMENT; UNVERIFIED live
            // that it activates rather than reloads, hence the count/identity post-check DocOps applies.
            _uiApp.OpenAndActivateDocument(doc.PathName);
            var after = DocumentCount();
            var active = ActiveDocument();

            return new DocActivateOutcome
            {
                CountBefore = before,
                CountAfter = after,
                ActiveIsTarget = active != null && active.Equals(doc),
            };
        });

        public DocOpenOutcome OpenFile(string path) => Mapped(() =>
        {
            var before = DocumentCount();
            _uiApp.OpenAndActivateDocument(path);
            return new DocOpenOutcome { CountBefore = before, CountAfter = DocumentCount() };
        });

        public DocCloseOutcome CloseUnmodified(DocInfo target) => Mapped(() =>
        {
            var doc = Resolve(target);

            // Last-moment re-checks in the same work item, immediately before the call (rail 2).
            if (doc.IsLinked)
            {
                return DocCloseOutcome.RefusedLinked;
            }

            var active = ActiveDocument();
            if (active != null && active.Equals(doc))
            {
                return DocCloseOutcome.RefusedActive;
            }

            if (doc.IsModified)
            {
                return DocCloseOutcome.RefusedModified;
            }

            // false = do not save. IsModified was read false on the line above.
            return doc.Close(false) ? DocCloseOutcome.Closed : DocCloseOutcome.Cancelled;
        });

        private Document? ActiveDocument() => _uiApp.ActiveUIDocument?.Document;

        private int DocumentCount() => _uiApp.Application.Documents.Size;

        /// <summary>Re-finds the document a <see cref="DocInfo"/> was listed from, by handle, and checks it is the same one.</summary>
        private Document Resolve(DocInfo target)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            var handle = 0;
            foreach (Document doc in _uiApp.Application.Documents)
            {
                if (handle == target.Handle)
                {
                    if (string.Equals(doc.Title, target.Title, StringComparison.Ordinal) &&
                        string.Equals(doc.PathName ?? string.Empty, target.Path, StringComparison.Ordinal))
                    {
                        return doc;
                    }
                    break;
                }
                handle++;
            }

            throw new InvalidOperationException("the set of open documents changed during the request; list them again");
        }

        private static DocInfo Describe(Document doc, int handle, Document? active)
        {
            var workshared = doc.IsWorkshared;
            return new DocInfo
            {
                Handle = handle,
                Title = doc.Title ?? string.Empty,
                Path = doc.PathName ?? string.Empty,
                Active = active != null && active.Equals(doc),
                Workshared = workshared,
                Detached = doc.IsDetached,
                CentralPath = workshared ? CentralPathOf(doc) : null,
                Modified = doc.IsModified,
                Linked = doc.IsLinked,
                Family = doc.IsFamilyDocument,
                ReadOnlyFile = doc.IsReadOnlyFile,
            };
        }

        /// <summary>The user-visible central path, or null when Revit returns none or refuses (e.g. a detached copy).</summary>
        private static string? CentralPathOf(Document doc)
        {
            try
            {
                var modelPath = doc.GetWorksharingCentralModelPath();
                if (modelPath == null)
                {
                    return null;
                }

                var text = ModelPathUtils.ConvertModelPathToUserVisiblePath(modelPath);
                return string.IsNullOrEmpty(text) ? null : text;
            }
            catch (Exception ex) when (RevitExceptionClassifier.IsRevitApiException(ex))
            {
                return null;
            }
        }

        private static T Mapped<T>(Func<T> body)
        {
            try
            {
                return body();
            }
            catch (Exception ex) when (RevitExceptionClassifier.IsRevitApiException(ex))
            {
                throw new DocSessionRefusedException(ex.Message, ex);
            }
        }
    }
}
