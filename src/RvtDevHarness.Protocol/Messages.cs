using System;
using System.Collections.Generic;

namespace RvtDevHarness.Protocol
{
    /// <summary>Protocol-wide constants.</summary>
    public static class ProtocolConstants
    {
        public const int Version = 2;

        /// <summary>
        /// Version the contract here, never the assembly version - see the csproj pin.
        /// <para>1 = the original kernel/core split (design §19.3).</para>
        /// <para>2 = change preview (InvokePreview/ClearPendingChange on IHarnessKernel, 2026-09-14).</para>
        /// <para>3 = Protocol v3: core.* ops, runId/token envelope, IHarnessAppEventSink, InvokePython (agent-loop hardening, 2026-11).</para>
        /// <para>4 = data overlays (SetOverlayLayer/ClearOverlayLayers/DescribeOverlayLayers on IHarnessKernel, 2026-12).</para>
        /// </summary>
        public const int ContractVersion = 4;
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

        /// <summary>Dry-run of a model-mutating snippet. The kernel runs a
        /// [RvtDevHarness.HarnessPreview]-marked type inside an always-rolled-back TransactionGroup,
        /// captures what Revit produced and draws it as an overlay for a human to Accept or Reject.
        /// Like every other op this is NOT a permission input - the decision is made on the loaded type.</summary>
        public const string Preview = "preview";

        /// <summary>Withdraws the kernel's pending change set and clears the preview overlay.
        /// Carries no payload beyond the base request fields.</summary>
        public const string PreviewClear = "preview-clear";

        /// <summary>Prefix of ops that are routed to the Core generically. Like every other op string this is
        /// NOT a permission input: the gate decision is made on the loaded type, never on the op.</summary>
        public const string CorePrefix = "core.";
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

        /// <summary>A [RvtDevHarness.HarnessPreview]-marked type was sent down the ordinary run/query/eval
        /// path. Preview-marked types run only through the sandboxed preview path (or a human-driven
        /// replay), regardless of the gate, so nothing a preview builds can persist by accident.</summary>
        public const string PreviewOnly = "preview-only";

        /// <summary>The /preview path received a type that does not carry the
        /// [RvtDevHarness.HarnessPreview] marker; only marked types may be previewed.</summary>
        public const string NotAPreview = "not-a-preview";

        /// <summary>The request's token was missing or wrong.</summary>
        public const string Unauthorized = "unauthorized";

        /// <summary>No Python host is registered with the kernel, so a Python-backed op cannot be served.</summary>
        public const string PyHostUnavailable = "py-host-unavailable";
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

        /// <summary>Caller-chosen id correlating the requests of one agent run; null when absent (omitted from the wire).</summary>
        public string? RunId { get; set; }

        /// <summary>Caller-supplied token; carried only. Nothing in the Protocol reads or enforces it.</summary>
        public string? Token { get; set; }

        public virtual string Encode() => JsonCodec.Serialize(ToJsonObject());

        protected virtual Dictionary<string, object?> ToJsonObject()
        {
            var obj = new Dictionary<string, object?>
            {
                ["v"] = (long)V,
                ["op"] = Op,
                ["id"] = Id,
            };
            if (RunId != null)
            {
                obj["runId"] = RunId;
            }
            if (Token != null)
            {
                obj["token"] = Token;
            }
            return obj;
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
                var run = RunRequest.FromRaw(raw);
                run.RunId = GetString(raw, "runId");
                run.Token = GetString(raw, "token");
                return run;
            }

            if (op == Ops.Preview)
            {
                // Same payload as a run request plus the preview-only "label"/"append" fields.
                var preview = PreviewRequest.FromPreviewRaw(raw);
                preview.RunId = GetString(raw, "runId");
                preview.Token = GetString(raw, "token");
                return preview;
            }

            // "preview-clear" and "core.*" ops carry no typed payload and ride the bare-request branch below.
            return new PipeRequest
            {
                V = GetInt(raw, "v", ProtocolConstants.Version),
                Op = op,
                Id = GetString(raw, "id") ?? string.Empty,
                RunId = GetString(raw, "runId"),
                Token = GetString(raw, "token"),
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
    /// Request to dry-run a preview-marked type: the same load/construct/invoke payload as a
    /// <see cref="RunRequest"/>, plus how the resulting option joins the kernel's pending change set.
    /// </summary>
    public class PreviewRequest : RunRequest
    {
        public PreviewRequest()
        {
            Op = Ops.Preview;
        }

        /// <summary>Human-facing name for this option, shown on the ribbon; empty when unlabelled.</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>True to add this option alongside the ones already pending; false (the default)
        /// replaces the pending change set with this single option.</summary>
        public bool Append { get; set; }

        protected override Dictionary<string, object?> ToJsonObject()
        {
            var obj = base.ToJsonObject();
            obj["label"] = Label;
            obj["append"] = Append;
            return obj;
        }

        internal static PreviewRequest FromPreviewRaw(Dictionary<string, object?> raw)
        {
            return new PreviewRequest
            {
                V = GetInt(raw, "v", ProtocolConstants.Version),
                Op = GetString(raw, "op") ?? Ops.Preview,
                Id = GetString(raw, "id") ?? string.Empty,
                AssemblyPath = GetString(raw, "assemblyPath") ?? string.Empty,
                FullClassName = GetString(raw, "fullClassName") ?? string.Empty,
                TimeoutMs = GetLong(raw, "timeoutMs", 120000),
                Label = GetString(raw, "label") ?? string.Empty,
                Append = GetBool(raw, "append", false),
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
                    if (op == Ops.Ping) return PingResultResponse.FromRaw(raw);
                    if (op == Ops.Preview) return PreviewResultResponse.FromRaw(raw);
                    if (op != null && op.StartsWith(Ops.CorePrefix, StringComparison.Ordinal)) return CoreResultResponse.FromRaw(raw);
                    return RunResultResponse.FromRaw(raw);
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

        /// <summary>The request's run id, echoed back; null when the request had none (omitted from the wire).</summary>
        public string? RunId { get; set; }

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
            if (RunId != null)
            {
                obj["runId"] = RunId;
            }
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
                RunId = PipeRequest.GetString(raw, "runId"),
            };
        }
    }

    /// <summary>
    /// Result of a "core.*" request. Rides "type":"result" with an "op" that starts with
    /// <see cref="Ops.CorePrefix"/>. <see cref="Data"/> is the raw JSON text of the payload; because the
    /// hand-rolled codec has no raw passthrough it is re-encoded on the wire, so it round-trips
    /// byte-for-byte only for compact, canonical input and semantically otherwise.
    /// </summary>
    public class CoreResultResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Result;

        /// <summary>The full op this result answers; starts with <see cref="Ops.CorePrefix"/>.</summary>
        public string Op { get; set; } = string.Empty;

        public bool Ok { get; set; }

        /// <summary>Raw JSON text of the payload; "null" when there is none.</summary>
        public string Data { get; set; } = "null";

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["op"] = Op;
            obj["ok"] = Ok;

            object? data = null;
            if (!string.IsNullOrWhiteSpace(Data))
            {
                try
                {
                    data = JsonCodec.Parse(Data);

                    // The payload is re-encoded inside the envelope, one level deeper, and the receiver's
                    // Parse refuses nesting beyond MaxDepth: a payload that fits only on its own would
                    // produce a frame the peer cannot read.
                    if (DepthOf(data) > JsonCodec.MaxDepth - 1)
                    {
                        throw new FormatException("data nested too deeply");
                    }

                    // Surfaces what Parse lets through but Serialize refuses (net8 parses 1e999 to
                    // Infinity) here, inside the try, instead of later in Encode. Result discarded.
                    JsonCodec.Serialize(data);
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException)
                {
                    // Encode must never throw on a bad payload: report the failure on the wire instead.
                    // (net48's double.Parse throws OverflowException for out-of-range numbers.)
                    obj["ok"] = false;
                    data = null;
                }
            }
            obj["data"] = data;
        }

        /// <summary>Nesting depth of a parsed JSON value: scalars 0, an empty container 1. Bounded by Parse's MaxDepth.</summary>
        private static int DepthOf(object? v)
        {
            if (v is string)
            {
                return 0;
            }

            var max = 0;
            if (v is IDictionary<string, object?> dict)
            {
                foreach (var child in dict.Values)
                {
                    max = Math.Max(max, DepthOf(child));
                }
                return 1 + max;
            }

            if (v is System.Collections.IEnumerable items)
            {
                foreach (var item in items)
                {
                    max = Math.Max(max, DepthOf(item));
                }
                return 1 + max;
            }

            return 0;
        }

        internal static CoreResultResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new CoreResultResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Op = PipeRequest.GetString(raw, "op") ?? string.Empty,
                Ok = PipeRequest.GetBool(raw, "ok", false),
                Data = raw.TryGetValue("data", out var d) ? JsonCodec.Serialize(d) : "null",
            };
        }
    }

    /// <summary>
    /// Result of a "preview" request: what the dry run produced before it was rolled back, and where
    /// the resulting option landed in the kernel's pending change set. Rides "type":"result" with
    /// "op":"preview", the same discriminator pair ping and run use.
    /// </summary>
    public class PreviewResultResponse : PipeResponse
    {
        public override string Type => ResponseTypes.Result;

        /// <summary>Kernel-assigned id of the pending change set this preview belongs to; empty when none was created.</summary>
        public string ChangeSetId { get; set; } = string.Empty;

        /// <summary>"awaiting-human" | "previewed-refused" | "previewed-empty"; "error" on a failure.</summary>
        public string State { get; set; } = string.Empty;

        /// <summary>The option's human-facing label, echoed from the request.</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>Zero-based index of this option within the pending set.</summary>
        public long OptionIndex { get; set; }

        /// <summary>Total number of options now pending.</summary>
        public long OptionCount { get; set; }

        /// <summary>Elements the dry run added, before rollback.</summary>
        public long Added { get; set; }

        /// <summary>Elements the dry run modified, before rollback.</summary>
        public long Modified { get; set; }

        /// <summary>Elements the dry run deleted, before rollback.</summary>
        public long Deleted { get; set; }

        /// <summary>Revit failure messages the dry run posted (severity + description); empty when clean.</summary>
        public List<string> Failures { get; set; } = new List<string>();

        /// <summary>How the geometry was drawn: "drawn" | "bbox-only" | "skipped" | "none".</summary>
        public string Overlay { get; set; } = string.Empty;

        /// <summary>Triangle count of the overlay mesh; 0 when nothing was drawn.</summary>
        public long Triangles { get; set; }

        /// <summary>Capped per-element identity list, each a flat bag such as {id, kind, category, name}.</summary>
        public List<Dictionary<string, object?>> Elements { get; set; } = new List<Dictionary<string, object?>>();

        /// <summary>The impl's own output message.</summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>Build stamp read from the previewed assembly; empty when unreadable.</summary>
        public string Stamp { get; set; } = string.Empty;

        /// <summary>Wall-clock duration of the dry run in milliseconds.</summary>
        public long DurationMs { get; set; }

        /// <summary>Alive-but-unloaded impl load contexts after the dry run (net8 only); 0 on net48.</summary>
        public long AlcLeaks { get; set; }

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["op"] = Ops.Preview;
            obj["changeSetId"] = ChangeSetId;
            obj["state"] = State;
            obj["label"] = Label;
            obj["optionIndex"] = OptionIndex;
            obj["optionCount"] = OptionCount;
            obj["added"] = Added;
            obj["modified"] = Modified;
            obj["deleted"] = Deleted;
            obj["failures"] = Failures;
            obj["overlay"] = Overlay;
            obj["triangles"] = Triangles;
            obj["elements"] = Elements;
            obj["message"] = Message;
            obj["stamp"] = Stamp;
            obj["durationMs"] = DurationMs;
            obj["alcLeaks"] = AlcLeaks;
        }

        internal static PreviewResultResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new PreviewResultResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                ChangeSetId = PipeRequest.GetString(raw, "changeSetId") ?? string.Empty,
                State = PipeRequest.GetString(raw, "state") ?? string.Empty,
                Label = PipeRequest.GetString(raw, "label") ?? string.Empty,
                OptionIndex = PipeRequest.GetLong(raw, "optionIndex", 0),
                OptionCount = PipeRequest.GetLong(raw, "optionCount", 0),
                Added = PipeRequest.GetLong(raw, "added", 0),
                Modified = PipeRequest.GetLong(raw, "modified", 0),
                Deleted = PipeRequest.GetLong(raw, "deleted", 0),
                Failures = ReadStringList(raw, "failures"),
                Overlay = PipeRequest.GetString(raw, "overlay") ?? string.Empty,
                Triangles = PipeRequest.GetLong(raw, "triangles", 0),
                Elements = ReadObjectList(raw, "elements"),
                Message = PipeRequest.GetString(raw, "message") ?? string.Empty,
                Stamp = PipeRequest.GetString(raw, "stamp") ?? string.Empty,
                DurationMs = PipeRequest.GetLong(raw, "durationMs", 0),
                AlcLeaks = PipeRequest.GetLong(raw, "alcLeaks", 0),
            };
        }

        /// <summary>JsonCodec parses every array as List&lt;object?&gt;; keep only the strings in it.</summary>
        private static List<string> ReadStringList(Dictionary<string, object?> raw, string key)
        {
            var result = new List<string>();
            if (raw.TryGetValue(key, out var value) && value is List<object?> items)
            {
                foreach (var item in items)
                {
                    if (item is string s) result.Add(s);
                }
            }
            return result;
        }

        /// <summary>Same as <see cref="ReadStringList"/>, for an array of flat objects.</summary>
        private static List<Dictionary<string, object?>> ReadObjectList(Dictionary<string, object?> raw, string key)
        {
            var result = new List<Dictionary<string, object?>>();
            if (raw.TryGetValue(key, out var value) && value is List<object?> items)
            {
                foreach (var item in items)
                {
                    if (item is Dictionary<string, object?> obj) result.Add(obj);
                }
            }
            return result;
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

        /// <summary>The kernel's pending change set, as described by the kernel-owned store: state,
        /// selected option, option list, age and the last resolved change. Null when the kernel has no
        /// preview support or nothing has ever been previewed; the key is then omitted from the wire
        /// payload entirely, exactly like <see cref="CoreStatus"/>.</summary>
        public Dictionary<string, object?>? PendingChange { get; set; }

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
            if (PendingChange != null)
            {
                // Omitted entirely when null so a kernel without preview support is indistinguishable
                // from one that simply has nothing pending.
                obj["pendingChange"] = PendingChange;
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
                PendingChange = raw.TryGetValue("pendingChange", out var pendingChange)
                    ? pendingChange as Dictionary<string, object?>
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

        /// <summary>The request's run id, echoed back; null when the request had none (omitted from the wire).</summary>
        public string? RunId { get; set; }

        protected override void WriteFields(Dictionary<string, object?> obj)
        {
            obj["code"] = Code;
            obj["message"] = Message;
            obj["stack"] = Stack;
            if (RunId != null)
            {
                obj["runId"] = RunId;
            }
        }

        internal static ErrorResponse FromRaw(Dictionary<string, object?> raw)
        {
            return new ErrorResponse
            {
                Id = PipeRequest.GetString(raw, "id") ?? string.Empty,
                Code = PipeRequest.GetString(raw, "code") ?? ErrorCodes.Exception,
                Message = PipeRequest.GetString(raw, "message") ?? string.Empty,
                Stack = PipeRequest.GetString(raw, "stack"),
                RunId = PipeRequest.GetString(raw, "runId"),
            };
        }
    }
}
