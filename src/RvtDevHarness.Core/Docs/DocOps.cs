using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>
    /// The Revit-free half of the five <c>core.doc.*</c> ops (WP-DOC; the wire contract and rails live in
    /// <c>.claude\worklog\wp\WP-DOC.md</c>). Argument parsing, the gate check, targeting, policy and response
    /// shaping all live here; Revit is reached only through <see cref="IDocSession"/>.
    ///
    /// Threading: <see cref="Recent"/> runs entirely on the TRANSPORT thread and makes no Revit call (it never
    /// dispatches). The other four parse on the transport thread and do their work inside
    /// <see cref="IHarnessKernel.Dispatch"/> on the UI thread.
    ///
    /// Rails (each is an audit item):
    /// <list type="number">
    /// <item>open/switch/close read <see cref="IHarnessKernel.GateOpen"/> as the FIRST statement of the dispatched
    /// work item, before the session is even created and before any file probe; closed -> <c>gate-closed</c>.
    /// Because human ribbon clicks also run on the UI thread, the gate cannot change between check and action.
    /// list/recent are never gated and never mutate.</item>
    /// <item>No document is ever closed with saving. <see cref="IDocSession.CloseUnmodified"/> is reached only after
    /// <see cref="DocInfo.Modified"/> was read false in the same work item, and the adapter re-reads it.</item>
    /// <item>No dialogs, no event subscriptions.</item>
    /// <item>No Revit object is held beyond one work item: the session is created inside the work item and is a
    /// local there; this class has no mutable static state.</item>
    /// </list>
    /// </summary>
    internal static class DocOps
    {
        internal const string GateClosedMessage =
            "the transaction gate is closed; a human must open it on the RvtDevHarness ribbon (click 'Gate CLOSED')";

        // Refusal codes (WP-DOC §1). The CLI detects a refusal by the presence of the "refused" key.
        internal const string BadArguments = "bad-arguments";
        internal const string NotFound = "not-found";
        internal const string AmbiguousTitle = "ambiguous-title";
        internal const string Linked = "linked";
        internal const string ActiveDocument = "active-document";
        internal const string Modified = "modified";
        internal const string NoPath = "no-path";
        internal const string NotAbsolute = "not-absolute";
        internal const string FileMissing = "file-missing";
        internal const string BadExtension = "bad-extension";
        internal const string CentralModel = "central-model";
        internal const string LaterVersion = "later-version";
        internal const string RecentUnavailable = "recent-unavailable";
        internal const string RecentIndexOutOfRange = "recent-index-out-of-range";
        internal const string SwitchMismatch = "switch-mismatch";
        internal const string OpenMismatch = "open-mismatch";
        internal const string CloseCancelled = "close-cancelled";
        internal const string RevitRefused = "revit-refused";

        /// <summary>Extensions <c>core.doc.open</c> accepts, compared case-insensitively.</summary>
        internal static readonly IReadOnlyList<string> OpenExtensions = new[] { ".rvt", ".rfa", ".rte", ".rft" };

        internal enum Verb
        {
            List,
            Recent,
            Open,
            Switch,
            Close,
        }

        // --- router entry points (production seams) ------------------------------------------------------------

        internal static PipeResponse List(IHarnessKernel kernel, string op, string requestJson, Action? onQueued) =>
            List(kernel, op, requestJson, onQueued, DocSessionFactory.Create);

        internal static PipeResponse Recent(IHarnessKernel kernel, string op, string requestJson) =>
            Recent(kernel, op, requestJson, RecentFileList.ReadForCurrentUser);

        internal static PipeResponse Open(IHarnessKernel kernel, string op, string requestJson, Action? onQueued) =>
            Open(kernel, op, requestJson, onQueued, DocSessionFactory.Create, RecentFileList.ReadForCurrentUser);

        internal static PipeResponse Switch(IHarnessKernel kernel, string op, string requestJson, Action? onQueued) =>
            Switch(kernel, op, requestJson, onQueued, DocSessionFactory.Create);

        internal static PipeResponse Close(IHarnessKernel kernel, string op, string requestJson, Action? onQueued) =>
            Close(kernel, op, requestJson, onQueued, DocSessionFactory.Create);

        // --- verbs (injectable seams, used directly by the unit tests) ------------------------------------------

        internal static PipeResponse List(IHarnessKernel kernel, string op, string requestJson, Action? onQueued,
            Func<object, IDocSession> sessionFactory)
        {
            if (!DocRequest.TryParse(Verb.List, op, requestJson, out var request, out var early))
            {
                return early!;
            }

            return kernel.Dispatch(op, request!.Id, request.TimeoutMs, app => Guarded(kernel, op, () =>
            {
                // Never gated, never mutates: one read of Application.Documents.
                var docs = sessionFactory(app).ListDocuments();
                var list = new List<object?>(docs.Count);
                foreach (var doc in docs)
                {
                    list.Add(DocJson(doc));
                }

                return Success(op, new Dictionary<string, object?>
                {
                    ["count"] = (long)docs.Count,
                    ["documents"] = list,
                });
            }), onQueued);
        }

        internal static PipeResponse Recent(IHarnessKernel kernel, string op, string requestJson,
            Func<string, RecentFileSnapshot> recentReader)
        {
            if (!DocRequest.TryParse(Verb.Recent, op, requestJson, out var request, out var early))
            {
                return early!;
            }

            // Transport thread, no Dispatch, no Revit call: a file read only.
            var snapshot = recentReader(kernel.RevitVersion);
            var files = new List<object?>(snapshot.Files.Count);
            foreach (var entry in snapshot.Files)
            {
                files.Add(new Dictionary<string, object?>
                {
                    ["index"] = (long)entry.Index,
                    ["path"] = entry.Path,
                    ["exists"] = entry.Exists,
                });
            }

            var response = Success(op, new Dictionary<string, object?>
            {
                ["revitVersion"] = kernel.RevitVersion ?? string.Empty,
                ["iniPath"] = snapshot.IniPath,
                ["iniFound"] = snapshot.IniFound,
                ["iniLastWriteUtc"] = snapshot.IniLastWriteUtc.HasValue ? IsoUtc(snapshot.IniLastWriteUtc.Value) : null,
                ["files"] = files,
                ["note"] = snapshot.Note,
            });
            response.Id = request!.Id;
            return response;
        }

        internal static PipeResponse Open(IHarnessKernel kernel, string op, string requestJson, Action? onQueued,
            Func<object, IDocSession> sessionFactory, Func<string, RecentFileSnapshot> recentReader)
        {
            if (!DocRequest.TryParse(Verb.Open, op, requestJson, out var request, out var early))
            {
                return early!;
            }

            var req = request!;
            return kernel.Dispatch(op, req.Id, req.TimeoutMs, app =>
            {
                // Rail 1: first statement of the work item, before the recent list is read, before any file probe
                // and before the session exists.
                if (!kernel.GateOpen)
                {
                    return GateClosed();
                }

                return Guarded(kernel, op, () => OpenWork(op, req, app, sessionFactory, recentReader, kernel.RevitVersion));
            }, onQueued);
        }

        internal static PipeResponse Switch(IHarnessKernel kernel, string op, string requestJson, Action? onQueued,
            Func<object, IDocSession> sessionFactory)
        {
            if (!DocRequest.TryParse(Verb.Switch, op, requestJson, out var request, out var early))
            {
                return early!;
            }

            var req = request!;
            return kernel.Dispatch(op, req.Id, req.TimeoutMs, app =>
            {
                if (!kernel.GateOpen)
                {
                    return GateClosed();
                }

                return Guarded(kernel, op, () => SwitchWork(op, req, sessionFactory(app)));
            }, onQueued);
        }

        internal static PipeResponse Close(IHarnessKernel kernel, string op, string requestJson, Action? onQueued,
            Func<object, IDocSession> sessionFactory)
        {
            if (!DocRequest.TryParse(Verb.Close, op, requestJson, out var request, out var early))
            {
                return early!;
            }

            var req = request!;
            return kernel.Dispatch(op, req.Id, req.TimeoutMs, app =>
            {
                if (!kernel.GateOpen)
                {
                    return GateClosed();
                }

                return Guarded(kernel, op, () => CloseWork(op, req, sessionFactory(app)));
            }, onQueued);
        }

        // --- work items (UI thread, gate already checked) -------------------------------------------------------

        private static PipeResponse OpenWork(string op, DocRequest req, object app,
            Func<object, IDocSession> sessionFactory, Func<string, RecentFileSnapshot> recentReader, string revitVersion)
        {
            string path;
            string resolvedFrom;
            long? recentIndex = null;

            if (req.Index.HasValue)
            {
                var snapshot = recentReader(revitVersion);
                if (!snapshot.Available)
                {
                    return Refusal(op, RecentUnavailable, "the recent file list cannot be read" +
                        (string.IsNullOrEmpty(snapshot.Note) ? string.Empty : ": " + snapshot.Note));
                }

                RecentFileEntry? entry = null;
                foreach (var candidate in snapshot.Files)
                {
                    if (candidate.Index == req.Index.Value)
                    {
                        entry = candidate;
                        break;
                    }
                }

                if (entry == null)
                {
                    return Refusal(op, RecentIndexOutOfRange, "the recent file list has no entry " +
                        req.Index.Value.ToString(CultureInfo.InvariantCulture) + " (it has " +
                        snapshot.Files.Count.ToString(CultureInfo.InvariantCulture) + " entries)");
                }

                if (!PathRules.IsAbsolute(entry.Path) || !PathRules.TryGetFullPath(entry.Path, out path))
                {
                    return Refusal(op, NotAbsolute, "recent entry " + entry.Index.ToString(CultureInfo.InvariantCulture) +
                        " is not an absolute file path: " + entry.Path);
                }

                resolvedFrom = "recent";
                recentIndex = req.Index.Value;
            }
            else
            {
                // DocRequest already required an absolute path and normalised it with GetFullPath.
                path = req.Path!;
                resolvedFrom = "path";
            }

            if (!PathRules.HasOpenExtension(path))
            {
                return Refusal(op, BadExtension, "only .rvt, .rfa, .rte and .rft files can be opened: " + path);
            }

            // UI-thread stall risk: File.Exists here (and BasicFileInfo in ProbeFile below) on an unreachable UNC share
            // blocks Revit's UI thread for the length of an SMB timeout. Accepted: open is gated and human-initiated,
            // unlike doc.recent, which runs on the transport thread and therefore never probes a UNC path.
            if (!File.Exists(path))
            {
                return Refusal(op, FileMissing, "no file at " + path);
            }

            var session = sessionFactory(app);
            var docs = session.ListDocuments();

            var match = PathRules.FindByPath(docs, path, out var linkedMatch);
            if (match == null && linkedMatch != null)
            {
                return Refusal(op, Linked, "that file is loaded as a linked document and cannot be opened on its own: " + path);
            }

            if (match != null)
            {
                // Already open: activating it is a switch (same call, same post-check). BasicFileInfo is skipped:
                // its checks are about opening a file fresh, and the human already opened this one.
                if (!match.Active)
                {
                    var activated = session.Activate(match);
                    if (IsSwitchMismatch(activated))
                    {
                        return Refusal(op, SwitchMismatch, SwitchMismatchMessage(activated));
                    }

                    match = FindActive(session.ListDocuments()) ?? match;
                }

                return Success(op, OpenData(match, true, resolvedFrom, recentIndex, null, path));
            }

            var probe = session.ProbeFile(path);
            switch (PathRules.ClassifyCentral(probe, path))
            {
                case CentralCheck.Central:
                    return Refusal(op, CentralModel, "that file is a central model; open a local copy instead: " + path);
                case CentralCheck.Unconfirmed:
                    return Refusal(op, CentralModel, "that file is workshared and its central (" + probe.CentralPath +
                        ") could not be confirmed as a different file; open a local copy whose central is reachable, " +
                        "or open it in Revit yourself: " + path);
            }

            if (probe.IsSavedInLaterVersion)
            {
                return Refusal(op, LaterVersion, "that file was saved in a later Revit (" +
                    (string.IsNullOrEmpty(probe.Format) ? "unknown version" : probe.Format) +
                    ") than the running one: " + path);
            }

            var upgradedFrom = !probe.IsSavedInCurrentVersion && !string.IsNullOrEmpty(probe.Format) ? probe.Format : null;

            var countBefore = CountNonLinked(docs);
            session.OpenFile(path);

            // Post-check (audit M2/R1), over NON-LINKED documents only: opening a host also loads its Revit links,
            // which appear in Application.Documents too. Exactly one new non-linked document must appear and it must
            // be the active one. Anything else is reported, never papered over by falling back to whatever is active.
            var after = session.ListDocuments();
            var opened = NewActiveNonLinked(docs, after, path);
            if (CountNonLinked(after) != countBefore + 1 || opened == null)
            {
                return Refusal(op, OpenMismatch, OpenMismatchMessage(path, countBefore, after));
            }

            return Success(op, OpenData(opened, false, resolvedFrom, recentIndex, upgradedFrom, path));
        }

        private static int CountNonLinked(IList<DocInfo> docs)
        {
            var n = 0;
            foreach (var doc in docs)
            {
                if (!doc.Linked)
                {
                    n++;
                }
            }
            return n;
        }

        /// <summary>
        /// The active, non-linked document after an open, if it is the newly opened one: either it sits at the
        /// requested path (FindByPath normalisation), or - when Revit spells the path differently (8.3 short name,
        /// mapped drive vs UNC) - its path matches no non-linked document that was open before. Null otherwise.
        /// </summary>
        private static DocInfo? NewActiveNonLinked(IList<DocInfo> before, IList<DocInfo> after, string path)
        {
            var active = FindActive(after);
            if (active == null || active.Linked)
            {
                return null;
            }

            if (PathRules.SamePath(active.Path, path))
            {
                return active;
            }

            if (string.IsNullOrEmpty(active.Path))
            {
                return null;
            }

            foreach (var doc in before)
            {
                if (!doc.Linked && PathRules.SamePath(doc.Path, active.Path))
                {
                    return null;
                }
            }
            return active;
        }

        private static PipeResponse SwitchWork(string op, DocRequest req, IDocSession session)
        {
            var docs = session.ListDocuments();
            var target = Target(op, docs, req, out var refusal);
            if (target == null)
            {
                return refusal!;
            }

            if (target.Active)
            {
                // Already active: no Revit call at all.
                return Success(op, new Dictionary<string, object?>
                {
                    ["document"] = DocJson(target),
                    ["changed"] = false,
                });
            }

            if (string.IsNullOrEmpty(target.Path))
            {
                return Refusal(op, NoPath, "'" + target.Title + "' has never been saved, so it has no path to activate it by");
            }

            var outcome = session.Activate(target);
            if (IsSwitchMismatch(outcome))
            {
                return Refusal(op, SwitchMismatch, SwitchMismatchMessage(outcome));
            }

            var now = FindActive(session.ListDocuments()) ?? target;
            return Success(op, new Dictionary<string, object?>
            {
                ["document"] = DocJson(now),
                ["changed"] = true,
            });
        }

        private static PipeResponse CloseWork(string op, DocRequest req, IDocSession session)
        {
            var docs = session.ListDocuments();
            var target = Target(op, docs, req, out var refusal);
            if (target == null)
            {
                return refusal!;
            }

            if (target.Active)
            {
                return Refusal(op, ActiveDocument, ActiveMessage(target));
            }

            if (target.Modified)
            {
                return Refusal(op, Modified, ModifiedMessage(target));
            }

            // Rail 2: reached only with Modified == false read in this work item; the adapter re-reads it.
            switch (session.CloseUnmodified(target))
            {
                case DocCloseOutcome.Closed:
                    var remaining = session.ListDocuments().Count;
                    return Success(op, new Dictionary<string, object?>
                    {
                        ["closed"] = new Dictionary<string, object?>
                        {
                            ["title"] = target.Title,
                            ["path"] = target.Path,
                        },
                        ["remaining"] = (long)remaining,
                    });
                case DocCloseOutcome.Cancelled:
                    return Refusal(op, CloseCancelled, "a DocumentClosing handler cancelled closing '" + target.Title + "'");
                case DocCloseOutcome.RefusedActive:
                    return Refusal(op, ActiveDocument, ActiveMessage(target));
                case DocCloseOutcome.RefusedModified:
                    return Refusal(op, Modified, ModifiedMessage(target));
                case DocCloseOutcome.RefusedLinked:
                    return Refusal(op, Linked, "'" + target.Title + "' is a linked document and cannot be closed on its own");
                default:
                    return new ErrorResponse { Code = ErrorCodes.Exception, Message = "unknown close outcome" };
            }
        }

        // --- policy helpers (pure) -----------------------------------------------------------------------------

        /// <summary>
        /// Picks the target of switch/close: by path (case-insensitive after GetFullPath) or by exact title, among
        /// non-linked documents. A linked-only match is refused as <c>linked</c>; several title matches as
        /// <c>ambiguous-title</c> (listing their paths); nothing as <c>not-found</c>.
        /// </summary>
        internal static DocInfo? Target(string op, IList<DocInfo> docs, DocRequest req, out PipeResponse? refusal)
        {
            refusal = null;
            if (req.Path != null)
            {
                var match = PathRules.FindByPath(docs, req.Path, out var linkedMatch);
                if (match != null)
                {
                    return match;
                }

                refusal = linkedMatch != null
                    ? Refusal(op, Linked, "the document at " + req.Path + " is a linked document")
                    : Refusal(op, NotFound, "no open document has the path " + req.Path);
                return null;
            }

            var title = req.Title ?? string.Empty;
            var matches = new List<DocInfo>();
            var linkedTitleMatch = false;
            foreach (var doc in docs)
            {
                if (!string.Equals(doc.Title, title, StringComparison.Ordinal))
                {
                    continue;
                }

                if (doc.Linked)
                {
                    linkedTitleMatch = true;
                }
                else
                {
                    matches.Add(doc);
                }
            }

            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                var paths = new List<string>();
                foreach (var doc in matches)
                {
                    paths.Add(string.IsNullOrEmpty(doc.Path) ? "(never saved)" : doc.Path);
                }

                refusal = Refusal(op, AmbiguousTitle, "more than one open document is titled '" + title + "': " +
                    string.Join(", ", paths) + "; target one by path instead");
                return null;
            }

            refusal = linkedTitleMatch
                ? Refusal(op, Linked, "the document titled '" + title + "' is a linked document")
                : Refusal(op, NotFound, "no open document is titled '" + title + "'");
            return null;
        }

        /// <summary>The post-check after OpenAndActivateDocument on an open doc: the count changed or the active doc is not the target.</summary>
        internal static bool IsSwitchMismatch(DocActivateOutcome outcome) =>
            outcome == null || outcome.CountBefore != outcome.CountAfter || !outcome.ActiveIsTarget;

        private static string SwitchMismatchMessage(DocActivateOutcome outcome) =>
            "after activating, the document count went from " + outcome.CountBefore.ToString(CultureInfo.InvariantCulture) +
            " to " + outcome.CountAfter.ToString(CultureInfo.InvariantCulture) + " and the active document " +
            (outcome.ActiveIsTarget ? "is" : "is not") + " the target; check Revit before retrying";

        private static string OpenMismatchMessage(string path, int countBefore, IList<DocInfo> after)
        {
            var active = FindActive(after);
            var activeText = active == null
                ? "no document is active"
                : "the active document is '" + active.Title + "' (" + (string.IsNullOrEmpty(active.Path) ? "never saved" : active.Path) +
                  (active.Linked ? ", linked" : string.Empty) + ")";
            var opened = PathRules.FindByPath(after, path, out _);
            return "after opening, expected " + path + " to be the one new, active document; the non-linked document count went from " +
                countBefore.ToString(CultureInfo.InvariantCulture) + " to " + CountNonLinked(after).ToString(CultureInfo.InvariantCulture) +
                ", the requested path is " + (opened == null ? "not open" : "open") + ", and " + activeText +
                ". The file may now be open in Revit; run `rvtharness doc list` (revit_doc_list) before retrying";
        }

        private static string ActiveMessage(DocInfo target) =>
            "'" + target.Title + "' is the active document and Revit cannot close it from the API; switch to another document first";

        private static string ModifiedMessage(DocInfo target) =>
            "'" + target.Title + "' has unsaved changes; it was left open and nothing was saved";

        private static DocInfo? FindActive(IList<DocInfo> docs)
        {
            foreach (var doc in docs)
            {
                if (doc.Active)
                {
                    return doc;
                }
            }
            return null;
        }

        // --- response shaping ----------------------------------------------------------------------------------

        /// <summary>The wire "doc" object; every key always present, in the documented order.</summary>
        internal static Dictionary<string, object?> DocJson(DocInfo doc) => new Dictionary<string, object?>
        {
            ["title"] = doc.Title ?? string.Empty,
            ["path"] = doc.Path ?? string.Empty,
            ["active"] = doc.Active,
            ["workshared"] = doc.Workshared,
            ["detached"] = doc.Detached,
            ["centralPath"] = doc.Workshared && !string.IsNullOrEmpty(doc.CentralPath) ? doc.CentralPath : null,
            ["modified"] = doc.Modified,
            ["linked"] = doc.Linked,
            ["family"] = doc.Family,
            ["readOnlyFile"] = doc.ReadOnlyFile,
        };

        private static Dictionary<string, object?> OpenData(DocInfo doc, bool alreadyOpen, string resolvedFrom,
            long? recentIndex, string? upgradedFrom, string requestedPath)
        {
            var data = new Dictionary<string, object?>
            {
                ["document"] = DocJson(doc),
                ["alreadyOpen"] = alreadyOpen,
                ["resolvedFrom"] = resolvedFrom,
                ["recentIndex"] = recentIndex.HasValue ? (object)recentIndex.Value : null,
                ["upgradedFrom"] = upgradedFrom,
            };

            // Only when Revit spells the path differently (e.g. 8.3 short name, mapped drive vs UNC): document.path
            // is Revit's PathName, requestedPath is the path the open was asked for.
            if (!string.Equals(doc.Path ?? string.Empty, requestedPath, StringComparison.Ordinal))
            {
                data["requestedPath"] = requestedPath;
            }

            return data;
        }

        internal static CoreResultResponse Success(string op, Dictionary<string, object?> data) =>
            new CoreResultResponse { Op = op, Ok = true, Data = JsonCodec.Serialize(data) };

        internal static CoreResultResponse Refusal(string op, string code, string message) => new CoreResultResponse
        {
            Op = op,
            Ok = false,
            Data = JsonCodec.Serialize(new Dictionary<string, object?>
            {
                ["refused"] = code,
                ["message"] = message,
            }),
        };

        internal static ErrorResponse GateClosed() =>
            new ErrorResponse { Code = ErrorCodes.GateClosed, Message = GateClosedMessage };

        private static string IsoUtc(DateTime value) =>
            (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime())
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        /// <summary>
        /// Runs a work body, mapping the adapter's <see cref="DocSessionRefusedException"/> (and only that) to
        /// <c>revit-refused</c> and anything else to an <c>exception</c> error.
        /// </summary>
        private static PipeResponse Guarded(IHarnessKernel kernel, string op, Func<PipeResponse> body)
        {
            try
            {
                return body();
            }
            catch (DocSessionRefusedException ex)
            {
                return Refusal(op, RevitRefused, "Revit refused: " + ex.Message);
            }
            catch (Exception ex)
            {
                try
                {
                    kernel.Log("ERROR", "'" + op + "' failed.", ex);
                }
                catch (Exception)
                {
                    // The kernel's logger is documented never to throw; a response is still owed.
                }

                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = ex.Message,
                    Stack = ex.ToString(),
                };
            }
        }
    }

    /// <summary>A parsed, validated <c>core.doc.*</c> request (WP-DOC §1 request rules).</summary>
    internal sealed class DocRequest
    {
        public string Id { get; private set; } = string.Empty;

        /// <summary>Passed to Dispatch unchanged; 0 when absent (the dispatcher applies its default).</summary>
        public long TimeoutMs { get; private set; }

        /// <summary>Absolute, GetFullPath-normalised; null when not sent.</summary>
        public string? Path { get; private set; }

        public long? Index { get; private set; }

        public string? Title { get; private set; }

        /// <summary>
        /// Parses and validates. On failure <paramref name="early"/> is the response to return: a malformed body is an
        /// <c>exception</c> error (same shape RunHandler uses), a rule violation is a <c>bad-arguments</c> refusal.
        /// </summary>
        internal static bool TryParse(DocOps.Verb verb, string op, string requestJson, out DocRequest? request, out PipeResponse? early)
        {
            request = null;
            early = null;

            Dictionary<string, object?>? raw;
            try
            {
                raw = JsonCodec.Parse(requestJson ?? string.Empty) as Dictionary<string, object?>;
            }
            catch (Exception ex)
            {
                early = new ErrorResponse { Code = ErrorCodes.Exception, Message = "malformed request: " + ex.Message };
                return false;
            }

            if (raw == null)
            {
                early = new ErrorResponse { Code = ErrorCodes.Exception, Message = "malformed request: expected a JSON object" };
                return false;
            }

            var parsed = new DocRequest();
            if (raw.TryGetValue("id", out var idValue) && idValue is string id)
            {
                parsed.Id = id;
            }

            if (raw.TryGetValue("timeoutMs", out var timeoutValue) && timeoutValue != null)
            {
                if (!TryGetInteger(timeoutValue, out var timeout))
                {
                    return Bad(op, parsed.Id, "timeoutMs must be an integer", out early);
                }
                parsed.TimeoutMs = timeout;
            }

            var hasPath = raw.ContainsKey("path");
            var hasIndex = raw.ContainsKey("index");
            var hasTitle = raw.ContainsKey("title");

            switch (verb)
            {
                case DocOps.Verb.List:
                case DocOps.Verb.Recent:
                    if (hasPath || hasIndex || hasTitle)
                    {
                        return Bad(op, parsed.Id, "this verb takes no path, index or title", out early);
                    }
                    break;

                case DocOps.Verb.Open:
                    if (hasTitle)
                    {
                        return Bad(op, parsed.Id, "open takes a path or an index, not a title", out early);
                    }
                    if (hasPath == hasIndex)
                    {
                        return Bad(op, parsed.Id, "open takes exactly one of path or index", out early);
                    }
                    break;

                default: // Switch, Close
                    if (hasIndex)
                    {
                        return Bad(op, parsed.Id, "this verb takes a path or a title, not an index", out early);
                    }
                    if (hasPath == hasTitle)
                    {
                        return Bad(op, parsed.Id, "this verb takes exactly one of path or title", out early);
                    }
                    break;
            }

            if (hasPath)
            {
                if (!(raw["path"] is string path) || path.Length == 0)
                {
                    return Bad(op, parsed.Id, "path must be a non-empty string", out early);
                }

                if (!PathRules.IsAbsolute(path) || !PathRules.TryGetFullPath(path, out var full))
                {
                    return Bad(op, parsed.Id, "path must be an absolute file path: " + path, out early);
                }

                parsed.Path = full;
            }

            if (hasIndex)
            {
                if (!(raw["index"] is long index))
                {
                    return Bad(op, parsed.Id, "index must be an integer", out early);
                }

                if (index < 1)
                {
                    return Bad(op, parsed.Id, "index must be 1 or greater", out early);
                }

                parsed.Index = index;
            }

            if (hasTitle)
            {
                if (!(raw["title"] is string title) || title.Length == 0)
                {
                    return Bad(op, parsed.Id, "title must be a non-empty string", out early);
                }

                parsed.Title = title;
            }

            request = parsed;
            return true;
        }

        private static bool TryGetInteger(object value, out long result)
        {
            switch (value)
            {
                case long l:
                    result = l;
                    return true;
                case double d when d >= long.MinValue && d <= long.MaxValue && Math.Floor(d) == d:
                    result = (long)d;
                    return true;
                default:
                    result = 0;
                    return false;
            }
        }

        private static bool Bad(string op, string id, string message, out PipeResponse? early)
        {
            var refusal = DocOps.Refusal(op, DocOps.BadArguments, message);
            refusal.Id = id;
            early = refusal;
            return false;
        }
    }

    /// <summary>Path rules shared by request validation, the open pre-checks and targeting. Pure.</summary>
    /// <summary>Outcome of <see cref="PathRules.ClassifyCentral"/>; both non-NotCentral values refuse as central-model.</summary>
    internal enum CentralCheck
    {
        NotCentral,
        Central,
        Unconfirmed,
    }

    internal static class PathRules
    {
        /// <summary>
        /// Fully qualified only: <c>X:\...</c> / <c>X:/...</c> or a UNC <c>\\server\share\...</c>. Rejects drive-relative
        /// (<c>C:foo</c>), root-relative (<c>\foo</c>) and plain relative paths, any NUL character, and the Win32
        /// device/extended-length prefixes <c>\\?\</c> and <c>\\.\</c> (either separator).
        /// </summary>
        internal static bool IsAbsolute(string? path)
        {
            if (string.IsNullOrEmpty(path) || path!.IndexOf('\0') >= 0)
            {
                return false;
            }

            if (path.Length >= 4 && IsSeparator(path[0]) && IsSeparator(path[1]) &&
                (path[2] == '?' || path[2] == '.') && IsSeparator(path[3]))
            {
                return false;
            }

            if (path.Length >= 3 && IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
            {
                return true;
            }

            return path.Length >= 5 && IsSeparator(path[0]) && IsSeparator(path[1]) && !IsSeparator(path[2]);
        }

        internal static bool TryGetFullPath(string path, out string full)
        {
            try
            {
                full = System.IO.Path.GetFullPath(path);
                return true;
            }
            catch (Exception)
            {
                full = string.Empty;
                return false;
            }
        }

        internal static bool HasOpenExtension(string path)
        {
            string ext;
            try
            {
                ext = System.IO.Path.GetExtension(path) ?? string.Empty;
            }
            catch (Exception)
            {
                return false;
            }

            foreach (var allowed in DocOps.OpenExtensions)
            {
                if (string.Equals(ext, allowed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Fails safe: a workshared file is treated as central unless it is provably a local, i.e. its CentralPath is
        /// non-empty, not textually the same path, AND <see cref="FileIdentity"/> says it is a different file. Same
        /// file (an alias such as a mapped drive vs UNC) or empty CentralPath is <see cref="CentralCheck.Central"/>;
        /// an undetermined identity (central missing, unreachable, unreadable) is <see cref="CentralCheck.Unconfirmed"/>.
        /// A non-workshared file is never central. BasicFileInfo.IsCentral is not used: live on Revit 2024 it reports
        /// true for a workshared local copy.
        /// </summary>
        internal static CentralCheck ClassifyCentral(DocFileProbe probe, string path)
        {
            if (!probe.IsWorkshared)
            {
                return CentralCheck.NotCentral;
            }

            if (string.IsNullOrEmpty(probe.CentralPath) || SamePath(probe.CentralPath, path))
            {
                return CentralCheck.Central;
            }

            switch (probe.CentralIdentity)
            {
                case FileIdentityResult.DifferentFile:
                    return CentralCheck.NotCentral;
                case FileIdentityResult.SameFile:
                    return CentralCheck.Central;
                default:
                    return CentralCheck.Unconfirmed;
            }
        }

        /// <summary>Case-insensitive comparison after GetFullPath on both sides (raw text when GetFullPath fails, e.g. a cloud path).</summary>
        internal static bool SamePath(string? a, string? b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }

            var left = TryGetFullPath(a!, out var fa) ? fa : a!;
            var right = TryGetFullPath(b!, out var fb) ? fb : b!;
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The first non-linked doc at <paramref name="path"/>; <paramref name="linkedMatch"/> is the first linked one.</summary>
        internal static DocInfo? FindByPath(IList<DocInfo> docs, string path, out DocInfo? linkedMatch)
        {
            linkedMatch = null;
            foreach (var doc in docs)
            {
                if (!SamePath(doc.Path, path))
                {
                    continue;
                }

                if (!doc.Linked)
                {
                    return doc;
                }

                linkedMatch = linkedMatch ?? doc;
            }
            return null;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private static bool IsSeparator(char c) => c == '\\' || c == '/';
    }
}
