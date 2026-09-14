using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class MessagesTests
    {
        [Test]
        public void PingRequest_RoundTrips()
        {
            var request = new PipeRequest { V = ProtocolConstants.Version, Op = Ops.Ping, Id = "req-1" };
            var json = request.Encode();

            var parsed = PipeRequest.Parse(json);

            Assert.That(parsed.V, Is.EqualTo(ProtocolConstants.Version));
            Assert.That(parsed.Op, Is.EqualTo(Ops.Ping));
            Assert.That(parsed.Id, Is.EqualTo("req-1"));
        }

        [Test]
        public void RunRequest_RoundTrips()
        {
            var request = new RunRequest
            {
                Id = "req-2",
                AssemblyPath = @"C:\build\Impl.dll",
                FullClassName = "My.Namespace.Command",
                TimeoutMs = 5000,
            };
            var json = request.Encode();

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Run));
            Assert.That(parsed.Id, Is.EqualTo("req-2"));
            Assert.That(parsed.AssemblyPath, Is.EqualTo(@"C:\build\Impl.dll"));
            Assert.That(parsed.FullClassName, Is.EqualTo("My.Namespace.Command"));
            Assert.That(parsed.TimeoutMs, Is.EqualTo(5000L));
        }

        [Test]
        public void RunRequest_TimeoutMs_DefaultsTo120000_WhenFieldMissing()
        {
            var json = "{\"v\":1,\"op\":\"run\",\"id\":\"req-3\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\"}";

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.TimeoutMs, Is.EqualTo(120000L));
        }

        [Test]
        public void RunRequest_Parse_IgnoresUnknownFields()
        {
            var json = "{\"v\":1,\"op\":\"run\",\"id\":\"req-4\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\",\"timeoutMs\":10,\"unexpected\":\"field\",\"nested\":{\"x\":1}}";

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.AssemblyPath, Is.EqualTo("a.dll"));
        }

        [Test]
        public void AckResponse_RoundTrips()
        {
            var response = new AckResponse { Id = "req-1", Status = "queued" };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as AckResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Type, Is.EqualTo(ResponseTypes.Ack));
            Assert.That(parsed.Id, Is.EqualTo("req-1"));
            Assert.That(parsed.Status, Is.EqualTo("queued"));
        }

        [Test]
        public void RunResultResponse_RoundTrips()
        {
            var response = new RunResultResponse
            {
                Id = "req-2",
                Ok = true,
                RevitResult = "Succeeded",
                Message = "done",
                Stamp = "abc123",
                DurationMs = 250,
                AlcLeaks = 0,
                TempFolder = @"C:\temp\run-1",
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as RunResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Type, Is.EqualTo(ResponseTypes.Result));
            Assert.That(parsed.Id, Is.EqualTo("req-2"));
            Assert.That(parsed.Ok, Is.True);
            Assert.That(parsed.RevitResult, Is.EqualTo("Succeeded"));
            Assert.That(parsed.Message, Is.EqualTo("done"));
            Assert.That(parsed.Stamp, Is.EqualTo("abc123"));
            Assert.That(parsed.DurationMs, Is.EqualTo(250L));
            Assert.That(parsed.AlcLeaks, Is.EqualTo(0L));
            Assert.That(parsed.TempFolder, Is.EqualTo(@"C:\temp\run-1"));
        }

        [Test]
        public void RunResultResponse_TempFolder_CanBeNull()
        {
            var response = new RunResultResponse { Id = "req-2", Ok = false, TempFolder = null };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as RunResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.TempFolder, Is.Null);
        }

        [Test]
        public void PingResultResponse_RoundTrips()
        {
            var response = new PingResultResponse
            {
                Id = "req-5",
                Ok = true,
                Pid = 4242,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                ShimHash = "deadbeef",
                CanConstructCommandData = true,
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Type, Is.EqualTo(ResponseTypes.Result));
            Assert.That(parsed.Id, Is.EqualTo("req-5"));
            Assert.That(parsed.Ok, Is.True);
            Assert.That(parsed.Pid, Is.EqualTo(4242L));
            Assert.That(parsed.RevitVersion, Is.EqualTo("2024"));
            Assert.That(parsed.ShimVersion, Is.EqualTo("1.0.0"));
            Assert.That(parsed.ShimHash, Is.EqualTo("deadbeef"));
            Assert.That(parsed.CanConstructCommandData, Is.True);
        }

        [TestCase(ErrorCodes.Busy)]
        [TestCase(ErrorCodes.Denied)]
        [TestCase(ErrorCodes.Timeout)]
        [TestCase(ErrorCodes.LoadFailed)]
        [TestCase(ErrorCodes.TypeNotFound)]
        [TestCase(ErrorCodes.NotACommand)]
        [TestCase(ErrorCodes.Exception)]
        [TestCase(ErrorCodes.Version)]
        public void ErrorResponse_RoundTrips_ForEveryCode(string code)
        {
            var response = new ErrorResponse
            {
                Id = "req-6",
                Code = code,
                Message = "something went wrong",
                Stack = "at Foo.Bar()",
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as ErrorResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Type, Is.EqualTo(ResponseTypes.Error));
            Assert.That(parsed.Code, Is.EqualTo(code));
            Assert.That(parsed.Message, Is.EqualTo("something went wrong"));
            Assert.That(parsed.Stack, Is.EqualTo("at Foo.Bar()"));
        }

        [Test]
        public void ErrorResponse_Stack_CanBeNull()
        {
            var response = new ErrorResponse { Id = "req-7", Code = ErrorCodes.Exception, Message = "oops", Stack = null };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as ErrorResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Stack, Is.Null);
        }

        [Test]
        public void AckResponse_Status_DefaultsToQueued_WhenFieldMissing()
        {
            var json = "{\"type\":\"ack\",\"id\":\"req-8\"}";

            var parsed = PipeResponse.Parse(json) as AckResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Status, Is.EqualTo("queued"));
        }

        [Test]
        public void QueryRequest_RoundTrips_AsARunRequest_PreservingTheOp()
        {
            var request = new RunRequest
            {
                Op = Ops.Query,
                Id = "req-10",
                AssemblyPath = @"C:\build\Snippet.dll",
                FullClassName = "RvtDevHarness.Generated.Snippet",
                TimeoutMs = 5000,
            };
            var json = request.Encode();

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Query));
            Assert.That(parsed.AssemblyPath, Is.EqualTo(@"C:\build\Snippet.dll"));
            Assert.That(parsed.FullClassName, Is.EqualTo("RvtDevHarness.Generated.Snippet"));
            Assert.That(parsed.TimeoutMs, Is.EqualTo(5000L));
        }

        [Test]
        public void EvalRequest_RoundTrips_AsARunRequest_PreservingTheOp()
        {
            var request = new RunRequest
            {
                Op = Ops.Eval,
                Id = "req-11",
                AssemblyPath = @"C:\build\Snippet.dll",
                FullClassName = "RvtDevHarness.Generated.Snippet",
            };
            var json = request.Encode();

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Eval));
        }

        [Test]
        public void RunRequest_Op_DefaultsToRun_WhenTheFieldIsMissing()
        {
            var json = "{\"v\":1,\"op\":\"run\",\"id\":\"req-12\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\"}";

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Run));
        }

        [TestCase("query")]
        [TestCase("eval")]
        public void RunResultResponse_RoundTrips_PreservingTheOp(string op)
        {
            var response = new RunResultResponse
            {
                Id = "req-13",
                Op = op,
                Ok = true,
                RevitResult = "Succeeded",
                Message = "{\"title\":\"Project1\"}",
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as RunResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(op));
            Assert.That(parsed.Message, Is.EqualTo("{\"title\":\"Project1\"}"));
        }

        [Test]
        public void RunResultResponse_Op_DefaultsToRun()
        {
            var response = new RunResultResponse { Id = "req-14", Ok = true };

            var parsed = PipeResponse.Parse(response.Encode()) as RunResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Run));
        }

        [Test]
        public void PingResultResponse_RoundTrips_GateGuardAndHttpPort()
        {
            var response = new PingResultResponse
            {
                Id = "req-15",
                Ok = true,
                Pid = 4242,
                RevitVersion = "2024",
                ShimVersion = "1.0.0",
                ShimHash = "deadbeef",
                CanConstructCommandData = true,
                GateOpen = true,
                SaveGuardActive = false,
                HttpPort = 51234,
            };

            var parsed = PipeResponse.Parse(response.Encode()) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.GateOpen, Is.True);
            Assert.That(parsed.SaveGuardActive, Is.False);
            Assert.That(parsed.HttpPort, Is.EqualTo(51234L));
        }

        [Test]
        public void PingResultResponse_GateFields_DefaultToTheSafeValues_WhenMissing()
        {
            // An older shim answers without the new fields; the CLI must not read that as "gate open".
            var json = "{\"type\":\"result\",\"op\":\"ping\",\"id\":\"req-16\",\"ok\":true}";

            var parsed = PipeResponse.Parse(json) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.GateOpen, Is.False);
            Assert.That(parsed.SaveGuardActive, Is.False);
            Assert.That(parsed.HttpPort, Is.EqualTo(0L));
        }

        [Test]
        public void ErrorResponse_RoundTrips_GateClosed()
        {
            var response = new ErrorResponse
            {
                Id = "req-17",
                Code = ErrorCodes.GateClosed,
                Message = "Transaction gate is closed",
            };

            var parsed = PipeResponse.Parse(response.Encode()) as ErrorResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Code, Is.EqualTo("gate-closed"));
        }

        [Test]
        public void PingResultResponse_CoreFields_RoundTrip_IncludingNestedCoreStatus()
        {
            var response = new PingResultResponse
            {
                Id = "req-20",
                Ok = true,
                CoreLoaded = true,
                CoreStamp = "stamp-abc",
                CoreAssembly = @"C:\core\RvtDevHarness.Core.dll",
                CoreContractVersion = ProtocolConstants.ContractVersion,
                CoreAlcLeaks = 2,
                CoreStatus = new Dictionary<string, object?>
                {
                    ["coreVersion"] = "1.2.3",
                    ["requestsHandled"] = 7L,
                    ["healthy"] = true,
                    ["handlers"] = new List<object?> { "run", "query", "eval" },
                },
            };

            var parsed = PipeResponse.Parse(response.Encode()) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.CoreLoaded, Is.True);
            Assert.That(parsed.CoreStamp, Is.EqualTo("stamp-abc"));
            Assert.That(parsed.CoreAssembly, Is.EqualTo(@"C:\core\RvtDevHarness.Core.dll"));
            Assert.That(parsed.CoreContractVersion, Is.EqualTo((long)ProtocolConstants.ContractVersion));
            Assert.That(parsed.CoreAlcLeaks, Is.EqualTo(2L));
            Assert.That(parsed.CoreStatus, Is.Not.Null);
            Assert.That(parsed.CoreStatus!["coreVersion"], Is.EqualTo("1.2.3"));
            Assert.That(parsed.CoreStatus["requestsHandled"], Is.EqualTo(7L));
            Assert.That(parsed.CoreStatus["healthy"], Is.EqualTo(true));
            Assert.That(parsed.CoreStatus["handlers"], Is.EqualTo(new List<object?> { "run", "query", "eval" }));
        }

        [Test]
        public void PingResultResponse_NullCoreStatus_IsOmittedFromTheWire()
        {
            var response = new PingResultResponse { Id = "req-21", Ok = true, CoreLoaded = false };

            var json = response.Encode();

            Assert.That(json, Does.Not.Contain("coreStatus"));
            var parsed = PipeResponse.Parse(json) as PingResultResponse;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.CoreStatus, Is.Null);
        }

        [Test]
        public void PingResultResponse_CoreFields_DefaultToNoCore_WhenMissing()
        {
            // An older shim answers without any core field; the CLI must read that as "no core loaded".
            var json = "{\"type\":\"result\",\"op\":\"ping\",\"id\":\"req-22\",\"ok\":true,\"pid\":42}";

            var parsed = PipeResponse.Parse(json) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.CoreLoaded, Is.False);
            Assert.That(parsed.CoreStamp, Is.Empty);
            Assert.That(parsed.CoreAssembly, Is.Empty);
            Assert.That(parsed.CoreContractVersion, Is.EqualTo(0L));
            Assert.That(parsed.CoreAlcLeaks, Is.EqualTo(0L));
            Assert.That(parsed.CoreStatus, Is.Null);
        }

        [Test]
        public void CoreReloadRequest_ParsesAsRunRequest()
        {
            var json = "{\"op\":\"core-reload\",\"assemblyPath\":\"x.dll\"}";

            var parsed = PipeRequest.Parse(json) as RunRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.CoreReload));
            Assert.That(parsed.AssemblyPath, Is.EqualTo("x.dll"));
            Assert.That(parsed.FullClassName, Is.Empty);
        }

        [Test]
        public void UnknownOp_ParsesAsBarePipeRequest()
        {
            var json = "{\"v\":1,\"op\":\"not-a-real-op\",\"id\":\"req-23\"}";

            var parsed = PipeRequest.Parse(json);

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed, Is.Not.InstanceOf<RunRequest>());
            Assert.That(parsed.Op, Is.EqualTo("not-a-real-op"));
            Assert.That(parsed.Id, Is.EqualTo("req-23"));
        }

        [Test]
        public void PipeResponse_Parse_IgnoresUnknownFields()
        {
            var json = "{\"type\":\"ack\",\"id\":\"req-9\",\"status\":\"queued\",\"extra\":123,\"more\":{\"a\":[1,2,3]}}";

            var parsed = PipeResponse.Parse(json) as AckResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Id, Is.EqualTo("req-9"));
        }
    }
}
