using System;
using System.Reflection;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The pure binding decision behind <c>ProtocolBinder</c>: given an assembly name (full display name or
    /// bare simple name), return the ONE assembly the harness is willing to hand to a hot-loaded assembly —
    /// the shim's already-loaded <c>RvtDevHarness.Protocol</c> — and <c>null</c> for everything else.
    ///
    /// Why this exists (design §7/§8, §12): on net48 an <see cref="Assembly.LoadFile(string)"/>'d assembly's
    /// references probe only the DEFAULT load context (Revit's install dir + the GAC). The harness ships
    /// <c>RvtDevHarness.Protocol.dll</c> in <c>%LOCALAPPDATA%\RvtDevHarness\shim\&lt;V&gt;\</c>, which is on
    /// neither probe path, so from a hot-loaded core it can bind ONLY through
    /// <c>AppDomain.AssemblyResolve</c>. Answering with the already-loaded copy (never a second
    /// <see cref="Assembly.LoadFile(string)"/>, which would mint a SECOND identity and break interface
    /// unification) is what lets the core's <c>IHarnessCore</c> be the kernel's <c>IHarnessCore</c>.
    ///
    /// <c>RvtDevHarness.Shim</c> is deliberately NOT resolvable here: nothing legitimate needs it, and
    /// resolving it would make the reflection attack documented in <c>RailSnapshot</c> materially easier.
    ///
    /// Deliberately Revit-free (<c>System.*</c> only) and free of <c>#if</c> so it can be link-compiled into
    /// the net8 unit-test project and tested there (the <see cref="LoaderNet48"/> link-compile pattern).
    /// Never throws: a malformed name is simply "not Protocol".
    /// </summary>
    public static class ProtocolBinderLogic
    {
        /// <summary>The one simple assembly name this binder will ever answer.</summary>
        public const string ProtocolSimpleName = "RvtDevHarness.Protocol";

        /// <summary>
        /// Returns the shim's already-loaded <c>RvtDevHarness.Protocol</c> assembly when
        /// <paramref name="assemblyFullOrSimpleName"/>'s SIMPLE name is exactly
        /// <see cref="ProtocolSimpleName"/> (ordinal, case-insensitive); <c>null</c> otherwise — including
        /// for <c>RvtDevHarness.Shim</c>, for near misses such as <c>RvtDevHarness.Protocol.Extra</c>, and
        /// for null/empty/malformed input.
        /// </summary>
        public static Assembly? Resolve(string? assemblyFullOrSimpleName)
        {
            var simpleName = TryGetSimpleName(assemblyFullOrSimpleName);
            if (simpleName == null)
            {
                return null;
            }

            return string.Equals(simpleName, ProtocolSimpleName, StringComparison.OrdinalIgnoreCase)
                ? typeof(RvtDevHarness.Protocol.ProtocolConstants).Assembly
                : null;
        }

        /// <summary>
        /// The simple name of <paramref name="name"/>: parsed out of a display name ("X, Version=...") when
        /// it looks like one, otherwise the trimmed input itself. Returns null for null/empty/unparseable.
        /// </summary>
        private static string? TryGetSimpleName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            var trimmed = name!.Trim();
            if (trimmed.IndexOf(',') < 0)
            {
                // Already a bare simple name (this is what the loaders hand us).
                return trimmed;
            }

            try
            {
                var parsed = new AssemblyName(trimmed).Name;
                return string.IsNullOrEmpty(parsed) ? null : parsed;
            }
            catch (Exception)
            {
                // Malformed display name: not Protocol, and never a throw out of a resolve handler.
                return null;
            }
        }
    }
}
