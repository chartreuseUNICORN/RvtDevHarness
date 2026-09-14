namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Holds the one <see cref="McpServerLauncher"/> built at startup, so the ribbon's
    /// <see cref="ToggleMcpServerCommand"/> (a separate, manifest-loaded <c>IExternalCommand</c> instance
    /// per click) and <see cref="RibbonState.Refresh"/> can reach it. Same shape and same reason as
    /// <see cref="RibbonState"/>'s button holders.
    ///
    /// SECURITY: this is a static held INSIDE the never-reloadable shim and read only from ribbon code.
    /// No transport, no dispatcher and no hot-loaded core sees this type — the kernel's surface to the
    /// core is <c>KernelServices</c>, which does not expose it — so there is no protocol path to the
    /// launcher. Null when the launcher could not be built (logged at startup); the button then reads
    /// "N/A" and does nothing.
    /// </summary>
    public static class McpServerState
    {
        /// <summary>The session's MCP launcher, or null when startup could not build one.</summary>
        public static McpServerLauncher? Launcher { get; set; }
    }
}
