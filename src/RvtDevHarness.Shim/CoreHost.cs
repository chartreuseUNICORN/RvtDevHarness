using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Owns the ONE hot-loaded <see cref="IHarnessCore"/> for the session: loading it, swapping it,
    /// stopping the old one, and feeding requests to it (design §19).
    ///
    /// TRUST BOUNDARY (the statement this class exists to enforce the enforceable half of): the core is
    /// harness code INSIDE the trust boundary. It is long-lived, it runs on transport threads, and it is
    /// NOT constrained by the type-based transaction-gate decision — that invariant covers hot-loaded
    /// IMPLS, which still go through <see cref="CommandInvoker"/>. What this class does still guarantee:
    /// <list type="bullet">
    /// <item>No core entry point can open the transaction gate or lift the save/sync guard and have it
    /// stick: every core call the kernel makes ON THE UI THREAD (<see cref="IHarnessCore.Start"/>,
    /// <see cref="IHarnessCore.Stop"/>, and every dispatched work item, bracketed in
    /// <see cref="HarnessEventHandler.Execute"/>) is wrapped in a <see cref="RailSnapshot"/> capture and
    /// restore, logged as SECURITY.</item>
    /// <item>A core is only ever loaded from a path a human's <c>reload-core</c> named, or from a
    /// <c>last-core.json</c> record whose SHA-256 still matches the file on disk
    /// (<see cref="CoreHostLogic.RecordMatchesDisk"/>), or from the shim's own install folder.</item>
    /// <item>A core built against a different <see cref="ProtocolConstants.ContractVersion"/> is refused
    /// before it is started.</item>
    /// <item>A reload never races a request: the in-flight counter refuses a swap while the current core
    /// is serving, and new requests are refused while a swap is in progress.</item>
    /// </list>
    /// What is NOT bracketed, by design: core code running on a TRANSPORT thread
    /// (<see cref="IHarnessCore.HandleRequest"/> before it dispatches, and
    /// <see cref="IHarnessCore.DescribeStatus"/> behind <c>ping</c>) — the rails are read and restored on
    /// the UI thread, and bracketing a transport thread would only produce false SECURITY lines when the
    /// human flips a ribbon button at the same moment. See the residual-risk note in
    /// <see cref="RailSnapshot"/>.
    /// </summary>
    public sealed class CoreHost
    {
        /// <summary>Above this, a core's <see cref="IHarnessCore.Stop"/> is logged at ERROR (contract: ~1s).</summary>
        private const long StopBudgetMs = 1000;

        private readonly IHarnessKernel _kernel;
        private readonly object _gate = new object();

        private IHarnessCore? _current;
        private LoadedImpl? _currentImpl;
        private long _currentOwner; // AppEventRelay owner of _current, 0 = none; guarded by _gate
        private string _stamp = string.Empty;
        private string _assemblyPath = string.Empty;
        private int _contractVersion;
        private int _alcLeaks;

        /// <summary>Requests currently inside the core; a reload is refused while this is non-zero.</summary>
        private int _inFlight;

        /// <summary>True between the start and the end of a swap; new core requests are refused as busy.</summary>
        private bool _reloading;

        public CoreHost(IHarnessKernel kernel, string localAppDataRoot, string revitVersion)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            LastCoreFilePath = CoreHostLogic.LastCoreFilePath(localAppDataRoot ?? string.Empty, revitVersion ?? string.Empty);
        }

        /// <summary>Where the autoload record for this Revit version is written/read.</summary>
        public string LastCoreFilePath { get; private set; }

        /// <summary>Whether a core is loaded and serving.</summary>
        public bool IsLoaded
        {
            get { lock (_gate) { return _current != null; } }
        }

        /// <summary>The loaded core's build stamp; empty when none.</summary>
        public string Stamp
        {
            get { lock (_gate) { return _stamp; } }
        }

        /// <summary>The path the loaded core was loaded from; empty when none.</summary>
        public string AssemblyPath
        {
            get { lock (_gate) { return _assemblyPath; } }
        }

        /// <summary>The loaded core's compiled-in contract version; 0 when none.</summary>
        public int ContractVersion
        {
            get { lock (_gate) { return _contractVersion; } }
        }

        /// <summary>
        /// Alive-but-unloaded CORE load contexts measured after the last swap (net8 only; 0 on net48).
        /// Snippet, impl and replay contexts are not counted.
        /// </summary>
        public int AlcLeaks
        {
            get { lock (_gate) { return _alcLeaks; } }
        }

        /// <summary>
        /// Claims a slot in the in-flight counter, so a reload cannot swap the core out from under the
        /// caller. Returns false when there is no core, or a swap is in progress. Every true MUST be
        /// paired with an <see cref="Exit"/> in a <c>finally</c>.
        /// </summary>
        public bool TryEnter() => TryEnter(out _, out _);

        /// <summary>
        /// The ONE implementation of "claim a slot": hands back the core to call under the same lock that
        /// incremented the counter, so a swap can never land between the check and the call.
        /// <paramref name="reloading"/> distinguishes "no core" (the caller's fallback signal) from "a swap
        /// is in progress" (a retryable busy).
        /// </summary>
        private bool TryEnter(out IHarnessCore? core, out bool reloading)
        {
            lock (_gate)
            {
                core = null;
                reloading = _reloading;

                if (_reloading || _current == null)
                {
                    return false;
                }

                core = _current;
                _inFlight++;
                return true;
            }
        }

        /// <summary>Releases a slot claimed by <see cref="TryEnter"/>. Idempotent below zero.</summary>
        public void Exit()
        {
            lock (_gate)
            {
                if (_inFlight > 0)
                {
                    _inFlight--;
                }
            }
        }

        /// <summary>
        /// Hands <paramref name="op"/> to the current core. Returns <c>null</c> — and ONLY null — when no
        /// core is loaded; the caller (<see cref="ShimApp.RouteRequest"/>) answers
        /// <c>ErrorResponse { Code = ErrorCodes.NoCore }</c>. There is no built-in run path. Never throws
        /// and never returns null for any other reason: a core that throws, or answers null, becomes an
        /// <c>exception</c> error response.
        ///
        /// Runs on the transport thread by contract (design §19) — the core is expected to call
        /// <see cref="IHarnessKernel.Dispatch"/> for anything that touches Revit.
        /// </summary>
        public PipeResponse? HandleRequest(string op, string requestJson, Action? onQueued)
        {
            if (!TryEnter(out var core, out var reloading))
            {
                return reloading
                    ? new ErrorResponse
                    {
                        Code = ErrorCodes.Busy,
                        Message = "the harness core is being reloaded; retry shortly.",
                    }
                    : null;
            }

            try
            {
                var response = core!.HandleRequest(op ?? string.Empty, requestJson ?? string.Empty, onQueued);
                if (response == null)
                {
                    SafeError("CoreHost: the core returned null for op '" + op + "'.", null);
                    return new ErrorResponse
                    {
                        Code = ErrorCodes.Exception,
                        Message = "core returned null",
                    };
                }

                return response;
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: the core threw handling op '" + op + "'.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = ex.Message,
                    Stack = ex.ToString(),
                };
            }
            finally
            {
                Exit();
            }
        }

        /// <summary>
        /// A sanitised, fully copied snapshot of the core's own status bag for <c>ping.coreStatus</c>;
        /// <c>null</c> when no core is loaded or a swap is in flight (the ping then omits the key entirely
        /// rather than blocking the transport thread behind a reload). Exceptions from the
        /// core become <c>{ "error": "..." }</c> rather than a failed ping — <c>ping</c> is the call the
        /// human uses to diagnose a broken session, so it must survive a broken core.
        /// Nothing the core handed over is retained (see <see cref="CoreHostLogic.SanitizeStatus"/>).
        /// </summary>
        public Dictionary<string, object?>? DescribeStatusSafe()
        {
            if (!TryEnter(out var core, out _))
            {
                // No core, or a swap in flight — ping simply omits coreStatus rather than blocking.
                return null;
            }

            try
            {
                var raw = core!.DescribeStatus();
                return CoreHostLogic.SanitizeStatus(raw);
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: the core threw from DescribeStatus.", ex);
                return new Dictionary<string, object?>(StringComparer.Ordinal) { ["error"] = ex.Message };
            }
            finally
            {
                Exit();
            }
        }

        /// <summary>
        /// Loads <paramref name="dllPath"/> and makes it the current core. MUST run on the Revit UI
        /// thread: <see cref="ShimApp"/> only reaches it through a <see cref="RequestDispatcher"/> work
        /// item, so it shares the one slot with every run/query/eval and cannot interleave with one.
        /// <paramref name="app"/> is that work item's <see cref="UIApplication"/>; it is not used (a core's
        /// <see cref="IHarnessCore.Start"/> runs with no document by contract, because autoload runs at
        /// <c>OnStartup</c> where there is none) and is present to make the UI-thread requirement explicit
        /// in the signature.
        ///
        /// Sequence — refuse if busy → load → (net48) detach the loader's resolve hook → restore
        /// HOTRELOAD_IMPL_DIR → find the single core type → read the stamp → construct → contract check →
        /// Start(new) bracketed → swap → Stop(old) bracketed and timed → null the old refs → dispose the
        /// old impl → count pinned contexts → write last-core.json. A failure at any step before the swap
        /// leaves the PREVIOUS core serving, untouched.
        /// </summary>
        public PipeResponse Reload(string dllPath, UIApplication app) => LoadCore(dllPath, "reload");

        /// <summary>
        /// Startup autoload (design §19): the hash-verified <c>last-core.json</c> record first, then the
        /// core <c>install-shim</c> deployed next to the shim, else nothing (ping reports
        /// <c>coreLoaded:false</c> and the human runs <c>rvtharness reload-core</c>). Returns whether a
        /// core ended up loaded. Never throws — a failed autoload must not take Revit startup down.
        ///
        /// Runs from <c>OnStartup</c>, where <paramref name="app"/> is null and there is no active
        /// document: <see cref="IHarnessCore.Start"/> is documented to tolerate that and must not touch a
        /// Revit document. <paramref name="localAppDataRoot"/> and <paramref name="revitVersion"/> are the
        /// same values the constructor received.
        /// </summary>
        public bool AutoLoad(UIApplication? app, string localAppDataRoot, string revitVersion)
        {
            try
            {
                LastCoreFilePath = CoreHostLogic.LastCoreFilePath(localAppDataRoot, revitVersion);

                var record = LastCoreRecord.TryLoad(LastCoreFilePath);
                if (CoreHostLogic.RecordMatchesDisk(record, out var reason))
                {
                    SafeInfo("CoreHost: autoloading the last core from '" + record!.AssemblyPath + "' (sha256 verified).");
                    return Succeeded(LoadCore(record.AssemblyPath, "autoload:last-core"));
                }

                SafeInfo("CoreHost: not autoloading from " + CoreHostLogic.LastCoreFileName + " — " + reason + ".");

                var installed = CoreHostLogic.InstalledDefaultCorePath(localAppDataRoot, revitVersion);
                if (File.Exists(installed))
                {
                    SafeInfo("CoreHost: autoloading the installed default core from '" + installed + "'.");
                    return Succeeded(LoadCore(installed, "autoload:installed"));
                }

                SafeInfo(
                    "CoreHost: no core loaded (no usable " + CoreHostLogic.LastCoreFileName + " record and no installed core at '" +
                    installed + "'). Run 'rvtharness reload-core'.");
                return false;
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: autoload failed; continuing with no core.", ex);
                return false;
            }
        }

        /// <summary>
        /// Stops and disposes the current core at shutdown, bracketed and timed exactly like a swap.
        /// Never throws.
        /// </summary>
        public void Shutdown()
        {
            IHarnessCore? core;
            long owner = 0;
            LoadedImpl? impl;

            lock (_gate)
            {
                core = _current;
                impl = _currentImpl;
                owner = _currentOwner;
                _currentOwner = 0;
                _current = null;
                _currentImpl = null;
                _stamp = string.Empty;
                _assemblyPath = string.Empty;
                _contractVersion = 0;
            }

            if (core == null && impl == null)
            {
                return;
            }

            StopCore(core, "shutdown");
            AppEventRelayState.Relay.RevokeOwner(owner);
            core = null;

            try
            {
                impl?.Dispose();
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: disposing the core's loader at shutdown failed.", ex);
            }

            SafeInfo("CoreHost: core stopped and unloaded at shutdown.");
        }

        /// <summary>
        /// The whole load/swap sequence, shared by <see cref="Reload"/> and <see cref="AutoLoad"/>.
        /// <paramref name="trigger"/> is a log-only label. Never throws.
        /// </summary>
        private PipeResponse LoadCore(string dllPath, string trigger)
        {
            var totalSw = Stopwatch.StartNew();

            lock (_gate)
            {
                if (_reloading)
                {
                    return Busy("a core reload is already in progress; retry when it completes.");
                }

                if (_inFlight != 0)
                {
                    return Busy("the core is serving " + _inFlight + " request(s); retry when they complete.");
                }

                _reloading = true;
            }

            try
            {
                return LoadCoreUnderReloadFlag(dllPath, trigger, totalSw);
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: core " + trigger + " failed unexpectedly; the previous core (if any) is untouched.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "core " + trigger + " failed: " + ex.Message,
                    Stack = ex.ToString(),
                };
            }
            finally
            {
                lock (_gate)
                {
                    _reloading = false;
                }
            }
        }

        private PipeResponse LoadCoreUnderReloadFlag(string dllPath, string trigger, Stopwatch totalSw)
        {
            if (string.IsNullOrEmpty(dllPath))
            {
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "core " + trigger + " requires an assemblyPath.",
                };
            }

            // Capture the ambient value BEFORE the load so it can be put back immediately afterwards: the
            // core's loader is long-lived (it must be, the core stays loaded), and leaving HOTRELOAD_IMPL_DIR
            // pointing at the core's folder would misdirect every impl that reads it for the rest of the
            // session. The loader's own Dispose restores the same value again when the core is replaced.
            var priorImplDir = Environment.GetEnvironmentVariable(LoaderNet48.ImplDirEnvVar);

            LoadedImpl impl;
            try
            {
                impl = ImplLoader.LoadCore(dllPath, LogDelegate);
            }
            catch (Exception ex)
            {
                Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, priorImplDir);
                SafeError("CoreHost: failed to load the core from '" + dllPath + "'.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.LoadFailed,
                    Message = "Failed to load core '" + dllPath + "': " + ex.Message,
                    Stack = ex.ToString(),
                };
            }

            // net48: the loader's scoped AssemblyResolve hook must NOT outlive the load, or this long-lived
            // loader would answer (from the core's temp folder) for every later impl's dependencies. The
            // session-wide ProtocolBinder keeps answering for RvtDevHarness.Protocol. No-op on net8.
            try
            {
                impl.DetachResolveHook();
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: detaching the core loader's resolve hook failed.", ex);
            }

            Environment.SetEnvironmentVariable(LoaderNet48.ImplDirEnvVar, priorImplDir);

            var coreType = CoreHostLogic.FindSingleCoreType(impl.LoadedAssembly, out var problem);
            if (coreType == null)
            {
                DisposeQuietly(impl, "rejected core");
                SafeError("CoreHost: " + problem + ".", null);
                return new ErrorResponse
                {
                    Code = ErrorCodes.TypeNotFound,
                    Message = problem,
                };
            }

            var stamp = BuildStamp.TryReadAssemblyMetadata(impl.LoadedAssembly) ?? string.Empty;

            IHarnessCore newCore;
            int newContractVersion;
            try
            {
                newCore = (IHarnessCore)Activator.CreateInstance(coreType)!;
                newContractVersion = newCore.ContractVersion;
            }
            catch (Exception ex)
            {
                DisposeQuietly(impl, "uninstantiable core");
                SafeError("CoreHost: could not construct '" + coreType.FullName + "'.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "could not construct core type '" + coreType.FullName + "': " + ex.Message,
                    Stack = ex.ToString(),
                };
            }

            var contractProblem = CoreHostLogic.CheckContract(newContractVersion);
            if (contractProblem != null)
            {
                newCore = null!;
                DisposeQuietly(impl, "contract-mismatched core");
                SafeError("CoreHost: " + contractProblem + ".", null);
                return new ErrorResponse
                {
                    Code = ErrorCodes.ContractMismatch,
                    Message = contractProblem,
                };
            }

            // Start the NEW core before anything is swapped, bracketed by the rails: a core that fails to
            // start (or tries to open the gate on its way up) leaves the previous core serving.
            // The app-event start scope (WP-1.6a): SubscribeAppEvents is honoured only inside it, and every
            // sink registered there is tagged with this core's owner so it can be revoked wholesale.
            var owner = AppEventRelayState.Relay.NewOwner();
            var startRails = RailSnapshot.Capture();
            try
            {
                using (AppEventRelayState.Relay.EnterStart(owner))
                {
                    newCore.Start(_kernel);
                }
            }
            catch (Exception ex)
            {
                // A core that registered sinks and then threw leaves nothing behind.
                AppEventRelayState.Relay.RevokeOwner(owner);
                RailSnapshot.RestoreIfChanged(startRails, "core:start");
                newCore = null!;
                DisposeQuietly(impl, "core that failed to start");
                SafeError("CoreHost: the new core threw from Start; keeping the previous core.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "core Start failed: " + ex.Message,
                    Stack = ex.ToString(),
                };
            }

            RailSnapshot.RestoreIfChanged(startRails, "core:start");

            IHarnessCore? oldCore;
            LoadedImpl? oldImpl;
            long oldOwner;
            lock (_gate)
            {
                oldCore = _current;
                oldImpl = _currentImpl;
                oldOwner = _currentOwner;
                _currentOwner = owner;

                _current = newCore;
                _currentImpl = impl;
                _stamp = stamp;
                _assemblyPath = dllPath;
                _contractVersion = newContractVersion;
            }

            var replacedPrevious = oldCore != null;
            var stopMs = StopCore(oldCore, "swap");

            // The old core's sinks go BEFORE its context is unloaded below, even when its Stop forgot them.
            AppEventRelayState.Relay.RevokeOwner(oldOwner);

            // PINNING (net8): every reference to the old core must be gone before the old context is
            // unloaded, or the unload leaves a harness-held reference to the old core alive.
            // The kernel's own field is already repointed above; this drops the local.
            oldCore = null;
            DisposeQuietly(oldImpl, "previous core");
            oldImpl = null;

            // Core contexts only (WP-1.15): snippet/impl contexts are not a core pin, and counting them
            // inflated this figure. The count must stay AFTER the dispose above.
            var alcLeaks = CountAliveUnloadedCoreContexts();
            lock (_gate)
            {
                _alcLeaks = alcLeaks;
            }

            var pinned = CoreHostLogic.CorePinnedMessage(alcLeaks);
            if (pinned != null)
            {
                SafeError(pinned, null);
            }

            TryWriteLastCoreRecord(dllPath, stamp);

            totalSw.Stop();

            var summary = JsonCodec.Serialize(new Dictionary<string, object?>
            {
                ["assembly"] = dllPath,
                ["stamp"] = stamp,
                ["contractVersion"] = (long)newContractVersion,
                ["alcLeaks"] = (long)alcLeaks,
                ["stopMs"] = stopMs,
                ["replacedPrevious"] = replacedPrevious,
            });

            SafeInfo("CoreHost: core " + trigger + " OK — " + summary);

            return new RunResultResponse
            {
                Op = Ops.CoreReload,
                Ok = true,
                RevitResult = string.Empty,
                Stamp = stamp,
                Message = summary,
                DurationMs = totalSw.ElapsedMilliseconds,
                AlcLeaks = alcLeaks,
            };
        }

        /// <summary>
        /// Stops <paramref name="core"/> inside a <see cref="RailSnapshot"/> bracket, timing it and logging
        /// at ERROR when it overruns its ~1s contract. Exceptions are swallowed and logged: a core that
        /// cannot stop must not block the swap that is replacing it. Returns the elapsed milliseconds.
        /// </summary>
        private static long StopCore(IHarnessCore? core, string trigger)
        {
            if (core == null)
            {
                return 0;
            }

            var rails = RailSnapshot.Capture();
            var sw = Stopwatch.StartNew();
            try
            {
                core.Stop();
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: the previous core threw from Stop (" + trigger + "); continuing.", ex);
            }
            finally
            {
                sw.Stop();
                RailSnapshot.RestoreIfChanged(rails, "core:stop");
            }

            if (sw.ElapsedMilliseconds > StopBudgetMs)
            {
                SafeError(
                    "CoreHost: the previous core's Stop took " + sw.ElapsedMilliseconds + "ms (" + trigger +
                    "), over the " + StopBudgetMs + "ms contract; it blocked the Revit UI thread for that long.",
                    null);
            }

            return sw.ElapsedMilliseconds;
        }

        private void TryWriteLastCoreRecord(string dllPath, string stamp)
        {
            try
            {
                var record = new LastCoreRecord
                {
                    AssemblyPath = dllPath,
                    Sha256 = CoreHostLogic.Sha256OfFile(dllPath) ?? string.Empty,
                    Stamp = string.IsNullOrEmpty(stamp) ? null : stamp,
                    WrittenUtcTicks = DateTime.UtcNow.Ticks,
                };

                if (string.IsNullOrEmpty(record.Sha256))
                {
                    // Without a hash the record cannot be re-verified, and an unverifiable record must
                    // never be autoloaded — so do not write one at all.
                    SafeError("CoreHost: could not hash '" + dllPath + "'; skipping the autoload record.", null);
                    return;
                }

                record.Save(LastCoreFilePath);
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: could not write '" + LastCoreFilePath + "'; this core will not autoload next session.", ex);
            }
        }

        private static int CountAliveUnloadedCoreContexts()
        {
#if NET
            try
            {
                return LoaderAlc.CountAliveUnloadedCoreContexts();
            }
            catch (Exception)
            {
                return 0;
            }
#else
            // net48 cannot unload an assembly at all, so there is no context to leak.
            return 0;
#endif
        }

        private static bool Succeeded(PipeResponse response) => response is RunResultResponse result && result.Ok;

        private static ErrorResponse Busy(string message) => new ErrorResponse
        {
            Code = ErrorCodes.Busy,
            Message = message,
        };

        private static void DisposeQuietly(LoadedImpl? impl, string what)
        {
            try
            {
                impl?.Dispose();
            }
            catch (Exception ex)
            {
                SafeError("CoreHost: disposing the loader for the " + what + " failed.", ex);
            }
        }

        private static readonly Action<string, Exception?> LogDelegate = (message, ex) =>
        {
            if (ex != null)
            {
                SafeError(message, ex);
            }
            else
            {
                SafeInfo(message);
            }
        };

        private static void SafeInfo(string message)
        {
            try
            {
                ShimLog.Info(message);
            }
            catch (Exception)
            {
                // logging must never throw on the UI thread
            }
        }

        private static void SafeError(string message, Exception? ex)
        {
            try
            {
                ShimLog.Error(message, ex);
            }
            catch (Exception)
            {
                // logging must never throw on the UI thread
            }
        }
    }
}
