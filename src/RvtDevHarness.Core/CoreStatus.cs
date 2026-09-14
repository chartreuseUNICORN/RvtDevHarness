using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The core's small mutable status holder, surfaced through <see cref="IHarnessCore.DescribeStatus"/>
    /// and copied by the kernel into ping's nested "coreStatus".
    ///
    /// <see cref="Describe"/> returns a FRESH dictionary on every call and puts only primitives in it.
    /// That is a pinning rule, not tidiness (design §19): the kernel reads this bag from a long-lived
    /// ping path, and on net8 any object of the core's collectible load context that the kernel retained
    /// would pin that context across a swap, keeping stale code alive.
    /// </summary>
    internal sealed class CoreStatus
    {
        /// <summary>The core's own version, independent of the contract version. Bump by hand.</summary>
        internal const string CoreVersion = "0.1.0";

        private long _requestsHandled;
        private string _lastOp = string.Empty;
        private DateTime _startedUtc;

        /// <summary>Records the moment <see cref="HarnessCore.Start"/> ran.</summary>
        internal void MarkStarted(DateTime startedUtc)
        {
            _startedUtc = startedUtc;
        }

        /// <summary>
        /// Counts one handled request and records its op. Called from TRANSPORT threads, so the counter
        /// is interlocked and the op is a volatile write of an immutable string.
        /// </summary>
        internal void RecordRequest(string op)
        {
            Interlocked.Increment(ref _requestsHandled);
            Volatile.Write(ref _lastOp, op ?? string.Empty);
        }

        /// <summary>Requests routed so far, for tests and diagnostics.</summary>
        internal long RequestsHandled => Interlocked.Read(ref _requestsHandled);

        /// <summary>A new dictionary of primitives every call. Never throws.</summary>
        internal IDictionary<string, object?> Describe()
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["coreVersion"] = CoreVersion,
                ["startedUtc"] = _startedUtc == default(DateTime)
                    ? string.Empty
                    : _startedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["requestsHandled"] = Interlocked.Read(ref _requestsHandled),
                ["lastOp"] = Volatile.Read(ref _lastOp),
                ["contractVersion"] = (long)ProtocolConstants.ContractVersion,
            };
        }
    }
}
