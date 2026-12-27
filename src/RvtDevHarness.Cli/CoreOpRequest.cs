using System.Collections.Generic;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Cli
{
    /// <summary>
    /// A <c>core.*</c> pipe request: the bare <see cref="PipeRequest"/> envelope plus flat optional target fields
    /// (WP-DOC §1). Only the fields that are set are written; <see cref="TimeoutMs"/> is written only when positive
    /// (absent or &lt;= 0 means the dispatcher default on the server side).
    /// </summary>
    public sealed class CoreOpRequest : PipeRequest
    {
        public string? Path { get; set; }
        public long? Index { get; set; }
        public string? Title { get; set; }
        public long TimeoutMs { get; set; }

        /// <summary>The arguments of a <c>core.viz.*</c> op, as <see cref="JsonCodec"/> parsed them.</summary>
        public Dictionary<string, object?>? Spec { get; set; }

        protected override Dictionary<string, object?> ToJsonObject()
        {
            var obj = base.ToJsonObject();
            if (TimeoutMs > 0)
            {
                obj["timeoutMs"] = TimeoutMs;
            }
            if (Path != null)
            {
                obj["path"] = Path;
            }
            if (Index.HasValue)
            {
                obj["index"] = Index.Value;
            }
            if (Title != null)
            {
                obj["title"] = Title;
            }
            if (Spec != null)
            {
                obj["spec"] = Spec;
            }
            return obj;
        }
    }
}
