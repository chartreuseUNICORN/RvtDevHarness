namespace RvtDevHarness.Protocol
{
    /// <summary>Process exit codes shared by the CLI and its scripts.</summary>
    public static class ExitCodes
    {
        /// <summary>The requested operation completed successfully.</summary>
        public const int Ok = 0;

        /// <summary>Generic, otherwise-unclassified failure.</summary>
        public const int Failure = 1;

        /// <summary>No running Revit process could be found.</summary>
        public const int NoRevit = 2;

        /// <summary>Revit is running, but its harness pipe was not found (shim not loaded).</summary>
        public const int NoShimPipe = 3;

        /// <summary>The shim's session stamp is older than the current build; restart Revit.</summary>
        public const int ShimStale = 4;

        /// <summary>The pipe was busy, or the request timed out waiting for a response.</summary>
        public const int BusyOrTimeout = 5;

        /// <summary>The impl load succeeded but the freshness canary shows a stale (non-hot-reloaded) load.</summary>
        public const int StaleImplLoad = 6;

        /// <summary>Bad CLI usage or an invalid/missing hotreload.json configuration.</summary>
        public const int UsageOrConfig = 7;

        /// <summary>the transaction gate is closed; a human must open it on the RvtDevHarness ribbon</summary>
        public const int GateClosed = 8;

        /// <summary>the harness core was built against a different contract version than the installed shim; reinstall the shim</summary>
        public const int CoreContractMismatch = 9;

        /// <summary>the request's token was missing or wrong</summary>
        public const int Unauthorized = 10;

        /// <summary>no Python host is registered with the kernel</summary>
        public const int PyHostUnavailable = 11;
    }
}
