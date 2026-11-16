namespace RvtDevHarness.Mcp
{
    /// <summary>Pure helpers for the envelope CliToolRunner.ToCallToolResult builds. No I/O, no SDK types.</summary>
    public static class HarnessToolResult
    {
        /// <summary>The ExitCodes constant name for a code, or "Unknown" for anything outside 0-11.</summary>
        public static string ExitNameFor(int exitCode) => exitCode switch
        {
            RvtDevHarness.Protocol.ExitCodes.Ok => nameof(RvtDevHarness.Protocol.ExitCodes.Ok),
            RvtDevHarness.Protocol.ExitCodes.Failure => nameof(RvtDevHarness.Protocol.ExitCodes.Failure),
            RvtDevHarness.Protocol.ExitCodes.NoRevit => nameof(RvtDevHarness.Protocol.ExitCodes.NoRevit),
            RvtDevHarness.Protocol.ExitCodes.NoShimPipe => nameof(RvtDevHarness.Protocol.ExitCodes.NoShimPipe),
            RvtDevHarness.Protocol.ExitCodes.ShimStale => nameof(RvtDevHarness.Protocol.ExitCodes.ShimStale),
            RvtDevHarness.Protocol.ExitCodes.BusyOrTimeout => nameof(RvtDevHarness.Protocol.ExitCodes.BusyOrTimeout),
            RvtDevHarness.Protocol.ExitCodes.StaleImplLoad => nameof(RvtDevHarness.Protocol.ExitCodes.StaleImplLoad),
            RvtDevHarness.Protocol.ExitCodes.UsageOrConfig => nameof(RvtDevHarness.Protocol.ExitCodes.UsageOrConfig),
            RvtDevHarness.Protocol.ExitCodes.GateClosed => nameof(RvtDevHarness.Protocol.ExitCodes.GateClosed),
            RvtDevHarness.Protocol.ExitCodes.CoreContractMismatch => nameof(RvtDevHarness.Protocol.ExitCodes.CoreContractMismatch),
            RvtDevHarness.Protocol.ExitCodes.Unauthorized => nameof(RvtDevHarness.Protocol.ExitCodes.Unauthorized),
            RvtDevHarness.Protocol.ExitCodes.PyHostUnavailable => nameof(RvtDevHarness.Protocol.ExitCodes.PyHostUnavailable),
            _ => "Unknown",
        };

        /// <summary>
        /// Caps <paramref name="s"/> to at most <paramref name="maxBytes"/> UTF-8 bytes, cutting on a char
        /// boundary (binary search on char count): the returned prefix never ends on a lone high surrogate
        /// (checked explicitly after the search; <c>GetByteCount</c> counts a lone surrogate as 3 bytes, so
        /// the search alone can land on one). Returns the original string unchanged with truncated=false
        /// when it already fits.
        /// </summary>
        public static (string Text, bool Truncated) CapUtf8(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s) || System.Text.Encoding.UTF8.GetByteCount(s) <= maxBytes)
            {
                return (s ?? string.Empty, false);
            }

            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (System.Text.Encoding.UTF8.GetByteCount(s, 0, mid) <= maxBytes) lo = mid; else hi = mid - 1;
            }
            if (lo > 0 && char.IsHighSurrogate(s[lo - 1])) lo--;
            return (s.Substring(0, lo), true);
        }

        /// <summary>
        /// The last <paramref name="maxChars"/> characters of <paramref name="s"/>, or all of it; never
        /// starts on a lone low surrogate. <paramref name="maxChars"/> &lt;= 0 returns an empty string.
        /// </summary>
        public static string Tail(string s, int maxChars)
        {
            if (maxChars <= 0) return string.Empty;
            if (string.IsNullOrEmpty(s) || s.Length <= maxChars) return s ?? string.Empty;

            var start = s.Length - maxChars;
            if (start > 0 && char.IsLowSurrogate(s[start])) start++;
            return s.Substring(start);
        }
    }
}
