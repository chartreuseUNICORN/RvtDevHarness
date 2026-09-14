using System;
using System.Collections.Generic;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.HotLoadTarget
{
    /// <summary>
    /// A minimal <see cref="IHarnessCore"/> used ONLY as a hot-load target, to prove the property the
    /// loaders' Protocol special-case exists for: an <see cref="IHarnessCore"/> implementation loaded
    /// through <c>LoaderAlc</c>/<c>LoaderNet48</c> unifies with the LOADING process's
    /// <c>RvtDevHarness.Protocol</c>, so the test can perform a real cast to the interface rather than
    /// reflecting over a same-named-but-different type.
    ///
    /// This is the one type in this assembly that touches a shared contract; it is still reached by
    /// REFLECTION only from the tests, so the assembly is never pulled into the test's default context.
    /// </summary>
    public sealed class CoreTargetStub : IHarnessCore
    {
        /// <summary>The kernel handed to <see cref="Start"/>, so the test can assert identity across the boundary.</summary>
        public static IHarnessKernel? LastKernel;

        public int ContractVersion => ProtocolConstants.ContractVersion;

        public void Start(IHarnessKernel kernel)
        {
            LastKernel = kernel;
            kernel.Log("info", "stub started", null);
        }

        public void Stop()
        {
            LastKernel = null;
        }

        public PipeResponse HandleRequest(string op, string requestJson, Action? onQueued)
        {
            return new ErrorResponse { Code = "stub", Message = op };
        }

        public IDictionary<string, object?> DescribeStatus()
        {
            return new Dictionary<string, object?> { ["stub"] = true };
        }
    }
}
