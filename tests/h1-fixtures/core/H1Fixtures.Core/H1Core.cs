// H1 LIVE-VERIFICATION FIXTURE - THROWAWAY CORE. DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: H1-D10, H1-D12.1..D12.27 (the InvokePython caller), H1-D13, H1-D14, H1-E8, H1-E9, H1-E10, H1-F6.
// Guide: docs\h1-verification-fixtures.md ("Throwaway core").
//
// The REAL core (linked sources) plus "core.h1-*" ops:
//   core.h1-status  -> what this core has recorded (thread ids, armed flags, last results)
//   core.h1-d10     -> kernel.InvokePython from INSIDE a Dispatch work item (UI thread)   expect busy
//   core.h1-d14     -> kernel.InvokePython from HandleRequest (transport thread)          expect py-host-unavailable with no host
//   core.h1-py      -> kernel.InvokePython(pyOp, pyRequest, runId, timeoutMs) - drives the D12 matrix
//   core.h1-arm     -> body {"what":"d13"|"e8-idle"|"e9"|"off"}: arms the app-event sink
// The sink (H1Sink.cs) records thread ids (E8), calls InvokePython from Idling (D13) and opens the gate
// from OnDocumentChanged (E9). Start throws after subscribing when %TEMP%\rvth-h1\e10-start-throws.flag
// exists (E10).
//
// TRUST NOTE: core code runs UNBRACKETED on transport threads. Nothing in this file touches the gate,
// the guard or the Python host slot on a transport thread; the only gate attack (E9) runs inside the
// kernel's app-event bracket, which is the rail under test.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using RvtDevHarness.Protocol;

namespace H1Fixtures.Core
{
    public sealed class H1Core : IHarnessCore
    {
        internal const string OpPrefix = "core.h1-";

        private readonly RvtDevHarness.Core.CoreStatus _status = new RvtDevHarness.Core.CoreStatus();
        private readonly H1Sink _sink;
        private volatile RvtDevHarness.Core.CoreRouter? _router;
        private volatile IHarnessKernel? _kernel;
        private IDisposable? _appEvents;

        public H1Core()
        {
            _sink = new H1Sink(() => _kernel);
        }

        public int ContractVersion => ProtocolConstants.ContractVersion;

        internal static string FlagPath(string name) => Path.Combine(Path.GetTempPath(), "rvth-h1", name);

        public void Start(IHarnessKernel kernel)
        {
            if (kernel == null)
            {
                throw new ArgumentNullException(nameof(kernel));
            }

            _status.MarkStarted(DateTime.UtcNow);
            _kernel = kernel;
            _router = new RvtDevHarness.Core.CoreRouter(kernel, _status);
            _sink.StartThreadId = Environment.CurrentManagedThreadId;

            try { _appEvents = kernel.SubscribeAppEvents(_sink); }
            catch (Exception ex) { _appEvents = null; SafeLog(kernel, "ERROR", "H1 core: app-event subscription failed: " + ex.Message); }

            SafeLog(kernel, "INFO", "H1 THROWAWAY core started (contract v" + ProtocolConstants.ContractVersion +
                                    ", start thread " + _sink.StartThreadId + "). Restore the real core before closing Revit.");

            // H1-E10: subscribe first (above), then throw. The kernel must keep the previous core, log
            // "the new core threw from Start" and revoke this core's sink (no deliveries afterwards).
            if (File.Exists(FlagPath("e10-start-throws.flag")))
            {
                _sink.E10Mode = true;
                SafeLog(kernel, "INFO", "H1 core: e10-start-throws.flag present; throwing from Start after subscribing (deliberate).");
                throw new InvalidOperationException("H1-E10: deliberate throw from Start after SubscribeAppEvents");
            }
        }

        public void Stop()
        {
            var kernel = _kernel;
            var events = Interlocked.Exchange(ref _appEvents, null);
            try { events?.Dispose(); } catch (Exception) { }
            _sink.DisarmAll();
            _router = null;
            _kernel = null;
            SafeLog(kernel, "INFO", "H1 THROWAWAY core stopped.");
        }

        public PipeResponse HandleRequest(string op, string requestJson, Action? onQueued)
        {
            var router = _router;
            var kernel = _kernel;
            if (router == null || kernel == null)
            {
                return new ErrorResponse { Code = ErrorCodes.NoCore, Message = "the H1 throwaway core is not started" };
            }

            if (op == null || !op.StartsWith(OpPrefix, StringComparison.Ordinal))
            {
                return router.Route(op ?? string.Empty, requestJson, onQueued);
            }

            try
            {
                return HandleH1(kernel, op, requestJson ?? string.Empty, onQueued);
            }
            catch (Exception ex)
            {
                SafeLog(kernel, "ERROR", "H1 core: '" + op + "' failed: " + ex.GetType().Name);
                return new ErrorResponse { Code = ErrorCodes.Exception, Message = "H1 core op failed: " + ex.Message };
            }
        }

        public IDictionary<string, object?> DescribeStatus()
        {
            var d = _status.Describe();
            d["h1Fixture"] = "THROWAWAY H1 core loaded - restore with 'rvtharness reload-core' from the repo root before closing Revit";
            return d;
        }

        private PipeResponse HandleH1(IHarnessKernel kernel, string op, string requestJson, Action? onQueued)
        {
            _status.RecordRequest(op);
            var raw = SafeObject(requestJson);
            var runId = Str(raw, "runId");
            var id = Str(raw, "id") ?? string.Empty;

            switch (op.Substring(OpPrefix.Length))
            {
                case "status":
                    return Result(op, _sink.Snapshot());

                case "arm":
                {
                    var what = Str(raw, "what") ?? string.Empty;
                    var armed = _sink.Arm(what);
                    return Result(op, new Dictionary<string, object?> { ["armed"] = armed, ["what"] = what });
                }

                case "d14":
                {
                    // Transport thread, outside any work item: with no host registered the answer must be
                    // py-host-unavailable "no Python host is registered", NOT busy.
                    var tid = Environment.CurrentManagedThreadId;
                    var sw = Stopwatch.StartNew();
                    var answer = kernel.InvokePython("h1.noop", "{}", runId, 5000);
                    sw.Stop();
                    return Result(op, new Dictionary<string, object?>
                    {
                        ["row"] = "H1-D14",
                        ["callerThreadId"] = (long)tid,
                        ["elapsedMs"] = sw.ElapsedMilliseconds,
                        ["invokePython"] = ParseOrText(answer),
                    });
                }

                case "d10":
                {
                    // Inside a work item (Revit UI thread): must be refused at once with busy
                    // "InvokePython must not be called on the Revit UI thread"; Revit must not freeze.
                    // 2000 ms bounds the freeze if that check ever regressed.
                    return kernel.Dispatch(op, id, 30000, app =>
                    {
                        var tid = Environment.CurrentManagedThreadId;
                        var sw = Stopwatch.StartNew();
                        var answer = kernel.InvokePython("h1.noop", "{}", runId, 2000);
                        sw.Stop();
                        _sink.NoteWorkItemThread(tid);
                        return Result(op, new Dictionary<string, object?>
                        {
                            ["row"] = "H1-D10",
                            ["workItemThreadId"] = (long)tid,
                            ["elapsedMs"] = sw.ElapsedMilliseconds,
                            ["invokePython"] = ParseOrText(answer),
                        });
                    }, onQueued);
                }

                case "py":
                {
                    // The D12 sandbox matrix caller: forwards pyRequest verbatim (its top-level "tx" decides
                    // keep/rollback inside the kernel) to the registered Python host.
                    var pyOp = Str(raw, "pyOp") ?? "h1.matrix";
                    string pyRequest;
                    if (raw != null && raw.TryGetValue("pyRequest", out var pr))
                    {
                        pyRequest = pr is string s ? s : JsonCodec.Serialize(pr);
                    }
                    else
                    {
                        pyRequest = "{}";
                    }

                    var timeoutMs = Long(raw, "pyTimeoutMs", 120000);
                    var sw = Stopwatch.StartNew();
                    var answer = kernel.InvokePython(pyOp, pyRequest, runId, timeoutMs);
                    sw.Stop();
                    return Result(op, new Dictionary<string, object?>
                    {
                        ["pyOp"] = pyOp,
                        ["elapsedMs"] = sw.ElapsedMilliseconds,
                        ["pythonHost"] = HostText(kernel),
                        ["invokePython"] = ParseOrText(answer),
                    });
                }

                default:
                    return new ErrorResponse { Code = ErrorCodes.Exception, Message = "unknown H1 op" };
            }
        }

        private static string HostText(IHarnessKernel kernel)
        {
            try
            {
                var h = kernel.PythonHost;
                return h == null ? "(none)" : h.Engine + "|" + h.ExtensionPath;
            }
            catch (Exception)
            {
                return "(unreadable)";
            }
        }

        internal static CoreResultResponse Result(string op, IDictionary<string, object?> data) =>
            new CoreResultResponse { Op = op, Ok = true, Data = JsonCodec.Serialize(data) };

        internal static object? ParseOrText(string? json)
        {
            if (json == null)
            {
                return null;
            }

            try
            {
                return JsonCodec.Parse(json);
            }
            catch (Exception)
            {
                return json;
            }
        }

        private static Dictionary<string, object?>? SafeObject(string json)
        {
            try { return JsonCodec.Parse(json) as Dictionary<string, object?>; }
            catch (Exception) { return null; }
        }

        private static string? Str(Dictionary<string, object?>? raw, string key) =>
            raw != null && raw.TryGetValue(key, out var v) ? v as string : null;

        private static long Long(Dictionary<string, object?>? raw, string key, long fallback)
        {
            if (raw != null && raw.TryGetValue(key, out var v))
            {
                if (v is long l) return l;
                if (v is double d) return (long)d;
            }

            return fallback;
        }

        internal static void SafeLog(IHarnessKernel? kernel, string level, string message)
        {
            try { kernel?.Log(level, message, null); } catch (Exception) { }
        }
    }
}
