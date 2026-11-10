# RS-12: Sending a fixed Bearer header from the ModelContextProtocol 2.2.0 client

**Fact sheet** | ModelContextProtocol 2.2.0 (client side, Streamable HTTP) | **Date:** 2026-11-09 | Follows RS-01, RS-01b, RS-11.

Scratch downloads: `$env:TEMP\rs12\` (outside the repo). Nothing in the repo was built or changed. The only repo write is this sheet.

## Questions asked

- **Q1** Does `HttpClientTransportOptions` have `AdditionalHeaders` in 2.2.0? Exact type? Applied to every request (POST, GET SSE, DELETE)? Quote the applying code.
- **Q2** Is there an `HttpClientTransport` ctor taking a caller-owned `HttpClient`? Exact signature, `ownsHttpClient` default, does the transport dispose it?
- **Q3** Does a built-in OAuth option interfere with a static `Authorization` header (overwrite, or react to 401 `WWW-Authenticate: Bearer`)? Behaviour when unset?
- **Q4** Which exception surfaces on a 401 during `McpClient.CreateAsync`? Quote the throw site.
- **Q5** `ProcessStartInfo.EnvironmentVariables` and `ProcessStartInfo.Environment` availability on .NET Framework 4.8 and .NET 8.

## Versions, tags, sources consulted

- Repo pin: `src\RvtDevHarness.Mcp\RvtDevHarness.Mcp.csproj` line 15 `<PackageReference Include="ModelContextProtocol" Version="2.2.0" />`. Line 16 pins `ModelContextProtocol.AspNetCore` 2.2.0 (server side, not used here).
- Local NuGet cache (read): `%USERPROFILE%\.nuget\packages\modelcontextprotocol.core\2.2.0\lib\net8.0\ModelContextProtocol.Core.xml` (the types live in the `ModelContextProtocol.Core` package, which `ModelContextProtocol` 2.2.0 depends on at `[2.2.0]`; see `%USERPROFILE%\.nuget\packages\modelcontextprotocol\2.2.0\modelcontextprotocol.nuspec` `<dependency id="ModelContextProtocol.Core" version="[2.2.0]"`). The `.dll` was not decompiled.
- Source at git tag `v2.2.0`, fetched raw with curl from `raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Client/...`. The nuspec records repository commit `6fa3825973949a9c4f0cd8af344e15a8db09dc35`. `HttpClientTransportOptions.cs` is byte-identical at tag and commit (checked by diff). The other files were fetched at the tag only.
- Tree listing: `api.github.com/repos/modelcontextprotocol/csharp-sdk/git/trees/v2.2.0?recursive=1` (not truncated).
- Not checked: the net9/net10/netstandard2.0 builds of the Core XML and dll. The repo targets net8.0.

## Q1: `AdditionalHeaders`

- Declared as `public IDictionary<string, string>? AdditionalHeaders { get; set; }` on `HttpClientTransportOptions` (`sealed class`, namespace `ModelContextProtocol.Client`). Type is `IDictionary<string, string>?`, nullable, default null.
  - `opts-v2.2.0.cs` (tag v2.2.0 `src/ModelContextProtocol.Core/Client/HttpClientTransportOptions.cs`) line 78. URL: `https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Client/HttpClientTransportOptions.cs#L78`
  - XML doc: `ModelContextProtocol.Core.xml` line 2076 (`P:ModelContextProtocol.Client.HttpClientTransportOptions.AdditionalHeaders`): "Gets or sets custom HTTP headers to include in requests to the SSE server." Remarks: "...sent with each request to the server."
- The header is applied by `CopyAdditionalHeaders`, which loops over the dictionary and calls `headers.TryAddWithoutValidation(header.Key, header.Value)`:
  - `StreamableHttp.cs` lines 567-568 (approx 567): `if (!headers.TryAddWithoutValidation(header.Key, header.Value)) { throw new InvalidOperationException(...) }`
  - `StreamableHttp.cs` lines 538-541: `internal static void CopyAdditionalHeaders(HttpRequestHeaders headers, IDictionary<string, string>? additionalHeaders, string? sessionId, string? protocolVersion, string? lastEventId = null)`. A null dictionary returns early (line 561-ish). No value validation is done by the SDK.
- Call sites in `StreamableHttpClientSessionTransport` (Streamable HTTP mode):
  - POST (every JSON-RPC request, notification, response): `StreamableHttp.cs` line 158 `new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)`, then line 166 `CopyAdditionalHeaders(httpRequestMessage.Headers, _options.AdditionalHeaders, SessionId, protocolVersionForRequest);`.
  - Standalone GET SSE stream and SSE resume: `StreamableHttp.cs` line 380 `new HttpRequestMessage(HttpMethod.Get, _options.Endpoint)` and line 382 `CopyAdditionalHeaders(request.Headers, _options.AdditionalHeaders, SessionId, _negotiatedProtocolVersion, state.LastEventId);`.
  - DELETE on dispose: `StreamableHttp.cs` lines 519-520 `new HttpRequestMessage(HttpMethod.Delete, _options.Endpoint)` / `CopyAdditionalHeaders(deleteRequest.Headers, _options.AdditionalHeaders, SessionId, _negotiatedProtocolVersion);`.
- All outgoing messages reach the POST path: `McpSessionHandler.cs` line 898 `return (msg.Context?.RelatedTransport ?? _transport).SendMessageAsync(msg, ct);`, and `StreamableHttp.cs` line 64-67 `SendMessageAsync` calls `SendHttpRequestAsync(message, ...)`. So `server/discover`, `initialize`, `tools/list`, `tools/call`, `resources/list`, `resources/read` all get the header (inferred from this chain, not from a per-method test).
- Legacy SSE transport (used only when AutoDetect falls back, or `TransportMode = Sse`): the SSE POST (`ssehttp.cs` line 92) and SSE GET (`ssehttp.cs` line 159) also call `CopyAdditionalHeaders` with `_options.AdditionalHeaders`.
- Version notes: 2.2.0 only checked. The same property exists in the 2.2.0 Core XML for net8.0 (line 2076).

## Q2: caller-owned `HttpClient` constructor

- Exact signature (`HttpClientTransport.cs` line 45, tag v2.2.0):
  `public HttpClientTransport(HttpClientTransportOptions transportOptions, HttpClient httpClient, ILoggerFactory? loggerFactory = null, bool ownsHttpClient = false)`
  - `ownsHttpClient` default is `false`. Source: `https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Client/HttpClientTransport.cs#L45`
  - XML: `ModelContextProtocol.Core.xml` line 2007 `M:ModelContextProtocol.Client.HttpClientTransport.#ctor(ModelContextProtocol.Client.HttpClientTransportOptions,System.Net.Http.HttpClient,Microsoft.Extensions.Logging.ILoggerFactory,System.Boolean)`. Doc for `ownsHttpClient`: "true to dispose of httpClient when the transport is disposed; false if the caller is retaining ownership".
- The one-arg-plus-logger ctor (`HttpClientTransport.cs` line 29) is `public HttpClientTransport(HttpClientTransportOptions transportOptions, ILoggerFactory? loggerFactory = null)` and delegates with `new HttpClient(), loggerFactory, ownsHttpClient: true`. So the existing `McpClientUpstream.ConnectAsync` form (`new HttpClientTransport(new HttpClientTransportOptions{...})`) creates and owns its own `HttpClient`.
- Disposal: `HttpClientTransport.cs` lines 106-109 `public ValueTask DisposeAsync() { _ownedHttpClient?.Dispose(); return default; }`. `_ownedHttpClient` is set only `if (ownsHttpClient)` (line ~63). With `ownsHttpClient: false` (default in the caller-owned ctor), the transport does NOT dispose the `HttpClient`. The caller must dispose it.
- Version notes: 2.2.0 only.

## Q3: OAuth option and interference

- `public ClientOAuthOptions? OAuth { get; set; }` on `HttpClientTransportOptions` (`opts-v2.2.0.cs` line 128; XML line 2129, "Gets or sets the authorization provider to use for authentication.").
- Selection (`HttpClientTransport.cs` line 54): `if (transportOptions.OAuth is { } clientOAuthOptions) { _mcpHttpClient = new ClientOAuthProvider(_options.Endpoint, clientOAuthOptions, httpClient, loggerFactory); } else { _mcpHttpClient = new(httpClient); }`.
  - Unset (null): the plain `McpHttpClient` (`McpHttpClient.cs` line 13 `internal class McpHttpClient(HttpClient httpClient)`) is used. Its `SendAsync` only sets `Content` and calls `httpClient.SendAsync(...)` (line 24). It does not inspect 401 or `WWW-Authenticate`, and does not touch `Authorization`. A 401 is returned to the transport, which throws (Q4).
- If OAuth IS set, `ClientOAuthProvider.SendAsync` (`ClientOAuthProvider.cs` ~line 194-216):
  - Line 198: `if (request.Headers.Authorization is null && request.RequestUri is not null)` then it injects its own `Bearer` token. Because `AdditionalHeaders` are copied before `SendAsync` (`StreamableHttp.cs` line 166), a static `Authorization` header already present makes this branch skip. So the provider does not overwrite the static header on the first send.
  - Line 215-216: `var usedAccessToken = request.Headers.Authorization?.Parameter; return await HandleUnauthorizedResponseAsync(...)` when `ShouldRetryWithNewAccessToken(response)` is true. `ShouldRetryWithNewAccessToken` (ClientOAuthProvider.cs ~line 262-265) is true for any 401.
  - `HandleUnauthorizedResponseAsync` (~line 293-): if no `WWW-Authenticate` it logs; if there is no `Bearer` scheme it throws `new McpException($"The server does not support the '{BearerScheme}' authentication scheme. Server supports: [{serverSchemes}].")` (line 308). Otherwise it calls `GetAccessTokenAsync` and retries with `retryRequest.Headers.Authorization = new AuthenticationHeaderValue(BearerScheme, accessToken);` (the retry copies every header except `Authorization`).
  - The default authorization callback writes the URL to the console and runs an interactive flow: `ClientOAuthProvider.cs` lines 174-176 `Console.WriteLine(...)`.
  - Conclusion: with OAuth set, a 401 from the Revit-side server would start an interactive OAuth flow (Console output, browser redirect) instead of failing fast, and the static token would be replaced on retry. Do NOT set `OAuth` when using a fixed header.
- Version notes: 2.2.0 only.

## Q4: exception on 401 during connect

- Unset-OAuth, `TransportMode` default (`AutoDetect`): `HttpClientTransportOptions.TransportMode` default is `HttpTransportMode.AutoDetect` (`opts-v2.2.0.cs` line 49 `public HttpTransportMode TransportMode { get; set; } = HttpTransportMode.AutoDetect;`).
  - `AutoDetectingClientSessionTransport` first POSTs over Streamable HTTP. For a non-success response without a JSON-RPC error body it falls back to SSE (`AutoDetectingClientSessionTransport.cs` ~lines 95-108, comment: "Fall back to SSE per the original behavior").
  - It captures the Streamable HTTP error with `HttpResponseMessageExtensions.CreateHttpRequestExceptionWithBodyAsync` and, if the SSE fallback also fails, rethrows: `AutoDetectingClientSessionTransport.cs` line 149 `throw HttpRequestExceptionExtensions.Create(` with the original status (`streamableHttpError.GetStatusCode()`, line ~152), and the comment says it "keep[s] HttpRequestException as the surfaced type so existing callers can still catch it and read StatusCode".
  - Source: `https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/ModelContextProtocol.Core/Client/AutoDetectingClientSessionTransport.cs`
- Streamable HTTP mode (`TransportMode = StreamableHttp`), POST returns 401 with no JSON-RPC body: `StreamableHttp.cs` line 89 `await response.EnsureSuccessStatusCodeWithResponseBodyAsync(cancellationToken)`. The helper (`Common/HttpResponseMessageExtensions.cs` line 22-26) does `throw await CreateHttpRequestExceptionWithBodyAsync(response, cancellationToken)`. Message format (lines 65-72): `$"Response status code does not indicate success: {statusCodeInt} ({response.ReasonPhrase}). Response body: {responseBody}"` (body part only when non-empty). Status is stored via `HttpRequestExceptionExtensions.Create(message, innerException: null, response.StatusCode)`.
  - Exception type: `System.Net.Http.HttpRequestException`, with `StatusCode == HttpStatusCode.Unauthorized` (on net8 the ctor takes the status). On netstandard2.0 the status is kept in `Exception.Data` and read with the `GetStatusCode()` extension (`HttpRequestExceptionExtensions`, `Common/HttpResponseMessageExtensions.cs` lines 79-117).
  - Source: `https://raw.githubusercontent.com/modelcontextprotocol/csharp-sdk/v2.2.0/src/Common/HttpResponseMessageExtensions.cs`
- Propagation through `McpClient.CreateAsync`: `McpClient.Methods.cs` line 40 `public static async Task<McpClient> CreateAsync(IClientTransport clientTransport, McpClientOptions? clientOptions = null, ILoggerFactory? loggerFactory = null, CancellationToken cancellationToken = default)`. Its catch block (line ~56-76) keeps the original exception when it is already in the chain and ends with `throw;` (line 76). The XML remarks (`ModelContextProtocol.Core.xml`, `M:...McpClient.CreateAsync`) state: "If the server requires authentication ... an HttpRequestException with an HTTP 401 Unauthorized status code will be thrown."
- Connect-time 401 is not caught by the discover fallback: `McpClientImpl.cs` lines 391-392 catch `HttpRequestException ex when (ex.GetStatusCode() is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)` only, so 401 propagates (`fallbackToInitialize` is not set).
- `McpException` is thrown on 401 only in the OAuth path (Q3, line 308, no `Bearer` scheme advertised). Not on the unset-OAuth path.
- Practical handling: catch `HttpRequestException` and check `ex.GetStatusCode()` (portable) or `ex.StatusCode` (net5+ only). Mark as `UNVERIFIED` that the connect-time exception is not wrapped in `ClientTransportClosedException`: the code path (`McpClient.Methods.cs` ~line 60-76) rethrows the original when the same exception is in the chain, which the code says is the normal HTTP case. Not executed.

## Q5: `ProcessStartInfo.EnvironmentVariables` and `Environment`

- `EnvironmentVariables` returns `StringDictionary`:
  - .NET 8 source (dotnet/runtime, `src/libraries/System.Diagnostics.Process/src/System/Diagnostics/ProcessStartInfo.cs` line 92): `public StringDictionary EnvironmentVariables => new StringDictionaryWrapper((Environment as DictionaryWrapper)!);` URL: `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/ProcessStartInfo.cs` (fetched from `main`, not from a release tag; the API is stable).
  - Docs (dotnet-api-docs XML, `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Diagnostics/ProcessStartInfo.xml` line 570): `<MemberSignature Language="C#" Value="public System.Collections.Specialized.StringDictionary EnvironmentVariables { get; }" />`.
  - learn.microsoft.com page `https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.environmentvariables?view=net-8.0` shows the same C# signature. Its "Applies to" list is not in the static HTML (JS-rendered), so it is `UNVERIFIED` per framework from that page.
  - .NET Framework 4.8: `EnvironmentVariables` is documented in the same API family; the .NET 8 Environment page remarks (below) refer to it as the .NET Framework equivalent. Its presence on net48 is `UNVERIFIED` as a fact from an applies-to list. No net48 source was retrieved (microsoft/referencesource raw path returned 404).
- `Environment` returns `IDictionary<string, string?>` (C# signature) / `IDictionary<string,string>` (ILAsm):
  - .NET 8 source (dotnet/runtime, same file, line 94): `public IDictionary<string, string?> Environment`.
  - Docs XML (dotnet-api-docs, line 520-523): `<MemberSignature Language="C#" Value="public System.Collections.Generic.IDictionary&lt;string,string?&gt; Environment { get; }" />`; `<AssemblyName>System.Diagnostics.Process</AssemblyName>` `<AssemblyVersion>8.0.0.0</AssemblyVersion>`. The assembly metadata lists only the .NET 8 assembly for this member.
  - learn.microsoft.com (`...processstartinfo.environment?view=net-8.0`, and `?view=netframework-4.8`) remarks: "On .NET Framework applications, using the Environment property is the same as using the EnvironmentVariables property." This sentence is on both the net-8.0 and netframework-4.8 page versions, which means the property is documented as applicable to .NET Framework apps. The applies-to list itself is not in the static HTML, so it is `UNVERIFIED`.
  - Remarks (net-8.0 page): "You must set the UseShellExecute property to false to start the process after changing the Environment property."
- Nullability: `string?` in the C# signature is a compile-time annotation only; the ILAsm signature is `IDictionary<string, string>` (`dnapi-psi.xml` line 521). Whether a net48 build with nullable annotations warns on this is UNVERIFIED (no net48 compile was run).
- Version notes: .NET 8: both members present (source). .NET Framework 4.8: `EnvironmentVariables` and `Environment` both stated to apply to .NET Framework by the doc remarks; applies-to lists not captured (UNVERIFIED).

## Recommendation (simplest verified way to send the header)

Keep the existing `new HttpClientTransport(new HttpClientTransportOptions { Endpoint = EndpointFor(port) })` shape and add two members on the same options object: `AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }` (type `IDictionary<string, string>?`, Q1), and, to avoid the SSE fallback noise on a 401, `TransportMode = HttpTransportMode.StreamableHttp` (`opts-v2.2.0.cs` line 49 enum member; the fallback is in Q4). Leave `OAuth` unset (Q3). Do not pass your own `HttpClient` unless you also need to control its lifetime: the 2-arg ctor `(options, loggerFactory)` owns and disposes its client, while `(options, httpClient, loggerFactory, ownsHttpClient)` (Q2) does not dispose a caller `HttpClient` by default. Catch `HttpRequestException` around `McpClient.CreateAsync` and read the status with `GetStatusCode()` (Q4). Use only a bare token in the value: the SDK adds it with `TryAddWithoutValidation` and does not validate it (`StreamableHttp.cs` 567).

## Unverified / could not find

- Q5 applies-to lists for `EnvironmentVariables` and `Environment` on .NET Framework 4.8 and .NET 8: the learn.microsoft.com pages render the "Applies to" list with JavaScript, so static HTML (curl) did not include it. URLs tried: `learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.environment?view=net-8.0`, `...?view=netframework-4.8`, `...environmentvariables?view=net-8.0`, `...environmentvariables?view=netframework-4.8`. Net48 source (microsoft/referencesource `ProcessStartInfo.cs`): path returned 404 and the tree API returned no entries.
- Q4 runtime behaviour: the 401 exception chain was traced by reading source at v2.2.0, not by running a server. No probe was built or run (BOUNDARIES). Exact `Data`/`StatusCode` values on netstandard2.0 not verified.
- Q1 per-method coverage: the header is applied on the POST path shared by all JSON-RPC messages. This is inferred from the call chain (`McpSessionHandler.cs` line 898 to `StreamableHttp.cs` line 64-67 to 158-166), not from a per-method test.
- Core dll for netstandard2.0 / net9 / net10 builds of 2.2.0 were not checked (only net8.0 XML read; source at tag v2.2.0 is version-independent).
- `Environment` and `EnvironmentVariables` are not used by the sheet's recommendation; Q5 is a side question and is recorded for completeness.
