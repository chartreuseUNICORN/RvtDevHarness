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
        public void PipeResponse_Parse_IgnoresUnknownFields()
        {
            var json = "{\"type\":\"ack\",\"id\":\"req-9\",\"status\":\"queued\",\"extra\":123,\"more\":{\"a\":[1,2,3]}}";

            var parsed = PipeResponse.Parse(json) as AckResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Id, Is.EqualTo("req-9"));
        }
    }
}
