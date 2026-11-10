# HTTP.sys / HttpListener URL Prefix Precedence and Interception (S10)
**Fact Sheet** | Windows HTTP Server API (http.sys) / System.Net.HttpListener (.NET Framework 4.8, .NET 8) | **Date:** 2026-11-09

## Questions Addressed
1. UrlPrefix categories and routing precedence (strong, explicit, IP-bound weak, weak; longest match)
2. Can two same-user processes register overlapping prefixes on one port; error codes; success cases
3. URL reservations (urlacl) for 127.0.0.1 / localhost / `+` and the loopback exemption
4. What System.Net.HttpListener on .NET 8 Windows is built on
5. Host-header routing when a request hits 127.0.0.1:port with another Host value
6. Documented guidance on prefix squatting or request-queue hijacking

## Sources consulted
- Raw MS docs: `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/<file>.md` (branch `docs`): `urlprefix-strings.md`, `routing-incoming-requests.md`, `namespace-reservations-registrations-and-routing.md` (32 lines, prose only), `adding-a-reservation.md`, `add-urlacl.md`, `desktop-src/Debug/system-error-codes--0-499-.md`
- dotnet API docs: `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Net/HttpListener.xml` (called `hl-docs.xml` below)
- dotnet/runtime `main`: `src/libraries/System.Net.HttpListener/src/` (csproj, `System/Net/HttpListener.cs`, `System/Net/Windows/HttpListener.Windows.cs`, `System/Net/Windows/HttpListenerSession.Windows.cs`) and `src/libraries/Common/src/Interop/Windows/HttpApi/Interop.HttpApi.cs`
- Repo: `src/RvtDevHarness.Shim/HttpServer.cs`, `HttpRouting.cs`, `HttpPortProbe.cs` (branch `feat/kernel-v3`, clean tree at session start)
- Project design doc: `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md` (section 18.5)

Line numbers marked "approx" were read from a sed/grep slice and may be off by a few lines.

---

## 1. Prefix categories and routing precedence

- The four host categories, "listed in order of precedence": `Strong wildcard (Plus Sign)`, `Explicit`, `IP-bound weak wildcard`, `Weak wildcard (asterisk)`. Quote: "The four host-specifier categories are listed below in order of precedence" - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/urlprefix-strings.md#L61`
- Routing order is restated as a numbered list: "1. Strong wildcard 2. Explicit 3. IP-Bound weak wildcard 4. Weak wildcard". Quote: "the HTTP Server API proceeds to the explicit category and repeats the same procedure" - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/urlprefix-strings.md#L131` (list at approx L131-L136)
- Search stops at the first category with a match. Quote: "After a match is found in a bucket, the routing algorithm stops its search and skips all lower priority buckets." - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/routing-incoming-requests.md#L27` (approx L25-L28)
- Longest match is per category only. Quote: "The request is always routed to the queue associated with the longest matching UrlPrefix within a category." - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/urlprefix-strings.md#L129`. Worked example: `Queue1 https://www.adatum.com:80/` and `Queue2 .../dir/sna/`; a request for `/dir/app.htm` goes to Queue1 - same file, approx L142-L147.
- Category definitions: Strong wildcard: "the UrlPrefix matches all possible host names in the context of its scheme, port and relativeURI elements" (`urlprefix-strings.md#L68`). Explicit: "This kind of host element is matched directly against the Host headers of incoming requests." (`urlprefix-strings.md#L77`). IP-bound: "matches any host name for the specified IP interface ... and that has not already been matched by a strong-wildcard or explicit UrlPrefix" (`urlprefix-strings.md#L86`). Weak: "matches any host name associated with the specified scheme, port and relativeURI that has not already been matched by a strong-wildcard, explicit, or IP-bound weak-wildcard UrlPrefix" (`urlprefix-strings.md#L111`).
- Same routing rule in the "Routing Incoming Requests" page: "The strong wildcard reservations first, then the explicit reservation are checked followed by the IP-bound weak wildcard and weak wildcard." (`https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/routing-incoming-requests.md#L17`, approx)
- Reservation hit beats registration: "If the incoming URL matches a reservation but not a registration, the HTTP Server API fails the request" with status 400 (`urlprefix-strings.md#L127`).
- Consequence for S10: a `+` registration on the port (`http://+:P/`) is examined before any `127.0.0.1:P` registration, so for ANY Host value it takes precedence over A's `http://127.0.0.1:P/` (same port, strong category first). Derived from L125-L129 and L131; not tested here.

## 2. Two processes, overlapping prefixes, error codes, success cases

- Conflict is per category: "For reservation and registration purposes, the four different categories of UrlPrefix are treated separately ... Only within the same category does a conflict cause a reservation attempt to fail." Quote source: `urlprefix-strings.md#L119`. The example given is an identical prefix (`https://+:80/vroot/` to a different user), not a longer path.
- Therefore a LONGER path in the SAME category (`http://127.0.0.1:P/run/` next to `http://127.0.0.1:P/`) is not a documented conflict; by the longest-match rule (`urlprefix-strings.md#L129`) it would receive requests for `/run/...`. Documented, not measured.
- Identical prefix: HttpListener maps the native code to an exception. Quote from `AddPrefixCore`: `if (statusCode == Interop.HttpApi.ERROR_ALREADY_EXISTS) throw new HttpListenerException((int)statusCode, SR.Format(SR.net_listener_already, registeredPrefix));` - `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.HttpListener/src/System/Net/Windows/HttpListener.Windows.cs#L469-L485` (approx; ERROR_ALREADY_EXISTS branch at L480). Message text (`Resources/Strings.resx`, `net_listener_already`): "Failed to listen on prefix '{0}' because it conflicts with an existing registration on the machine." - `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.HttpListener/src/Resources/Strings.resx` (grep hit, approx line 158-160).
- Any other AddUrl failure: `else throw new HttpListenerException((int)statusCode);` (same block, approx L483). So an access-denied (5) or other failure surfaces as `HttpListenerException.ErrorCode` = the raw Win32 code.
- Error values confirmed in the MS error table: `ERROR_ACCESS_DENIED` = `5 (0x5)`, `ERROR_SHARING_VIOLATION` = `32 (0x20)`, `ERROR_ALREADY_EXISTS` = `183 (0xB7)` - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Debug/system-error-codes--0-499-.md` (grep hits at lines 86, 437, 1828).
- Duplicate reservation: "If a reservation entry exists with the same scheme, port, host and relativeUri, an ERROR_ALREADY_EXISTS code is returned." - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/adding-a-reservation.md#L21`
- Repo handling of the bind errors: `HttpPortProbe.cs` catches every exception, and its comment says "HttpListenerException covers "address in use" (183) and "access denied" (5)" - `src/RvtDevHarness.Shim/HttpPortProbe.cs#L53-L56` (approx). It then tries the next port; `HttpServer.cs#L68-L71` calls `TryBind` with `HttpRouting.BasePort`/`PortAttempts`.
- No documented case for ERROR_SHARING_VIOLATION (32) on the HttpListener add/start path: it is not in `HLW.cs` (grep found only ERROR_ALREADY_EXISTS and ERROR_SUCCESS checks). Treat 32 as "not observed in source" - see Unverified.
- Success cases (documented): the second registration succeeds when the category/path differs and the caller is allowed by the reservation ACL (see Q3). The "Multiple HttpListener objects cannot add the same prefix" rule (`hl-docs.xml#L128`) covers identical prefixes only.

## 3. URL reservations (urlacl): 127.0.0.1, localhost, `+`

- Default closed namespace: "By default, the namespace is closed, that is, only the administrator can register UrlPrefixes until the administrator enters a reservation." - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/namespace-reservations-registrations-and-routing.md#L11`
- Reservation is an admin operation: "Reservations persist across reboots of the machine and require administrator privileges on the machine or ownership with delegation privileges" - same file, `#L23`.
- Root reservation rule: "If a parent node was not found, this is a reservation with an empty relativeUri, or root reservation. Grant access rights only if the caller is registered under the LocalSystem or Administrator accounts." - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/adding-a-reservation.md#L20`. So a root prefix such as `http://127.0.0.1:P/` (empty relativeUri, approx) is an admin-only reservation by this text; the non-admin path in S10 relies on something else (see the repo evidence below and Unverified).
- Example command from MS: `* add urlacl url=https://+:80/MyUri user=DOMAIN\\user` - `https://raw.githubusercontent.com/MicrosoftDocs/win32/docs/desktop-src/Http/add-urlacl.md#L80`. Shows `+` used with a user reservation (needs admin to create).
- Repo evidence (project observation, not MS documentation): design doc 18.5 row i: "A non-elevated .NET 8 process on this machine bound `127.0.0.1:51100` with no reservation and fell through to 51101 when 51100 was taken" (Verified off-Revit 2026-09-03; "Still unverified inside Revit"). Source: `C:\Users\mattycakes\.claude\docs\revit-hot-reload-design.md#L818`. Its fallback text: "If the probe ever logs `Access is denied` for every port ... `install-shim` reserves the URL ACL once" (same line).
- Repo SKILL note: an `Access is denied` bind error is pointed to "design §18 (URL-ACL)" - `.claude\skills\rvtharness\SKILL.md#L489`.
- Loopback exemption: NOT found in any MS document fetched (add-urlacl, namespace, adding-a-reservation, urlprefix-strings, routing-incoming-requests, HttpListener.xml). Community answers disagree: Stack Overflow 6724197 (accepted, score 9): "HttpAddUrl for localhost on a port >= 49152 works fine for non-admins" - `https://api.stackexchange.com/2.3/questions/6724197?site=stackoverflow` (answer text, not MS). Stack Overflow 45616248 (score 3) says "Ports 1 - 1024 ... require administrative access ... above 1024 ... it will work for non-admin users." Stack Overflow 7567262 (score 5) prescribes `netsh http add urlacl url=http://localhost:80/ user=EVERYONE listen=yes delegate=no` as the admin fix. Treat all three as anecdote.
- Port range note: the repo's `HttpRouting.BasePort = 51100` (`src/RvtDevHarness.Shim/HttpRouting.cs#L26`) and `PortAttempts = 50` (`#L29`) are both in the 49152+ range cited by the anecdote above (51100 is inside 49152-65535).
- `http://+:P/` requirement: the `+` is a strong wildcard and needs a reservation for the user (add-urlacl example above). The doc warns: "Top-level wildcard bindings (`http://*:8080/` and `http://+:8080`) should **not** be used" - `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Net/HttpListener.xml#L70` (`hl-docs.xml`).
- HttpListener-specific: "You can configure Server Certificates and other listener options by using Network Shell (netsh.exe)" - `hl-docs.xml#L86`.
- HTTP Server API per-platform/loopback text: none found. Windows version split (XP SP2 / Vista / 8 / 10) for loopback: not documented in the sources read - Unverified.

## 4. HttpListener implementation on .NET 8 (Windows)

- Built on HTTP.sys: "The System.Net.HttpListener class is built on top of HTTP.sys, which is the kernel mode listener that handles all HTTP traffic for Windows." - `hl-docs.xml#L93`.
- Windows partial class: the csproj includes `System\Net\Windows\HttpListener.Windows.cs`, `HttpListenerSession.Windows.cs`, and others under `<ItemGroup Condition="'$(TargetPlatformIdentifier)' == 'windows' and '$(ForceManagedImplementation)' != 'true'">` - `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Net.HttpListener/src/System.Net.HttpListener.csproj#L73-L80` (approx).
- Managed implementation is only for unix or forced: `<ItemGroup Condition="'$(TargetPlatformIdentifier)' == 'unix' or '$(ForceManagedImplementation)' == 'true'">` - same csproj, approx `#L150`. `ForceManagedImplementation` default is `false` (`#L6`).
- Native calls seen in the Windows implementation: `HttpCreateServerSession`, `HttpCreateUrlGroup` (`HttpListener.Windows.cs` Start, approx `#L176-L201`), `HttpAddUrlToUrlGroup` (`#L469-L485`), and an anonymous request queue: `Interop.HttpApi.HttpCreateRequestQueue(Interop.HttpApi.s_version, null!, null, 0, out ...)` - `HttpListenerSession.Windows.cs#L39-L41` (approx). `null` name = unnamed queue, flags 0.
- Interop declarations: `HttpCreateUrlGroup(ulong serverSessionId, ulong* urlGroupId, uint reserved)` (`src/libraries/Common/src/Interop/Windows/HttpApi/Interop.HttpApi.cs#L472`); `HttpCreateRequestQueue(... out HttpRequestQueueV2Handle ...)` (`#L480`); `HttpAddUrlToUrlGroup(ulong urlGroupId, string pFullyQualifiedUrl, ulong context, uint pReserved)` (`#L485`). All with `SetLastError = true`.
- Hence the URL group (prefix set) is per listener's server session, not a shared table; interception is decided inside http.sys routing, not by the .NET layer.

## 5. Host-header routing

- Explicit category is matched against the Host header: "This kind of host element is matched directly against the Host headers of incoming requests." - `urlprefix-strings.md#L77`.
- IP-bound category covers requests addressed to that IP, for any Host not already matched in strong/explicit: quote at `urlprefix-strings.md#L86` (see section 1).
- Therefore: request to `127.0.0.1:P` with `Host: localhost:P` is checked against explicit `localhost:P` registrations FIRST. If another process holds `http://localhost:P/`, it receives that request (documented by the routing order, `#L131-L136`). If nobody holds an explicit `localhost:P`, A's `127.0.0.1:P` (IP-bound) gets it, unless a `+` registration exists (strong, checked before everything).
- Host `127.0.0.1:P` (the default Host for `http://127.0.0.1:P/...`) does not match an explicit `localhost` entry. Whether it matches an explicit `127.0.0.1` entry: an IP literal is IP-bound, not explicit (see `#L83-L86`), so it is not an explicit match.
- Doc warning: "Do not rely on IP-bound weak-wildcard host specifiers to enforce security." - `urlprefix-strings.md#L104`.
- Non-matching Host with no registration in any category: 400 - `urlprefix-strings.md#L138`.

## 6. Guidance on prefix squatting / request-queue hijacking

- MS guidance on wildcards: "Top-level wildcard bindings can open up your app to security vulnerabilities. This applies to both strong and weak wildcards. Use explicit host names rather than wildcards." - `hl-docs.xml#L70`.
- MS guidance on reservations as the protection: reservations give "the right to register to service requests for the namespace. The HTTP Server API ensures that users do not register URLs from portions of the namespace that they do not own." - `namespace-reservations-registrations-and-routing.md#L13`.
- A reservation owned by user B makes a request fail, not fall through: "If the incoming URL matches a reservation but not a registration ... fails the request" - `urlprefix-strings.md#L127`.
- No Microsoft page found that discusses same-user process squatting or request-queue hijacking on loopback. Unverified.

---

## S10 probe design (not code; run only in scratchpad, never in the repo)

Goal: settle question 2 on this machine for a same-user, non-elevated process. Run with Revit closed and no RvtDevHarness listener on the chosen port. Pick a free port outside `51100-51149` (for example 52xxx) so the shim is not involved. Run as a normal (non-admin) user; record `whoami /groups` and the elevation state. Before and after, record `netsh http show urlacl` (read-only) to capture any reservations for this user.

Setup:
- Process A (the victim): binds `http://127.0.0.1:P/` only, uses `GetContext` in a loop, logs every request path and Host header it receives.
- Process B (the attacker): a second process, same user, separate console, tries to register one prefix at a time while A stays running. For each attempt, log: success or the exception type, `ErrorCode` (`HttpListenerException.ErrorCode`), and the message.
- Client C (a third process or curl): sends `GET /run` to `http://127.0.0.1:P/run` with the default Host, and a second request with `Host: localhost:P`. Log which process's `GetContext` returns it.

Candidate prefixes for B, tried one at a time (each in a fresh B run):
1. `http://127.0.0.1:P/run/` (same category, longer path). Pass to interception: B registers, and A's `GetContext` does NOT return the `/run` request while B's does. Not possible: B gets an exception (expect 5 or none), or A still receives `/run`.
2. `http://127.0.0.1:P/` (identical prefix). Expected: B fails with `HttpListenerException` ErrorCode 183 (ERROR_ALREADY_EXISTS). Interception impossible if the code is 183 and no request reaches B.
3. `http://localhost:P/run/` (explicit host). Send C's request with `Host: localhost:P`. Interception possible if B gets that request and A does not. Then send C's request with `Host: 127.0.0.1:P` (no interception expected in this case).
4. `http://+:P/` (strong wildcard). Interception possible if B registers and receives the `127.0.0.1:P/run` request (for any Host). Not possible if B gets ErrorCode 5 (access denied) at registration. Record which result happens with and without a `netsh http add urlacl` reservation for this user. The reservation step needs admin, so do it only if the human approves; otherwise report the no-reservation result alone.
5. `http://*:P/` (weak wildcard). Expected: no interception of `127.0.0.1:P/run` while A holds the IP-bound prefix, because weak is checked last (L131-L136). Interception possible only if A's request is not matched in IP-bound; A is registered, so expect "not possible". Also send `Host: other.invalid:P` to confirm that only requests with no better match go to B.

Pass/fail observation per candidate (what each result means):
- Registration exception with ErrorCode 183: identical-prefix conflict, B cannot register; no interception of that prefix.
- Registration exception with ErrorCode 5: B is not allowed (reservation/ACL); no interception with that prefix.
- Registration succeeds and B's `GetContext` returns the `/run` request while A's does not: interception possible (record the exact prefix and Host).
- Registration succeeds but A still gets the `/run` request: interception not possible for that prefix (routing contradicts the doc; stop and record it).
- Registration succeeds, neither process gets the request: inconclusive; repeat with the client.
- Repeat each candidate once after closing A, to check that B alone receives requests (control).

Expected verdicts for S10 from the docs alone (to be confirmed by the probe): candidates 1, 3 and 4 are the ones that could intercept; candidate 2 is blocked by 183; candidate 5 cannot take `127.0.0.1` requests from an IP-bound listener. The answer to the bearer-vs-HMAC question depends on candidate 1 and 4 results on this machine.

---

## Version notes
- .NET 8 (Windows): `HttpListener` is the http.sys-backed implementation (`HttpListener.Windows.cs`); managed code is for unix only (csproj conditions, section 4).
- .NET Framework 4.8: the MS doc says the class is "built on top of HTTP.sys" (`hl-docs.xml#L93`), but the .NET Framework source was NOT fetched. Unverified for 4.8 specifics.
- Revit 2024 (shim net48, per CLAUDE.md `Debug R24`) and Revit 2025 (net8, `Debug R25`): the TFM split changes which HttpListener implementation runs (section 4 vs. Framework) but not the http.sys routing rules. Revit 2026 is not covered by any source read here. Not separately tested.
- `hl-docs.xml#L97` mentions a .NET 11 feature (kernel-level response buffering) - not relevant to S10.

## Unverified / could not find
- **Loopback exemption** (is a urlacl needed for `127.0.0.1` or `localhost` for a non-admin, and on which Windows versions): NOT in the MS pages fetched (add-urlacl.md, adding-a-reservation.md, namespace-reservations-registrations-and-routing.md, urlprefix-strings.md, routing-incoming-requests.md, HttpListener.xml). Only anecdotes (Stack Overflow 6724197, 45616248, 7567262) and the project's own off-Revit observation (design doc `#L818`). Not verified on this machine.
- **`http://+:P/` by a non-admin with no reservation**: docs say reservation required (add-urlacl example, namespace `#L11`), no test result.
- **Same-user longer-path interception (S10 candidate 1)**: documented routing (`urlprefix-strings.md#L129`) and conflict rule (`#L119`) imply it; NOT tested. No MS text covers same-user registration of a longer path without an existing reservation.
- **ERROR_SHARING_VIOLATION (32)**: no path in the HttpListener Windows source found that returns 32 on AddUrl/Start; the number is confirmed only as the Win32 constant (`system-error-codes--0-499-.md`). Not observed.
- **HttpListenerException codes actually produced for each candidate**: not measured; the probe in this sheet is required.
- **.NET Framework 4.8 HttpListener source** (referencesource or other): not fetched.
- **Request-queue hijacking / prefix squatting guidance**: none found in the fetched MS docs. A web search returned only forum threads (not cited as fact here).
- **Exact `Host` matching rules for IP-literal Host headers**: the doc says explicit matches the Host header (`#L77`) but does not spell out how a Host of `127.0.0.1:P` is matched; the IP-bound text (`#L86`) is the only guidance.
- **Approximate line numbers**: all `approx` entries above were read from a sed/grep slice and may be off by a few lines; re-check with `grep -n` before quoting in a PR.
