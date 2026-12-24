using System;
using System.Collections.Generic;
using RvtDevHarness.Core.Docs;
using RvtDevHarness.Core.Graph;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The core's op table. Runs on a TRANSPORT thread, one instance per started core, holding the kernel
    /// and the status counters.
    ///
    /// The op is a label, never a permission: "run", "query" and "eval" all go to the same
    /// <see cref="RunHandler"/> and the same kernel path, and the transaction gate is still decided on the
    /// loaded TYPE inside the kernel's CommandInvoker. Branching on the op string here would be the start
    /// of a second, string-based permission model, which is exactly what the design forbids.
    ///
    /// "preview" and "preview-clear" have a handler of their own only because their payload and response
    /// shapes differ. That is still not a permission: whether a dry run happens is decided by the
    /// [RvtDevHarness.HarnessPreview] marker on the loaded TYPE inside the kernel, which refuses a marked
    /// type on the ordinary run/query/eval path and an unmarked one on the preview path.
    ///
    /// "core.*" ops are looked up in a Core-owned registry by exact ordinal name; the op remains a label,
    /// not a permission. A registered handler is Core code compiled into this assembly and none takes a
    /// type name or assembly path from the request.
    ///
    /// <see cref="Route"/> never throws. A core that let an exception escape onto a transport thread would
    /// leave the client with a dropped connection instead of an error response.
    /// </summary>
    internal sealed class CoreRouter
    {
        private readonly IHarnessKernel _kernel;
        private readonly CoreStatus _status;
        private readonly GraphOps _graph;

        // "core.<name>" handlers, looked up by exact ordinal name (the part after Ops.CorePrefix). They run
        // on the TRANSPORT thread, unbracketed, like HandleRequest/DescribeStatus (CLAUDE.md: core code runs
        // unbracketed on transport threads). A handler that needs the Revit API must go through
        // _kernel.Dispatch, as RunHandler does: "doc.list", "doc.open", "doc.switch" and "doc.close" do (and the
        // last three check the human-opened gate inside the dispatched work item); "status" and "doc.recent"
        // never touch Revit. The graph.* handlers never dispatch themselves: graph.build starts a transport-side
        // loop that calls Dispatch from its own thread, and graph.status/graph.cancel never touch Revit.
        // A registered name must satisfy ^[a-z0-9.-]{1,64}$, not start with '.', contain no '..' and not be
        // "reload" (the shim rejects every other shape before the Core sees it).
        // Delegate = (fullOp, requestJson, onQueued) -> response.
        private readonly Dictionary<string, Func<string, string, Action?, PipeResponse>> _coreOps;

        internal CoreRouter(IHarnessKernel kernel, CoreStatus status, GraphOps graph)
            : this(kernel, status, graph, RecentFileList.ReadForCurrentUser)
        {
        }

        /// <summary>
        /// Test seam: <paramref name="recentReader"/> replaces the per-user Revit.ini reader behind "doc.recent" and
        /// "doc.open --index", so a routing test never reads the real user's Revit.ini.
        /// </summary>
        internal CoreRouter(IHarnessKernel kernel, CoreStatus status, GraphOps graph, Func<string, RecentFileSnapshot> recentReader)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _status = status ?? throw new ArgumentNullException(nameof(status));
            _graph = graph ?? throw new ArgumentNullException(nameof(graph));
            if (recentReader == null) throw new ArgumentNullException(nameof(recentReader));
            _coreOps = new Dictionary<string, Func<string, string, Action?, PipeResponse>>(StringComparer.Ordinal)
            {
                ["status"] = (op, requestJson, onQueued) => StatusOp(op),

                // Document navigation (WP-DOC). One delegate per verb, so the registry key - not a parse of the
                // op string - picks the code path. Each is Core code compiled into this assembly; none takes a
                // type name or an assembly path from the request.
                ["doc.list"] = (op, requestJson, onQueued) => DocOps.List(_kernel, op, requestJson, onQueued),
                ["doc.recent"] = (op, requestJson, onQueued) => DocOps.Recent(_kernel, op, requestJson, recentReader),
                ["doc.open"] = (op, requestJson, onQueued) =>
                    DocOps.Open(_kernel, op, requestJson, onQueued, DocSessionFactory.Create, recentReader),
                ["doc.switch"] = (op, requestJson, onQueued) => DocOps.Switch(_kernel, op, requestJson, onQueued),
                ["doc.close"] = (op, requestJson, onQueued) => DocOps.Close(_kernel, op, requestJson, onQueued),

                // Model knowledge graph. These ignore onQueued: graph.build answers immediately and runs its
                // extraction loop off the request thread.
                ["graph.build"] = (op, requestJson, onQueued) => _graph.Build(op),
                ["graph.status"] = (op, requestJson, onQueued) => _graph.Status(op),
                ["graph.cancel"] = (op, requestJson, onQueued) => _graph.Cancel(op),
            };
        }

        /// <summary>The registered "core.*" names (without the prefix); a test seam.</summary>
        internal IReadOnlyCollection<string> CoreOpNames => _coreOps.Keys;

        /// <summary>Read-only: serializes the core's own status counters. No Revit API, no kernel call, never reads the body.</summary>
        private PipeResponse StatusOp(string op)
        {
            return new CoreResultResponse { Op = op, Ok = true, Data = JsonCodec.Serialize(_status.Describe()) };
        }

        internal PipeResponse Route(string op, string requestJson, Action? onQueued)
        {
            var opLabel = op ?? string.Empty;
            _status.RecordRequest(opLabel);

            try
            {
                // "ping" and "core-reload" are answered by the KERNEL and never reach a core (both must
                // keep working when no core is loaded or the loaded one is broken). If one ever arrives
                // here it is a kernel routing bug, not a request this core may serve, so it deliberately
                // falls through to the unknown-op answer below.
                if (string.Equals(opLabel, Ops.Run, StringComparison.Ordinal) ||
                    string.Equals(opLabel, Ops.Query, StringComparison.Ordinal) ||
                    string.Equals(opLabel, Ops.Eval, StringComparison.Ordinal))
                {
                    return RunHandler.Handle(_kernel, opLabel, requestJson, onQueued);
                }

                // "preview" and "preview-clear" go to their own handler because they carry a different
                // payload and a different response shape - NOT because the op grants anything. The rule
                // above is unchanged: a preview is only ever a preview because the loaded TYPE carries
                // the [RvtDevHarness.HarnessPreview] marker, which the kernel's CommandInvoker checks;
                // an unmarked type sent down this path is refused there, and a marked one sent down the
                // run/query/eval path above is refused there. Neither decision is made from this string.
                if (string.Equals(opLabel, Ops.Preview, StringComparison.Ordinal) ||
                    string.Equals(opLabel, Ops.PreviewClear, StringComparison.Ordinal))
                {
                    return PreviewHandler.Handle(_kernel, opLabel, requestJson, onQueued);
                }

                // "core.<name>": an exact, ordinal, case-sensitive registry lookup. An unregistered name
                // (empty, upper-case, "reload", anything else) falls through to the unknown-op answer below.
                // "core-reload" (hyphen) does not start with the prefix and is never a core op.
                if (opLabel.StartsWith(Ops.CorePrefix, StringComparison.Ordinal))
                {
                    var name = opLabel.Substring(Ops.CorePrefix.Length);
                    if (_coreOps.TryGetValue(name, out var handler))
                    {
                        return handler(opLabel, requestJson, onQueued) ?? new ErrorResponse
                        {
                            Code = ErrorCodes.Exception,
                            Message = "core op '" + name + "' produced no response",
                        };
                    }
                }

                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = "unknown op '" + opLabel + "'",
                };
            }
            catch (Exception ex)
            {
                SafeLog("routing '" + opLabel + "' failed.", ex);
                return new ErrorResponse
                {
                    Code = ErrorCodes.Exception,
                    Message = ex.Message,
                    Stack = ex.ToString(),
                };
            }
        }

        private void SafeLog(string message, Exception? ex)
        {
            try
            {
                _kernel.Log("ERROR", message, ex);
            }
            catch (Exception)
            {
                // The kernel's logger is documented never to throw; if it ever does, a router on a
                // transport thread still has to produce a response.
            }
        }
    }
}
