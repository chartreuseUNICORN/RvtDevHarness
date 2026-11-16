using System;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Core;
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
        [TestCase(ErrorCodes.Unauthorized)]
        [TestCase(ErrorCodes.PyHostUnavailable)]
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
        public void PreviewRequest_RoundTrips()
        {
            var request = new PreviewRequest
            {
                Id = "req-30",
                AssemblyPath = @"C:\build\Preview.dll",
                FullClassName = "My.Namespace.PreviewCommand",
                TimeoutMs = 9000,
                Label = "north wall",
                Append = true,
            };
            var json = request.Encode();

            var parsed = PipeRequest.Parse(json) as PreviewRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Op, Is.EqualTo(Ops.Preview));
            Assert.That(parsed.Id, Is.EqualTo("req-30"));
            Assert.That(parsed.AssemblyPath, Is.EqualTo(@"C:\build\Preview.dll"));
            Assert.That(parsed.FullClassName, Is.EqualTo("My.Namespace.PreviewCommand"));
            Assert.That(parsed.TimeoutMs, Is.EqualTo(9000L));
            Assert.That(parsed.Label, Is.EqualTo("north wall"));
            Assert.That(parsed.Append, Is.True);
        }

        [Test]
        public void PreviewRequest_LabelAndAppend_DefaultWhenFieldsMissing()
        {
            var json = "{\"v\":1,\"op\":\"preview\",\"id\":\"req-31\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\"}";

            var parsed = PipeRequest.Parse(json) as PreviewRequest;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Label, Is.Empty);
            Assert.That(parsed.Append, Is.False);
            Assert.That(parsed.TimeoutMs, Is.EqualTo(120000L));
        }

        [Test]
        public void PreviewClearRequest_ParsesAsBarePipeRequest()
        {
            // "preview-clear" carries no payload, so it must NOT come back as a RunRequest.
            var json = "{\"v\":1,\"op\":\"preview-clear\",\"id\":\"req-32\"}";

            var parsed = PipeRequest.Parse(json);

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed, Is.Not.InstanceOf<RunRequest>());
            Assert.That(parsed.Op, Is.EqualTo(Ops.PreviewClear));
            Assert.That(parsed.Id, Is.EqualTo("req-32"));
        }

        [Test]
        public void PreviewResultResponse_RoundTrips_IncludingFailuresAndElements()
        {
            var response = new PreviewResultResponse
            {
                Id = "req-33",
                ChangeSetId = "cs-abc",
                State = "awaiting-human",
                Label = "option A",
                OptionIndex = 1,
                OptionCount = 3,
                Added = 4,
                Modified = 2,
                Deleted = 1,
                Failures = new List<string> { "Warning: walls overlap", "Error: join failed" },
                Overlay = "drawn",
                Triangles = 1234,
                Elements = new List<Dictionary<string, object?>>
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = 987654L,
                        ["kind"] = "added",
                        ["category"] = "Walls",
                        ["name"] = "Generic - 8\"",
                    },
                },
                Message = "created 4 walls",
                Stamp = "2026-09-14T12:00:00Z",
                DurationMs = 321,
                AlcLeaks = 0,
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as PreviewResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Type, Is.EqualTo(ResponseTypes.Result));
            Assert.That(parsed.Id, Is.EqualTo("req-33"));
            Assert.That(parsed.ChangeSetId, Is.EqualTo("cs-abc"));
            Assert.That(parsed.State, Is.EqualTo("awaiting-human"));
            Assert.That(parsed.Label, Is.EqualTo("option A"));
            Assert.That(parsed.OptionIndex, Is.EqualTo(1L));
            Assert.That(parsed.OptionCount, Is.EqualTo(3L));
            Assert.That(parsed.Added, Is.EqualTo(4L));
            Assert.That(parsed.Modified, Is.EqualTo(2L));
            Assert.That(parsed.Deleted, Is.EqualTo(1L));
            Assert.That(parsed.Failures, Is.EqualTo(new List<string> { "Warning: walls overlap", "Error: join failed" }));
            Assert.That(parsed.Overlay, Is.EqualTo("drawn"));
            Assert.That(parsed.Triangles, Is.EqualTo(1234L));
            Assert.That(parsed.Elements, Has.Count.EqualTo(1));
            Assert.That(parsed.Elements[0]["id"], Is.EqualTo(987654L));
            Assert.That(parsed.Elements[0]["kind"], Is.EqualTo("added"));
            Assert.That(parsed.Elements[0]["category"], Is.EqualTo("Walls"));
            Assert.That(parsed.Elements[0]["name"], Is.EqualTo("Generic - 8\""));
            Assert.That(parsed.Message, Is.EqualTo("created 4 walls"));
            Assert.That(parsed.Stamp, Is.EqualTo("2026-09-14T12:00:00Z"));
            Assert.That(parsed.DurationMs, Is.EqualTo(321L));
            Assert.That(parsed.AlcLeaks, Is.EqualTo(0L));
        }

        [Test]
        public void PipeResponse_Parse_DispatchesResultWithPreviewOpToPreviewResult()
        {
            // The "result" discriminator is shared; only "op" separates ping / preview / run.
            var json = "{\"type\":\"result\",\"op\":\"preview\",\"id\":\"req-34\",\"state\":\"previewed-empty\"}";

            var parsed = PipeResponse.Parse(json);

            Assert.That(parsed, Is.InstanceOf<PreviewResultResponse>());
            Assert.That(((PreviewResultResponse)parsed).State, Is.EqualTo("previewed-empty"));
            Assert.That(((PreviewResultResponse)parsed).Failures, Is.Empty);
            Assert.That(((PreviewResultResponse)parsed).Elements, Is.Empty);
        }

        [Test]
        public void PingResultResponse_PendingChange_RoundTrips()
        {
            var response = new PingResultResponse
            {
                Id = "req-35",
                Ok = true,
                PendingChange = new Dictionary<string, object?>
                {
                    ["state"] = "awaiting-human",
                    ["selectedIndex"] = 0L,
                    ["optionCount"] = 2L,
                    ["options"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["id"] = "opt-1", ["label"] = "north" },
                    },
                },
            };
            var json = response.Encode();

            var parsed = PipeResponse.Parse(json) as PingResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.PendingChange, Is.Not.Null);
            Assert.That(parsed.PendingChange!["state"], Is.EqualTo("awaiting-human"));
            Assert.That(parsed.PendingChange["selectedIndex"], Is.EqualTo(0L));
            Assert.That(parsed.PendingChange["optionCount"], Is.EqualTo(2L));
            var options = parsed.PendingChange["options"] as List<object?>;
            Assert.That(options, Is.Not.Null);
            Assert.That(((Dictionary<string, object?>)options![0]!)["label"], Is.EqualTo("north"));
        }

        [Test]
        public void PingResultResponse_NullPendingChange_IsOmittedFromTheWire()
        {
            var response = new PingResultResponse { Id = "req-36", Ok = true, PendingChange = null };

            var json = response.Encode();

            Assert.That(json, Does.Not.Contain("pendingChange"));
            var parsed = PipeResponse.Parse(json) as PingResultResponse;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.PendingChange, Is.Null);
        }

        [Test]
        public void PipeResponse_Parse_IgnoresUnknownFields()
        {
            var json = "{\"type\":\"ack\",\"id\":\"req-9\",\"status\":\"queued\",\"extra\":123,\"more\":{\"a\":[1,2,3]}}";

            var parsed = PipeResponse.Parse(json) as AckResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Id, Is.EqualTo("req-9"));
        }

        // --- Protocol v3 (contract 3) ---------------------------------------------------------------

        [TestCase("{\"v\":1,\"op\":\"ping\",\"id\":\"req-40\"}", typeof(PipeRequest), "ping")]
        [TestCase("{\"v\":1,\"op\":\"run\",\"id\":\"req-41\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\"}", typeof(RunRequest), "run")]
        [TestCase("{\"v\":1,\"op\":\"query\",\"id\":\"req-42\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\"}", typeof(RunRequest), "query")]
        [TestCase("{\"v\":1,\"op\":\"preview\",\"id\":\"req-43\",\"assemblyPath\":\"a.dll\",\"fullClassName\":\"T\",\"label\":\"x\"}", typeof(PreviewRequest), "preview")]
        public void PipeRequest_V1ShapedJson_WithoutRunIdOrToken_StillDecodes(string json, Type expectedType, string expectedOp)
        {
            var parsed = PipeRequest.Parse(json);

            Assert.That(parsed, Is.InstanceOf(expectedType));
            Assert.That(parsed.V, Is.EqualTo(1));
            Assert.That(parsed.Op, Is.EqualTo(expectedOp));
            Assert.That(parsed.Id, Does.StartWith("req-4"));
            Assert.That(parsed.RunId, Is.Null);
            Assert.That(parsed.Token, Is.Null);
            if (parsed is RunRequest run)
            {
                Assert.That(run.AssemblyPath, Is.EqualTo("a.dll"));
                Assert.That(run.FullClassName, Is.EqualTo("T"));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PipeRequest_RunIdAndToken_RoundTrip(bool asRunRequest)
        {
            PipeRequest request = asRunRequest
                ? new RunRequest { Id = "req-44", AssemblyPath = "a.dll", FullClassName = "T", RunId = "r-9", Token = "tok-secret" }
                : new PipeRequest { Id = "req-44", RunId = "r-9", Token = "tok-secret" };

            var parsed = PipeRequest.Parse(request.Encode());

            Assert.That(parsed.RunId, Is.EqualTo("r-9"));
            Assert.That(parsed.Token, Is.EqualTo("tok-secret"));
            Assert.That(parsed.Id, Is.EqualTo("req-44"));
            Assert.That(parsed is RunRequest, Is.EqualTo(asRunRequest));
        }

        [Test]
        public void PipeRequest_PreviewRequest_RunIdAndToken_RoundTrip()
        {
            var request = new PreviewRequest
            {
                Id = "req-44p",
                AssemblyPath = "a.dll",
                FullClassName = "T",
                Label = "north",
                RunId = "r-10",
                Token = "tok-preview",
            };

            var parsed = PipeRequest.Parse(request.Encode());

            Assert.That(parsed, Is.InstanceOf<PreviewRequest>());
            Assert.That(parsed.RunId, Is.EqualTo("r-10"));
            Assert.That(parsed.Token, Is.EqualTo("tok-preview"));
            Assert.That(parsed.Id, Is.EqualTo("req-44p"));
        }

        [Test]
        public void PipeRequest_Defaults_VIsTwo_ContractIsThree()
        {
            Assert.That(new PipeRequest().V, Is.EqualTo(2));
            Assert.That(ProtocolConstants.Version, Is.EqualTo(2));
            Assert.That(ProtocolConstants.ContractVersion, Is.EqualTo(3));
            Assert.That(new HarnessCore().ContractVersion, Is.EqualTo(3));
        }

        [Test]
        public void PipeRequest_WithNoRunIdOrToken_EncodeOmitsBothKeys()
        {
            var json = new RunRequest { Id = "req-45", AssemblyPath = "a.dll", FullClassName = "T" }.Encode();

            Assert.That(json, Does.Not.Contain("\"runId\""));
            Assert.That(json, Does.Not.Contain("\"token\""));
            Assert.That(json, Does.Contain("\"v\":2"));
        }

        [TestCase("r-1")]
        [TestCase(null)]
        public void RunResultResponse_RunId_RoundTripsAndIsOmittedWhenNull(string? runId)
        {
            var json = new RunResultResponse { Id = "req-46", Ok = true, RunId = runId }.Encode();

            var parsed = PipeResponse.Parse(json) as RunResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.RunId, Is.EqualTo(runId));
            if (runId == null)
            {
                Assert.That(json, Does.Not.Contain("runId"));
            }
        }

        [Test]
        public void ErrorResponse_RunId_RoundTrips()
        {
            var json = new ErrorResponse { Id = "req-47", Code = ErrorCodes.PyHostUnavailable, Message = "m", RunId = "r-2" }.Encode();

            var parsed = PipeResponse.Parse(json) as ErrorResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.RunId, Is.EqualTo("r-2"));

            var noRunId = new ErrorResponse { Id = "req-48", Code = ErrorCodes.Exception }.Encode();
            Assert.That(noRunId, Does.Not.Contain("runId"));
            Assert.That(((ErrorResponse)PipeResponse.Parse(noRunId)).RunId, Is.Null);
        }

        [Test]
        public void ExitCodes_ZeroToNine_AreUnchanged_AndTenElevenArePresent()
        {
            Assert.That(ExitCodes.Ok, Is.EqualTo(0));
            Assert.That(ExitCodes.Failure, Is.EqualTo(1));
            Assert.That(ExitCodes.NoRevit, Is.EqualTo(2));
            Assert.That(ExitCodes.NoShimPipe, Is.EqualTo(3));
            Assert.That(ExitCodes.ShimStale, Is.EqualTo(4));
            Assert.That(ExitCodes.BusyOrTimeout, Is.EqualTo(5));
            Assert.That(ExitCodes.StaleImplLoad, Is.EqualTo(6));
            Assert.That(ExitCodes.UsageOrConfig, Is.EqualTo(7));
            Assert.That(ExitCodes.GateClosed, Is.EqualTo(8));
            Assert.That(ExitCodes.CoreContractMismatch, Is.EqualTo(9));
            Assert.That(ExitCodes.Unauthorized, Is.EqualTo(10));
            Assert.That(ExitCodes.PyHostUnavailable, Is.EqualTo(11));
            Assert.That(Ops.CorePrefix, Is.EqualTo("core."));
            Assert.That(ErrorCodes.Unauthorized, Is.EqualTo("unauthorized"));
            Assert.That(ErrorCodes.PyHostUnavailable, Is.EqualTo("py-host-unavailable"));
        }

        [Test]
        public void CoreResultResponse_CompactData_RoundTripsByteForByte()
        {
            const string data = "{\"a\":1,\"b\":[true,null,\"x\"],\"c\":{\"d\":2.5}}";
            var json = new CoreResultResponse { Id = "req-49", Op = "core.status", Ok = true, Data = data }.Encode();

            var parsed = PipeResponse.Parse(json) as CoreResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Id, Is.EqualTo("req-49"));
            Assert.That(parsed.Op, Is.EqualTo("core.status"));
            Assert.That(parsed.Ok, Is.True);
            Assert.That(parsed.Data, Is.EqualTo(data));
        }

        [Test]
        public void CoreResultResponse_PrettyData_RoundTripsSemanticallyNotByteForByte()
        {
            const string pretty = "{ \"a\": 1,\n  \"b\": [ true, null, \"x\" ],\n  \"c\": { \"d\": 2.5 } }";
            var json = new CoreResultResponse { Id = "req-50", Op = "core.status", Ok = true, Data = pretty }.Encode();

            var parsed = PipeResponse.Parse(json) as CoreResultResponse;

            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Data, Is.Not.EqualTo(pretty));
            Assert.That(parsed.Data, Is.EqualTo("{\"a\":1,\"b\":[true,null,\"x\"],\"c\":{\"d\":2.5}}"));
        }

        [Test]
        public void CoreResultResponse_NullOrEmptyData_EncodesJsonNull()
        {
            foreach (var data in new string?[] { null, "", "   " })
            {
                var response = new CoreResultResponse { Id = "req-51", Op = "core.x", Ok = true };
                response.Data = data!;

                var json = response.Encode();

                var raw = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
                Assert.That(raw.ContainsKey("data"), Is.True, "data key for [" + data + "]");
                Assert.That(raw["data"], Is.Null, "data value for [" + data + "]");
                Assert.That(raw["ok"], Is.EqualTo(true));
                Assert.That(((CoreResultResponse)PipeResponse.Parse(json)).Data, Is.EqualTo("null"));
            }
        }

        [Test]
        public void CoreResultResponse_InvalidDataJson_EncodesOkFalseAndNullData_DoesNotThrow()
        {
            foreach (var data in new[]
            {
                "{not json",
                "{\"a\":1} trailing",
                new string('[', JsonCodec.MaxDepth + 2),
                "1e999",
                "-1e999",
                new string('9', 400),
                new string('[', 64) + new string(']', 64),
            })
            {
                var response = new CoreResultResponse { Id = "req-52", Op = "core.x", Ok = true, Data = data };
                var label = "input [" + data.Substring(0, Math.Min(40, data.Length)) + "]";

                string json = string.Empty;
                Assert.DoesNotThrow(() => json = response.Encode(), label);

                var raw = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
                Assert.That(raw["ok"], Is.EqualTo(false), label);
                Assert.That(raw["data"], Is.Null, label);
            }
        }

        [Test]
        public void CoreResultResponse_HundredThousandOpenBrackets_EncodesOkFalse_DoesNotThrow()
        {
            var response = new CoreResultResponse { Id = "req-52b", Op = "core.x", Ok = true, Data = new string('[', 100000) };

            string json = string.Empty;
            Assert.DoesNotThrow(() => json = response.Encode());

            var raw = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
            Assert.That(raw["ok"], Is.EqualTo(false));
            Assert.That(raw["data"], Is.Null);
        }

        [Test]
        public void CoreResultResponse_Depth63_Data_EncodesOkTrue_AndRoundTripsThroughParse()
        {
            var data = new string('[', 63) + new string(']', 63);
            var json = new CoreResultResponse { Id = "req-53", Op = "core.x", Ok = true, Data = data }.Encode();

            var raw = (Dictionary<string, object?>)JsonCodec.Parse(json)!;
            Assert.That(raw["ok"], Is.EqualTo(true));
            Assert.That(raw["data"], Is.Not.Null);
            Assert.DoesNotThrow(() => PipeResponse.Parse(json), "the receiver must be able to parse the frame");

            var big = new CoreResultResponse { Id = "req-54", Op = "core.x", Ok = true, Data = "1.5e300" }.Encode();
            var bigRaw = (Dictionary<string, object?>)JsonCodec.Parse(big)!;
            Assert.That(bigRaw["ok"], Is.EqualTo(true));
            Assert.That(bigRaw["data"], Is.EqualTo(1.5e300));
        }

        [Test]
        public void PipeResponseParse_ResultWithNonCoreOp_StillRunResultResponse()
        {
            Assert.That(PipeResponse.Parse("{\"type\":\"result\",\"op\":\"run\",\"id\":\"a\"}"), Is.InstanceOf<RunResultResponse>());
            Assert.That(PipeResponse.Parse("{\"type\":\"result\",\"op\":\"query\",\"id\":\"b\"}"), Is.InstanceOf<RunResultResponse>());
            Assert.That(PipeResponse.Parse("{\"type\":\"result\",\"op\":\"core.status\",\"id\":\"c\"}"), Is.InstanceOf<CoreResultResponse>());
            // The prefix is case-sensitive ordinal: "Core.x" is not a core op.
            Assert.That(PipeResponse.Parse("{\"type\":\"result\",\"op\":\"Core.status\",\"id\":\"d\"}"), Is.InstanceOf<RunResultResponse>());
        }

        [Test]
        public void HarnessCore_AppEventSink_IsNoOp()
        {
            var sink = new HarnessCore().AppEventSink;

            Assert.That(sink.WantsIdle, Is.False);
            Assert.DoesNotThrow(() => sink.OnDocumentOpened(new object()));
            Assert.DoesNotThrow(() => sink.OnDocumentClosing(new object()));
            Assert.DoesNotThrow(() => sink.OnDocumentChanged(new object(), new object()));
            Assert.DoesNotThrow(() => sink.OnIdle(10));
        }

        [Test]
        public void HarnessCore_Start_SubscribesItsOwnSinkOnce()
        {
            var kernel = new FakeHarnessKernel();
            var core = new HarnessCore();

            core.Start(kernel);

            Assert.That(kernel.Subscribed, Has.Count.EqualTo(1));
            Assert.That(ReferenceEquals(kernel.Subscribed[0], core.AppEventSink), Is.True,
                "Start must subscribe the core's own AppEventSink");
        }

        [Test]
        public void HarnessCore_Stop_DisposesTheRegistration()
        {
            var kernel = new FakeHarnessKernel();
            var core = new HarnessCore();
            core.Start(kernel);

            core.Stop();

            Assert.That(kernel.Registrations, Has.Count.EqualTo(1));
            Assert.That(kernel.Registrations[0].DisposeCalls, Is.EqualTo(1));

            core.Stop();

            Assert.That(kernel.Registrations[0].DisposeCalls, Is.EqualTo(1), "a second Stop must dispose nothing");
        }

        [Test]
        public void HarnessCore_Start_SubscribeThrows_StillStarts()
        {
            var kernel = new FakeHarnessKernel { SubscribeThrows = new InvalidOperationException("subscribe boom") };
            var core = new HarnessCore();

            Assert.DoesNotThrow(() => core.Start(kernel));

            var response = core.HandleRequest("core.status", "{}", null);
            Assert.That(response, Is.InstanceOf<CoreResultResponse>(), "expected a routed core result, got: " + response.Encode());
            Assert.That(response is ErrorResponse error && error.Code == ErrorCodes.NoCore, Is.False);
            Assert.DoesNotThrow(() => core.Stop());
        }

        [Test]
        public void HarnessCore_Restart_SubscribesAgain()
        {
            var kernel = new FakeHarnessKernel();
            var core = new HarnessCore();

            core.Start(kernel);
            core.Stop();
            core.Start(kernel);

            Assert.That(kernel.Registrations, Has.Count.EqualTo(2));
            Assert.That(kernel.Registrations[0].DisposeCalls, Is.EqualTo(1));
            Assert.That(kernel.Registrations[1].DisposeCalls, Is.EqualTo(0), "the live registration must not be disposed");
            Assert.That(ReferenceEquals(kernel.Subscribed[1], core.AppEventSink), Is.True);
        }
    }
}
