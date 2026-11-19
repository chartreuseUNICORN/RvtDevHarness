using System;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The verdict for one Python run's document transaction groups (WP-1.5b). <see cref="Rollback"/> is the
    /// enum's zero value on purpose: a default-initialised verdict never keeps anything.
    /// </summary>
    internal enum PyVerdict
    {
        /// <summary>Assimilate every group: the run's changes stay (one undo item per document).</summary>
        Keep = 1,

        /// <summary>Roll every group back: the run's changes vanish. The default.</summary>
        Rollback = 0,
    }

    /// <summary>
    /// Everything <see cref="PySandboxDecision.Decide"/> reads. Every field is KERNEL state read by
    /// <c>PySandbox</c> (the start state before the host runs, the end state after it returned) except
    /// <see cref="KeepRequested"/> (the client's <c>tx</c>, which can only LOWER privilege) and
    /// <see cref="HostFailed"/> (a failure, which can only lower privilege). Nothing the host returns is here.
    /// A default instance decides Rollback.
    /// </summary>
    internal readonly struct PyDecisionInput
    {
        internal PyDecisionInput(bool keepRequested, bool gateOpenAtStart, bool gateOpenAtEnd,
                                 long epochAtStart, long epochAtEnd, bool railsTampered, bool hostFailed)
        {
            KeepRequested = keepRequested;
            GateOpenAtStart = gateOpenAtStart;
            GateOpenAtEnd = gateOpenAtEnd;
            EpochAtStart = epochAtStart;
            EpochAtEnd = epochAtEnd;
            RailsTampered = railsTampered;
            HostFailed = hostFailed;
        }

        /// <summary>The request carried <c>"tx":"keep"</c> (<see cref="PySandboxDecision.ParseKeep"/>).</summary>
        internal bool KeepRequested { get; }

        /// <summary>The transaction gate was open when <see cref="RailSnapshot.Capture"/> ran, before the host.</summary>
        internal bool GateOpenAtStart { get; }

        /// <summary>The transaction gate was open after the host returned, read before the rail restore.</summary>
        internal bool GateOpenAtEnd { get; }

        /// <summary>The gate's open-epoch in the start snapshot.</summary>
        internal long EpochAtStart { get; }

        /// <summary>The gate's open-epoch after the host returned.</summary>
        internal long EpochAtEnd { get; }

        /// <summary>
        /// <see cref="RailSnapshot.RestoreIfChanged"/> reported a rail change (reverted when toward more permissive,
        /// kept when toward less). A gate closed mid-run is kept closed, so it also arrives as
        /// <see cref="GateOpenAtEnd"/> false: either input alone forces a rollback.
        /// </summary>
        internal bool RailsTampered { get; }

        /// <summary>The host threw, or returned something that is not a serialisable JSON object.</summary>
        internal bool HostFailed { get; }
    }

    /// <summary>The element ids one Python run changed in one wrapped document (kernel-captured, never host-supplied).</summary>
    internal sealed class PyDocDelta
    {
        internal PyDocDelta(string? title, long[]? added, long[]? modified, long[]? deleted)
        {
            Title = title ?? string.Empty;
            Added = added ?? Array.Empty<long>();
            Modified = modified ?? Array.Empty<long>();
            Deleted = deleted ?? Array.Empty<long>();
        }

        internal string Title { get; }
        internal long[] Added { get; }
        internal long[] Modified { get; }
        internal long[] Deleted { get; }
    }

    /// <summary>A document the Python run opened, and whether the kernel closed it again (unsaved).</summary>
    internal sealed class PyOpenedDoc
    {
        internal PyOpenedDoc(string? title, bool closed)
        {
            Title = title ?? string.Empty;
            Closed = closed;
        }

        internal string Title { get; }
        internal bool Closed { get; }
    }

    /// <summary>
    /// What became of one document a Python run created (WP-1.11b). <see cref="LeftOpen"/> is the zero value on
    /// purpose: an unset state is the loud one.
    /// </summary>
    internal enum PyCreatedState
    {
        /// <summary>The document is still open and unsaved; the harness did not (or could not) close it. A reported residual.</summary>
        LeftOpen = 0,

        /// <summary>The document was closed without saving (or was already gone).</summary>
        Closed,

        /// <summary>The run's changes were kept, so the created document stays open (unsaved).</summary>
        Kept,
    }

    /// <summary>What <c>PySandbox.CloseCreated</c> does with one created document (WP-1.11b); <see cref="LeaveOpen"/> is the zero value (no close).</summary>
    internal enum PyCreatedAction
    {
        /// <summary>Do not close it (the active document, or one whose active-ness could not be read).</summary>
        LeaveOpen = 0,

        /// <summary>Close it without saving.</summary>
        Close,

        /// <summary>The run was kept: leave it open.</summary>
        KeepOpen,

        /// <summary>The document is already invalid, so there is nothing to close.</summary>
        AlreadyGone,
    }

    /// <summary>A document the Python run created (kernel-captured, never host-supplied) and its final state.</summary>
    internal sealed class PyCreatedDoc
    {
        internal PyCreatedDoc(string? title, PyCreatedState state)
        {
            Title = title ?? string.Empty;
            State = state;
        }

        internal string Title { get; }
        internal PyCreatedState State { get; }
    }

    /// <summary>
    /// The documents one Python run created, in first-seen order (WP-1.11b). Identity is the DEFAULT comparer
    /// (<c>Equals</c>/<c>GetHashCode</c>), never reference identity: every Revit <c>Document</c> wrapper is a new
    /// object (P14-6). Uncapped, because closing is the safety action (the cap applies to the report only). A null
    /// document is not tracked and marks the set <see cref="Incomplete"/>. Never throws.
    /// </summary>
    internal sealed class PyCreatedDocSet<T> where T : class
    {
        private readonly List<T> _docs = new List<T>();
        private readonly List<string?> _eventTitles = new List<string?>();
        private readonly HashSet<T> _seen = new HashSet<T>();

        /// <summary>True when the kernel could not track every creation (a null event document, or a failed handler).</summary>
        internal bool Incomplete { get; private set; }

        /// <summary>How many distinct documents are tracked.</summary>
        internal int Count => _docs.Count;

        /// <summary>The tracked document at <paramref name="i"/> (first-seen order).</summary>
        internal T DocAt(int i) => _docs[i];

        /// <summary>The title the creation event reported for the document at <paramref name="i"/> (may be null or empty).</summary>
        internal string? EventTitleAt(int i) => _eventTitles[i];

        /// <summary>Records that a creation could not be tracked.</summary>
        internal void MarkIncomplete()
        {
            Incomplete = true;
        }

        /// <summary>True when <paramref name="doc"/> was added; null is not (and marks the set incomplete), an equal document is not.</summary>
        internal bool Add(T? doc, string? eventTitle)
        {
            if (doc == null)
            {
                Incomplete = true;
                return false;
            }

            try
            {
                if (!_seen.Add(doc))
                {
                    return false;
                }
            }
            catch
            {
                // An unhashable wrapper cannot be deduplicated; tracking it twice only costs a second, harmless Close.
                _docs.Add(doc);
                _eventTitles.Add(eventTitle);
                return true;
            }

            _docs.Add(doc);
            _eventTitles.Add(eventTitle);
            return true;
        }
    }

    /// <summary>
    /// The transaction names one Python run's <c>DocumentChanged</c> commits reported (WP-1.11a): ordinal
    /// first-seen dedupe in O(1) per name, a hard cap at <see cref="PySandboxDecision.MaxTxNames"/>, and a
    /// <see cref="Truncated"/> flag set when a NEW name was refused at the cap. The names are host-chosen
    /// text, so the set is bounded. Never throws.
    /// </summary>
    internal sealed class PyTxNameSet
    {
        private readonly List<string> _names = new List<string>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The accepted names, first-seen order.</summary>
        internal IList<string> Names => _names;

        /// <summary>True when at least one new name was refused because the cap was reached.</summary>
        internal bool Truncated { get; private set; }

        /// <summary>True when <paramref name="name"/> was added; null, empty, duplicate and over-cap names are not.</summary>
        internal bool Add(string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            if (_seen.Contains(name!))
            {
                return false;
            }

            if (_names.Count >= PySandboxDecision.MaxTxNames)
            {
                Truncated = true;
                return false;
            }

            _seen.Add(name!);
            _names.Add(name!);
            return true;
        }
    }

    /// <summary>Why <c>SaveSyncGuard</c> refuses (or does not refuse) one save-type event (WP-1.12); <see cref="Unknown"/> is the zero value on purpose: an unset reason refuses.</summary>
    internal enum SaveRefusalReason
    {
        /// <summary>No reason was decided. Refuses.</summary>
        Unknown = 0,

        /// <summary>Neither the guard is armed nor a Python run in flight: the save proceeds.</summary>
        None = 1,

        /// <summary>The guard is armed (the default; only the human lifts it).</summary>
        GuardArmed = 2,

        /// <summary>A Python run is in flight; refused whatever the lift state.</summary>
        PythonRunInFlight = 3,
    }

    /// <summary>
    /// Counts the Python runs in flight (WP-1.12), read by <c>SaveSyncGuard</c> to refuse every save while one runs.
    /// A COUNTER, not a bool, so a nested or re-entrant run's end cannot clear the outer run's window. Thread-safe;
    /// <see cref="EndRun"/> never takes the count below zero and <see cref="BeginRun"/> stops counting just below
    /// <see cref="int.MaxValue"/> (no overflow). There is deliberately no member that clears it in one step. Never throws.
    /// </summary>
    internal sealed class PyRunFlag
    {
        private readonly object _sync = new object();
        private int _depth;

        /// <summary>A run begins: one more in flight.</summary>
        internal void BeginRun()
        {
            lock (_sync)
            {
                if (_depth < int.MaxValue - 1)
                {
                    _depth++;
                }
            }
        }

        /// <summary>A run ended: one fewer in flight, never below zero.</summary>
        internal void EndRun()
        {
            lock (_sync)
            {
                if (_depth > 0)
                {
                    _depth--;
                }
            }
        }

        /// <summary>True while at least one run is in flight.</summary>
        internal bool InFlight
        {
            get
            {
                lock (_sync)
                {
                    return _depth > 0;
                }
            }
        }

        /// <summary>How many runs are in flight (tests and logs only; never a decision input on its own).</summary>
        internal int Depth
        {
            get
            {
                lock (_sync)
                {
                    return _depth;
                }
            }
        }
    }

    /// <summary>
    /// How <c>PySandbox.FinalizeGroups</c> must end the groups (WP-1.11a). A default instance rolls back.
    /// </summary>
    internal readonly struct PyFinalizePlan
    {
        internal PyFinalizePlan(bool keep, int keepFailedIndex)
        {
            Keep = keep;
            KeepFailedIndex = keepFailedIndex;
        }

        /// <summary>True: assimilate every group. False: roll every group back.</summary>
        internal bool Keep { get; }

        /// <summary>-1 when no group blocked the keep; otherwise the index of the first group that is no longer Started.</summary>
        internal int KeepFailedIndex { get; }
    }

    /// <summary>Which answer <c>PySandbox.RunCore</c> returns (WP-1.11a); <see cref="Success"/> is the zero value.</summary>
    internal enum PyAnswer
    {
        /// <summary>Build the merged success answer.</summary>
        Success = 0,

        /// <summary>A group rollback was not confirmed (wins over everything).</summary>
        Unconfirmed,

        /// <summary>The approved keep did not complete.</summary>
        KeepFailed,

        /// <summary>A rail change was reported (reverted, or kept when less permissive).</summary>
        RailTamper,

        /// <summary>The host threw.</summary>
        HostThrew,

        /// <summary>The host returned something that is not a JSON object.</summary>
        HostNotObject,
    }

    /// <summary>
    /// The Revit-free half of <c>PySandbox</c> (WP-1.5b): the WHOLE gate decision for a Python run, plus
    /// the request/response shaping around it. Link-compiled into the unit tests (same split as
    /// <see cref="RailTamper"/> next to <see cref="RailSnapshot"/>).
    /// <para>
    /// There is no loaded type and no read-only marker for Python, so the decision is made on kernel state alone:
    /// the gate as captured BEFORE the host ran, the gate and its epoch AFTER it returned, and whether the rail
    /// bracket reported anything (reverted or kept). The request's <c>tx</c> and a host failure can only turn a Keep into a
    /// Rollback; no op string, no Revit type and no value the host returns is an input. Pure.
    /// </para>
    /// </summary>
    internal static class PySandboxDecision
    {
        /// <summary>Longest id list per document and kind put into the merged answer.</summary>
        internal const int MaxIdsPerList = 10000;

        /// <summary>Longest host exception stack text put into an error answer (WP-1.11a), before "..." is appended.</summary>
        internal const int MaxStackLength = 8192;

        /// <summary>Most distinct transaction names put into the merged answer (WP-1.11a).</summary>
        internal const int MaxTxNames = 1000;

        /// <summary>Most created documents put into the merged answer (WP-1.11b); left-open entries are reported first, then kept, then closed.</summary>
        internal const int MaxCreatedDocsReported = 100;

        /// <summary>The one <c>tx</c> wire value that requests keeping the changes. Ordinal, exact.</summary>
        internal const string KeepValue = "keep";

        /// <summary>Longest op accepted by <see cref="IsSafeOp"/>.</summary>
        internal const int MaxOpLength = 64;

        /// <summary>
        /// Keep iff the request asked to keep, the gate was open at start AND at end, the open-epoch did not
        /// move, no rail change was reported (reverted or kept) and the host did not fail. Anything else rolls back.
        /// </summary>
        internal static PyVerdict Decide(PyDecisionInput i)
        {
            return i.KeepRequested
                   && i.GateOpenAtStart
                   && i.GateOpenAtEnd
                   && i.EpochAtStart == i.EpochAtEnd
                   && !i.RailsTampered
                   && !i.HostFailed
                ? PyVerdict.Keep
                : PyVerdict.Rollback;
        }

        /// <summary>The first failing condition, in a fixed order, or <c>"keep"</c>. Log text only; never a decision input.</summary>
        internal static string Reason(PyDecisionInput i)
        {
            if (!i.KeepRequested) return "tx-not-requested";
            if (!i.GateOpenAtStart) return "gate-closed-at-start";
            if (!i.GateOpenAtEnd) return "gate-closed-at-end";
            if (i.EpochAtStart != i.EpochAtEnd) return "epoch-changed";
            if (i.RailsTampered) return "rails-tampered";
            if (i.HostFailed) return "host-failed";
            return "keep";
        }

        /// <summary>
        /// True only when <paramref name="requestJson"/> is a JSON object whose top-level <c>"tx"</c> member is
        /// the string <c>"keep"</c> (ordinal, case-sensitive, untrimmed). Everything else - a missing key, any
        /// other value or type, null, empty, malformed, too deep, or any exception - is false (rollback).
        /// </summary>
        internal static bool ParseKeep(string? requestJson)
        {
            if (string.IsNullOrEmpty(requestJson))
            {
                return false;
            }

            try
            {
                return JsonCodec.Parse(requestJson!) is Dictionary<string, object?> obj
                       && obj.TryGetValue("tx", out var tx)
                       && tx is string value
                       && string.Equals(value, KeepValue, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Shape check for an op label that reaches the Python host and the logs: 1..64 chars, each in
        /// <c>a-z 0-9 . -</c> (ordinal ranges; no regex, no culture). Never a permission input.
        /// </summary>
        internal static bool IsSafeOp(string? op)
        {
            if (op == null || op.Length < 1 || op.Length > MaxOpLength)
            {
                return false;
            }

            for (var k = 0; k < op.Length; k++)
            {
                var c = op[k];
                var allowed = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
                if (!allowed)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The host's response as a JSON object the codec can also re-serialise, or null. The trial
        /// <see cref="JsonCodec.Serialize"/> (result discarded) catches what <see cref="JsonCodec.Parse"/> lets
        /// through but cannot be written back (net8 parses <c>1e999</c> to Infinity). Never throws.
        /// </summary>
        internal static Dictionary<string, object?>? TryParseHostObject(string? json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                if (!(JsonCodec.Parse(json!) is Dictionary<string, object?> obj))
                {
                    return null;
                }

                JsonCodec.Serialize(obj);
                return obj;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// How to end the run's groups for <paramref name="verdict"/> (WP-1.11a; mirrors the pre-check in
        /// <c>PySandbox.FinalizeGroups</c>). Anything but <see cref="PyVerdict.Keep"/> is a rollback and
        /// <paramref name="isStillStarted"/> is not called. For a Keep every group index is asked in order and the
        /// first group that is not still Started (or whose predicate throws, or a null predicate) withdraws the
        /// keep and stops the scan. All started, or no groups, keeps. Never throws.
        /// </summary>
        internal static PyFinalizePlan PlanFinalize(PyVerdict verdict, int groupCount, Func<int, bool> isStillStarted)
        {
            if (verdict != PyVerdict.Keep)
            {
                return new PyFinalizePlan(false, -1);
            }

            for (var i = 0; i < groupCount; i++)
            {
                bool started;
                try
                {
                    started = isStillStarted != null && isStillStarted(i);
                }
                catch
                {
                    started = false;
                }

                if (!started)
                {
                    return new PyFinalizePlan(false, i);
                }
            }

            return new PyFinalizePlan(true, -1);
        }

        /// <summary>
        /// The answer <c>PySandbox.RunCore</c> returns, first match wins (WP-1.11a): an unconfirmed rollback, then a
        /// failed keep, then a rail tamper, then a thrown host, then a host that returned a non-object, else success.
        /// <paramref name="hostThrew"/> alone (without <paramref name="hostFailed"/>) is success. Pure.
        /// </summary>
        internal static PyAnswer SelectAnswer(bool unconfirmed, bool keepFailed, bool railsTampered, bool hostFailed, bool hostThrew)
        {
            if (unconfirmed)
            {
                return PyAnswer.Unconfirmed;
            }

            if (keepFailed)
            {
                return PyAnswer.KeepFailed;
            }

            if (railsTampered)
            {
                return PyAnswer.RailTamper;
            }

            if (hostFailed)
            {
                return hostThrew ? PyAnswer.HostThrew : PyAnswer.HostNotObject;
            }

            return PyAnswer.Success;
        }

        /// <summary>True only for a Keep verdict whose groups all assimilated and none had an unconfirmed rollback. Pure.</summary>
        internal static bool IsKept(PyVerdict verdict, bool keepFailed, bool unconfirmed)
        {
            return verdict == PyVerdict.Keep && !keepFailed && !unconfirmed;
        }

        /// <summary>
        /// Makes a host exception's stack text safe to return (WP-1.11a), same cut as
        /// <see cref="RailTamper.SanitizeQuoted"/> (cap <see cref="MaxStackLength"/>, "..." appended when cut, never
        /// splitting a surrogate pair) except that tab, LF and CR are kept because a stack trace is multi-line.
        /// Every other char below U+0020, U+007F..U+009F, U+2028 and U+2029 becomes one space. Null and empty come
        /// back unchanged. Pure, never throws.
        /// </summary>
        internal static string? SanitizeStack(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            var cut = text!.Length > MaxStackLength;
            var length = cut ? MaxStackLength : text.Length;
            if (cut && char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }

            char[]? chars = null;
            for (var i = 0; i < length; i++)
            {
                var c = text[i];
                var control = (c < 0x20 && c != 0x09 && c != 0x0A && c != 0x0D)
                              || (c >= 0x7F && c <= 0x9F)
                              || c == 0x2028
                              || c == 0x2029;
                if (control)
                {
                    chars ??= text.ToCharArray(0, length);
                    chars[i] = ' ';
                }
            }

            if (chars == null && !cut)
            {
                return text;
            }

            var body = chars != null ? new string(chars) : text.Substring(0, length);
            return cut ? body + "..." : body;
        }

        /// <summary>
        /// What to do with one created document (WP-1.11b), first match wins: already invalid -> nothing to close;
        /// the run was kept -> leave it open; active or active-ness unknown -> never closed; else close it. Pure.
        /// </summary>
        internal static PyCreatedAction DecideCreated(bool kept, bool knownInvalid, bool activeOrUnknown)
        {
            if (knownInvalid)
            {
                return PyCreatedAction.AlreadyGone;
            }

            if (kept)
            {
                return PyCreatedAction.KeepOpen;
            }

            if (activeOrUnknown)
            {
                return PyCreatedAction.LeaveOpen;
            }

            return PyCreatedAction.Close;
        }

        /// <summary>
        /// The reported state after <see cref="DecideCreated"/>'s action was carried out (WP-1.11b). A close counts
        /// only when Revit returned true, nothing threw and the document is no longer valid (or unreadable is
        /// treated as still valid by the caller); everything unproven, and any undefined action, is
        /// <see cref="PyCreatedState.LeftOpen"/>. Pure.
        /// </summary>
        internal static PyCreatedState CreatedOutcome(PyCreatedAction action, bool closeReturnedTrue, bool closeThrew, bool stillValidOrUnreadable)
        {
            switch (action)
            {
                case PyCreatedAction.AlreadyGone:
                    return PyCreatedState.Closed;

                case PyCreatedAction.KeepOpen:
                    return PyCreatedState.Kept;

                case PyCreatedAction.LeaveOpen:
                    return PyCreatedState.LeftOpen;

                case PyCreatedAction.Close:
                    return closeReturnedTrue && !closeThrew && !stillValidOrUnreadable
                        ? PyCreatedState.Closed
                        : PyCreatedState.LeftOpen;

                default:
                    return PyCreatedState.LeftOpen;
            }
        }

        /// <summary>
        /// The title to report for a created document: the close-time read, else the event-time read, else
        /// <c>"(untitled document)"</c> (an <c>EditFamily</c> event carries an empty title; the later read is the .rfa name).
        /// </summary>
        internal static string PickTitle(string? atClose, string? atEvent)
        {
            if (!string.IsNullOrEmpty(atClose))
            {
                return atClose!;
            }

            if (!string.IsNullOrEmpty(atEvent))
            {
                return atEvent!;
            }

            return "(untitled document)";
        }

        /// <summary>The wire spelling of a created-document state; anything undefined is the loud <c>"leftOpen"</c>.</summary>
        internal static string StateWire(PyCreatedState s)
        {
            switch (s)
            {
                case PyCreatedState.Closed:
                    return "closed";

                case PyCreatedState.Kept:
                    return "kept";

                default:
                    return "leftOpen";
            }
        }

        /// <summary>
        /// The suffix every error answer of a Python run carries when documents the run created are still open
        /// (amendment A1, F3): <c>" N document(s) this run created are still open and unsaved; see the shim log."</c>,
        /// where N counts the <see cref="PyCreatedState.LeftOpen"/> entries (and any undefined state, which reports
        /// as <c>leftOpen</c>) of the FULL, uncapped list. Empty when there are none; null lists and null items count
        /// as nothing. Pure, never throws.
        /// </summary>
        internal static string CreatedLeftOpenNote(IList<PyCreatedDoc>? createdDocs)
        {
            var count = 0;
            if (createdDocs != null)
            {
                foreach (var c in createdDocs)
                {
                    if (c != null && c.State != PyCreatedState.Kept && c.State != PyCreatedState.Closed)
                    {
                        count++;
                    }
                }
            }

            return count == 0
                ? string.Empty
                : " " + count.ToString(CultureInfo.InvariantCulture) +
                  " document(s) this run created are still open and unsaved; see the shim log.";
        }

        /// <summary>
        /// The suffix every error answer of a Python run carries when the kernel could not track every creation
        /// (amendment A2, N-R3): <c>" A document this run created may not have been tracked; see the shim log."</c>
        /// when <paramref name="incomplete"/> is set, else empty. Pure.
        /// </summary>
        internal static string CreatedIncompleteNote(bool incomplete)
        {
            return incomplete
                ? " A document this run created may not have been tracked; see the shim log."
                : string.Empty;
        }

        /// <summary>
        /// Everything an error answer of a Python run appends about the documents it created (amendments A1 F3, A2
        /// N-R3): <see cref="CreatedLeftOpenNote"/> followed by <see cref="CreatedIncompleteNote"/>. Empty when
        /// nothing was left open and tracking was complete. Pure, never throws.
        /// </summary>
        internal static string CreatedErrorNote(IList<PyCreatedDoc>? createdDocs, bool incomplete)
        {
            return CreatedLeftOpenNote(createdDocs) + CreatedIncompleteNote(incomplete);
        }

        /// <summary>
        /// True when <paramref name="isMatch"/> answers true for any non-null item of <paramref name="items"/>
        /// (amendment A2, F4: the open-at-start guard of <c>PySandbox.CloseCreated</c>, which matches with
        /// <c>Equals</c> only). Every item is asked, first to last, until one matches. A null or empty list is
        /// false. A throwing <paramref name="isMatch"/> propagates out of this method (it is not swallowed here).
        /// The production predicate, <c>PySandbox.OpenAtStartMatch</c>, answers TRUE on a throw (the document is
        /// left open, with a SECURITY line from the guard), whereas <c>SameDocumentByEquals</c> answers false and is
        /// used only for the opened-document dedupe.
        /// </summary>
        internal static bool AnyMatches<T>(IList<T>? items, Func<T, bool> isMatch) where T : class
        {
            if (isMatch == null)
            {
                throw new ArgumentNullException(nameof(isMatch));
            }

            if (items == null)
            {
                return false;
            }

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item != null && isMatch(item))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Why <c>SaveSyncGuard</c> must refuse one save-type event, or <see cref="SaveRefusalReason.None"/>
        /// (WP-1.12). The guard and a Python run in flight are independent causes: an armed guard wins the label
        /// (so its log line stays as it was), otherwise a run in flight refuses even when the human lifted the
        /// guard. <see cref="SaveRefusalReason.None"/> only when neither holds. Pure.
        /// </summary>
        internal static SaveRefusalReason DecideSave(bool guardActive, bool pythonRunInFlight)
        {
            if (guardActive)
            {
                return SaveRefusalReason.GuardArmed;
            }

            if (pythonRunInFlight)
            {
                return SaveRefusalReason.PythonRunInFlight;
            }

            return SaveRefusalReason.None;
        }

        /// <summary>True for every reason except <see cref="SaveRefusalReason.None"/>: an unknown or undefined value cancels. Pure.</summary>
        internal static bool ShouldCancel(SaveRefusalReason reason)
        {
            return reason != SaveRefusalReason.None;
        }

        /// <summary>
        /// The log suffix for a refusal: empty for <see cref="SaveRefusalReason.GuardArmed"/> (its line is unchanged),
        /// <c>"a Python run is in flight"</c> for <see cref="SaveRefusalReason.PythonRunInFlight"/>, else
        /// <c>"the harness could not tell why; refused"</c>. Pure.
        /// </summary>
        internal static string SaveRefusalText(SaveRefusalReason reason)
        {
            switch (reason)
            {
                case SaveRefusalReason.GuardArmed:
                    return string.Empty;

                case SaveRefusalReason.PythonRunInFlight:
                    return "a Python run is in flight";

                default:
                    return "the harness could not tell why; refused";
            }
        }

        /// <summary>
        /// The SECURITY line for a run-in-flight depth that changed across one Python run (WP-1.12 A1, audit N1),
        /// or null when it did not. <c>PySandbox.Run</c> reads the depth before its Begin and after its End; any
        /// difference means something other than that pair moved the counter during the run (for example a
        /// reflective Begin leaving it stuck, which refuses every human save until restart). Detection only:
        /// nothing restores the counter. Pure.
        /// </summary>
        internal static string? DepthChangedMessage(int before, int after)
        {
            return before == after
                ? null
                : "SECURITY: python sandbox: run-in-flight depth changed across the run (before=" +
                  before.ToString(CultureInfo.InvariantCulture) + ", after=" +
                  after.ToString(CultureInfo.InvariantCulture) + ")";
        }

        /// <summary>Every key the kernel writes (or removes) in <see cref="Merge"/>; a host key matching any of them in any case is dropped.</summary>
        private static readonly HashSet<string> KernelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tx_count", "txNames", "delta", "openedDocs", "kept", "deltaTruncated", "txNamesTruncated",
            "createdDocs", "createdDocsTruncated", "createdDocsIncomplete",
        };

        /// <summary>
        /// Writes the kernel's own keys onto <paramref name="host"/> and returns the serialised object:
        /// <c>tx_count</c>, <c>txNames</c> (distinct, at most <see cref="MaxTxNames"/>), <c>delta</c>
        /// (<c>{doc, added, modified, deleted}</c> per document, each id list capped at
        /// <see cref="MaxIdsPerList"/>), <c>openedDocs</c> (<c>{title, closed}</c>) and <c>kept</c>.
        /// Every host key that matches a kernel key under <see cref="StringComparer.OrdinalIgnoreCase"/> is removed
        /// first (so a host cannot forge <c>kept</c> as <c>Kept</c>). <c>deltaTruncated=true</c> is set when any
        /// list was cut and <c>txNamesTruncated=true</c> when names were cut (by this call or by the caller:
        /// <paramref name="txNamesTruncated"/>); both are absent otherwise. Null lists and null items are treated
        /// as empty/skipped. WP-1.11b: <c>createdDocs</c> (<c>{title, state}</c>, left open first, then kept, then closed, at most
        /// <see cref="MaxCreatedDocsReported"/>) is written only when at least one entry exists,
        /// <c>createdDocsTruncated=true</c> only when that list was cut and <c>createdDocsIncomplete=true</c> only
        /// when <paramref name="createdDocsIncomplete"/> is set.
        /// </summary>
        internal static string Merge(Dictionary<string, object?> host, int txCount, IList<string> txNames,
                                     IList<PyDocDelta> delta, IList<PyOpenedDoc> openedDocs, bool kept,
                                     bool txNamesTruncated = false, IList<PyCreatedDoc>? createdDocs = null,
                                     bool createdDocsIncomplete = false)
        {
            var target = host ?? new Dictionary<string, object?>();

            foreach (var key in new List<string>(target.Keys))
            {
                if (KernelKeys.Contains(key))
                {
                    target.Remove(key);
                }
            }

            var nameSet = new PyTxNameSet();
            if (txNames != null)
            {
                foreach (var name in txNames)
                {
                    nameSet.Add(name);
                }
            }

            var names = new List<object?>(nameSet.Names.Count);
            foreach (var name in nameSet.Names)
            {
                names.Add(name);
            }

            var namesTruncated = txNamesTruncated || nameSet.Truncated;

            var truncated = false;
            var docs = new List<object?>();
            if (delta != null)
            {
                foreach (var d in delta)
                {
                    if (d == null)
                    {
                        continue;
                    }

                    docs.Add(new Dictionary<string, object?>
                    {
                        ["doc"] = d.Title,
                        ["added"] = Capped(d.Added, ref truncated),
                        ["modified"] = Capped(d.Modified, ref truncated),
                        ["deleted"] = Capped(d.Deleted, ref truncated),
                    });
                }
            }

            var opened = new List<object?>();
            if (openedDocs != null)
            {
                foreach (var o in openedDocs)
                {
                    if (o == null)
                    {
                        continue;
                    }

                    opened.Add(new Dictionary<string, object?>
                    {
                        ["title"] = o.Title,
                        ["closed"] = o.Closed,
                    });
                }
            }

            target["tx_count"] = txCount;
            target["txNames"] = names;
            target["delta"] = docs;
            target["openedDocs"] = opened;
            target["kept"] = kept;
            if (truncated)
            {
                target["deltaTruncated"] = true;
            }

            if (namesTruncated)
            {
                target["txNamesTruncated"] = true;
            }

            // Report order (amendment A1, N4): left open (and any undefined state, which reports as leftOpen), then
            // kept, then closed, so a document that is still open is never cut by the cap.
            var created = new List<PyCreatedDoc>();
            if (createdDocs != null)
            {
                foreach (var c in createdDocs)
                {
                    if (c != null && c.State != PyCreatedState.Kept && c.State != PyCreatedState.Closed)
                    {
                        created.Add(c);
                    }
                }

                foreach (var c in createdDocs)
                {
                    if (c != null && c.State == PyCreatedState.Kept)
                    {
                        created.Add(c);
                    }
                }

                foreach (var c in createdDocs)
                {
                    if (c != null && c.State == PyCreatedState.Closed)
                    {
                        created.Add(c);
                    }
                }
            }

            if (created.Count > 0)
            {
                var reportCount = Math.Min(created.Count, MaxCreatedDocsReported);
                var report = new List<object?>(reportCount);
                for (var k = 0; k < reportCount; k++)
                {
                    report.Add(new Dictionary<string, object?>
                    {
                        ["title"] = created[k].Title,
                        ["state"] = StateWire(created[k].State),
                    });
                }

                target["createdDocs"] = report;
                if (created.Count > MaxCreatedDocsReported)
                {
                    target["createdDocsTruncated"] = true;
                }
            }

            if (createdDocsIncomplete)
            {
                target["createdDocsIncomplete"] = true;
            }

            return JsonCodec.Serialize(target);
        }

        private static List<object?> Capped(long[] ids, ref bool truncated)
        {
            var source = ids ?? Array.Empty<long>();
            var count = source.Length;
            if (count > MaxIdsPerList)
            {
                count = MaxIdsPerList;
                truncated = true;
            }

            var list = new List<object?>(count);
            for (var k = 0; k < count; k++)
            {
                list.Add(source[k]);
            }

            return list;
        }
    }
}
