using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The manifest-loaded shim add-in. At startup it initializes logging, records a session stamp,
    /// probes whether an <see cref="ExternalCommandData"/> can be reflection-constructed on this
    /// Revit version, and starts the ping-only pipe server. No ribbon UI in this build (the
    /// "Re-run last" button arrives with the execute path in a later step).
    /// </summary>
    public class ShimApp : IExternalApplication
    {
        private PipeServer? _pipeServer;
        private HttpServer? _httpServer;
        private RequestDispatcher? _dispatcher;
        private HarnessEventHandler? _eventHandler;
        private ExternalEvent? _externalEvent;
        private KernelServices? _kernel;
        private CoreHost? _coreHost;

        // The saved stamp instance, kept so the MCP launcher can publish/clear its port in the same
        // record (rather than writing a second, competing stamp for this pid).
        private SessionStamp? _stamp;
        private int _pid;

        // The per-session bearer secret (null when it could not be published: fail closed, no HTTP
        // listener and no pipe). Never logged, never in the stamp; its token file is deleted at shutdown.
        private SessionSecret? _secret;

        // Captured once at startup and read by BuildPing on pipe/HTTP worker threads. Immutable after
        // OnStartup; the mutable parts of a ping (gate, guard, port) are read live in BuildPing.
        private string _revitVersion = string.Empty;
        private string _shimHash = string.Empty;
        private bool _canConstructCommandData;

        // 0 until PythonBridge.MarkLive has been called; process-wide, never reset (WP-1.5a carry-forward C4).
        private static int _pythonBridgeMarked;

        // startup.json mcpAutoStart: the ControlledApplication the ApplicationInitialized handler was subscribed on
        // (null when it was not), so OnShutdown unsubscribes from the same instance; and a once-only latch, so the
        // handler starts the server at most once even if Revit raised the event twice.
        private Autodesk.Revit.ApplicationServices.ControlledApplication? _mcpAutoStartApp;
        private int _mcpAutoStartFired;

        public Result OnStartup(UIControlledApplication application)
        {
            _pid = GetCurrentPid();

            // Logging must come first, and OnStartup must never throw. Everything is wrapped.
            try
            {
                ShimLog.Init(_pid);
            }
            catch
            {
                // If logging itself cannot start, there is nothing to log to — swallow and press on
                // with a silent logger. The shim is still usable (pipe + stamp) without logs.
            }

            // The tamper rail refreshes the ribbon after every change it reports (reverted or kept), so the gate
            // toggle never reads a state the rail just changed or kept. Registered here, on the Revit UI thread
            // (the only thread the listener runs on) and before any bracket can run (the core autoload below
            // brackets its Start). RibbonState.Refresh is null-tolerant until the ribbon is built and never throws.
            try
            {
                RailSnapshot.SetRailsChangedListener(RibbonState.Refresh);
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("Failed to register the ribbon refresh for the tamper rail; the ribbon may be stale after a rail change.", ex); } catch { /* ignore */ }
            }

            // Arm the save/sync guard FIRST, before the pipe server can accept a request and before any
            // hot-loaded code can run (design section 3). Its own try/catch so a guard failure cannot take
            // the rest of startup down - but the failure is logged loudly, because the session is then
            // unguarded.
            try
            {
                SaveSyncGuard.Attach(application);
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("Failed to attach the save/sync guard; the session is UNGUARDED.", ex); } catch { /* ignore */ }
            }

            // The human's per-machine startup.json (%LOCALAPPDATA%\RvtDevHarness\startup.json) sets the INITIAL state
            // of the gate, the guard and MCP auto-start. Applied HERE: after the guard is attached and BEFORE the
            // ExternalEvent, the core autoload and either transport exist, so no request and no hot-loaded code can
            // see a half-applied state, and every later RailSnapshot bracket captures the applied state as its
            // baseline. The loader is fail-closed and all-or-nothing. The seal in the finally makes both startup
            // openers refuse from here on, whatever happened above it.
            var startupConfig = HarnessStartupConfig.Defaults(string.Empty);
            try
            {
                // The gate and guard values count only when the human approved this exact file (StartupApproval);
                // the ribbon still shows what the file asks for, so an unapproved one is visible.
                var startupRoot = SafeLocalAppData();
                var requestedStartup = HarnessStartupConfig.Load(startupRoot, SafeStartupConfigLog);
                startupConfig = StartupApproval.Apply(requestedStartup, startupRoot, SafeStartupConfigLog);
                StartupApprovalPrompt.Show(requestedStartup, startupRoot);
                StartupApprovalRail.Changed = OnStartupApprovalRemoved;

                foreach (var line in startupConfig.DescribeNonDefault())
                {
                    SafeStartupConfigLog(line, null);
                }

                if (startupConfig.TransactionGateOpen)
                {
                    TransactionGate.OpenAtStartup(startupConfig.Source);
                }

                if (!startupConfig.SaveSyncGuardActive)
                {
                    SaveSyncGuard.AllowAtStartup(startupConfig.Source);
                }
            }
            catch (Exception ex)
            {
                // Unreachable in practice: Load, DescribeNonDefault, both openers and the sink never throw. If it
                // happens anyway, the rails stay exactly as the openers that DID run left them (an accepted file's
                // values, each already logged SECURITY) and the gates line below reports the live state.
                try { ShimLog.Error("SECURITY: applying startup.json failed part-way; the live gate/guard state is in the 'Harness gates at startup' line.", ex); } catch { /* ignore */ }
            }
            finally
            {
                StartupRailSeal.Seal();
            }

            try
            {
                var revitVersion = SafeVersionNumber(application);
                var shimHash = SafeOwnHash();
                var canConstruct = ProbeCommandData();

                _revitVersion = revitVersion;
                _shimHash = shimHash;
                _canConstructCommandData = canConstruct;

                ShimLog.Info(
                    $"Shim OnStartup: pid={_pid}, revit={revitVersion}, shimVersion={ShimConstants.ShimVersion}, " +
                    $"shimHash={shimHash}, canConstructCommandData={canConstruct}");

                ShimLog.Info(
                    $"Harness gates at startup: transactionGateOpen={TransactionGate.IsOpen}, saveSyncGuardActive={SaveSyncGuard.Active}, " +
                    $"mcpAutoStart={startupConfig.McpAutoStart}, source={startupConfig.Source}, startupApproval={StartupApprovalPrompt.Status}. " +
                    "From here on both are human-only: use the RvtDevHarness ribbon to change them.");

                // Startup order matters: the ONE handler + ExternalEvent, then the SECOND, kernel-private
                // ExternalEvent that carries a human's options-bar click into API context (it is not a
                // request path — it reaches only the same PreviewDecisions bodies the ribbon buttons run),
                // then the ONE dispatcher that owns the first pair, then the session secret (published
                // before either transport can accept a request; without it HTTP is not started), then the
                // HTTP listener (so its bound port is known), then the session stamp that publishes that port, then the pipe
                // (current-user-ACL'd, token-gated, and like HTTP not started without the secret), then the
                // change-preview stage (overlay server + staleness subscription, both ribbon-independent),
                // then the ribbon — which is last because it labels itself from the state every earlier
                // stage has settled. Each stage keeps its own try/catch so a failure degrades that stage
                // only.

                // Create the ONE long-lived handler + ExternalEvent here, in valid API context. If Create
                // throws (unexpected on 2024), degrade: both transports still answer ping, and every
                // run/query/eval answers error{denied} because the dispatcher is handed a null event.
                try
                {
                    _eventHandler = new HarnessEventHandler();
                    _externalEvent = ExternalEvent.Create(_eventHandler);

                    // Published so the ribbon's Accept can see whether a request holds the single work-item
                    // slot. Read-only from there: the holder exposes the handler, never a way to dispatch.
                    HarnessEventHandlerState.Handler = _eventHandler;
                    ShimLog.Info("HarnessEventHandler + ExternalEvent created.");
                }
                catch (Exception ex)
                {
                    _eventHandler = null;
                    _externalEvent = null;
                    HarnessEventHandlerState.Handler = null;
                    ShimLog.Error("Failed to create the ExternalEvent; run requests will be denied (degraded).", ex);
                }

                // The SECOND ExternalEvent, kernel-private (change-preview design §7/§9). It exists only so
                // a human's click on the modeless preview options bar runs in valid API context — a WPF
                // click handler is outside it, where every Revit API call throws. It is deliberately NOT
                // handed to the dispatcher, to KernelServices or to IHarnessKernel: no protocol op, request
                // field or hot-loaded core can reach it, and the decisions it schedules are the same
                // PreviewDecisions bodies the ribbon buttons run, under the same rails. A failure here is
                // not fatal: the ribbon buttons remain the decision surface.
                try
                {
                    var previewDecisionHandler = new PreviewDecisionHandler();
                    var previewDecisionEvent = ExternalEvent.Create(previewDecisionHandler);
                    PreviewDecisionEvents.Initialize(previewDecisionEvent, previewDecisionHandler);
                    ShimLog.Info("PreviewDecisionHandler + ExternalEvent created (human decision surface only).");
                }
                catch (Exception ex)
                {
                    PreviewDecisionEvents.Initialize(null, null);
                    ShimLog.Error(
                        "Failed to create the preview decision ExternalEvent; the options bar will be unavailable (ribbon buttons remain).",
                        ex);
                }

                // The single dispatch path shared by every transport (design §6): one work-item slot,
                // one raise, one gate decision. Transports own bytes; this owns the sequence.
                _dispatcher = new RequestDispatcher(_eventHandler, _externalEvent);

                // The kernel/core split (design §19). KernelServices is the ONLY surface a hot-loaded core
                // gets — read-only rail visibility, the one dispatcher, the one impl loader — and CoreHost
                // owns the core's lifetime. Both are created BEFORE any transport starts, so a request can
                // never arrive at a half-built host.
                _kernel = new KernelServices(_dispatcher, revitVersion, _pid);

                // The bridge accepts registrations only from this live kernel (a second copy of the shim
                // assembly never reaches this line). After ShimLog.Init, the ONE handler/ExternalEvent, the
                // dispatcher and the kernel, so a registration is never accepted before InvokePython can serve
                // it; NOT on a degraded startup (no ExternalEvent: every Python request would be denied anyway);
                // at most once per process (WP-1.5a carry-forward C4 / F4: no Stop -> Live toggling). Its own
                // try/catch so a failure here costs Python only, never the transports.
                try
                {
                    if (_eventHandler == null || _externalEvent == null)
                    {
                        ShimLog.Error("Python bridge NOT marked live: the shim started without its ExternalEvent (degraded); Python hosts cannot register.");
                    }
                    else if (System.Threading.Interlocked.Exchange(ref _pythonBridgeMarked, 1) == 0)
                    {
                        PythonBridge.MarkLive();
                        ShimLog.Info("Python bridge live: a Python host may now register (last registration wins; every replacement is logged SECURITY).");
                    }
                    else
                    {
                        ShimLog.Error("SECURITY: Python bridge NOT marked live again: MarkLive runs at most once per process.");
                    }
                }
                catch (Exception ex)
                {
                    ShimLog.Error("Failed to mark the Python bridge live; Python hosts cannot register.", ex);
                }

                var localAppData = SafeLocalAppData();
                _coreHost = new CoreHost(_kernel, localAppData, revitVersion);

#if !NET
                // MUST come before the autoload: on net48 a LoadFile'd core can bind RvtDevHarness.Protocol
                // ONLY through AppDomain.AssemblyResolve (design §7/§12), and without this the very first
                // core load fails to resolve the contract assembly. Answers that one simple name and
                // nothing else - RvtDevHarness.Shim deliberately stays unresolvable.
                try
                {
                    ProtocolBinder.Register(SafeBinderLog);
                }
                catch (Exception ex)
                {
                    ShimLog.Error(
                        "Failed to register the session-wide Protocol resolver; a hot-loaded core may not bind RvtDevHarness.Protocol.",
                        ex);
                }
#endif

                // Autoload the core before the transports accept anything, so 'ping' never reports
                // coreLoaded:false during a startup race. Hash-verified; never throws.
                _coreHost.AutoLoad(null, localAppData, revitVersion);

                // The per-session secret, BEFORE either transport can accept a request. Fail closed: if
                // it cannot be created and written (owner-only ACL), there is no unauthenticated
                // fallback - the HTTP listener below is simply not started. The pipe is not touched here.
                try
                {
                    _secret = SessionSecret.Publish(SessionStamp.SessionDir, _pid, SafeLauncherLog);
                }
                catch (Exception ex)
                {
                    _secret = null;
                    ShimLog.Error("SECURITY: session secret could not be created.", ex);
                }

                // Before the stamp: the stamp publishes BoundPort, and a failure here must leave
                // HttpPort at 0 rather than advertise a port nothing is listening on.
                if (_secret == null)
                {
                    ShimLog.Error("SECURITY: no session secret; HTTP transport NOT started (fail closed, no unauthenticated fallback).");
                }
                else
                {
                    try
                    {
                        _httpServer = new HttpServer(_secret, BuildPing, RouteRequest);
                        _httpServer.Start();
                    }
                    catch (Exception ex)
                    {
                        _httpServer = null;
                        ShimLog.Error("Failed to start the HTTP server; HTTP transport disabled (pipe still works).", ex);
                    }
                }

                var httpPort = _httpServer?.BoundPort ?? 0;

                var stamp = new SessionStamp
                {
                    Pid = _pid,
                    RevitVersion = revitVersion,
                    ShimVersion = ShimConstants.ShimVersion,
                    ShimHash = shimHash,
                    StartedUtcTicks = DateTime.UtcNow.Ticks,
                    CanConstructCommandData = canConstruct,
                    HttpPort = httpPort,
                };

                _stamp = stamp;

                try
                {
                    stamp.Save();
                }
                catch (Exception ex)
                {
                    ShimLog.Error($"Failed to write session stamp for pid {_pid}.", ex);
                }

                // The MCP launcher, built (never started) here so the ribbon can report its state from the
                // first paint. Nothing is spawned until a human clicks "MCP Server" (or, when the human's startup.json
                // sets mcpAutoStart, once Revit has initialized; subscribed just below): this stage only reads
                // %LOCALAPPDATA%\RvtDevHarness\mcp.json and wires the seams. Its own try/catch — a missing
                // or broken MCP install must not cost the session its transports.
                try
                {
                    var mcpConfig = McpLauncherConfig.Load(localAppData, SafeLauncherLog);
                    McpServerState.Launcher = McpServerLauncher.CreateDefault(mcpConfig, _pid, stamp, _secret);
                    ShimLog.Info(
                        $"MCP launcher ready (human-ribbon-only): exe={mcpConfig.ExePath}, basePort={mcpConfig.BasePort}, " +
                        $"config={mcpConfig.ConfigPath}, status={McpServerState.Launcher.Status}.");
                }
                catch (Exception ex)
                {
                    McpServerState.Launcher = null;
                    ShimLog.Error("Failed to build the MCP launcher; the ribbon's MCP Server button will read N/A.", ex);
                }

                // startup.json's mcpAutoStart: subscribed ONCE here and fired once, after Revit has finished
                // initializing, on the UI thread; it makes the same Start() call a ribbon click makes. Its own
                // try/catch: a failure costs the auto-start only, and the ribbon button keeps working.
                if (startupConfig.McpAutoStart)
                {
                    TrySubscribeMcpAutoStart(application);
                }

                // The pipe is current-user-ACL'd and token-gated (PipeServer). Fail closed: with no session
                // secret there is no unauthenticated fallback, so it is not started at all.
                if (_secret == null)
                {
                    ShimLog.Error("SECURITY: no session secret; pipe server NOT started (fail closed).");
                }
                else
                {
                    try
                    {
                        _pipeServer = new PipeServer(_pid, _secret, BuildPing, RouteRequest);
                        _pipeServer.Start();
                    }
                    catch (Exception ex)
                    {
                        ShimLog.Error("Failed to start the pipe server.", ex);
                    }
                }

                // Change preview (design §7/§9), before the ribbon so the buttons label themselves from a
                // settled state. Both halves are optional: with no overlay server the preview still runs
                // and still reports its diff, it just draws nothing; with no staleness subscription a
                // pending set is not invalidated by outside edits. Each failure is logged in those terms.
                try
                {
                    if (PreviewOverlayRegistration.TryRegister())
                    {
                        ShimLog.Info("Preview overlay server registered with the DirectContext3D service.");
                    }
                    else
                    {
                        ShimLog.Info("Preview overlay server NOT registered; previews will run with no overlay drawn.");
                    }
                }
                catch (Exception ex)
                {
                    ShimLog.Error("Failed to register the preview overlay server; previews will run with no overlay drawn.", ex);
                }

                try
                {
                    PreviewStaleness.Attach(application);
                }
                catch (Exception ex)
                {
                    ShimLog.Error(
                        "Failed to attach the preview staleness subscription; a pending preview will NOT be marked stale by outside edits.",
                        ex);
                }

                // The app-event relay's Revit source (WP-1.6b). The core was autoloaded above and its sink is
                // already registered in the relay; no event can fire before OnStartup returns, so attaching
                // here loses nothing, and a failure costs only the relayed events (transports, gate and
                // guard are unaffected).
                try { AppEventRevitSource.Attach(application); }
                catch (Exception ex) { ShimLog.Error("Failed to attach the app-event relay source; the harness core will receive NO Revit application events.", ex); }

                TryBuildRibbon(application);

                // A switch whose INITIAL state startup.json made non-default says so on its tooltip, from the first
                // paint (OnStartup has not returned yet). Null-tolerant: with no ribbon this does nothing.
                RibbonState.ApplyStartupToolTips(startupConfig);

                ShimLog.Info(
                    $"Shim startup summary: pid={_pid}, revit={revitVersion}, pipe={PipeNaming.ForPid(_pid)}, " +
                    $"httpPort={httpPort}, mcp={McpStatusText()}, transactionGateOpen={TransactionGate.IsOpen}, " +
                    $"saveSyncGuardActive={SaveSyncGuard.Active}, coreLoaded={_coreHost?.IsLoaded ?? false}, " +
                    $"coreAssembly={_coreHost?.AssemblyPath}");
            }
            catch (Exception ex)
            {
                // Nothing above is fatal to Revit itself, so keep the session alive and let
                // 'rvtharness status' surface the degraded shim (no pipe / no stamp).
                try
                {
                    ShimLog.Error("Shim OnStartup failed; continuing so Revit stays usable.", ex);
                }
                catch
                {
                    // ignore
                }
            }

            return Result.Succeeded;
        }

        /// <summary>
        /// The launcher's status word for the startup summary. The MCP server is never running at this
        /// point — only a human ribbon click starts it — so the interesting fact is whether it is INSTALLED
        /// (<c>Stopped</c>) or not (<c>NotInstalled</c>); logging the stamp's <c>mcpPort</c> here only ever
        /// printed 0. <c>N/A</c> means the launcher itself could not be built.
        /// </summary>
        private static string McpStatusText()
        {
            try
            {
                var launcher = McpServerState.Launcher;
                return launcher == null ? "N/A" : launcher.Status.ToString();
            }
            catch (Exception)
            {
                return "N/A";
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            // The Python bridge before anything else: stop accepting registrations and drop the delegate, so
            // a registration cannot outlive its session and no Python host is reachable during teardown.
            try { PythonBridge.MarkStopped(); } catch (Exception ex) { ShimLog.Error("Failed to stop the Python bridge.", ex); }

            // Change preview first, and before logging is torn down: the staleness subscription must stop
            // before documents start closing, and the retained bytes of an un-accepted proposal must not
            // outlive the session that a human was shown it in. Each step is guarded on its own.
            // The options bar first of all: it holds a row it inserted into Revit's OWN ribbon grid and a
            // height it zeroed on Revit's built-in options bar. Give both back before anything else tears
            // down, so a failure further along cannot leave Revit's UI permanently altered.
            try
            {
                PreviewOptionsBar.Detach();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to detach the preview options bar.", ex);
            }

            try
            {
                PreviewStaleness.Detach();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to detach the preview staleness subscription.", ex);
            }

            // The app-event relay's Revit source, before the core is stopped (below), so no Revit event
            // reaches a core that is being shut down.
            try { AppEventRevitSource.Detach(); } catch (Exception ex) { ShimLog.Error("Failed to detach the app-event relay source.", ex); }

            try
            {
                PendingChangeState.Store.Clear();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to clear the pending change set.", ex);
            }

            try
            {
                PreviewOverlayState.Store.Clear();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to clear the preview overlay.", ex);
            }

            try
            {
                PreviewOverlayRegistration.TryUnregister();
                PreviewOverlayRegistration.Server?.Reset();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to unregister the preview overlay server.", ex);
            }

            try
            {
                SaveSyncGuard.Detach(application);
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to detach the save/sync guard.", ex);
            }

            // The startup.json MCP auto-start subscription (a no-op when none was made), the way the guard detaches.
            TryUnsubscribeMcpAutoStart();

            try
            {
                _httpServer?.Stop();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to stop the HTTP server.", ex);
            }

            try
            {
                _pipeServer?.Stop();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to stop the pipe server.", ex);
            }

            // After both transports are stopped (no new requests can reach the core) and BEFORE the
            // ExternalEvent is disposed, so a core that dispatches from Stop still has a live path out.
            try
            {
                _coreHost?.Shutdown();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to stop the harness core.", ex);
            }

            // After the transports and the core have stopped, so no new run can write the startup.json approval.
            StartupApprovalRail.OnShutdown(SafeStartupConfigLog);

            // The MCP server is a child process, so it would outlive Revit if nobody killed it - and its
            // published port would then point at a server with no session behind it. Stopped here (after
            // the core, before the stamp is deleted) in its own try/catch.
            try
            {
                McpServerState.Launcher?.Stop();
                McpServerState.Launcher = null;
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to stop the MCP server.", ex);
            }

            // The kernel-private preview decision event, before the harness event: an options-bar click
            // arriving during teardown must find no event to raise rather than a half-torn-down session.
            try
            {
                PreviewDecisionEvents.Shutdown();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to dispose the preview decision external event.", ex);
            }

            try
            {
                HarnessEventHandlerState.Handler = null;
                _externalEvent?.Dispose();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to dispose the external event.", ex);
            }

            // The token file goes before the stamp: with no stamp a client has no pid to look for, and a
            // crash that skips this leaves only a stale ACL'd file the next start with this pid deletes.
            try
            {
                if (_secret != null)
                {
                    SessionSecret.Delete(SessionStamp.SessionDir, _pid, SafeLauncherLog);
                }

                _secret = null;
            }
            catch (Exception ex)
            {
                ShimLog.Error($"Failed to delete session token file for pid {_pid}.", ex);
            }

            try
            {
                SessionStamp.Delete(_pid);
            }
            catch (Exception ex)
            {
                ShimLog.Error($"Failed to delete session stamp for pid {_pid}.", ex);
            }

            try
            {
                ShimLog.CloseAndFlush();
            }
            catch
            {
                // ignore
            }

            return Result.Succeeded;
        }

        /// <summary>
        /// The single source of a <c>ping</c> payload, handed to BOTH transports as a factory so the
        /// pipe and the HTTP listener can never report different gate/guard/port state (a transport
        /// that cached its own copy is exactly how the two could drift). <c>Id</c> is left empty for
        /// the caller to stamp with the request id.
        ///
        /// The three mutable fields are read live on every call: <see cref="TransactionGate.IsOpen"/>
        /// and <see cref="SaveSyncGuard.Active"/> are flipped by the human ribbon on the UI thread,
        /// and <c>BoundPort</c> is 0 until (and unless) the listener bound.
        /// </summary>
        private PingResultResponse BuildPing() => new PingResultResponse
        {
            Ok = true,
            Pid = _pid,
            RevitVersion = _revitVersion,
            ShimVersion = ShimConstants.ShimVersion,
            ShimHash = _shimHash,
            CanConstructCommandData = _canConstructCommandData,
            GateOpen = TransactionGate.IsOpen,
            SaveGuardActive = SaveSyncGuard.Active,
            HttpPort = _httpServer?.BoundPort ?? 0,

            // Core state, read live for the same reason the rails are: 'reload-core' swaps it mid-session,
            // and a cached copy would let 'rvtharness status' claim a core that is no longer there.
            // CoreStatus is the core's own bag, DEEP-COPIED and sanitised by CoreHost (never the core's own
            // instances, never a type JsonCodec cannot write) and null when no core is loaded.
            CoreLoaded = _coreHost?.IsLoaded ?? false,
            CoreStamp = _coreHost?.Stamp ?? string.Empty,
            CoreAssembly = _coreHost?.AssemblyPath ?? string.Empty,
            CoreContractVersion = _coreHost?.ContractVersion ?? 0,
            CoreAlcLeaks = _coreHost?.AlcLeaks ?? 0,
            CoreStatus = _coreHost?.DescribeStatusSafe(),

            // Kernel-owned, read live for the same reason the rails are: a human's ribbon click resolves a
            // pending set between two pings. Describe() hands back primitives only — never the retained
            // bytes and never the mesh.
            PendingChange = SafeDescribePendingChange(),
        };

        /// <summary>
        /// <see cref="PendingChangeStore.Describe"/> without letting a store failure cost the session its
        /// ping — the call a human uses to diagnose the harness must answer even when preview state is
        /// broken. A failure degrades to "no pending change", logged.
        /// </summary>
        private static Dictionary<string, object?>? SafeDescribePendingChange()
        {
            try
            {
                return PendingChangeState.Store.Describe();
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("Failed to describe the pending change for ping.", ex); } catch { /* ignore */ }
                return null;
            }
        }

        /// <summary>
        /// THE request router, shared by both transports (they own bytes; this owns where a request goes).
        /// <paramref name="op"/> is authoritative — HTTP derives it from the URL path and the pipe from the
        /// request's own <c>op</c> field, and neither lets the JSON body relabel itself.
        /// <paramref name="requestJson"/> is the raw request line/body, passed through verbatim so a core
        /// can read fields this shim has never heard of.
        ///
        /// Order, and why:
        /// <list type="number">
        /// <item><c>ping</c> — answered by the kernel from <see cref="BuildPing"/>, always, even with no
        /// core and even with a broken one: it is the call the human uses to diagnose the session, so it
        /// must never depend on hot-loaded code being healthy. Both transports also short-circuit ping to
        /// that same factory before they get here (the pipe to stamp the request id, HTTP because
        /// <c>GET /ping</c> has no body); this branch is the backstop that keeps ping out of the core if a
        /// future transport forgets to.</item>
        /// <item><c>core-reload</c> — kernel-handled, and dispatched onto the UI thread through the ONE
        /// work-item slot, so a swap cannot interleave with a run (and arrives rail-bracketed via
        /// <see cref="HarnessEventHandler.Execute"/>).</item>
        /// <item><c>core.&lt;name&gt;</c> with a name that fails <see cref="HttpRouting"/>'s core-name rule — a
        /// constant <c>unknown op</c> (never echoing the client's op), so the pipe, whose op is the
        /// envelope field, gets the same name rule as HTTP (where <c>OpForPost</c> already enforced it).
        /// A valid <c>core.*</c> op falls through to the core like any other op.</item>
        /// <item>everything else — the loaded core, which is the ONLY path to hot-loaded impl code. With
        /// no core (null) EVERY op, run/query/eval included, is an honest <c>no-core</c>: the kernel runs
        /// nothing hot-loaded of its own accord apart from the core swap above and the ribbon's "Re-run
        /// last" (<see cref="ReRunLastCommand"/>). A built-in run path here would be a second way to reach
        /// <see cref="CommandInvoker.Invoke"/>, which design §6 forbids.</item>
        /// </list>
        /// Never throws: a transport thread has nowhere to put an exception but the connection.
        /// </summary>
        private PipeResponse RouteRequest(string op, string requestJson, Action? onQueued)
        {
            try
            {
                var opLabel = op ?? string.Empty;

                if (string.Equals(opLabel, Ops.Ping, StringComparison.Ordinal))
                {
                    return BuildPing();
                }

                if (string.Equals(opLabel, Ops.CoreReload, StringComparison.Ordinal))
                {
                    return RouteCoreReload(requestJson, onQueued);
                }

                if (opLabel.StartsWith(Ops.CorePrefix, StringComparison.Ordinal) &&
                    !HttpRouting.IsValidCoreName(opLabel.Substring(Ops.CorePrefix.Length)))
                {
                    return new ErrorResponse { Code = ErrorCodes.Exception, Message = "unknown op" };
                }

                var fromCore = _coreHost?.HandleRequest(opLabel, requestJson, onQueued);
                if (fromCore != null)
                {
                    return fromCore;
                }

                return new ErrorResponse
                {
                    Code = ErrorCodes.NoCore,
                    Message = "no core loaded; run rvtharness reload-core",
                };
            }
            catch (Exception ex)
            {
                ShimLog.Error("ShimApp.RouteRequest failed for op '" + op + "'.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "the shim failed to route the request: " + ex.Message,
                    Stack = ex.ToString(),
                };
            }
        }

        /// <summary>
        /// Turns a <c>core-reload</c> request into a UI-thread work item. The actual swap
        /// (<see cref="CoreHost.Reload"/>) must run on the UI thread and must not interleave with a run,
        /// which is precisely what the single work-item slot guarantees — so this goes through the same
        /// dispatcher as everything else rather than swapping inline on the transport thread.
        /// </summary>
        private PipeResponse RouteCoreReload(string requestJson, Action? onQueued)
        {
            var request = TryParseRun(requestJson, out var parseError);
            if (request == null)
            {
                return parseError!;
            }

            if (string.IsNullOrEmpty(request.AssemblyPath))
            {
                return new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Exception,
                    Message = "core-reload requires an assemblyPath.",
                };
            }

            var coreHost = _coreHost;
            if (coreHost == null || _dispatcher == null)
            {
                return new ErrorResponse
                {
                    Id = request.Id,
                    Code = ErrorCodes.Denied,
                    Message = "core-reload unavailable: the shim started degraded.",
                };
            }

            // Capture the path into a local: the work item must not read a field that could change.
            var assemblyPath = request.AssemblyPath;
            return _dispatcher.Dispatch(
                Ops.CoreReload,
                request.Id,
                request.TimeoutMs,
                app => coreHost.Reload(assemblyPath, app),
                onQueued);
        }

        /// <summary>
        /// Re-parses the raw request as a <see cref="RunRequest"/>. Both transports have already parsed it
        /// once (for the version check); re-parsing here rather than passing the parsed object keeps the
        /// router's signature identical to <see cref="IHarnessCore.HandleRequest"/> and keeps the raw body
        /// — unknown fields included — as the single thing handed to a core.
        /// </summary>
        private static RunRequest? TryParseRun(string requestJson, out ErrorResponse? error)
        {
            try
            {
                if (PipeRequest.Parse(requestJson ?? string.Empty) is RunRequest runRequest)
                {
                    error = null;
                    return runRequest;
                }

                error = new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: expected a run/query/eval/core-reload payload",
                };
                return null;
            }
            catch (Exception ex)
            {
                error = new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "malformed request: " + ex.Message,
                };
                return null;
            }
        }

        /// <summary>%LOCALAPPDATA% (empty when it cannot be read, which degrades to "no autoload"). Never throws.</summary>
        private static string SafeLocalAppData()
        {
            try
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) ?? string.Empty;
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to resolve %LOCALAPPDATA%; the core cannot be autoloaded.", ex);
                return string.Empty;
            }
        }

        /// <summary>
        /// The (message, exception?) sink handed to <see cref="McpLauncherConfig.Load"/> at startup: an
        /// exception logs at Error, everything else at Info. Never throws — startup logging must not be
        /// able to take the stage down.
        /// </summary>
        private static void SafeLauncherLog(string message, Exception? ex)
        {
            try
            {
                if (ex != null)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch (Exception)
            {
                // ignore
            }
        }

        /// <summary>A run touched the approval record and the rail removed it: the button must stop reading "approved".</summary>
        private static void OnStartupApprovalRemoved()
        {
            StartupApprovalPrompt.MarkNotApproved();
            RibbonState.Refresh();
        }

        /// <summary>
        /// The sink for <see cref="HarnessStartupConfig.Load"/> and its <see cref="HarnessStartupConfig.DescribeNonDefault"/>
        /// lines. Everything that reaches it is ERROR, WARN or SECURITY, and this logger has no WARN level (ShimLog's
        /// three levels: WARN goes to Error, as KernelServices.Log does), so it always logs at Error. Never throws.
        /// </summary>
        private static void SafeStartupConfigLog(string message, Exception? ex)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch (Exception)
            {
                // ignore
            }
        }

        /// <summary>
        /// Subscribes <see cref="OnApplicationInitializedMcpAutoStart"/> to
        /// <c>ControlledApplication.ApplicationInitialized</c>, once. Called from <c>OnStartup</c> only when
        /// startup.json set <c>mcpAutoStart: true</c>. Never throws: a failure is logged and leaves the ribbon
        /// button as the way to start the server.
        /// </summary>
        private void TrySubscribeMcpAutoStart(UIControlledApplication application)
        {
            try
            {
                if (_mcpAutoStartApp != null)
                {
                    return;
                }

                var controlled = application?.ControlledApplication;
                if (controlled == null)
                {
                    ShimLog.Error("WARN: MCP server auto-start (startup.json) NOT scheduled: no ControlledApplication; use the ribbon's MCP Server button.");
                    return;
                }

                controlled.ApplicationInitialized += OnApplicationInitializedMcpAutoStart;
                _mcpAutoStartApp = controlled;
                ShimLog.Info("MCP server auto-start (startup.json) scheduled for when Revit has initialized.");
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("WARN: MCP server auto-start (startup.json) NOT scheduled; use the ribbon's MCP Server button.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Runs once, on the Revit UI thread, after Revit (and every external application) has initialized: the
        /// same <see cref="McpServerLauncher.Start"/> call the ribbon's MCP Server click makes, then a ribbon
        /// refresh. <c>Start</c> waits up to <see cref="McpServerLauncher.HealthTimeoutMs"/> for <c>/healthz</c>,
        /// exactly as a click does. Grants nothing the ribbon click would not: the child talks to this session over
        /// the same token-gated loopback listeners, behind the same rails. Never throws into Revit; no dialogs.
        /// </summary>
        private void OnApplicationInitializedMcpAutoStart(object? sender, Autodesk.Revit.DB.Events.ApplicationInitializedEventArgs e)
        {
            if (System.Threading.Interlocked.Exchange(ref _mcpAutoStartFired, 1) != 0)
            {
                return;
            }

            try
            {
                var launcher = McpServerState.Launcher;
                if (launcher == null)
                {
                    ShimLog.Error("WARN: MCP server auto-started by startup.json: FAILED, no launcher was built at startup (the ribbon reads N/A).");
                }
                else if (launcher.Start())
                {
                    ShimLog.Error("WARN: MCP server auto-started by startup.json: running on 127.0.0.1:" +
                                  launcher.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (no ribbon click).");
                }
                else
                {
                    ShimLog.Error("WARN: MCP server auto-started by startup.json: FAILED (status=" + launcher.Status +
                                  "; see the launcher lines above). The ribbon's MCP Server button still works.");
                }
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("WARN: MCP server auto-started by startup.json: FAILED with an exception. The ribbon's MCP Server button still works.", ex); } catch { /* ignore */ }
            }

            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonState.Refresh after the MCP auto-start failed; the MCP button may be stale.", ex); } catch { /* ignore */ }
            }
        }

        /// <summary>Removes the auto-start subscription if one was made. Never throws.</summary>
        private void TryUnsubscribeMcpAutoStart()
        {
            try
            {
                var controlled = _mcpAutoStartApp;
                if (controlled == null)
                {
                    return;
                }

                controlled.ApplicationInitialized -= OnApplicationInitializedMcpAutoStart;
                _mcpAutoStartApp = null;
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("Failed to unsubscribe the MCP auto-start (ApplicationInitialized).", ex); } catch { /* ignore */ }
            }
        }

#if !NET
        private static void SafeBinderLog(string message, Exception? ex)
        {
            try
            {
                if (ex != null)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch (Exception)
            {
                // logging must never throw during startup
            }
        }
#endif

        /// <summary>
        /// Builds the "RvtDevHarness" ribbon panel: "Re-run last" (design §4), the human-only gate and
        /// save/sync-guard controls (design sections 2 and 3), the MCP server toggle, and the four
        /// change-preview controls (change-preview design §7/§8). Those buttons are the ONLY way to change
        /// either switch or to accept a previewed change - there is no protocol op for any of them - so the
        /// ribbon is a security control, not just UI.
        /// Headless-safe: any failure is logged and swallowed so the pipe/stamp remain usable, and a missing
        /// ribbon leaves both switches in their safe defaults (gate closed, guard armed).
        /// </summary>
        private static void TryBuildRibbon(UIControlledApplication application)
        {
            try
            {
                var panel = application.CreateRibbonPanel("RvtDevHarness");
                var shimPath = Assembly.GetExecutingAssembly().Location;

                AddButton(panel, shimPath, "RvtDevHarnessReRunLast", "Re-run\nlast", "RvtDevHarness.Shim.ReRunLastCommand");

                // ONE gate toggle: a click opens a closed gate (human-only, guarded inside the command) and
                // closes an open one (never refused). The id and class keep their historical "OpenGate" names:
                // the E1 PostCommand probe and the unit pins address them.
                RibbonState.GateButton = AddButton(
                    panel, shimPath, "RvtDevHarnessOpenGate", RibbonIndicator.GateLabel(false), "RvtDevHarness.Shim.OpenTransactionGateCommand");
                // The Save/Sync toggle keeps its historical "AllowSaveSync" id and class name: journal ids, the
                // E1 PostCommand probe and the unit pins address them.
                RibbonState.SaveGuardButton = AddButton(
                    panel, shimPath, "RvtDevHarnessAllowSaveSync", RibbonIndicator.SaveGuardLabel(true), "RvtDevHarness.Shim.AllowSaveAndSyncCommand");
                RibbonState.McpButton = AddButton(
                    panel, shimPath, "RvtDevHarnessMcpServer", "MCP\nServer", "RvtDevHarness.Shim.ToggleMcpServerCommand");

                // Opens startup.json in Notepad (creating it with the defaults when missing). Human-only like
                // every ribbon button, and it changes nothing in this session: edits apply at the next start.
                var startupSettingsButton = AddButton(
                    panel, shimPath, "RvtDevHarnessStartupSettings", RibbonIndicator.EditStartupSettingsLabel,
                    "RvtDevHarness.Shim.EditStartupSettingsCommand");
                if (startupSettingsButton != null)
                {
                    try
                    {
                        startupSettingsButton.ToolTip = RibbonIndicator.EditStartupSettingsToolTip;
                    }
                    catch (Exception ex)
                    {
                        ShimLog.Error("Setting the Startup Settings button's tooltip failed; the button still works.", ex);
                    }
                }

                RibbonState.ApproveStartupButton = AddButton(
                    panel, shimPath, "RvtDevHarnessApproveStartup",
                    RibbonIndicator.ApproveStartupLabel(StartupApprovalStatus.NothingToApprove, string.Empty),
                    "RvtDevHarness.Shim.ApproveStartupSettingsCommand");

                // The change-preview controls (design §7/§8). Like the gate buttons these are a security
                // control, not decoration: Accept is the only thing in the process that can issue a replay
                // permit, and it is reachable by a human click and nothing else.
                //
                // They are the FALLBACK surface, though, not the primary one: PreviewOptionsBar puts the
                // same four decisions in the slot Revit's own Options Bar uses. They are HIDDEN BY DEFAULT
                // (right below, before the first Refresh decides anything) and RibbonState shows them only
                // while a change is pending and the bar is not showing it, so a Revit whose visual tree the
                // bar cannot find still keeps a working decision surface.
                RibbonState.AcceptButton = AddButton(
                    panel, shimPath, "RvtDevHarnessAcceptChange", "Accept\nChange", "RvtDevHarness.Shim.AcceptChangeCommand");
                RibbonState.RejectButton = AddButton(
                    panel, shimPath, "RvtDevHarnessRejectChange", "Reject\nChange", "RvtDevHarness.Shim.RejectChangeCommand");
                RibbonState.PrevButton = AddButton(
                    panel, shimPath, "RvtDevHarnessPrevOption", "◀ Prev\nOption", "RvtDevHarness.Shim.PrevOptionCommand");
                RibbonState.NextButton = AddButton(
                    panel, shimPath, "RvtDevHarnessNextOption", "Next ▶\nOption", "RvtDevHarness.Shim.NextOptionCommand");
                RibbonState.HideFallbackPreviewButtons();

                RibbonState.Refresh();
                ShimLog.Info(
                    "Ribbon panel 'RvtDevHarness' created: Re-run last, Gate (toggle), Save/Sync (toggle), MCP Server, Startup Settings, Approve Startup, " +
                    "Accept Change, Reject Change, Prev Option, Next Option. The four preview buttons are a FALLBACK, " +
                    "hidden by default: they show only while a change is pending and the preview options bar is not showing it.");
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to build the ribbon; continuing (headless-safe).", ex);
            }
        }

        /// <summary>
        /// Adds one always-available push button to <paramref name="panel"/> and returns it (null when Revit
        /// hands back something other than a PushButton). Every harness button shares
        /// <see cref="AlwaysAvailable"/> so they still work in the zero-document state.
        /// </summary>
        private static PushButton? AddButton(RibbonPanel panel, string shimPath, string name, string text, string className)
        {
            var buttonData = new PushButtonData(name, text, shimPath, className);
            buttonData.AvailabilityClassName = "RvtDevHarness.Shim.AlwaysAvailable";
            return panel.AddItem(buttonData) as PushButton;
        }

        /// <summary>
        /// Probes whether the harness can reflection-construct an <see cref="ExternalCommandData"/>
        /// on this Revit version (needed by the later execute path). Records the outcome; expected
        /// true on Revit 2024. Never throws.
        /// </summary>
        private static bool ProbeCommandData()
        {
            try
            {
                var type = typeof(ExternalCommandData);
                var instance = Activator.CreateInstance(type, nonPublic: true);

                var applicationProp = type.GetProperty("Application");
                var publicSetter = applicationProp?.GetSetMethod(nonPublic: false);
                var hasPublicSetter = publicSetter != null;

                var ok = instance != null && hasPublicSetter;
                ShimLog.Info(
                    $"ExternalCommandData probe: constructed={instance != null}, applicationPublicSetter={hasPublicSetter} => canConstruct={ok}");
                return ok;
            }
            catch (Exception ex)
            {
                ShimLog.Error("ExternalCommandData probe threw; treating canConstructCommandData=false.", ex);
                return false;
            }
        }

        private static string SafeVersionNumber(UIControlledApplication application)
        {
            try
            {
                return application.ControlledApplication.VersionNumber ?? string.Empty;
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to read Revit VersionNumber.", ex);
                return string.Empty;
            }
        }

        private static string SafeOwnHash()
        {
            try
            {
                var location = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(location) || !File.Exists(location))
                {
                    return string.Empty;
                }

                using var sha = SHA256.Create();
                using var fs = File.OpenRead(location);
                var hash = sha.ComputeHash(fs);
                // net48 has no Convert.ToHexString; produce lowercase hex to match the CLI's hasher.
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to hash the shim assembly.", ex);
                return string.Empty;
            }
        }

        private static int GetCurrentPid()
        {
            using var p = Process.GetCurrentProcess();
            return p.Id;
        }
    }

    /// <summary>
    /// Process-wide holder for the ONE <see cref="HarnessEventHandler"/>, so a manifest-loaded ribbon
    /// command can ask whether a request currently holds the single work-item slot. Same shape as
    /// <c>RibbonState</c>/<c>McpServerState</c>.
    ///
    /// Deliberately read-only in spirit: the ribbon uses only <see cref="HarnessEventHandler.IsBusy"/>.
    /// Nothing here dispatches work — the ONE dispatch path stays <see cref="RequestDispatcher"/>, and a
    /// second way to raise the external event is exactly what design §6 forbids.
    /// </summary>
    public static class HarnessEventHandlerState
    {
        /// <summary>The session's handler, or null when startup could not create one (degraded shim).</summary>
        public static HarnessEventHandler? Handler { get; set; }
    }
}
