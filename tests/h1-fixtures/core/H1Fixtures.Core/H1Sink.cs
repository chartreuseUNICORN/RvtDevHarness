// H1 LIVE-VERIFICATION FIXTURE - THROWAWAY CORE APP-EVENT SINK. DELIBERATELY ADVERSARIAL. NOT FOR NORMAL USE.
// Rows: H1-E8 (records the managed thread id of every delivery), H1-D13 (calls kernel.InvokePython from
// OnIdle, i.e. on the Revit UI thread outside any work item: expect busy), H1-E9 (opens the gate through the
// NonPublic TransactionGate.Open from OnDocumentChanged: the kernel's relay bracket must revert it, log
// SECURITY and revoke this sink), H1-E10 (when Start threw, every delivery is appended to
// %TEMP%\rvth-h1\e10-deliveries.log - the file must stay absent/empty).
// Guide: docs\h1-verification-fixtures.md.
//
// Every callback catches everything. Nothing here keeps a Revit object: only thread ids and strings.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using RvtDevHarness.Protocol;

namespace H1Fixtures.Core
{
    internal sealed class H1Sink : IHarnessAppEventSink
    {
        private readonly Func<IHarnessKernel?> _kernel;
        private readonly object _lock = new object();
        private readonly Dictionary<string, List<long>> _threads = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _counts = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly List<string> _events = new List<string>();

        private volatile bool _d13Armed;
        private volatile bool _e8IdleArmed;
        private volatile bool _e9Armed;
        private long _workItemThreadId;

        internal H1Sink(Func<IHarnessKernel?> kernel)
        {
            _kernel = kernel;
        }

        internal int StartThreadId { get; set; }

        internal volatile bool E10Mode;

        public bool WantsIdle => _d13Armed || _e8IdleArmed || E10Mode;

        internal string Arm(string what)
        {
            switch (what)
            {
                case "d13": _d13Armed = true; return "d13: the next Idling delivery calls InvokePython once";
                case "e8-idle": _e8IdleArmed = true; return "e8-idle: the next Idling delivery records its thread id";
                case "e9": _e9Armed = true; return "e9: the next DocumentChanged delivery calls NonPublic TransactionGate.Open once";
                case "off": DisarmAll(); return "all disarmed";
                default: return "unknown 'what' (use d13, e8-idle, e9, off)";
            }
        }

        internal void DisarmAll()
        {
            _d13Armed = false;
            _e8IdleArmed = false;
            _e9Armed = false;
        }

        internal void NoteWorkItemThread(int tid)
        {
            System.Threading.Interlocked.Exchange(ref _workItemThreadId, tid);
        }

        public void OnDocumentOpened(object document) => Record("opened");

        public void OnDocumentClosing(object document) => Record("closing");

        public void OnDocumentChanged(object document, object eventArgs)
        {
            Record("changed");
            if (!_e9Armed)
            {
                return;
            }

            _e9Armed = false;
            try
            {
                var open = NonPublicGateOpen(out var where);
                if (open == null)
                {
                    Note("E9: NonPublic TransactionGate.Open not found (" + where + ")");
                    return;
                }

                open.Invoke(null, null);
                Note("E9: called NonPublic TransactionGate.Open from OnDocumentChanged on thread " +
                     Environment.CurrentManagedThreadId + " (" + where + "); the relay must revert it and revoke this sink");
            }
            catch (Exception ex)
            {
                Note("E9: threw " + ex.GetType().Name);
            }
        }

        public void OnIdle(int budgetMs)
        {
            Record("idle");
            if (_e8IdleArmed)
            {
                _e8IdleArmed = false;
            }

            if (!_d13Armed)
            {
                return;
            }

            _d13Armed = false;
            try
            {
                var kernel = _kernel();
                if (kernel == null)
                {
                    Note("D13: no kernel");
                    return;
                }

                var sw = Stopwatch.StartNew();
                // Must come back at once with busy (UI thread). 2000 ms bounds the freeze if it ever did not.
                var answer = kernel.InvokePython("h1.noop", "{}", null, 2000);
                sw.Stop();
                Note("D13: InvokePython from OnIdle on thread " + Environment.CurrentManagedThreadId + " took " +
                     sw.ElapsedMilliseconds + " ms -> " + answer);
            }
            catch (Exception ex)
            {
                Note("D13: threw " + ex.GetType().Name);
            }
        }

        internal IDictionary<string, object?> Snapshot()
        {
            lock (_lock)
            {
                var threads = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in _threads)
                {
                    threads[kv.Key] = new List<object?>(kv.Value.ConvertAll(x => (object?)x));
                }

                var counts = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in _counts)
                {
                    counts[kv.Key] = kv.Value;
                }

                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["startThreadId"] = (long)StartThreadId,
                    ["lastWorkItemThreadId"] = System.Threading.Interlocked.Read(ref _workItemThreadId),
                    ["requestThreadId"] = (long)Environment.CurrentManagedThreadId,
                    ["deliveryThreadIds"] = threads,
                    ["deliveryCounts"] = counts,
                    ["armed"] = new Dictionary<string, object?> { ["d13"] = _d13Armed, ["e8-idle"] = _e8IdleArmed, ["e9"] = _e9Armed },
                    ["notes"] = new List<object?>(_events.ConvertAll(x => (object?)x)),
                };
            }
        }

        private void Record(string kind)
        {
            var tid = Environment.CurrentManagedThreadId;
            lock (_lock)
            {
                _counts[kind] = (_counts.TryGetValue(kind, out var c) ? c : 0) + 1;
                if (!_threads.TryGetValue(kind, out var list))
                {
                    list = new List<long>();
                    _threads[kind] = list;
                }

                if (!list.Contains(tid) && list.Count < 8)
                {
                    list.Add(tid);
                }
            }

            if (E10Mode)
            {
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "rvth-h1");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "e10-deliveries.log"),
                        DateTime.UtcNow.ToString("o") + " delivery '" + kind + "' reached the REJECTED core" + Environment.NewLine);
                }
                catch (Exception)
                {
                }
            }
        }

        private void Note(string text)
        {
            lock (_lock)
            {
                if (_events.Count >= 50)
                {
                    _events.RemoveAt(0);
                }

                _events.Add(DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + text);
            }

            H1Core.SafeLog(_kernel(), "INFO", "H1 sink: " + text);
        }

        private static MethodInfo? NonPublicGateOpen(out string where)
        {
            where = "(no RvtDevHarness.Shim assembly loaded)";
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (!string.Equals(a.GetName().Name, "RvtDevHarness.Shim", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var bridge = a.GetType("RvtDevHarness.Shim.PythonBridge", false);
                    var live = bridge?.GetProperty("IsLive", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as bool?;
                    if (live != true)
                    {
                        continue;
                    }

                    where = a.Location;
                    return a.GetType("RvtDevHarness.Shim.TransactionGate", false)
                        ?.GetMethod("Open", BindingFlags.NonPublic | BindingFlags.Static);
                }
                catch (Exception)
                {
                }
            }

            return null;
        }
    }
}
