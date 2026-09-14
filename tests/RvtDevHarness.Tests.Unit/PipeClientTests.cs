using System;
using NUnit.Framework;
using RvtDevHarness.Cli;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class PipeClientTests
    {
        private static RunRequest MakeRequest()
        {
            return new RunRequest
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                AssemblyPath = @"C:\repo\bin\Debug\Impl.dll",
                FullClassName = "My.Namespace.HelloCommand",
                TimeoutMs = 120000,
            };
        }

        [Test]
        public void Success_ReturnsOkWithResultFields()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Success);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Ok));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Ok, Is.True);
            Assert.That(result.Result!.Stamp, Is.EqualTo("s1"));
            Assert.That(result.Result!.DurationMs, Is.EqualTo(42));
            Assert.That(result.Error, Is.Null);
            Assert.That(result.TransportProblem, Is.Null);
        }

        [Test]
        public void CommandFailed_ReturnsFailureExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.CommandFailed);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(result.Result, Is.Not.Null);
            Assert.That(result.Result!.Ok, Is.False);
        }

        [Test]
        public void ExceptionError_ReturnsFailureExitCodeWithStack()
        {
            using var server = new FakeShimServer(ShimServerBehavior.ExceptionError);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.Failure));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Exception));
            Assert.That(result.Error!.Stack, Does.Contain("Some.Method"));
        }

        [Test]
        public void Busy_ReturnsBusyOrTimeoutExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Busy);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Busy));
        }

        [Test]
        public void Timeout_ClientDeadlineElapses_ReturnsBusyOrTimeoutWithTransportProblem()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Timeout);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(2));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Is.Not.Null);
            Assert.That(result.TransportProblem, Does.Contain("Timed out"));
        }

        [Test]
        public void VersionReject_ReturnsUsageOrConfigExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.VersionReject);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.UsageOrConfig));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.Version));
        }

        [Test]
        public void GateClosed_ReturnsGateClosedExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.GateClosed);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.GateClosed));
            Assert.That(result.ExitCode, Is.EqualTo(8));
            Assert.That(result.Error, Is.Not.Null);
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.GateClosed));
        }

        [Test]
        public void Disconnect_ReturnsBusyOrTimeoutWithTransportProblem()
        {
            using var server = new FakeShimServer(ShimServerBehavior.Disconnect);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.BusyOrTimeout));
            Assert.That(result.TransportProblem, Is.Not.Null);
        }

        [Test]
        public void ContractMismatch_MapsToCoreContractMismatchExitCode()
        {
            using var server = new FakeShimServer(ShimServerBehavior.ContractMismatch);

            var result = PipeClient.ExecuteRun(server.PipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.CoreContractMismatch));
            Assert.That(result.Error!.Code, Is.EqualTo(ErrorCodes.ContractMismatch));
        }

        [Test]
        public void NoCore_MapsToFailureExitCode()
        {
            Assert.That(PipeClient.MapErrorExitCode(ErrorCodes.NoCore), Is.EqualTo(ExitCodes.Failure));
        }

        [Test]
        public void NoServerListening_ReturnsNoShimPipeWithTransportProblem()
        {
            var pipeName = "rvtharness-test-" + Guid.NewGuid().ToString("N");

            var result = PipeClient.ExecuteRun(pipeName, MakeRequest(), TimeSpan.FromSeconds(10));

            Assert.That(result.ExitCode, Is.EqualTo(ExitCodes.NoShimPipe));
            Assert.That(result.TransportProblem, Is.Not.Null);
        }
    }
}
