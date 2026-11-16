using System;
using System.Collections.Generic;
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

        /// <summary><see cref="RailSnapshot.RestoreIfChanged"/> reported (and reverted) a rail change.</summary>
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

        /// <summary>A rail change was reverted.</summary>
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
    /// bracket had to revert anything. The request's <c>tx</c> and a host failure can only turn a Keep into a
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

        /// <summary>The one <c>tx</c> wire value that requests keeping the changes. Ordinal, exact.</summary>
        internal const string KeepValue = "keep";

        /// <summary>Longest op accepted by <see cref="IsSafeOp"/>.</summary>
        internal const int MaxOpLength = 64;

        /// <summary>
        /// Keep iff the request asked to keep, the gate was open at start AND at end, the open-epoch did not
        /// move, no rail had to be reverted and the host did not fail. Anything else rolls back.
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

        /// <summary>Every key the kernel writes (or removes) in <see cref="Merge"/>; a host key matching any of them in any case is dropped.</summary>
        private static readonly HashSet<string> KernelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tx_count", "txNames", "delta", "openedDocs", "kept", "deltaTruncated", "txNamesTruncated",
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
        /// as empty/skipped.
        /// </summary>
        internal static string Merge(Dictionary<string, object?> host, int txCount, IList<string> txNames,
                                     IList<PyDocDelta> delta, IList<PyOpenedDoc> openedDocs, bool kept,
                                     bool txNamesTruncated = false)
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
