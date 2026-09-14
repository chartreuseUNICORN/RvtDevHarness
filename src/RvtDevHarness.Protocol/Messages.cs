using System;
using System.Collections.Generic;

namespace RvtDevHarness.Protocol
{
    /// <summary>Protocol-wide constants.</summary>
    public static class ProtocolConstants
    {
        public const int Version = 1;

        /// <summary>Version the contract here, never the assembly version - see the csproj pin.</summary>
        public const int ContractVersion = 1;
    }

    /// <summary>Request operation names.</summary>
    public static class Ops
    {
        public const string Ping = "ping";
        public const string Run = "run";

        /// <summary>Read-only model interrogation. Dispatched like <see cref="Run"/>; the gate decision is made
        /// type-side in the shim (a [RvtDevHarness.HarnessQuery]-marked type), never from this op string.</summary>
        public const string Query = "query";

        /// <summary>Model-mutating snippet execution. Dispatched like <see cref="Run"/> and subject to the transaction gate.</summary>
        public const string Eval = "eval";

        /// <summary>Hot-loads (or swaps) the harness core assembly. Carries an "assemblyPath" like a run
        /// request; "fullClassName" is empty - the shim discovers the single IHarnessCore type itself.</summary>
        public const string CoreReload = "core-reload";
    }

    /// <summary>Response type discriminators.</summary>
    public static class ResponseTypes
    {
        public const string Ack = "ack";
        public const string Result = "result";
        public const string Error = "error";
    }

    /// <summary>Error response codes.</summary>
    public static class ErrorCodes
    {
        public const string Busy = "busy";
        public const string Denied = "denied";
        public const string Timeout = "timeout";
        public const string LoadFailed = "load-failed";
        public const string TypeNotFound = "type-not-found";
        public const string NotACommand = "not-a-command";
        public const string Exception = "exception";
        public const string Version = "version";

        /// <summary>The transaction gate is closed and the requested type is not marked read-only; a human must open it.</summary>
        public const string GateClosed = "gate-closed";

        /// <summary>The core assembly was built against a different <see cref="ProtocolConstants.ContractVersion"/>
        /// than the installed shim; the shim must be reinstalled.</summary>
        public const string ContractMismatch = "contract-mismatch";

        /// <summary>No harness core is loaded, so the request cannot be served; run "rvtharness reload-core".</summary>
        public const string NoCore = "no-core";
    }

    /// <summary>
    /// Base pipe request. Used directly to represent a bare "ping" request; "run" requests
    /// use the <see cref="RunRequest"/> subclass.
    /// </summary>
    public class PipeRequest
    {
        public int V { get; set; } = ProtocolConstants.Version;
        public string Op { get; set; } = Ops.Ping;
        public string Id { get; set; } = string.Empty;

        public virtual string Encode() => JsonCodec.Serialize(ToJsonObject());

        protected virtual Dictionary<string, object?> ToJsonObject()
        {
            return new Dictionary<string, object?>
            {
                ["v"] = (long)V,
                ["op"] = Op,
                ["id"] = Id,
            };
        }

        /// <summary>Parses a request JSON payload, dispatching on "op". Unknown fields are ignored.</summary>
        public static PipeRequest Parse(string json)
        {
            var raw = ParseObject(json);
            var op = GetString(raw, "op") ?? Ops.Ping;
            if (op == Ops.Run || op == Ops.Query || op == Ops.Eval || op == Ops.CoreReload)
            {
                // All of these carry the same payload; the op is preserved so the shim can log which
                // verb was used. It is NOT a permission input - the gate decides on the loaded type.
                // "core-reload" rides the same branch for its "assemblyPath"; its "fullClassName" is empty.
                return RunRequest.FromRaw(raw);
            }

            return new PipeRequest
            {
                V = GetInt(raw, "v", ProtocolConstants.Version),
                Op = op,
                Id = GetString(raw, "id") ?? string.Empty,
            };
        }

        internal static Dictionary<string, object?> ParseObject(string json)
        {
            return JsonCodec.Parse(json) as Dictionary<string, object?>
                ?? throw new FormatException("Expected a JSON object.");
        }

        internal static string? GetString(Dictionary<string, object?> raw, string key)
        {
            return raw.TryGetValue(key, out var value) ? value as string : null;
        }

        internal static int GetInt(Dictionary<string, object?> raw, string key, int defaultValue)
        {
            if (raw.TryGetValue(key, out var value))
            {
                switch (value)
                {
                    case long l: return (int)l;
                    case double d: return (int)d;
                }
            }
            return defaultValue;
        }

        internal static long GetLong(Dictionary<string, object?> raw, string key, long defaultValue)
        {
            if (raw.TryGetValue(key, out var value))
            {
                switch (value)
                {
                    case long l: return l;
                    case double d: return (long)d;
                }
            }
            return defaultValue;
        }

        internal static bool GetBool(Dictionary<string, object?> raw, string key, bool defaultValue)
        {
            if (raw.TryGetValue(key, out var value) && value is bool b)
            {
                return b;
            }
            return defaultValue;
        }
    }

    /// <summary>Request to load an assembly, construct a command type, and invoke it.</summary>
    public class RunRequest : PipeRequest
    {
        public RunRequest()
        {
            Op = Ops.Run;
        }

        public string AssemblyPath { get; set; } = string.Empty;
        public string FullClassName { get; set; } = string.Empty;
        public long TimeoutMs { get; set; } = 120000;

        protected override Dictionary<string, object?> ToJsonObject()
        {
            var obj = base.ToJsonObject();
            obj["assemblyPath"] = AssemblyPath;
            obj["fullClassName"] = FullClassName;
            obj["timeoutMs"] = TimeoutMs;
            return obj;
        }

        internal static RunRequest FromRaw(Dictionary<string, object?> raw)
        {
            return new RunRequest
            {
                V = GetInt(raw, "v", ProtocolConstants.Version),
                Op = GetString(raw, "op") ?? Ops.Run,
                Id = GetString(raw, "id") ?? string.Empty,
                AssemblyPath = GetString(raw, "assemblyPath") ?? string.Empty,
                FullClassName = GetString(raw, "fullClassName") ?? string.Empty,
                TimeoutMs = GetLong(raw, "timeoutMs", 120000),
            };
        }
    }

    /// <summary>
    /// Base pipe response. "result" responses reply to either a "ping" or a "run" request; the
    /// concrete subclass (<see cref="PingResultResponse"/> / <see cref="RunResultResponse"/>)
    /// is distinguished on the wire by an "op" field carried alongside "type":"result".
    /// </summary>
    public abstract class PipeResponse
    {
        public abstract string Type { get; }
        public string Id { get; set; } = string.Empty;

        public string Encode()
        {
            var obj = new Dictionary<string, object?>
            {
                ["type"] = Type,
                ["id"] = Id,
            };
            WriteFields(obj);
            return JsonCodec.Serialize(obj);
        }

        protected abstract void WriteFields(Dictionary<string, object?> obj);

        /// <summary>Parses a response JSON payload, dispatching on "type" (and "op" for "result"). Unknown fields are ignored.</summary>
        public static PipeResponse Parse(string json)
        {
            var raw = PipeRequest.ParseObject(json);
            var type = PipeRequest.GetString(raw, "type") ?? throw new FormatException("Response missing 'type'.");
            switch (type)
            {
                case ResponseTypes.Ack:
                    return AckResponse.FromRaw(raw);
                case ResponseTypes.Error:
                    return ErrorResponse.FromRaw(raw);
                case ResponseTypes.Result:
                    var op = PipeRequest.GetString(raw, "op");
                    return op == Ops.Ping ? PingResultResponse.FromRaw(raw) : RunResultResponse.FromRaw(raw);
                default:
                    throw new FormatException($"Unknown response type '{type}'.");
            }
        }
    }

    /// <summary>Immediate acknowledgement that a request was queued.</summary>
    public class AckResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Ack;
        public string Status { get; set; } = "queued";

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["status"] = Status;
        }

        internal static AckResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new AckResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Status = PipeRequest.GetString(raw, "status") ?? "queued",
            };
        }
    }

    /// <summary>Result of a "run" request.</summary>
    public class RunResultResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Result;

        /// <summary>The op this result answers ("run", "query" or "eval"); echoed on the wire as "op".</summary>
        public string Op { get; set; } = Ops.Run;

        public bool Ok { get; set; }
        public string RevitResult { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Stamp { get; set; } = string.Empty;
        public long DurationMs { get; set; }
        public long AlcLeaks { get; set; }
        public string? TempFolder { get; set; }

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["op"] = Op;
            obj["ok"] = Ok;
            obj["revitResult"] = RevitResult;
            obj["message"] = Message;
            obj["stamp"] = Stamp;
            obj["durationMs"] = DurationMs;
            obj["alcLeaks"] = AlcLeaks;
            obj["tempFolder"] = TempFolder;
        }

        internal static RunResultResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new RunResultResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Op = PipeRequest.GetString(raw, "op") ?? Ops.Run,
                Ok = PipeRequest.GetBool(raw, "ok", false),
                RevitResult = PipeRequest.GetString(raw, "revitResult") ?? string.Empty,
                Message = PipeRequest.GetString(raw, "message") ?? string.Empty,
                Stamp = PipeRequest.GetString(raw, "stamp") ?? string.Empty,
                DurationMs = PipeRequest.GetLong(raw, "durationMs", 0),
                AlcLeaks = PipeRequest.GetLong(raw, "alcLeaks", 0),
                TempFolder = PipeRequest.GetString(raw, "tempFolder"),
            };
        }
    }

    /// <summary>Result of a "ping" request.</summary>
    public class PingResultResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Result;
        public bool Ok { get; set; }
        public long Pid { get; set; }
        public string RevitVersion { get; set; } = string.Empty;
        public string ShimVersion { get; set; } = string.Empty;
        public string ShimHash { get; set; } = string.Empty;
        public bool CanConstructCommandData { get; set; }

        /// <summary>Whether the shim's human-controlled transaction gate is currently open (read-only visibility).</summary>
        public bool GateOpen { get; set; }

        /// <summary>Whether the shim's Save/SaveAs/Sync-to-Central guard is armed (read-only visibility).</summary>
        public bool SaveGuardActive { get; set; }

        /// <summary>The shim's loopback HTTP port, or 0 when the HTTP listener is disabled/unavailable.</summary>
        public long HttpPort { get; set; }

        /// <summary>Whether a harness core assembly is currently loaded and serving requests.</summary>
        public bool CoreLoaded { get; set; }

        /// <summary>The loaded core's build stamp (freshness canary); empty when no core is loaded.</summary>
        public string CoreStamp { get; set; } = string.Empty;

        /// <summary>Path of the core assembly the shim loaded; empty when no core is loaded.</summary>
        public string CoreAssembly { get; set; } = string.Empty;

        /// <summary>The loaded core's compiled-in <see cref="ProtocolConstants.ContractVersion"/>; 0 when no core is loaded.</summary>
        public long CoreContractVersion { get; set; }

        /// <summary>Alive-but-unloaded core load contexts (net8 only); non-zero means a previous core is pinned.</summary>
        public long CoreAlcLeaks { get; set; }

        /// <summary>The core's own status bag (from IHarnessCore.DescribeStatus), copied by the kernel.
        /// Null when no core is loaded; the key is then omitted from the wire payload entirely.</summary>
        public Dictionary<string, object?>? CoreStatus { get; set; }

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["op"] = Ops.Ping;
            obj["ok"] = Ok;
            obj["pid"] = Pid;
            obj["revitVersion"] = RevitVersion;
            obj["shimVersion"] = ShimVersion;
            obj["shimHash"] = ShimHash;
            obj["canConstructCommandData"] = CanConstructCommandData;
            obj["gateOpen"] = GateOpen;
            obj["saveGuardActive"] = SaveGuardActive;
            obj["httpPort"] = HttpPort;
            obj["coreLoaded"] = CoreLoaded;
            obj["coreStamp"] = CoreStamp;
            obj["coreAssembly"] = CoreAssembly;
            obj["coreContractVersion"] = CoreContractVersion;
            obj["coreAlcLeaks"] = CoreAlcLeaks;
            if (CoreStatus != null)
            {
                // Omitted entirely when null so an absent core is indistinguishable from an older shim.
                obj["coreStatus"] = CoreStatus;
            }
        }

        internal static PingResultResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new PingResultResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Ok = PipeRequest.GetBool(raw, "ok", false),
                Pid = PipeRequest.GetLong(raw, "pid", 0),
                RevitVersion = PipeRequest.GetString(raw, "revitVersion") ?? string.Empty,
                ShimVersion = PipeRequest.GetString(raw, "shimVersion") ?? string.Empty,
                ShimHash = PipeRequest.GetString(raw, "shimHash") ?? string.Empty,
                CanConstructCommandData = PipeRequest.GetBool(raw, "canConstructCommandData", false),
                GateOpen = PipeRequest.GetBool(raw, "gateOpen", false),
                SaveGuardActive = PipeRequest.GetBool(raw, "saveGuardActive", false),
                HttpPort = PipeRequest.GetLong(raw, "httpPort", 0),
                CoreLoaded = PipeRequest.GetBool(raw, "coreLoaded", false),
                CoreStamp = PipeRequest.GetString(raw, "coreStamp") ?? string.Empty,
                CoreAssembly = PipeRequest.GetString(raw, "coreAssembly") ?? string.Empty,
                CoreContractVersion = PipeRequest.GetLong(raw, "coreContractVersion", 0),
                CoreAlcLeaks = PipeRequest.GetLong(raw, "coreAlcLeaks", 0),
                CoreStatus = raw.TryGetValue("coreStatus", out var coreStatus)
                    ? coreStatus as Dictionary<string, object?>
                    : null,
            };
        }
    }

    /// <summary>Error response for a failed request.</summary>
    public class ErrorResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Error;
        public string Code { get; set; } = ErrorCodes.Exception;
        public string Message { get; set; } = string.Empty;
        public string? Stack { get; set; }

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["code"] = Code;
            obj["message"] = Message;
            obj["stack"] = Stack;
        }

        internal static ErrorResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new ErrorResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Code = PipeRequest.GetString(raw, "code") ?? ErrorCodes.Exception,
                Message = PipeRequest.GetString(raw, "message") ?? string.Empty,
                Stack = PipeRequest.GetString(raw, "stack"),
            };
        }
    }
}
