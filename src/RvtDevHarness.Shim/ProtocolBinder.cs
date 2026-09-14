#if !NET
using System;
using System.Reflection;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The SESSION-WIDE net48 <c>AppDomain.AssemblyResolve</c> handler that binds
    /// <c>RvtDevHarness.Protocol</c> for hot-loaded assemblies (design §7/§12). Registered once at shim
    /// startup and never unregistered for the life of the process; unlike the per-run
    /// <see cref="LoaderNet48"/> hook it is safe to leave hooked because its decision is a single
    /// hard-coded name and it never loads anything from disk — it hands back the assembly the shim
    /// already has (<see cref="ProtocolBinderLogic.Resolve"/>).
    ///
    /// net48 only: wrapped in <c>#if !NET</c> so the net8 shim build (Revit 2025+) sees an empty file —
    /// there the core's collectible ALC defers excluded names to the default context instead. The pure
    /// decision lives in <see cref="ProtocolBinderLogic"/>, which is <c>#if</c>-free and link-compiled
    /// into the net8 unit tests.
    ///
    /// Revit-free (<c>System.*</c> only); logging is an injected delegate rather than a direct
    /// <c>ShimLog</c> dependency, following <see cref="LoaderNet48"/>.
    /// </summary>
    public static class ProtocolBinder
    {
        private static readonly object Gate = new object();
        private static ResolveEventHandler? _handler;
        private static Action<string, Exception?>? _log;

        /// <summary>True while the session-wide handler is registered; observable for tests/diagnostics.</summary>
        public static bool IsRegistered
        {
            get { lock (Gate) { return _handler != null; } }
        }

        /// <summary>
        /// Registers the session-wide handler. Idempotent: a second call with the handler already
        /// registered does nothing (it does not stack a second handler).
        /// </summary>
        public static void Register(Action<string, Exception?>? log = null)
        {
            lock (Gate)
            {
                if (_handler != null)
                {
                    return;
                }

                _log = log;
                _handler = OnAssemblyResolve;
                AppDomain.CurrentDomain.AssemblyResolve += _handler;
                _log?.Invoke("ProtocolBinder: registered session-wide resolver for '" + ProtocolBinderLogic.ProtocolSimpleName + "'.", null);
            }
        }

        /// <summary>Unregisters the handler if registered. Idempotent. (Shutdown/test hygiene only.)</summary>
        public static void Unregister()
        {
            lock (Gate)
            {
                if (_handler == null)
                {
                    return;
                }

                AppDomain.CurrentDomain.AssemblyResolve -= _handler;
                _handler = null;
                _log?.Invoke("ProtocolBinder: unregistered session-wide resolver.", null);
                _log = null;
            }
        }

        private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            return ProtocolBinderLogic.Resolve(args?.Name);
        }
    }
}
#endif
