using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Fixed identity + version constants for the shim add-in. The <see cref="AddInId"/> is
    /// machine-wide and MUST NEVER CHANGE: a single shim install per Revit version serves every
    /// consumer repo, and two manifests declaring the same AddInId make Revit refuse to load it.
    /// </summary>
    public static class ShimConstants
    {
        /// <summary>Fixed, permanent AddInId for the shim manifest. Never change this.</summary>
        public const string AddInId = "09958eed-04f3-4ac0-b6fd-c938f818a1ba";

        /// <summary>Vendor id stamped into the manifest.</summary>
        public const string VendorId = "RVTH";

        /// <summary>Human-readable vendor description for the manifest.</summary>
        public const string VendorDescription = "RvtDevHarness developer hot-reload harness";

        /// <summary>Shim build version, reported in the session stamp and ping reply.</summary>
        public const string ShimVersion = "0.1.0";

        /// <summary>Pipe protocol version this shim speaks.</summary>
        public const int PipeProtocolVersion = ProtocolConstants.Version;
    }
}
