# S10 result: same-user prefix interception probe

Date: 2026-11-09. Port P = 54926 (free high port chosen via TcpListener port 0; outside 51100-51299).

## Environment
- Integrity (`whoami /groups | findstr /i "S-1-16"`): `Mandatory Label\Medium Mandatory Level   Label   S-1-16-8192` (non-elevated)
- Windows: `Microsoft Windows NT 10.0.26200.0` (Windows 11 Home)
- `netsh http show urlacl` lines containing `:54926`: none
- Runtime: .NET 8 console, `System.Net.HttpListener`; A binds `http://127.0.0.1:P/` (same prefix form as HttpServer.cs / HttpRouting.PrefixFor).
- Client: `curl.exe -s`; fourth request uses `-H "Host: localhost:P"`.

## Probe source (Program.cs)
```csharp
using System.Net;
using System.Text;

// a <port>            : victim, http://127.0.0.1:<port>/ , answers "A:<rawUrl>"
// b <port> <prefix>   : squatter, answers "B:<rawUrl>" if registered
string mode = args[0];
string tag = mode.ToUpperInvariant();
string prefix = mode == "a" ? "http://127.0.0.1:" + args[1] + "/" : args[2];
var listener = new HttpListener();
try
{
    listener.Prefixes.Add(prefix);
    listener.Start();
}
catch (HttpListenerException ex)
{
    Console.WriteLine("FAILED ErrorCode=" + ex.ErrorCode + " Message=" + ex.Message);
    return;
}
catch (Exception ex)
{
    Console.WriteLine("FAILED " + ex.GetType().Name + " " + ex.Message);
    return;
}
Console.WriteLine(mode == "a" ? "A-STARTED" : "REGISTERED");
Console.Out.Flush();
while (true)
{
    HttpListenerContext ctx = listener.GetContext();
    byte[] body = Encoding.UTF8.GetBytes(tag + ":" + ctx.Request.RawUrl);
    ctx.Response.ContentLength64 = body.Length;
    ctx.Response.OutputStream.Write(body, 0, body.Length);
    ctx.Response.Close();
}
```

## Results, A listening first (control `curl /run` returned `A:/run` every time)

| Candidate prefix for B | B registration result (verbatim) | /run | /run/x | /ping | /run with Host: localhost:P |
|---|---|---|---|---|---|
| `http://127.0.0.1:P/run/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |
| `http://127.0.0.1:P/` | FAILED ErrorCode=183 Message=Failed to listen on prefix 'http://127.0.0.1:54926/' because it conflicts with an existing registration on the machine. | n/a | n/a | n/a | n/a |
| `http://localhost:P/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |
| `http://localhost:P/run/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |
| `http://+:P/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |
| `http://*:P/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |
| `http://+:P/run/` | FAILED ErrorCode=5 Message=Access is denied. | n/a | n/a | n/a | n/a |

No candidate registered, so no request could reach B; A remained the only listener.

## Reverse order (B first, then A on `http://127.0.0.1:P/`)

| B prefix | B result | A result | /run | /run/x | /ping | /run Host: localhost:P |
|---|---|---|---|---|---|---|
| `http://127.0.0.1:P/run/` | REGISTERED | FAILED ErrorCode=5 Message=Access is denied. | B:/run | B:/run/x | HTTP 404 (re-run, status via `curl -w %{http_code}`; first run's body print was a script formatting bug) | B:/run |
| `http://+:P/` | FAILED ErrorCode=5 Message=Access is denied. | A-STARTED | not sent (B not registered) | - | - | - |

Re-run check of B alone on `http://127.0.0.1:P/run/` (no A): `/ping -> 404`, `/run -> 200`, `/ -> 404`.

## Conclusion
(ii) Interception was NOT observed for any of the 7 candidates when A already held `http://127.0.0.1:P/`: every B registration failed (ErrorCode 5 for six candidates, 183 for the identical prefix). Additional observation, order-dependent: when B (same user, non-admin) registered `http://127.0.0.1:P/run/` BEFORE A started, B registered, answered `/run` and `/run/x` (including with Host `localhost:P`), and A's registration of `http://127.0.0.1:P/` then failed with ErrorCode 5. `http://+:P/` was refused (ErrorCode 5) for B without a reservation in that order too. No probe process remains (checked via Get-Process: none); no urlacl, firewall or system setting was changed.
