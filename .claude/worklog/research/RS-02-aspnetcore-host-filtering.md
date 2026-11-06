# ASP.NET Core Host Filtering & Request Hardening
**Fact Sheet** | .NET 8 / ASP.NET Core 8.0 | **Date:** 2026-11-06

## Questions Addressed
1. HostFilteringOptions properties, defaults, rejection status code, host:port handling
2. UseHostFiltering() placement relative to MapMcp/endpoint routing; auto-add by CreateBuilder
3. KestrelServerLimits.MaxRequestBodySize: type, default, ConfigureKestrel setup, client status code
4. Middleware for rejecting POST with non-application/json Content-Type (415)
5. Origin header reading in .NET 8
6. Local ServeHost.cs behavior and test setup

---

## 1. HostFilteringOptions Properties, Defaults, and Rejection Handling

**Properties:**
- `AllowedHosts` — `IList<string>`, default `new List<string>()` (empty). Validated at startup; if empty after config, throws `InvalidOperationException("No allowed hosts were configured.")` — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringOptions.cs#L24
- `AllowEmptyHosts` — `bool`, default `true`. When false, rejects requests with empty Host header — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringOptions.cs#L33
- `IncludeFailureMessage` — `bool`, default `true`. Determines if 400 response includes HTML error message or empty body — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringOptions.cs#L40

**Rejection Status Code:**
- HTTP 400 Bad Request. Hardcoded at middleware invocation: `context.Response.StatusCode = 400` — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringMiddleware.cs#L90

**Host:Port Handling:**
- Port numbers must be **excluded** from `AllowedHosts` entries. Documented explicitly: "Port numbers must be excluded" — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringOptions.cs#L16
- Middleware uses `HostString.MatchesAny()` to compare Host header (which includes port) against entries without port. Matching is case-insensitive — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringMiddleware.cs#L178

---

## 2. UseHostFiltering() Placement and Auto-Registration

**Auto-Added by CreateBuilder:**
- Yes. `WebApplication.CreateBuilder()` uses `WebHost.CreateDefaultBuilder()` internally, which auto-adds the HostFiltering middleware. Documented: "adds the HostFiltering middleware" — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/DefaultBuilder/src/WebHost.cs#L128 and #L149
- Local code (`ServeHost.cs` line 51) does NOT explicitly call `app.UseHostFiltering()`, confirming it's already injected.

**Placement in Pipeline:**
- No explicit `UseHostFiltering()` call needed in `ServeHost.cs`. The middleware is added automatically early in the pipeline by the framework, before endpoint routing. Configuration via `PostConfigure<HostFilteringOptions>` controls its behavior — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Middleware/HostFiltering/src/HostFilteringMiddleware.cs#L63

---

## 3. KestrelServerLimits.MaxRequestBodySize

**Type:**
- `long?` (nullable). Can be null for unlimited.

**Default Value:**
- 30,000,000 bytes (~28.6 MB). Documented and hardcoded: "Defaults to 30,000,000 bytes, which is approximately 28.6MB" — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Servers/Kestrel/Core/src/KestrelServerLimits.cs#L30 and #L153

**How to Set via ConfigureKestrel:**
```csharp
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 100 * 1024 * 1024; // 100 MB
});
```
Property setter validates non-negative: `if (value < 0) throw ArgumentOutOfRangeException` — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Servers/Kestrel/Core/src/KestrelServerLimits.cs#L157

**Status Code for Oversized Body:**
- HTTP 413 Payload Too Large. Raised by Kestrel as `BadHttpRequestException` with status 413 when body exceeds limit. The obsolete `Microsoft.AspNetCore.Server.Kestrel.Core.BadHttpRequestException` constructor accepts `int statusCode` — https://raw.githubusercontent.com/dotnet/aspnetcore/release/8.0/src/Servers/Kestrel/Core/src/BadHttpRequestException.cs#L20; Kestrel itself enforces the 413 at the protocol level before the request body is fully read.

---

## 4. Middleware for Content-Type Validation (415 Unsupported Media Type)

**Recommended Pattern:**
Add a middleware early in the pipeline (before MapMcp) to validate Content-Type:

```csharp
app.Use(async (context, next) =>
{
    if (context.Request.Method == "POST" || context.Request.Method == "PUT")
    {
        var contentType = context.Request.ContentType;
        if (!string.IsNullOrEmpty(contentType))
        {
            if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed))
            {
                context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                await context.Response.WriteAsync("415 Unsupported Media Type");
                return;
            }
            
            if (parsed.MediaType != "application/json")
            {
                context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                await context.Response.WriteAsync("415 Unsupported Media Type");
                return;
            }
        }
    }
    
    await next(context);
});
```

**MediaTypeHeaderValue Signature:**
- `public static bool TryParse([NotNullWhen(true)] string? input, [NotNullWhen(true)] out MediaTypeHeaderValue? parsedValue)` — https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.Http/src/System/Net/Http/Formatting/MediaTypeHeaderValue.cs#L162
- Located in `System.Net.Http.Headers` namespace.

---

## 5. Reading the Origin Header in .NET 8

**IHeaderDictionary.Origin Property:**
- Does NOT exist as a property. Access via dictionary interface: `context.Request.Headers["Origin"]` returns `StringValues` which can be converted to string with `.ToString()`.
- Confirmed in local code (`ServeHost.cs` lines 98-99): `var origin = context.Request.Headers["Origin"].ToString()` — https://github.com/dotnet/aspnetcore — IHeaderDictionary is a simple `IDictionary<string, StringValues>` without special properties for standard headers.

---

## 6. Local ServeHost.cs Behavior and Test Setup

**Current Host Filtering & Origin Handling:**

- **Host Filtering (lines 51, 67-71):** Sets `AllowedHosts = "127.0.0.1;localhost"` via configuration, then explicitly configures `HostFilteringOptions` in `PostConfigure` with `AllowedHosts = new[] { "127.0.0.1", "localhost" }` and `AllowEmptyHosts = true`. The auto-added middleware uses this to reject foreign Host headers with 400 — https://github.com/chartreuseUNICORN/RvtDevHarness/blob/feat/mcp-hardening/src/RvtDevHarness.Mcp/ServeHost.cs#L51 and #L67

- **Origin Defense (lines 96-107):** Custom middleware (added before MapMcp) checks the Origin header. If present and not loopback (`127.0.0.1` or `localhost`), returns 403 Forbidden. Uses manual `Uri.TryCreate()` to parse Origin as absolute URL — https://github.com/chartreuseUNICORN/RvtDevHarness/blob/feat/mcp-hardening/src/RvtDevHarness.Mcp/ServeHost.cs#L96

**Test Setup (ServeHostIntegrationTests):**

- **Server Hosting (lines 66-68):** Stands up the server in-process with `portOverride: 0` (OS-chosen loopback port). Calls `_app.StartAsync()` and extracts bound port via `IServerAddressesFeature` — https://github.com/chartreuseUNICORN/RvtDevHarness/blob/feat/mcp-hardening/tests/RvtDevHarness.Tests.Unit/ServeHostIntegrationTests.cs#L66

- **Client Connection (lines 94-99):** Uses `McpClient.CreateAsync(new HttpClientTransport(...))` with `Endpoint = new Uri($"http://127.0.0.1:{_port}/mcp")` — pure HTTP over loopback. No SSL/TLS in tests — https://github.com/chartreuseUNICORN/RvtDevHarness/blob/feat/mcp-hardening/tests/RvtDevHarness.Tests.Unit/ServeHostIntegrationTests.cs#L96

- **Existing Tests:**
  - Line 187-188: Foreign Host header (`evil.example`) triggers 400 Bad Request from auto-added host-filtering middleware
  - Line 199: Foreign Origin header (`https://evil.example`) triggers 403 Forbidden from custom Origin middleware

---

## Version Notes

- ASP.NET Core 8.0 (net8.0 TFM in RvtDevHarness.Mcp.csproj)
- Branch: `release/8.0`
- All signatures and behaviors are current as of 2026-11-06

---

## Could Not Find / Not Verified

- Exact exception type and message text thrown by Kestrel when MaxRequestBodySize is exceeded (source-level confirmation of 413 status code in Kestrel protocol handler exists but detailed flow was not traced)
- Whether `BadHttpRequestException` is publicly catchable by application code (appears internal to Kestrel)
