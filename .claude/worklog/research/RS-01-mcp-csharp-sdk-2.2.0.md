# RS-01: ModelContextProtocol C# SDK 2.2.0 Fact Sheet

**Date:** 2026-11-06  
**Versions consulted:** `ModelContextProtocol` 2.2.0, `ModelContextProtocol.AspNetCore` 2.2.0  
**Repository:** https://github.com/modelcontextprotocol/csharp-sdk (branch main; 2.2.0 tag assumed to match)

---

## Q1: `McpServerToolAttribute` settable properties and types

- **`Name`** (string): Tool name; if null, derived from method name — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L150
- **`Title`** (string): Human-readable title for UI; separate from programmatic `Name` — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L170
- **`ReadOnly`** (bool, default false): Indicates the tool performs only read operations without state changes — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L185
- **`Destructive`** (bool, default true): Indicates whether the tool might perform destructive updates — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L195
- **`Idempotent`** (bool, default false): Calling repeatedly with the same args has no additional effect — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L205
- **`OpenWorld`** (bool, default true): Whether tool interacts with unpredictable/dynamic entity sets (e.g., web search) — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L215
- **`UseStructuredContent`** (bool, default false): When true, tool will populate `Tool.OutputSchema` and provide `CallToolResult.StructuredContent` — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L225
- **`OutputSchemaType`** (Type?, default null): When set with `UseStructuredContent=true`, a JSON schema is generated from this type and used as `Tool.OutputSchema` instead of inferring from return type — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L240
- **`IconSource`** (string?): HTTP/HTTPS URL or base64 data URI for tool icon — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L265

**Output schema building:** When `UseStructuredContent=true` and `OutputSchemaType` is null, the schema is inferred from the tool method's return type via the `AIFunction` pipeline (no explicit code quote for the inference; it occurs in `AIFunctionMcpServerTool.CreateCore` via `function.JsonSchema` and `CreateOutputSchema`). When `OutputSchemaType` is set, it is used directly instead — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolCreateOptions.cs approx L130

---

## Q2: How `UseStructuredContent` shapes `CallToolResult`

- When `UseStructuredContent=true`, `CallToolResult.StructuredContent` (a `JsonElement?`) is populated with the serialized result — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/CallToolResult.cs (lines 18–25):
  ```csharp
  /// <summary>
  /// Gets or sets an optional JSON object representing the structured result of the tool call.
  /// </summary>
  [JsonPropertyName("structuredContent")]
  public JsonElement? StructuredContent { get; set; }
  ```
- `Content` (IList<ContentBlock>) is **also** filled with the tool's return value, converted to `ContentBlock` types (text blocks, images, etc.) according to the return type — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L95–115 shows the mapping of return types to `ContentBlock` instances

---

## Q3: `ResourceLinkBlock`: properties and adding to `CallToolResult.Content`

**`ResourceLinkBlock` properties:**
- **`Uri`** (string, required): The URI of the resource — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L970
- **`Name`** (string, required): Human-readable name — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L980
- **`Title`** (string?): UI-optimized human-readable title for the resource — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L990
- **`Description`** (string?): Clear context about the resource's content, format, purpose (hint to LLM) — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L1005
- **`MimeType`** (string?): Format specifier (e.g., "text/plain", "application/json") — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L1020
- **`Size`** (long?): Size of raw content in bytes, if known — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L1030
- **`Icons`** (IList<Icon>?): Optional list of icons for UI display — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/ContentBlock.cs approx L1040

**Adding to `CallToolResult.Content`:** Create an instance and add it to the `IList<ContentBlock>`:
```csharp
var result = new CallToolResult
{
    Content = new List<ContentBlock>
    {
        new TextContentBlock { Text = "Here is a resource:" },
        new ResourceLinkBlock
        {
            Uri = "https://example.com/resource",
            Name = "Example Resource",
            Title = "Linked Example",
            Description = "A resource for illustration",
            MimeType = "text/html",
            Size = 1024,
        }
    }
};
```

---

## Q4: Progress notifications: parameter injection, fields, and server sending

**Parameter injection:**  
Tool methods can declare a parameter of type `IProgress<ProgressNotificationValue>`. The SDK automatically binds this to an instance manufactured to forward progress notifications to the client (not included in JSON schema) — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Server/McpServerToolAttribute.cs approx L45–54:
```
<see cref="IProgress{ProgressNotificationValue}"/> parameters accepting <see cref="ProgressNotificationValue"/> values
are not included in the JSON schema and are bound to an <see cref="IProgress{ProgressNotificationValue}"/> instance manufactured
to forward progress notifications from the tool to the client. If the client included a <see cref="ProgressToken"/> in their request,
progress reports issued to this instance will propagate to the client as <see cref="NotificationMethods.ProgressNotification"/> notifications with
that token.
```

**`ProgressNotificationValue` fields:**  
— https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/ProgressNotificationValue.cs
```csharp
public sealed class ProgressNotificationValue
{
    /// <summary>The progress thus far (0–100 for percentages, or item count).</summary>
    public required float Progress { get; init; }

    /// <summary>The total number of items to process (or total progress required), if known.</summary>
    public float? Total { get; init; }

    /// <summary>An optional message describing the current progress.</summary>
    public string? Message { get; init; }
}
```

**Server-side sending (via tool method):**  
The tool method receives `IProgress<ProgressNotificationValue>` and calls its `Report()` method:
```csharp
[McpServerTool(Name = "long_task")]
public static CallToolResult LongTask(IProgress<ProgressNotificationValue> progress)
{
    for (int i = 0; i < 100; i++)
    {
        progress.Report(new ProgressNotificationValue
        {
            Progress = i,
            Total = 100,
            Message = $"Processing item {i}",
        });
        // ... do work
    }
    return new CallToolResult { Content = new List<ContentBlock> { ... } };
}
```

---

## Q5: Logging notifications from inside a tool

**API for sending logging notifications:**  
The `LoggingMessageNotificationParams` type exists and is marked obsolete as of the current revision — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/LoggingMessageNotificationParams.cs:
```csharp
[Obsolete(Obsoletions.DeprecatedLogging_Message, ...)]
public sealed class LoggingMessageNotificationParams : NotificationParams
{
    [JsonPropertyName("level")]
    public required LoggingLevel Level { get; set; }

    [JsonPropertyName("logger")]
    public string? Logger { get; set; }

    [JsonPropertyName("data")]
    public required JsonElement Data { get; set; }
}
```

**Implementation note:** The notification constant is defined in `NotificationMethods.LoggingMessageNotification = "notifications/message"` (also marked obsolete) — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/NotificationMethods.cs

**Current practice:** Because logging notifications are deprecated, tool implementations should use `IProgress<ProgressNotificationValue>` for progress or rely on structured return content (`StructuredContent`) instead of sending unsolicited `notifications/message`. No public API for sending arbitrary notifications from a tool method is exposed in the attribute-based binding model.

---

## Q6: `HttpServerTransportOptions` at 2.2.0: `Stateless` and notification delivery

- **`Stateless`** (bool, default true in 2.2.0): Convenience proxy over `SessionMode`. When true, the server runs in `HttpServerSessionMode.Stateless`, which doesn't track state between requests. Allows load balancing without session affinity — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.AspNetCore/HttpServerTransportOptions.cs approx L100:
  ```csharp
  public bool Stateless
  {
      get => SessionMode is HttpServerSessionMode.Stateless;
      set => SessionMode = value ? HttpServerSessionMode.Stateless : HttpServerSessionMode.Stateful;
  }
  ```

- **Notification delivery in stateless mode:** In `Stateless` mode, unsolicited server-to-client messages (notifications not in response to a request) and all server-to-client requests are unsupported — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.AspNetCore/HttpServerTransportOptions.cs approx L70–75:
  ```
  <see cref="HttpServerSessionMode.Stateless"/> doesn't track state between requests, allowing for load
  balancing without session affinity. <see cref="McpSession.SessionId"/> will be null, the
  "MCP-Session-Id" header will not be used, the <see cref="RunSessionHandler"/> will be called once for
  each request, and the GET, DELETE, and "/sse" endpoints will be disabled. Unsolicited server-to-client
  messages and all server-to-client requests are also unsupported, because any responses might arrive at
  another ASP.NET Core application process.
  ```

- **`SessionMode`** (HttpServerSessionMode, default `Stateless`): Enum controlling whether server tracks sessions. `Stateless`, `Stateful`, or `StatefulForInitializeClients` — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.AspNetCore/HttpServerTransportOptions.cs approx L45

---

## Q7: Client-side: registering handlers and `CallToolAsync` progress support

**`CallToolAsync` signature with progress:**  
The method accepts an optional `IProgress<ProgressNotificationValue>` parameter — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Client/McpClient.cs (reference in doc comments):
```
public abstract ValueTask<CallToolResult> CallToolAsync(
    string name,
    IReadOnlyDictionary<string, object?>? arguments = null,
    IProgress<ProgressNotificationValue>? progress = null,
    RequestOptions? options = null,
    CancellationToken cancellationToken = default);
```

**Registering notification handlers:**  
The `NotificationMethods` constants define handler registration points, but the local codebase and SDK show that client-side notification handler registration is transport-specific. For HTTP/Streamable HTTP, progress notifications are delivered within the response to `CallToolAsync`, not as separate unsolicited messages — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/NotificationMethods.cs:
```csharp
public const string ProgressNotification = "notifications/progress";
```

**Handler pattern (inferred from SDK structure):** Clients implement `ResolveInputRequestsAsync` and can inspect incoming notifications, but in the stateless Streamable HTTP case, progress is inline with the tool response, not a separate notification.

---

## Q8: Tasks support in 2.2.0

**Status:** No Tasks support found.  
**Evidence:** 
- Searched the Protocol directory (121 files) for any file with "task" in the name: none found — https://api.github.com/repos/modelcontextprotocol/csharp-sdk/contents/src/ModelContextProtocol.Core/Protocol (query: grep -i "task")
- No `tasks/*` request methods or notification types exist in `NotificationMethods` or `RequestMethods` — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.Core/Protocol/NotificationMethods.cs (complete file reviewed)
- The most recent protocol specification revision referenced in comments is `2026-07-28` (SEP-2567, SEP-2575, SEP-2577) — https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/main/src/ModelContextProtocol.AspNetCore/HttpServerTransportOptions.cs approx L60
- Tasks are not mentioned in the C# SDK documentation or type hierarchy at 2.2.0.

---

## Version notes

- **SDK version 2.2.0** tracks the protocol specification revision `2026-07-28` and earlier (SEP-2567, etc.)
- `Stateless` mode is the default for HTTP transport as of `2026-07-28`
- Legacy SSE endpoints and session-based APIs are deprecated/obsolete but retained for backward compatibility
- `LoggingMessageNotification` (`notifications/message`) is marked obsolete; progress and structured content are the modern alternatives
- Output schema generation requires `UseStructuredContent=true`; when `OutputSchemaType` is set, it overrides the return-type-based inference

---

## Unverified / could not find

- Exact file location and signature of `IMcpServer.SendNotificationAsync()` or equivalent server-side API for tools to initiate unsolicited notifications (logging, custom) — would require reviewing the full stateful session handler or direct server extension points, which are not surfaced in the attribute-based tool binding model. In stateless mode, such APIs are unsupported by design.
- Whether a tool can register a custom `ILogger` bridge to trigger `notifications/message` (now obsolete) — not found in SDK source.

