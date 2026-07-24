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
        private HarnessEventHandler? _eventHandler;
        private ExternalEvent? _externalEvent;
        private int _pid;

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

            try
            {
                var revitVersion = SafeVersionNumber(application);
                var shimHash = SafeOwnHash();
                var canConstruct = ProbeCommandData();

                ShimLog.Info(
                    $"Shim OnStartup: pid={_pid}, revit={revitVersion}, shimVersion={ShimConstants.ShimVersion}, " +
                    $"shimHash={shimHash}, canConstructCommandData={canConstruct}");

                var stamp = new SessionStamp
                {
                    Pid = _pid,
                    RevitVersion = revitVersion,
                    ShimVersion = ShimConstants.ShimVersion,
                    ShimHash = shimHash,
                    StartedUtcTicks = DateTime.UtcNow.Ticks,
                    CanConstructCommandData = canConstruct,
                };

                try
                {
                    stamp.Save();
                }
                catch (Exception ex)
                {
                    ShimLog.Error($"Failed to write session stamp for pid {_pid}.", ex);
                }

                // Create the ONE long-lived handler + ExternalEvent here, in valid API context. If Create
                // throws (unexpected on 2024), degrade: the pipe still answers ping, and run answers
                // error{denied} because the PipeServer is handed a null event.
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

                try
                {
                    _pipeServer = new PipeServer(
                        _pid, revitVersion, ShimConstants.ShimVersion, shimHash, canConstruct, _eventHandler, _externalEvent);
                    _pipeServer.Start();
                }
                catch (Exception ex)
                {
                    ShimLog.Error("Failed to start the pipe server.", ex);
                }

                TryBuildRibbon(application);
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
        /// Builds the one-button "Re-run last" ribbon (design §4). Headless-safe: any failure is logged and
        /// swallowed so the pipe/stamp remain usable. The button targets <see cref="ReRunLastCommand"/> in
        /// this same shim assembly.
        /// </summary>
        private static void TryBuildRibbon(UIControlledApplication application)
        {
            try
            {
                var panel = application.CreateRibbonPanel("RvtDevHarness");
                var shimPath = Assembly.GetExecutingAssembly().Location;
                var buttonData = new PushButtonData(
                    "RvtDevHarnessReRunLast",
                    "Re-run\nlast",
                    shimPath,
                    "RvtDevHarness.Shim.ReRunLastCommand");
                buttonData.AvailabilityClassName = "RvtDevHarness.Shim.AlwaysAvailable";
                panel.AddItem(buttonData);
                ShimLog.Info("Ribbon panel 'RvtDevHarness' with Re-run last button created.");
            }
            catch (Exception ex)
            {
                ShimLog.Error("Failed to build the ribbon; continuing (headless-safe).", ex);
            }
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
