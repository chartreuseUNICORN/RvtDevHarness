using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>String constants for <see cref="PendingChangeStore.State"/> (design §3/§7).</summary>
    public static class PendingChangeStates
    {
        /// <summary>Nothing has ever been previewed this session (or the last one was cleared/resolved and no new set exists).</summary>
        public const string None = "none";

        /// <summary>A previewed option (or several) is pending human Accept/Reject.</summary>
        public const string AwaitingHuman = "awaiting-human";

        /// <summary>The human accepted the shown option and the replay's change counts matched the preview.</summary>
        public const string Accepted = "accepted";

        /// <summary>The human accepted the shown option but the replay's change counts diverged from the preview.</summary>
        public const string AcceptedDiverged = "accepted-diverged";

        /// <summary>The human rejected the shown option.</summary>
        public const string Rejected = "rejected";

        /// <summary>The pending set was withdrawn (explicit clear, or superseded by a newer Replace).</summary>
        public const string Cleared = "cleared";

        /// <summary>The model changed outside the harness while a set was awaiting-human; the overlay no longer matches reality.</summary>
        public const string Stale = "stale";

        /// <summary>A tamper rail restored the gate/guard, so the pending set was discarded (design §3).</summary>
        public const string DiscardedTamper = "discarded-tamper";
    }

    /// <summary>
    /// One proposed change an agent previewed: the exact bytes to replay on Accept, plus everything the
    /// human-facing summary and the overlay need. Immutable once constructed.
    /// </summary>
    public sealed class PendingOption
    {
        /// <summary>Deterministic id: lowercase hex SHA-256 over length-prefixed <see cref="Bytes"/> and the UTF-8 <see cref="ClassName"/> (see <see cref="ComputeId"/>).</summary>
        public string Id { get; }

        /// <summary>Human-facing label for this option (e.g. "north wall" or the op name when none was given).</summary>
        public string Label { get; }

        /// <summary>The exact compiled assembly bytes to replay on Accept.</summary>
        public byte[] Bytes { get; }

        /// <summary>The matching PDB bytes, when available; null otherwise.</summary>
        public byte[]? PdbBytes { get; }

        /// <summary>Fully-qualified name of the preview-marked type inside <see cref="Bytes"/>.</summary>
        public string ClassName { get; }

        /// <summary>Build stamp read from the assembly's metadata; null when unreadable.</summary>
        public string? Stamp { get; }

        /// <summary>Human- and wire-facing summary of the change (primitives/strings/lists/nested dictionaries only).</summary>
        public Dictionary<string, object?> Summary { get; }

        /// <summary>The overlay geometry for this option; null when nothing is drawable.</summary>
        public PreviewMesh? Mesh { get; }

        /// <summary>Count of elements the dry run added.</summary>
        public long Added { get; }

        /// <summary>Count of elements the dry run modified.</summary>
        public long Modified { get; }

        /// <summary>Count of elements the dry run deleted.</summary>
        public long Deleted { get; }

        /// <summary>When this option was constructed (UTC).</summary>
        public DateTime CreatedUtc { get; }

        public PendingOption(
            string label,
            byte[] bytes,
            byte[]? pdbBytes,
            string className,
            string? stamp,
            Dictionary<string, object?> summary,
            PreviewMesh? mesh,
            long added,
            long modified,
            long deleted,
            DateTime createdUtc)
        {
            Label = label ?? string.Empty;
            Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
            PdbBytes = pdbBytes;
            ClassName = className ?? string.Empty;
            Stamp = stamp;
            Summary = summary ?? new Dictionary<string, object?>();
            Mesh = mesh;
            Added = added;
            Modified = modified;
            Deleted = deleted;
            CreatedUtc = createdUtc;
            Id = ComputeId(Bytes, ClassName);
        }

        /// <summary>
        /// Deterministic id for a would-be option: lowercase hex SHA-256 over an UNAMBIGUOUS framing of
        /// <paramref name="bytes"/> and the UTF-8 encoding of <paramref name="className"/> — each field is
        /// preceded by its length as 8 little-endian bytes. The framing is load-bearing, not tidiness: a
        /// bare concatenation makes the id the human accepted a function of the boundary as much as the
        /// content (<c>{0x41,0x42} + "C"</c> and <c>{0x41} + "BC"</c> hash identically), so two different
        /// (bytes, class) pairs could share one change-set id. Never throws for well-formed inputs;
        /// deterministic across calls for the same inputs.
        /// </summary>
        public static string ComputeId(byte[] bytes, string className)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            className ??= string.Empty;

            using (var sha256 = SHA256.Create())
            {
                var classBytes = Encoding.UTF8.GetBytes(className);
                var combined = new byte[8 + bytes.Length + 8 + classBytes.Length];
                var offset = 0;

                WriteLength(combined, ref offset, bytes.Length);
                Buffer.BlockCopy(bytes, 0, combined, offset, bytes.Length);
                offset += bytes.Length;

                WriteLength(combined, ref offset, classBytes.Length);
                Buffer.BlockCopy(classBytes, 0, combined, offset, classBytes.Length);

                var hash = sha256.ComputeHash(combined);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                }

                return sb.ToString();
            }
        }

        /// <summary>Writes <paramref name="length"/> as 8 little-endian bytes and advances <paramref name="offset"/>.</summary>
        private static void WriteLength(byte[] buffer, ref int offset, int length)
        {
            var value = (ulong)length;
            for (var i = 0; i < 8; i++)
            {
                buffer[offset + i] = (byte)(value >> (i * 8));
            }

            offset += 8;
        }
    }

    /// <summary>Record of the most recently resolved pending set, kept after <see cref="PendingChangeStore.Options"/> is emptied.</summary>
    public sealed class ResolvedChange
    {
        public string Id { get; }
        public string Label { get; }
        public string State { get; }
        public string? Divergence { get; }
        public DateTime ResolvedUtc { get; }

        public ResolvedChange(string id, string label, string state, string? divergence, DateTime resolvedUtc)
        {
            Id = id ?? string.Empty;
            Label = label ?? string.Empty;
            State = state ?? string.Empty;
            Divergence = divergence;
            ResolvedUtc = resolvedUtc;
        }
    }

    /// <summary>
    /// The kernel-owned state machine for pending previewed changes (design §3/§7). Thread-safe: read by
    /// ping on transport threads, mutated by preview runs and ribbon commands on the UI thread. All
    /// members operate under one lock; every transition logs one line via <see cref="ShimLog"/>, but a
    /// logging failure must never make a transition throw. Revit-free (link-compiled into the unit tests).
    /// </summary>
    public sealed class PendingChangeStore
    {
        private readonly object _lock = new object();
        private readonly List<PendingOption> _options = new List<PendingOption>();
        private string _state = PendingChangeStates.None;
        private int _selectedIndex = -1;
        private DateTime? _createdUtc;
        private ResolvedChange? _lastResolved;

        /// <summary>Current state; one of <see cref="PendingChangeStates"/>. Starts <see cref="PendingChangeStates.None"/>.</summary>
        public string State
        {
            get { lock (_lock) { return _state; } }
        }

        /// <summary>Snapshot copy of the currently pending options; empty when none are pending.</summary>
        public IReadOnlyList<PendingOption> Options
        {
            get { lock (_lock) { return _options.ToArray(); } }
        }

        /// <summary>Index of the currently shown option within <see cref="Options"/>; -1 when empty.</summary>
        public int SelectedIndex
        {
            get { lock (_lock) { return _selectedIndex; } }
        }

        /// <summary>The currently selected option; null when none is selected.</summary>
        public PendingOption? Selected
        {
            get
            {
                lock (_lock)
                {
                    return SelectedUnsafe();
                }
            }
        }

        /// <summary>Number of options currently pending.</summary>
        public int OptionCount
        {
            get { lock (_lock) { return _options.Count; } }
        }

        /// <summary>When the current pending set was created; null when nothing is pending.</summary>
        public DateTime? CreatedUtc
        {
            get { lock (_lock) { return _createdUtc; } }
        }

        /// <summary>The most recently resolved change; null until something resolves.</summary>
        public ResolvedChange? LastResolved
        {
            get { lock (_lock) { return _lastResolved; } }
        }

        private PendingOption? SelectedUnsafe()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _options.Count)
            {
                return null;
            }

            return _options[_selectedIndex];
        }

        /// <summary>
        /// Discards any existing pending set (if it was awaiting-human, records it in
        /// <see cref="LastResolved"/> with state "cleared" — a newer proposal superseded it) and starts a
        /// new set containing only <paramref name="option"/>. Returns the option's index (always 0).
        /// </summary>
        public int Replace(PendingOption option)
        {
            if (option == null)
            {
                throw new ArgumentNullException(nameof(option));
            }

            lock (_lock)
            {
                if (string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    RecordResolvedUnsafe(PendingChangeStates.Cleared, null);
                }

                _options.Clear();
                _options.Add(option);
                _selectedIndex = 0;
                _state = PendingChangeStates.AwaitingHuman;
                _createdUtc = option.CreatedUtc;

                SafeLog($"Pending change replaced: option '{option.Label}' ({option.Id}) now awaiting human review.");
                return 0;
            }
        }

        /// <summary>
        /// Adds <paramref name="option"/> to the pending set when it is awaiting-human (the currently
        /// selected option is unchanged); otherwise behaves exactly like <see cref="Replace"/>. Returns
        /// the option's index within <see cref="Options"/>.
        /// </summary>
        public int Append(PendingOption option)
        {
            if (option == null)
            {
                throw new ArgumentNullException(nameof(option));
            }

            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    // Not currently awaiting-human: append behaves as a fresh Replace.
                }
                else
                {
                    _options.Add(option);
                    SafeLog($"Pending change appended: option '{option.Label}' ({option.Id}), {_options.Count} option(s) now awaiting human review.");
                    return _options.Count - 1;
                }
            }

            return Replace(option);
        }

        /// <summary>Cycles <see cref="SelectedIndex"/> forward with wrap-around. False (no change) when fewer than 2 options or not awaiting-human.</summary>
        public bool Next()
        {
            lock (_lock)
            {
                if (!CanCycleUnsafe())
                {
                    return false;
                }

                _selectedIndex = (_selectedIndex + 1) % _options.Count;
                SafeLog($"Pending change: cycled to option index {_selectedIndex}.");
                return true;
            }
        }

        /// <summary>Cycles <see cref="SelectedIndex"/> backward with wrap-around. False (no change) when fewer than 2 options or not awaiting-human.</summary>
        public bool Prev()
        {
            lock (_lock)
            {
                if (!CanCycleUnsafe())
                {
                    return false;
                }

                _selectedIndex = (_selectedIndex - 1 + _options.Count) % _options.Count;
                SafeLog($"Pending change: cycled to option index {_selectedIndex}.");
                return true;
            }
        }

        private bool CanCycleUnsafe()
        {
            return string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal)
                && _options.Count >= 2;
        }

        /// <summary>Selects the option at <paramref name="index"/> directly. False when out of range or not awaiting-human.</summary>
        public bool TrySelect(int index)
        {
            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    return false;
                }

                if (index < 0 || index >= _options.Count)
                {
                    return false;
                }

                _selectedIndex = index;
                SafeLog($"Pending change: selected option index {_selectedIndex}.");
                return true;
            }
        }

        /// <summary>
        /// True only when the store is awaiting-human and a selected option exists; hands back that
        /// option WITHOUT changing state — the caller (ribbon Accept) resolves it afterwards via
        /// <see cref="Resolve"/>.
        /// </summary>
        public bool TryBeginAccept(out PendingOption? option)
        {
            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    option = null;
                    return false;
                }

                var selected = SelectedUnsafe();
                if (selected == null)
                {
                    option = null;
                    return false;
                }

                option = selected;
                return true;
            }
        }

        /// <summary>
        /// Resolves the pending set: records <see cref="LastResolved"/> from the SELECTED option, sets
        /// <see cref="State"/> to <paramref name="state"/>, and clears <see cref="Options"/> /
        /// <see cref="SelectedIndex"/>. <paramref name="state"/> must be one of Accepted,
        /// AcceptedDiverged, Rejected or Cleared; anything else throws <see cref="ArgumentException"/>.
        /// </summary>
        public void Resolve(string state, string? divergence)
        {
            if (!IsResolveState(state))
            {
                throw new ArgumentException($"'{state}' is not a valid Resolve state.", nameof(state));
            }

            lock (_lock)
            {
                RecordResolvedUnsafe(state, divergence);
                SafeLog($"Pending change resolved: {state}.");
            }
        }

        private static bool IsResolveState(string state)
        {
            return string.Equals(state, PendingChangeStates.Accepted, StringComparison.Ordinal)
                || string.Equals(state, PendingChangeStates.AcceptedDiverged, StringComparison.Ordinal)
                || string.Equals(state, PendingChangeStates.Rejected, StringComparison.Ordinal)
                || string.Equals(state, PendingChangeStates.Cleared, StringComparison.Ordinal);
        }

        /// <summary>Must be called while holding <see cref="_lock"/>.</summary>
        private void RecordResolvedUnsafe(string state, string? divergence)
        {
            var selected = SelectedUnsafe();
            if (selected != null)
            {
                _lastResolved = new ResolvedChange(selected.Id, selected.Label, state, divergence, DateTime.UtcNow);
            }

            _options.Clear();
            _selectedIndex = -1;
            _state = state;
            _createdUtc = null;
        }

        /// <summary>Like <see cref="Resolve"/> with <see cref="PendingChangeStates.Stale"/>, but only when currently awaiting-human; a no-op otherwise.</summary>
        public void MarkStale()
        {
            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    return;
                }

                RecordResolvedUnsafe(PendingChangeStates.Stale, null);
                SafeLog("Pending change marked stale: the model changed outside the harness.");
            }
        }

        /// <summary>Like <see cref="Resolve"/> with <see cref="PendingChangeStates.DiscardedTamper"/>, but only when currently awaiting-human; a no-op otherwise.</summary>
        public void MarkTamper()
        {
            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    return;
                }

                RecordResolvedUnsafe(PendingChangeStates.DiscardedTamper, null);
                SafeLog("Pending change discarded: a tamper rail restored the gate/guard.");
            }
        }

        /// <summary>If awaiting-human, resolves as Cleared and returns true; otherwise returns false without changing anything.</summary>
        public bool Clear()
        {
            lock (_lock)
            {
                if (!string.Equals(_state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    return false;
                }

                RecordResolvedUnsafe(PendingChangeStates.Cleared, null);
                SafeLog("Pending change cleared.");
                return true;
            }
        }

        /// <summary>
        /// A fresh dictionary of primitives/strings/lists/nested dictionaries only, for the ping wire
        /// response — NEVER the byte arrays or the mesh. Integers are <c>long</c> (JsonCodec convention).
        /// </summary>
        public Dictionary<string, object?> Describe()
        {
            lock (_lock)
            {
                var ageSeconds = _createdUtc.HasValue
                    ? (long)Math.Max(0, (DateTime.UtcNow - _createdUtc.Value).TotalSeconds)
                    : 0L;

                var options = new List<Dictionary<string, object?>>();
                foreach (var option in _options)
                {
                    options.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = option.Id,
                        ["label"] = option.Label,
                        ["added"] = option.Added,
                        ["modified"] = option.Modified,
                        ["deleted"] = option.Deleted,
                        ["triangles"] = (long)(option.Mesh?.TriangleCount ?? 0),
                        ["overlay"] = option.Mesh?.OverlayMode ?? "none",
                    });
                }

                Dictionary<string, object?>? lastResolved = null;
                if (_lastResolved != null)
                {
                    lastResolved = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = _lastResolved.Id,
                        ["label"] = _lastResolved.Label,
                        ["state"] = _lastResolved.State,
                        ["divergence"] = _lastResolved.Divergence,
                        ["resolvedUtc"] = _lastResolved.ResolvedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    };
                }

                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["state"] = _state,
                    ["selectedIndex"] = (long)_selectedIndex,
                    ["optionCount"] = (long)_options.Count,
                    ["ageSeconds"] = ageSeconds,
                    ["options"] = options,
                    ["lastResolved"] = lastResolved,
                };
            }
        }

        /// <summary>Resets all state to the fresh-store default. Test-only.</summary>
        internal void ResetForTests()
        {
            lock (_lock)
            {
                _options.Clear();
                _selectedIndex = -1;
                _state = PendingChangeStates.None;
                _createdUtc = null;
                _lastResolved = null;
            }
        }

        private static void SafeLog(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch
            {
                // A state transition must never fail because logging failed.
            }
        }
    }

    /// <summary>Process-wide singleton holder, same shape as <c>RibbonState</c>/<c>McpServerState</c>.</summary>
    public static class PendingChangeState
    {
        /// <summary>The one pending-change store for this Revit session.</summary>
        public static PendingChangeStore Store { get; } = new PendingChangeStore();
    }
}
