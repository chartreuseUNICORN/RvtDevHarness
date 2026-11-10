# RS-01b: C# MCP SDK 2.2.0 — Structured Content and Annotations

**Date:** 2026-11-06  
**Versions consulted:** ModelContextProtocol 2.2.0 (tag `v2.2.0`); MCP Specification 2026-07-28  
**Repositories:**  
- https://github.com/modelcontextprotocol/csharp-sdk (tag v2.2.0)
- https://modelcontextprotocol.io/specification/2026-07-28/server/tools

**Questions addressed:** Q1–Q5 on CallToolResult handling, UseStructuredContent/OutputSchemaType behavior, output schema production, Tool.Annotations mapping, and protocol-level OutputSchema delivery.

---

## Q1: CallToolResult invocation and return handling

When a tool method returns a `CallToolResult` instance directly, the SDK returns it **as-is, unmodified**.

**Key code path** (`AIFunctionMcpServerTool.InvokeAsync`, lines 271–337):
```csharp
public override async ValueTask<CallToolResult> InvokeAsync(
    RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
{
    // ... argument marshaling ...
    object? result;
    result = await AIFunction.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);

    JsonElement? structuredContent = CreateStructuredResponse(result, request.Server.NegotiatedProtocolVersion);
    return result switch
    {
        // ... other cases populate StructuredContent ...
        CallToolResult callToolResponse => callToolResponse,  // ← RETURNED AS-IS, LINE 327
        // ... default case ...
    };
}
```

The `CallToolResult` branch at line 327 returns the instance directly without modification, bypassing the `structuredContent` population that all other branches receive.

- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Server/AIFunctionMcpServerTool.cs#L327

---

## Q2: UseStructuredContent / OutputSchemaType and CallToolResult.StructuredContent

When `UseStructuredContent = true` (and/or `OutputSchemaType` is set), the SDK does **not** automatically populate `CallToolResult.StructuredContent` if the method returns a `CallToolResult` instance directly. The method must populate it itself.

**Why:** `CreateStructuredResponse` is only called in the normal flow for other return types:
```csharp
// Line 291: CreateStructuredResponse is invoked BEFORE the switch
JsonElement? structuredContent = CreateStructuredResponse(result, request.Server.NegotiatedProtocolVersion);
return result switch
{
    // ... all other branches use structuredContent ...
    CallToolResult callToolResponse => callToolResponse,  // ← SKIPS structuredContent entirely
    // ...
};
```

**Implementation of CreateStructuredResponse** (lines 667–696):
```csharp
private JsonElement? CreateStructuredResponse(object? aiFunctionResult, string? negotiatedProtocolVersion)
{
    if (ProtocolTool.OutputSchema is null)
    {
        // Only provide structured responses if the tool has an output schema defined.
        return null;
    }

    JsonElement? elementResult = aiFunctionResult switch { /* ... */ };

    // Pre-SEP-2106 clients expect the {"result": <value>} envelope for non-object
    // schemas. SEP-2106 clients see the natural shape.
    if (!McpSessionHandler.SupportsNaturalOutputSchemas(negotiatedProtocolVersion) &&
        ShouldWrapValueForLegacyWire(ProtocolTool.OutputSchema.Value))
    {
        JsonNode? resultNode = elementResult is { } v
            ? JsonSerializer.SerializeToNode(v, McpJsonUtilities.JsonContext.Default.JsonElement)
            : null;
        return JsonSerializer.SerializeToElement(new JsonObject
        {
            ["result"] = resultNode
        }, McpJsonUtilities.JsonContext.Default.JsonObject);
    }

    return elementResult;
}
```

**No server-side validation found:** The SDK does not validate `CallToolResult.StructuredContent` against `Tool.OutputSchema`. The responsibility is delegated to the client per the protocol.

- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Server/AIFunctionMcpServerTool.cs#L667

---

## Q3: Tool.OutputSchema production from OutputSchemaType

**Schema creation** (lines 503–513 in `AIFunctionMcpServerTool.CreateOutputSchema`):
```csharp
private static JsonElement? CreateOutputSchema(AIFunction function, McpServerToolCreateOptions? toolCreateOptions)
{
    if (toolCreateOptions?.UseStructuredContent is not true)
    {
        return null;  // No output schema if UseStructuredContent is false
    }

    // Per SEP-2106, any valid JSON Schema document is acceptable for outputSchema.
    // Explicit OutputSchema takes precedence over AIFunction's return schema.
    if (toolCreateOptions.OutputSchema is { } explicitSchema)
    {
        return explicitSchema;  // ← EXPLICIT OutputSchema TAKES PRECEDENCE
    }

    if (function.ReturnJsonSchema is { } returnSchema)
    {
        return returnSchema;  // ← Fall back to inferred return schema
    }

    return null;
}
```

**OutputSchemaType handling** (lines 178–181 in `DeriveOptions`):
```csharp
if (toolAttr.OutputSchemaType is Type outputSchemaType)
{
    newOptions.OutputSchema ??= AIJsonUtilities.CreateJsonSchema(outputSchemaType,
        serializerOptions: newOptions.SerializerOptions ?? McpJsonUtilities.DefaultOptions,
        inferenceOptions: newOptions.SchemaCreateOptions);
}
```

When `OutputSchemaType` is set on the `[McpServerTool]` attribute, `AIJsonUtilities.CreateJsonSchema()` is called to generate a JSON Schema from the type. This schema is stored in `McpServerToolCreateOptions.OutputSchema` and takes precedence over the return type's inferred schema.

**Additionalproperties and required fields:** The SDK does not explicitly set `additionalProperties: false` or force `required` to include all properties—those depend on the `AIJsonSchemaCreateOptions` passed to `CreateJsonSchema` and the structure of `OutputSchemaType` itself. The default `AIJsonSchemaCreateOptions.Default` follows standard .NET reflection-based schema inference (properties typically become required if non-nullable).

- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Server/AIFunctionMcpServerTool.cs#L503
- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Server/AIFunctionMcpServerTool.cs#L178

---

## Q4: Tool.Annotations properties and attribute-to-annotation mapping

**ToolAnnotations type** (from `src/ModelContextProtocol.Core/Protocol/ToolAnnotations.cs`):
```csharp
public sealed class ToolAnnotations
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("destructiveHint")]
    public bool? DestructiveHint { get; set; }

    [JsonPropertyName("idempotentHint")]
    public bool? IdempotentHint { get; set; }

    [JsonPropertyName("openWorldHint")]
    public bool? OpenWorldHint { get; set; }

    [JsonPropertyName("readOnlyHint")]
    public bool? ReadOnlyHint { get; set; }
}
```

**Mapping from attribute to Annotations** (lines 133–147 in `AIFunctionMcpServerTool.Create`):
```csharp
if (options is not null)
{
    if (options.Title is not null ||
        options.Idempotent is not null ||
        options.Destructive is not null ||
        options.OpenWorld is not null ||
        options.ReadOnly is not null)
    {
        tool.Title = options.Title;

        tool.Annotations = new()
        {
            Title = options.Title,
            IdempotentHint = options.Idempotent,
            DestructiveHint = options.Destructive,
            OpenWorldHint = options.OpenWorld,
            ReadOnlyHint = options.ReadOnly,
        };
    }
    // ...
}
```

**Attribute to options mapping** (lines 148–169 in `DeriveOptions`):
When a `[McpServerTool]` attribute is present on the method, its properties are copied to `McpServerToolCreateOptions`:
```csharp
if (toolAttr._destructive is bool destructive)
{
    newOptions.Destructive ??= destructive;
}

if (toolAttr._idempotent is bool idempotent)
{
    newOptions.Idempotent ??= idempotent;
}

if (toolAttr._openWorld is bool openWorld)
{
    newOptions.OpenWorld ??= openWorld;
}

if (toolAttr._readOnly is bool readOnly)
{
    newOptions.ReadOnly ??= readOnly;
}
```

**Test assertion path:** To verify annotations in tests, access `ProtocolTool.Annotations` and read from its properties (e.g., `ProtocolTool.Annotations.ReadOnlyHint`, `ProtocolTool.Annotations.DestructiveHint`).

- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Protocol/ToolAnnotations.cs
- https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Server/AIFunctionMcpServerTool.cs#L133

---

## Q5: OutputSchema delivery and client-side validation

**OutputSchema is sent in tools/list:** The `outputSchema` property is part of the `Tool` definition returned in the `tools/list` response. Per the MCP Specification (2026-07-28):

> Tools may also provide an output schema for validation of structured results.
> If an output schema is provided:
> * Servers **MUST** provide structured results that conform to this schema.
> * Clients **SHOULD** validate structured results against this schema.

**Client validation expectation:** The specification designates client-side validation as a "SHOULD," not a "MUST." Clients are expected to use the `outputSchema` to:
1. Validate the shape of `structuredContent` returned in `tools/call` responses
2. Provide type information to programming language integrations
3. Guide LLM parsing and utilization of results

**Normative language:** The spec offers no mandate for enforcement; validation is advisory.

- https://modelcontextprotocol.io/specification/2026-07-28/server/tools (section "Structured Content" → "Output Schema")

---

## Implications for WP-0.3

- **CallToolResult bypass:** Tools that return `CallToolResult` directly must manually populate `StructuredContent` if they want a structured response sent; the SDK does not do it for them, even if `UseStructuredContent=true` and `OutputSchemaType` are set.

- **OutputSchema prevalence:** The explicit `OutputSchemaType` (via `McpServerToolCreateOptions.OutputSchema` or `[McpServerTool(OutputSchemaType = ...)]`) takes precedence over method return type inference when set.

- **Annotations routing:** `McpServerToolAttribute` properties (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`, `Title`) are copied first to `McpServerToolCreateOptions`, then to `Tool.Annotations` at creation time. Tests should verify against `ProtocolTool.Annotations.*Hint` properties.

- **Schema enforcement:** The SDK enforces `UseStructuredContent` as a prerequisite for `OutputSchema` population (both at creation time and in `CreateStructuredResponse`). If `UseStructuredContent` is false, `OutputSchema` is null regardless of settings.

- **Client-side validation:** Per the MCP spec, client-side validation of `structuredContent` against `Tool.OutputSchema` is advisory ("SHOULD"), not mandatory. Servers must conform; clients are encouraged but not required to validate.

- **Legacy wire format:** For clients negotiated before protocol version 2026-07-28 (pre-SEP-2106), non-object output schemas are wrapped in `{"result": <value>}` to maintain backwards compatibility. The SDK handles this transparently in `CreateStructuredResponse`.

---

## Unverified / could not find

- Exact JSON Schema options (e.g., `additionalProperties: false`, required-field inference rules) applied by `AIJsonUtilities.CreateJsonSchema()` when inferring a schema from `OutputSchemaType`. This depends on `AIJsonSchemaCreateOptions` passed and the structure of the type itself; no explicit SDK code sets these at the MCP tool layer.

- Whether a tool's `Annotations` block is regenerated on every `tools/list` call or cached at creation time. The code suggests creation-time population, but no explicit caching or invalidation logic is visible in the reviewed files.
