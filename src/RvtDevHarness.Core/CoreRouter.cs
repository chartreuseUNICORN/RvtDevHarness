using System;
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
    /// <see cref="Route"/> never throws. A core that let an exception escape onto a transport thread would
    /// leave the client with a dropped connection instead of an error response.
    /// </summary>
    internal sealed class CoreRouter
    {
        private readonly IHarnessKernel _kernel;
        private readonly CoreStatus _status;

        internal CoreRouter(IHarnessKernel kernel, CoreStatus status)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _status = status ?? throw new ArgumentNullException(nameof(status));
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
