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
        /// Writes the kernel's own keys onto <paramref name="host"/>, OVERWRITING any same-named host key (so a
        /// host cannot forge <c>kept</c>), and returns the serialised object: <c>tx_count</c>, <c>txNames</c>,
        /// <c>delta</c> (<c>{doc, added, modified, deleted}</c> per document, each id list capped at
        /// <see cref="MaxIdsPerList"/>), <c>openedDocs</c> (<c>{title, closed}</c>) and <c>kept</c>.
        /// <c>deltaTruncated=true</c> is set when any list was cut and removed otherwise (it is a kernel key too).
        /// Null lists and null items are treated as empty/skipped.
        /// </summary>
        internal static string Merge(Dictionary<string, object?> host, int txCount, IList<string> txNames,
                                     IList<PyDocDelta> delta, IList<PyOpenedDoc> openedDocs, bool kept)
        {
            var target = host ?? new Dictionary<string, object?>();

            var names = new List<object?>();
            if (txNames != null)
            {
                foreach (var name in txNames)
                {
                    if (name != null)
                    {
                        names.Add(name);
                    }
                }
            }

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
            else
            {
                target.Remove("deltaTruncated");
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
