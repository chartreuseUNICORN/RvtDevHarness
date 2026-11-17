using System;
using System.Text;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Kernel-owned, in-memory holder of the ONE registered Python host: the dispatch delegate pyRevit /
    /// Python handed to <see cref="PythonBridge.RegisterPythonHost"/> and the identity it asserted for itself
    /// (WP-1.5a, plan Phase 1 items 6 and 12). Lives in the kernel so it outlives core reloads; held by the
    /// single static on <see cref="PythonBridge"/>; never persisted.
    /// <para>
    /// The delegate belongs to Python. This registry NEVER invokes it (the caller of
    /// <see cref="Current"/> does, and reads it once per run so a registration that lands mid-run takes
    /// effect for the next run only). The identity is SELF-ASSERTED by whoever registers, so it is only ever
    /// stored and exposed sanitised and bounded (<see cref="TryParseIdentity"/>): it is evidence for a log
    /// line and a status field, never an authorisation input.
    /// </para>
    /// <para>
    /// Last registration wins: a replacement is never refused (a pyRevit Reload legitimately re-registers),
    /// but <see cref="PythonBridge"/> logs every replacement as SECURITY via <see cref="ReplacementLine"/>.
    /// </para>
    /// Revit-free and ShimLog-free (link-compiled into the unit tests).
    /// </summary>
    internal sealed class PythonHostRegistry
    {
        /// <summary>Upper bound for <see cref="PythonHostIdentity.Engine"/>.</summary>
        internal const int MaxEngineLength = 64;

        /// <summary>Upper bound for <see cref="PythonHostIdentity.ExtensionPath"/> (classic MAX_PATH).</summary>
        internal const int MaxExtensionPathLength = 260;

        /// <summary>
        /// One accepted registration. Immutable once built: the identity fields are copied into private
        /// readonly fields at construction, and <see cref="Identity"/> returns a fresh copy; mutating it changes
        /// nothing stored (WP-1.5a F1).
        /// </summary>
        internal sealed class Registration
        {
            private readonly string _engine;
            private readonly string _extensionPath;
            private readonly DateTime _registeredAtUtc;

            internal Registration(Func<string, string, string, string> dispatch, PythonHostIdentity identity, long generation)
            {
                Dispatch = dispatch;
                _engine = identity.Engine ?? "";
                _extensionPath = identity.ExtensionPath ?? "";
                _registeredAtUtc = identity.RegisteredAtUtc;
                Generation = generation;
            }

            /// <summary>(op, requestJson, runId) -> response JSON. Owned by Python; never invoked here.</summary>
            internal Func<string, string, string, string> Dispatch { get; }

            /// <summary>
            /// The sanitised, bounded, self-asserted identity. Identity returns a fresh copy; mutating it changes
            /// nothing stored.
            /// </summary>
            internal PythonHostIdentity Identity => new PythonHostIdentity
            {
                Engine = _engine,
                ExtensionPath = _extensionPath,
                RegisteredAtUtc = _registeredAtUtc,
            };

            /// <summary>1, 2, 3... per accepted registration in this registry; never reused, never reset.</summary>
            internal long Generation { get; }
        }

        /// <summary>Outcome of <see cref="Register"/>.</summary>
        internal readonly struct RegisterResult
        {
            internal RegisterResult(bool accepted, Registration? previous, Registration? current, bool sameIdentity)
            {
                Accepted = accepted;
                Previous = previous;
                Current = current;
                SameIdentity = sameIdentity;
            }

            /// <summary>False when the delegate was null or the identity was empty; the registry is then unchanged.</summary>
            internal bool Accepted { get; }

            /// <summary>The registration this one replaced; null on a first registration or a refusal.</summary>
            internal Registration? Previous { get; }

            /// <summary>The registration now held; null on a refusal.</summary>
            internal Registration? Current { get; }

            /// <summary>True only when <see cref="Previous"/> exists and both identity fields are ordinally equal.</summary>
            internal bool SameIdentity { get; }
        }

        // Serialises Register/Clear so Previous and Generation are exact under concurrent callers (a
        // replacement line can never read "generation 3 -> 3" or name the wrong predecessor). Current is
        // read lock-free; the field is only ever written through Interlocked.Exchange inside this lock.
        private readonly object _sync = new object();
        private Registration? _current;
        private long _lastGeneration;

        /// <summary>An empty registry. In-memory only; resolves to no file or user location.</summary>
        internal PythonHostRegistry()
        {
        }

        /// <summary>The registration in force right now, or null. A single volatile read.</summary>
        internal Registration? Current => Volatile.Read(ref _current);

        /// <summary>
        /// Registers <paramref name="dispatch"/> under <paramref name="identity"/> (see
        /// <see cref="TryParseIdentity"/> for the one accepted format). Refused, registry unchanged, when the
        /// delegate is null or the identity sanitises to nothing. Otherwise LAST REGISTRATION WINS.
        /// <paramref name="nowUtc"/> is the caller's (kernel's) clock, never the host's.
        /// </summary>
        internal RegisterResult Register(Func<string, string, string, string>? dispatch, string? identity, DateTime nowUtc)
        {
            if (dispatch == null || !TryParseIdentity(identity, nowUtc, out var parsed))
            {
                return new RegisterResult(false, null, null, false);
            }

            lock (_sync)
            {
                var next = new Registration(dispatch, parsed, _lastGeneration + 1);
                _lastGeneration = next.Generation;
                var previous = Interlocked.Exchange(ref _current, next);
                var same = previous != null &&
                           string.Equals(previous.Identity.Engine, next.Identity.Engine, StringComparison.Ordinal) &&
                           string.Equals(previous.Identity.ExtensionPath, next.Identity.ExtensionPath, StringComparison.Ordinal);
                return new RegisterResult(true, previous, next, same);
            }
        }

        /// <summary>Drops the registration. True when something was registered.</summary>
        internal bool Clear()
        {
            lock (_sync)
            {
                return Interlocked.Exchange(ref _current, null) != null;
            }
        }

        /// <summary>
        /// Compare-and-clear: drops the registration ONLY when the slot still holds exactly
        /// <paramref name="expected"/> (reference comparison). False, slot unchanged, when
        /// <paramref name="expected"/> is null or another registration is in force (WP-1.5a F4).
        /// </summary>
        internal bool ClearIf(Registration? expected)
        {
            lock (_sync)
            {
                if (expected == null || !ReferenceEquals(_current, expected))
                {
                    return false;
                }

                Interlocked.Exchange(ref _current, null);
                return true;
            }
        }

        /// <summary>
        /// Compare-and-swap: puts <paramref name="replacement"/> (null = clear) in the slot ONLY when it still
        /// holds exactly <paramref name="expected"/> (reference comparison; null expects an empty slot). False,
        /// slot unchanged, otherwise. Never touches the generation counter: generations stay unique and are
        /// never reused, so a restored registration keeps its own number and the next one gets a fresh one.
        /// </summary>
        internal bool ReplaceIf(Registration? expected, Registration? replacement)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_current, expected))
                {
                    return false;
                }

                Interlocked.Exchange(ref _current, replacement);
                return true;
            }
        }

        /// <summary>
        /// The SECURITY line for a FIRST registration (WP-1.5c F2): the identity is self-asserted, so even the
        /// first registrant is logged where an operator filtering for SECURITY sees it. Built only from the
        /// registration's sanitised fields, so it is always exactly one log line.
        /// </summary>
        internal static string FirstRegistrationLine(Registration current)
        {
            // Re-sanitised here as well as at store time: the stored fields are private but reachable by
            // NonPublic reflection, and a log line must never trust them (WP-1.13, 1.9b N1).
            var identity = current.Identity;
            var engine = Sanitize(identity.Engine, MaxEngineLength);
            var path = Sanitize(identity.ExtensionPath, MaxExtensionPathLength);
            return "SECURITY: Python host registered (generation " + current.Generation + "): '" +
                   engine + "|" + path + "'; the identity is self-asserted.";
        }

        /// <summary>
        /// THE identity convention (Phase 2 <c>pyhost.register()</c> must follow it):
        /// <c>"&lt;engine&gt;|&lt;extensionPath&gt;"</c>, split at the FIRST <c>'|'</c>; with no <c>'|'</c> the
        /// engine is <c>""</c> and the whole string is the extension path. Each field is
        /// <see cref="Sanitize"/>d (engine to <see cref="MaxEngineLength"/>, path to
        /// <see cref="MaxExtensionPathLength"/>). Returns false when nothing is left in either field (null,
        /// empty, whitespace, or a bare separator). <see cref="PythonHostIdentity.RegisteredAtUtc"/> is
        /// <paramref name="nowUtc"/>, so the host cannot choose its own time. On false,
        /// <paramref name="identity"/> is an empty (non-null) identity that must not be used.
        /// </summary>
        internal static bool TryParseIdentity(string? raw, DateTime nowUtc, out PythonHostIdentity identity)
        {
            var source = raw ?? string.Empty;
            var bar = source.IndexOf('|');
            var engine = bar < 0 ? string.Empty : Sanitize(source.Substring(0, bar), MaxEngineLength);
            var path = Sanitize(bar < 0 ? source : source.Substring(bar + 1), MaxExtensionPathLength);

            if (engine.Length == 0 && path.Length == 0)
            {
                identity = new PythonHostIdentity();
                return false;
            }

            identity = new PythonHostIdentity
            {
                Engine = engine,
                ExtensionPath = path,
                RegisteredAtUtc = nowUtc,
            };
            return true;
        }

        /// <summary>
        /// Makes a self-asserted string safe to store and log on one line: null becomes <c>""</c>; trimmed;
        /// truncated to <paramref name="maxLength"/> (re-trimmed at the cut); every C0 control (below U+0020),
        /// U+007F, every C1 control (U+0080-U+009F), U+2028, U+2029 and the bidi controls (U+200E, U+200F,
        /// U+202A-U+202E, U+2066-U+2069) becomes <c>'_'</c>. Ordinal, no culture, no regex. Idempotent (mapped
        /// chars are not whitespace, so a leading or trailing one becomes <c>'_'</c> rather than being trimmed).
        /// </summary>
        internal static string Sanitize(string? value, int maxLength)
        {
            if (value == null || maxLength <= 0)
            {
                return string.Empty;
            }

            var text = value.Trim();
            if (text.Length > maxLength)
            {
                // Re-trim at the cut so a second pass cannot shorten the result again (idempotence).
                text = text.Substring(0, maxLength).TrimEnd();
            }

            StringBuilder? mapped = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (IsUnsafeChar(c))
                {
                    mapped ??= new StringBuilder(text);
                    mapped[i] = '_';
                }
            }

            return mapped == null ? text : mapped.ToString();
        }

        private static bool IsUnsafeChar(char c)
        {
            return c < 0x20 || c == 0x7F ||
                   (c >= 0x80 && c <= 0x9F) ||
                   c == 0x2028 || c == 0x2029 ||
                   c == 0x200E || c == 0x200F ||
                   (c >= 0x202A && c <= 0x202E) ||
                   (c >= 0x2066 && c <= 0x2069);
        }

        /// <summary>
        /// The SECURITY line for a replacement (plan: every replacement is logged SECURITY). Built only from
        /// sanitised identity fields (re-sanitised here, see <see cref="FirstRegistrationLine"/>), so it is
        /// always exactly one log line. The wording distinguishes a repeated identity (self-asserted, never
        /// proof) from a different one.
        /// </summary>
        internal static string ReplacementLine(Registration previous, Registration next, bool sameIdentity)
        {
            var was = previous.Identity;
            var now = next.Identity;
            return "SECURITY: Python host REPLACED (generation " + previous.Generation + " -> " + next.Generation +
                   "): was '" + Sanitize(was.Engine, MaxEngineLength) + "|" + Sanitize(was.ExtensionPath, MaxExtensionPathLength) +
                   "', now '" + Sanitize(now.Engine, MaxEngineLength) + "|" + Sanitize(now.ExtensionPath, MaxExtensionPathLength) + "'; " +
                   (sameIdentity
                       ? "same identity (the identity is self-asserted: this is not proof that the same extension registered)."
                       : "DIFFERENT identity - an extension other than the previous host registered itself.");
        }
    }
}
