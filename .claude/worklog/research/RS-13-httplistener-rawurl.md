# RS-13: HttpListenerRequest.RawUrl and Url for unusual request targets (net48 vs net8.0)

**Fact sheet** | .NET Framework 4.8.9363.0 (CLR 4.0.30319.42000) and .NET 8.0.33 (CLR 8.0.33), Windows http.sys | **Date:** 2026-11-09 | Answers WP-1.8b research gap G1 (tests 9 and 10). Follows RS-11 (same probe approach: scratch console projects, raw TcpClient, both TFMs).

Probe root: `C:\Users\MATTYC~1\AppData\Local\Temp\rs13-probe\` (= `$env:TEMP\rs13-probe`, outside the repo). Probe source: `Probe\Program.cs`; build `dotnet build RawUrlProbe.csproj -c Debug --no-incremental` (SDK 10.0.402, the default with no global.json); run `Probe\bin\Debug\net48\RawUrlProbe.exe <port>` and `Probe\bin\Debug\net8.0\RawUrlProbe.exe <port>`. Outputs: `final-net48.txt`, `final-net8.txt` (the tables below are copied from these). Nothing in the repo was built or run; the only repo write is this sheet.

Ports: final runs 56120 (net48) and 56121 (net8.0); serve-mode dumps 55510 and 55511; first runs 57795 and 54343. All loopback, all in 52000-59999, none in 51000-51300. No elevation, no netsh, no URL ACL change. Both listeners started without error.

## Questions asked

- **Q1.** For each target below sent over a raw socket to `http://127.0.0.1:<port>/`, what do `RawUrl` and `Url.AbsolutePath` / `Url.Query` return on net48 and net8.0, and did the listener callback fire?
- **Q2.** Which of these targets does http.sys reject before the listener sees them, with what status and body?
- **Q3.** Where do net48 and net8.0 differ?
- **Q4.** What do the docs and runtime source say about how `RawUrl` and `Url` are produced?

Request shape (all cases): request line `<METHOD> <target> HTTP/1.1`, `Host: 127.0.0.1:<port>`, `Content-Length: 0` for POST/OPTIONS, `Connection: close`. GET cases have no Content-Length. Sent as Latin-1 bytes. HttpClient was not used.

## Q1 and Q2. Results per runtime

Columns: target sent | status line | listener saw it (method) | RawUrl | Url.AbsolutePath | Url.Query | body (first 80 chars) | transport note. "-" means the listener did not fire. Values are shown inside backticks; `\x..` is an escaped control or non-ASCII char. The `#` target row shows the 400 page cut at 80 chars; the full pages are in the section after the tables.

### net48 (.NET Framework 4.8.9363.0), from `final-net48.txt` (port 56120)

| target sent | status line | listener saw it | RawUrl | Url.AbsolutePath | Url.Query | body (first 80 chars) | transport note |
| /core/x | `HTTP/1.1 200 OK` | y (POST) | `/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| //core/x | `HTTP/1.1 200 OK` | y (POST) | `//core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| /core/x/ | `HTTP/1.1 200 OK` | y (POST) | `/core/x/` | `/core/x/` | `` | `ok` | EOF after 127 bytes |
| /core/a%2fb | `HTTP/1.1 200 OK` | y (POST) | `/core/a%2fb` | `/core/a/b` | `` | `ok` | EOF after 127 bytes |
| /core/a%2Fb | `HTTP/1.1 200 OK` | y (POST) | `/core/a%2Fb` | `/core/a/b` | `` | `ok` | EOF after 127 bytes |
| /core/%2e%2e | `HTTP/1.1 200 OK` | y (POST) | `/core/%2e%2e` | `/` | `` | `ok` | EOF after 127 bytes |
| /core/%2e%2e/run | `HTTP/1.1 200 OK` | y (POST) | `/core/%2e%2e/run` | `/run` | `` | `ok` | EOF after 127 bytes |
| /core/.. | `HTTP/1.1 200 OK` | y (POST) | `/core/..` | `/` | `` | `ok` | EOF after 127 bytes |
| /core/../run | `HTTP/1.1 200 OK` | y (POST) | `/core/../run` | `/run` | `` | `ok` | EOF after 127 bytes |
| /core/./x | `HTTP/1.1 200 OK` | y (POST) | `/core/./x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| /core/x?y=1 | `HTTP/1.1 200 OK` | y (POST) | `/core/x?y=1` | `/core/x` | `?y=1` | `ok` | EOF after 127 bytes |
| /core/x#f | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /core/a\b | `HTTP/1.1 200 OK` | y (POST) | `/core/a\b` | `/core/a/b` | `` | `ok` | EOF after 127 bytes |
| /core/a b | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 490 bytes |
| /core/x%00 | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /core/%zz | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /CORE/X | `HTTP/1.1 200 OK` | y (POST) | `/CORE/X` | `/CORE/X` | `` | `ok` | EOF after 127 bytes |
| /core/ + 3000 a | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| absolute http://127.0.0.1:P/core/x | `HTTP/1.1 200 OK` | y (POST) | `http://127.0.0.1:56120/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| absolute http://example.invalid/core/x | `HTTP/1.1 200 OK` | y (POST) | `http://example.invalid/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| OPTIONS * | `HTTP/1.1 200 OK` | y (OPTIONS) | `*` | `/*` | `` | `ok` | EOF after 127 bytes |
| GET /ping?x=1 | `HTTP/1.1 200 OK` | y (GET) | `/ping?x=1` | `/ping` | `?x=1` | `ok` | EOF after 127 bytes |
| GET /ping/ | `HTTP/1.1 200 OK` | y (GET) | `/ping/` | `/ping/` | `` | `ok` | EOF after 127 bytes |

### net8.0 (.NET 8.0.33), from `final-net8.txt` (port 56121)

| target sent | status line | listener saw it | RawUrl | Url.AbsolutePath | Url.Query | body (first 80 chars) | transport note |
| /core/x | `HTTP/1.1 200 OK` | y (POST) | `/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| //core/x | `HTTP/1.1 200 OK` | y (POST) | `//core/x` | `//core/x` | `` | `ok` | EOF after 127 bytes |
| /core/x/ | `HTTP/1.1 200 OK` | y (POST) | `/core/x/` | `/core/x/` | `` | `ok` | EOF after 127 bytes |
| /core/a%2fb | `HTTP/1.1 200 OK` | y (POST) | `/core/a%2fb` | `/core/a%2Fb` | `` | `ok` | EOF after 127 bytes |
| /core/a%2Fb | `HTTP/1.1 200 OK` | y (POST) | `/core/a%2Fb` | `/core/a%2Fb` | `` | `ok` | EOF after 127 bytes |
| /core/%2e%2e | `HTTP/1.1 200 OK` | y (POST) | `/core/%2e%2e` | `/` | `` | `ok` | EOF after 127 bytes |
| /core/%2e%2e/run | `HTTP/1.1 200 OK` | y (POST) | `/core/%2e%2e/run` | `/run` | `` | `ok` | EOF after 127 bytes |
| /core/.. | `HTTP/1.1 200 OK` | y (POST) | `/core/..` | `/` | `` | `ok` | EOF after 127 bytes |
| /core/../run | `HTTP/1.1 200 OK` | y (POST) | `/core/../run` | `/run` | `` | `ok` | EOF after 127 bytes |
| /core/./x | `HTTP/1.1 200 OK` | y (POST) | `/core/./x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| /core/x?y=1 | `HTTP/1.1 200 OK` | y (POST) | `/core/x?y=1` | `/core/x` | `?y=1` | `ok` | EOF after 127 bytes |
| /core/x#f | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /core/a\b | `HTTP/1.1 200 OK` | y (POST) | `/core/a\b` | `/core/a/b` | `` | `ok` | EOF after 127 bytes |
| /core/a b | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 490 bytes |
| /core/x%00 | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /core/%zz | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| /CORE/X | `HTTP/1.1 200 OK` | y (POST) | `/CORE/X` | `/CORE/X` | `` | `ok` | EOF after 127 bytes |
| /core/ + 3000 a | `HTTP/1.1 400 Bad Request` | n | - | - | - | `<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01//EN""http://www.w3.org/TR/html4/str...` | EOF after 503 bytes |
| absolute http://127.0.0.1:P/core/x | `HTTP/1.1 200 OK` | y (POST) | `http://127.0.0.1:56121/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| absolute http://example.invalid/core/x | `HTTP/1.1 200 OK` | y (POST) | `http://example.invalid/core/x` | `/core/x` | `` | `ok` | EOF after 127 bytes |
| OPTIONS * | `HTTP/1.1 200 OK` | y (OPTIONS) | `*` | `/*` | `` | `ok` | EOF after 127 bytes |
| GET /ping?x=1 | `HTTP/1.1 200 OK` | y (GET) | `/ping?x=1` | `/ping` | `?x=1` | `ok` | EOF after 127 bytes |
| GET /ping/ | `HTTP/1.1 200 OK` | y (GET) | `/ping/` | `/ping/` | `` | `ok` | EOF after 127 bytes |

## Q3. Differences between net48 and net8.0

- `//core/x`: `Url.AbsolutePath` is `/core/x` on net48 and `//core/x` on net8.0. `RawUrl` is `//core/x` on both. Source: `final-net48.txt` and `final-net8.txt`, row `//core/x`.
- `/core/a%2fb` and `/core/a%2Fb`: `Url.AbsolutePath` is `/core/a/b` on net48 (escape decoded) and `/core/a%2Fb` on net8.0 (escape kept, upper-cased). `RawUrl` is unchanged on both (`/core/a%2fb`, `/core/a%2Fb`). Source: both `final-*.txt` files, rows for the two `a%2?b` targets.
- Every other `RawUrl`, `Url.AbsolutePath` and `Url.Query` value matches between the two runtimes. The only differences found by `diff` of the two result sets (port numbers removed) were the `//core/x` and `%2f`/`%2F` rows.
- Same on both: `/core/..` and `/core/%2e%2e` give `/`; `/core/../run` and `/core/%2e%2e/run` give `/run`; `/core/./x` gives `/core/x`; `/core/a\b` gives `/core/a/b` (backslash becomes `/` in `Url`; `RawUrl` keeps `\`); `/CORE/X` keeps its case; `?y=1` goes to `Url.Query`, not the path; `OPTIONS *` gives `RawUrl` `*` and `AbsolutePath` `/*`.
- Same on both: absolute-form `POST http://127.0.0.1:<port>/core/x` gives `RawUrl` `http://127.0.0.1:<port>/core/x` and `AbsolutePath` `/core/x`. Absolute-form with `http://example.invalid/core/x` (Host header still 127.0.0.1) was delivered to the listener with 200, `RawUrl` `http://example.invalid/core/x`, `AbsolutePath` `/core/x`. No doc was checked for why http.sys does not reject the foreign host.
- http.sys rejections (Q2) are byte-identical on both runtimes apart from the Date header.
- Version note: `RawUrl` is the same on both runtimes in all 23 rows. Only `Url` construction differs. The net8 mechanism is in runtime source (Q4). The net48 mechanism is NOT verified (no .NET Framework reference source was fetched).

## Q2. Requests http.sys rejects before the listener

The `final` runs did not print full error pages, so full raw responses were captured in serve mode (listeners on 55510 for net48 and 55511 for net8.0, client `raw-400.ps1`). Output: `out-400-net48.txt`, `out-400-net8.txt`. Bodies were identical on both runtimes.

| target sent | status | body type and text (identical on both) | listener fired |
|---|---|---|---|
| `/core/x#f` | `400 Bad Request` | http.sys HTML page: `<h2>Bad Request - Invalid URL</h2>` / `HTTP Error 400. The request URL is invalid.` | n |
| `/core/x%00` | `400 Bad Request` | same `Invalid URL` page | n |
| `/core/%zz` | `400 Bad Request` | same `Invalid URL` page | n |
| `/core/a b` (literal space) | `400 Bad Request` | http.sys HTML page: `<h2>Bad Request</h2>` / `HTTP Error 400. The request is badly formed.` | n |
| `/core/` + 3000 x `a` (3006 chars) | `400 Bad Request` | same `Invalid URL` page | n |
| `/` + 300 x `a` (301 chars) | `400 Bad Request` | same `Invalid URL` page | n |
| `/core/` + 300 x `a` (306 chars) | `400 Bad Request` | same `Invalid URL` page | n |
| `/core/` + 260 x `a` (266 chars) | `200 OK`, body `ok` | not rejected | y |
| `/core/` + 200 x `a` (206 chars) | `200 OK`, body `ok` | not rejected | y |

- Body type: HTML from `Server: Microsoft-HTTPAPI/2.0`, `Content-Type: text/html; charset=us-ascii`, `Connection: close`. The listener never sees these; no handler runs. The client gets the page, then EOF.
- Cause of the 3000-`a` and 300-`a` rejections: NOT ISOLATED. The threshold lies between 266 and 306 total target characters on both runtimes. The exact limit and the setting behind it were not identified and no doc value was checked. Treat it as an observed threshold only.
- `/core/x#f`: the `#` fragment is rejected by http.sys, not stripped. Same on both.
- Not rejected by http.sys (listener fired): `//core/x`, `/core/x/`, `/core/a%2fb`, `/core/%2e%2e`, `/core/..`, `/core/x?y=1`, `/core/a\b`, `/CORE/X`, both absolute-form rows, `OPTIONS *`, `GET /ping?x=1`, `GET /ping/`.

## Q4. How the values are produced: docs and source

### Docs (fetched raw with curl, generic User-Agent)

- Raw XML: `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Net/HttpListenerRequest.xml`
  - `RawUrl` summary, line 1287: `<summary>Gets the URL information (without the host and port) requested by the client.</summary>`
  - `RawUrl` remarks, line 1293: "The raw URL includes the query string, if present."
  - `Url` remarks, line 1549: "The <xref:System.Net.HttpListenerRequest.Url> property is null if the <xref:System.Uri> from the client could not be parsed."
  - `Url` remarks, line 1551: `UnescapeRequestUrl` "indicates if HttpListener uses the raw unescaped URI instead of the converted URI where any percent-encoded values are converted and other normalization steps are taken."
  - `Url` remarks, lines 1561-1579: http.sys raw URI versus converted URI. Line 1575: "Un-escapes all percent encoded values." Line 1579: "Executes other normalization steps, like path compression."
- Learn pages (curl, HTTP 200): https://learn.microsoft.com/en-us/dotnet/api/system.net.httplistenerrequest.rawurl and https://learn.microsoft.com/en-us/dotnet/api/system.net.httplistenerrequest.url . The quoted sentences come from the XML that feeds those pages.
- The `Url` remarks describe http.sys behaviour, so they apply to both runtimes. They do not say which string survives on each runtime; the result tables are the evidence for that.

### Runtime source (dotnet/runtime, branch release/8.0; net8 only)

- `src/libraries/System.Net.HttpListener/src/System/Net/HttpListenerRequest.cs#L201`: `public string? RawUrl => _rawUrl;`
- Same file `#L226`: `public Uri? Url => RequestUri;`
- `src/libraries/System.Net.HttpListener/src/System/Net/Windows/HttpListenerRequest.Windows.cs#L67`: `_rawUrl = Marshal.PtrToStringAnsi(...)` from http.sys `pRawUrl`.
- Same file `#L505-L510`: `_requestUri ??= HttpListenerRequestUriBuilder.GetRequestUri(_rawUrl!, RequestScheme, _cookedUrlHost!, _cookedUrlPath!, _cookedUrlQuery!);`. So `Url` is built FROM `RawUrl`; the cooked path is only a fallback.
- `src/libraries/System.Net.HttpListener/src/System/Net/HttpListenerRequestUriBuilder.cs`:
  - `#L61` `public static Uri GetRequestUri(string rawUri, ...)`
  - `#L134` `private ParsingResult BuildRequestUriUsingRawPath(Encoding encoding)`; `#L153` `if (!Uri.TryCreate(_requestUriString.ToString(), UriKind.Absolute, out _requestUri))`
  - `#L294` `EmptyDecodeAndAppendRawOctetsList`: percent-octets are decoded to bytes and re-emitted through `AppendOctetsPercentEncoded`.
  - `#L334-L338`: `target.Append($"%{octet:X2}");`. So every `%XX`, including `%2F`, is re-emitted as upper-case `%XX` in the string given to `Uri.TryCreate`.
  - `#L432` `AddSlashToAsteriskOnlyPath`: `*` becomes `/*`.
- Inference (not run under a debugger): net8 keeps `%2F` as `%2F` because the builder re-emits every octet as `%XX` and `System.Uri` keeps it. This matches the observed `/core/a%2Fb`. The net48 path is a different code base and is NOT verified.

## Implication for WP-1.8b (tests 9 and 10)

- Routing on `RawUrl` is consistent across the runtimes in all 23 rows. `Url.AbsolutePath` differs for `//` and `%2F`, so a router that reads `Url.AbsolutePath` would route differently on net48 and net8.0.
- Expected statuses from this run: `/core/x#f`, `/core/x%00`, `/core/%zz`, `/core/a b` and 3000 x `a` get http.sys 400 with the listener not reached. `//core/x`, `/core/%2e%2e`, `/core/..` and `/core/a%2fb` reach the listener on both runtimes; a router matching `RawUrl` returns 404 for them.
- Test 9's `{400,404}` allowance for `/core/..` and `/core/status%00` matches: `/core/..` reaches the listener here, and `%00` is rejected by http.sys.

## Version notes

- The probe ran on plain .NET Framework 4.8.9363.0 and .NET 8.0.33 consoles, not inside Revit. Revit 2024 (net48) and Revit 2025 (net8.0) hosts were not tested.
- net48 vs net8.0 differences are only in `Url.AbsolutePath` for `//` and `%2F` (Q3).
- One OS only: Windows 11 (build 10.0.26200).

## Unverified / could not find

- net48 mechanism for `//core/x` collapsing to `/core/x` in `Url.AbsolutePath`, and for `%2F` decoding to `/`: observed only. No .NET Framework reference source was fetched.
- Exact http.sys limit that rejects targets between 266 and 306 total characters: not isolated. No doc or http.sys setting was checked.
- `HttpListenerElement.UnescapeRequestUrl` (doc line 1551): default and effect not tested. The doc says it changes the `Url` path, so a host with that config may differ.
- Absolute-form with a foreign host reached the listener on both runtimes: no doc or source checked for why http.sys allows it.
- Why http.sys rejects `#`, `%00` and `%zz` as "Invalid URL": observed only; no http.sys doc checked for the rule.
- Elevated process, HTTP/2, TLS, and methods other than POST, GET and OPTIONS: not probed.

## Probe source (`Probe\Program.cs`, verbatim final version, built on both TFMs)

```csharp
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// RS-13 probe: HttpListenerRequest.RawUrl / Url.AbsolutePath / Url.Query for unusual request
// targets sent over a raw TcpClient socket. Loopback only. Usage: RawUrlProbe.exe [port] [serve]
// "serve" starts the listener only (for manual raw-socket checks) and exits after 120 s.
internal static class Program
{
    private sealed class Rec
    {
        public string Method;
        public string RawUrl;
        public string Path;
        public string Query;
    }

    private static readonly ConcurrentQueue<Rec> Seen = new ConcurrentQueue<Rec>();
    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    private static string Esc(string s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c < 0x20 || c > 0x7e || c == '`') sb.AppendFormat("\\x{0:X2}", (int)c);
            else if (c == '|') sb.Append("\\|");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // Long values are cut to 100 chars and show their full length.
    private static string Show(string s)
    {
        if (s == null) return "null";
        if (s.Length <= 100) return "`" + Esc(s) + "`";
        return "`" + Esc(s.Substring(0, 100)) + "...`(len " + s.Length + ")";
    }

    private static void Serve(HttpListener l)
    {
        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = l.GetContext(); }
            catch (Exception) { return; }
            var r = ctx.Request;
            var rec = new Rec { Method = r.HttpMethod, RawUrl = r.RawUrl };
            Uri u = r.Url;
            rec.Path = u == null ? null : u.AbsolutePath;
            rec.Query = u == null ? null : u.Query;
            Seen.Enqueue(rec); // enqueued BEFORE the response is written, so the client can check it afterwards
            byte[] body = Encoding.ASCII.GetBytes("ok");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentLength64 = body.Length;
            ctx.Response.OutputStream.Write(body, 0, body.Length);
            ctx.Response.Close();
        }
    }

    private static byte[] Build(string method, string target, int port, bool post)
    {
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
        sb.Append("Host: 127.0.0.1:").Append(port).Append("\r\n");
        if (post) sb.Append("Content-Length: 0\r\n");
        sb.Append("Connection: close\r\n\r\n");
        return Latin1.GetBytes(sb.ToString());
    }

    // Returns everything the server sent before it closed the socket (raw bytes as Latin-1 text).
    private static string Exchange(int port, byte[] req, out string err)
    {
        err = null;
        var ms = new MemoryStream();
        try
        {
            using (var c = new TcpClient())
            {
                c.ReceiveTimeout = 5000;
                c.SendTimeout = 5000;
                c.Connect("127.0.0.1", port);
                NetworkStream s = c.GetStream();
                try
                {
                    s.Write(req, 0, req.Length);
                }
                catch (IOException e)
                {
                    err = "write: " + e.Message;
                }
                var buf = new byte[4096];
                try
                {
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    if (err == null) err = "EOF after " + ms.Length + " bytes";
                }
                catch (IOException e)
                {
                    err = (err == null ? "" : err + "; ") + "read: " + e.Message + " (after " + ms.Length + " bytes)";
                }
            }
        }
        catch (Exception e)
        {
            err = "connect: " + e.Message;
        }
        return Latin1.GetString(ms.ToArray());
    }

    private static int Main(string[] args)
    {
        int port;
        if (args.Length > 0) port = int.Parse(args[0]);
        else port = new Random().Next(52000, 60000);
        if (port >= 51000 && port <= 51300)
        {
            Console.WriteLine("REFUSED: port in protected range 51000-51300");
            return 3;
        }

        Console.WriteLine("RUNTIME: " + RuntimeInformation.FrameworkDescription);
        Console.WriteLine("CLR: " + Environment.Version);
        Console.WriteLine("PORT: " + port);

        var l = new HttpListener();
        l.Prefixes.Add("http://127.0.0.1:" + port + "/");
        try
        {
            l.Start();
        }
        catch (HttpListenerException e)
        {
            Console.WriteLine("LISTENER START FAILED: HttpListenerException " + e.ErrorCode + " | " + e.Message);
            return 2;
        }
        var t = new Thread(() => Serve(l)) { IsBackground = true };
        t.Start();

        if (args.Length > 1 && args[1] == "serve")
        {
            Console.WriteLine("SERVE MODE: listener up for 120 s");
            Thread.Sleep(120000);
            l.Close();
            return 0;
        }

        // label, method, target, post (Content-Length: 0)
        var cases = new object[][]
        {
            new object[] { "/core/x", "POST", "/core/x", true },
            new object[] { "//core/x", "POST", "//core/x", true },
            new object[] { "/core/x/", "POST", "/core/x/", true },
            new object[] { "/core/a%2fb", "POST", "/core/a%2fb", true },
            new object[] { "/core/a%2Fb", "POST", "/core/a%2Fb", true },
            new object[] { "/core/%2e%2e", "POST", "/core/%2e%2e", true },
            new object[] { "/core/%2e%2e/run", "POST", "/core/%2e%2e/run", true },
            new object[] { "/core/..", "POST", "/core/..", true },
            new object[] { "/core/../run", "POST", "/core/../run", true },
            new object[] { "/core/./x", "POST", "/core/./x", true },
            new object[] { "/core/x?y=1", "POST", "/core/x?y=1", true },
            new object[] { "/core/x#f", "POST", "/core/x#f", true },
            new object[] { "/core/a\\b", "POST", "/core/a\\b", true },
            new object[] { "/core/a b", "POST", "/core/a b", true },
            new object[] { "/core/x%00", "POST", "/core/x%00", true },
            new object[] { "/core/%zz", "POST", "/core/%zz", true },
            new object[] { "/CORE/X", "POST", "/CORE/X", true },
            new object[] { "/core/ + 3000 a", "POST", "/core/" + new string('a', 3000), true },
            new object[] { "absolute http://127.0.0.1:P/core/x", "POST", "http://127.0.0.1:" + port + "/core/x", true },
            new object[] { "absolute http://example.invalid/core/x", "POST", "http://example.invalid/core/x", true },
            new object[] { "OPTIONS *", "OPTIONS", "*", true },
            new object[] { "GET /ping?x=1", "GET", "/ping?x=1", false },
            new object[] { "GET /ping/", "GET", "/ping/", false },
        };

        Console.WriteLine();
        Console.WriteLine("| target sent | status line | listener saw it | RawUrl | Url.AbsolutePath | Url.Query | body (first 80 chars) | transport note |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");

        foreach (object[] c in cases)
        {
            string label = (string)c[0];
            string method = (string)c[1];
            string target = (string)c[2];
            bool post = (bool)c[3];

            Rec junk;
            while (Seen.TryDequeue(out junk)) { }

            string err;
            string resp = Exchange(port, Build(method, target, port, post), out err);

            int eol = resp.IndexOf("\r\n", StringComparison.Ordinal);
            string status = eol >= 0 ? resp.Substring(0, eol) : resp;
            int hdrEnd = resp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            string body = hdrEnd >= 0 ? resp.Substring(hdrEnd + 4) : "";
            if (body.Length > 80) body = body.Substring(0, 80) + "...";

            Rec rec;
            bool seen = Seen.TryDequeue(out rec);
            string seenCol = seen ? "y (" + rec.Method + ")" : "n";
            string raw = seen ? Show(rec.RawUrl) : "-";
            string path = seen ? Show(rec.Path) : "-";
            string query = seen ? Show(rec.Query) : "-";

            Console.WriteLine("| " + Esc(label).Replace("|", "\\|") + " | `" + Esc(status) + "` | " + seenCol + " | " + raw + " | " + path + " | " + query + " | `" + Esc(body) + "` | " + Esc(err) + " |");
        }

        Console.WriteLine();
        Console.WriteLine("DONE");
        l.Close();
        return 0;
    }
}
```
