using System;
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
        private int _pid;

        // Captured once at startup and read by BuildPing on pipe/HTTP worker threads. Immutable after
        // OnStartup; the mutable parts of a ping (gate, guard, port) are read live in BuildPing.
        private string _revitVersion = string.Empty;
        private string _shimHash = string.Empty;
        private bool _canConstructCommandData;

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
                    $"Harness gates at startup: transactionGateOpen={TransactionGate.IsOpen}, saveSyncGuardActive={SaveSyncGuard.Active}. " +
                    "Both are human-only: use the RvtDevHarness ribbon to change them.");

                // Startup order matters: the ONE handler + ExternalEvent, then the ONE dispatcher that
                // owns them, then the HTTP listener (so its bound port is known), then the session
                // stamp that publishes that port, then the pipe, then the ribbon. Each stage keeps its
                // own try/catch so a failure degrades that stage only.

                // Create the ONE long-lived handler + ExternalEvent here, in valid API context. If Create
                // throws (unexpected on 2024), degrade: both transports still answer ping, and every
                // run/query/eval answers error{denied} because the dispatcher is handed a null event.
                try
                {
                    _eventHandler = new HarnessEventHandler();
                    _externalEvent = ExternalEvent.Create(_eventHandler);
                    ShimLog.Info("HarnessEventHandler + ExternalEvent created.");
                }
                catch (Exception ex)
                {
                    _eventHandler = null;
                    _externalEvent = null;
                    ShimLog.Error("Failed to create the ExternalEvent; run requests will be denied (degraded).", ex);
                }

                // The single dispatch path shared by every transport (design §6): one work-item slot,
                // one raise, one gate decision. Transports own bytes; this owns the sequence.
                _dispatcher = new RequestDispatcher(_eventHandler, _externalEvent);

                // Before the stamp: the stamp publishes BoundPort, and a failure here must leave
                // HttpPort at 0 rather than advertise a port nothing is listening on.
                try
                {
                    _httpServer = new HttpServer(_dispatcher, BuildPing);
                    _httpServer.Start();
                }
                catch (Exception ex)
                {
                    _httpServer = null;
                    ShimLog.Error("Failed to start the HTTP server; HTTP transport disabled (pipe still works).", ex);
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

                try
                {
                    stamp.Save();
                }
                catch (Exception ex)
                {
                    ShimLog.Error($"Failed to write session stamp for pid {_pid}.", ex);
                }

                try
                {
                    _pipeServer = new PipeServer(_pid, _dispatcher, BuildPing);
                    _pipeServer.Start();
                }
                catch (Exception ex)
                {
                    ShimLog.Error("Failed to start the pipe server.", ex);
                }

                TryBuildRibbon(application);

                ShimLog.Info(
                    $"Shim startup summary: pid={_pid}, revit={revitVersion}, pipe={PipeNaming.ForPid(_pid)}, " +
                    $"httpPort={httpPort}, transactionGateOpen={TransactionGate.IsOpen}, " +
                    $"saveSyncGuardActive={SaveSyncGuard.Active}");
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

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                SaveSyncGuard.Detach(application);
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to detach the save/sync guard.", ex);
            }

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

            try
            {
                _externalEvent?.Dispose();
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to dispose the external event.", ex);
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
        };

        /// <summary>
        /// Builds the "RvtDevHarness" ribbon panel: "Re-run last" (design §4) plus the human-only gate and
        /// save/sync-guard controls (design sections 2 and 3). Those three buttons are the ONLY way to change
        /// either switch - there is no protocol op for them - so the ribbon is a security control, not just UI.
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
                RibbonState.GateButton = AddButton(
                    panel, shimPath, "RvtDevHarnessOpenGate", "Open\nGate", "RvtDevHarness.Shim.OpenTransactionGateCommand");
                AddButton(panel, shimPath, "RvtDevHarnessCloseGate", "Close\nGate", "RvtDevHarness.Shim.CloseTransactionGateCommand");
                RibbonState.SaveGuardButton = AddButton(
                    panel, shimPath, "RvtDevHarnessAllowSaveSync", "Allow\nSave/Sync", "RvtDevHarness.Shim.AllowSaveAndSyncCommand");

                RibbonState.Refresh();
                ShimLog.Info("Ribbon panel 'RvtDevHarness' created: Re-run last, Open Gate, Close Gate, Allow Save/Sync.");
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to build the ribbon; continuing (headless-safe).", ex);
            }
        }

        /// <summary>
        /// Adds one always-available push button to <paramref name="panel"/> and returns it (null when Revit
        /// hands back something other than a PushButton). All four harness buttons share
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
}
