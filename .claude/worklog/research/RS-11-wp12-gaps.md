# RS-11: WP-1.2a / WP-1.2b research gaps (compiled and run probes)

**Fact sheet** | .NET Framework 4.8, .NET 8.0 (plain), .NET 8.0-windows | **Date:** 2026-11-09 | Closes WP-1.2a G1-G3 and WP-1.2b G1-G4 (G3 answered negatively). Follows RS-03b, RS-04, S10.

Probe root: `C:\Users\MATTYC~1\AppData\Local\Temp\rs11\` (= `$env:TEMP\rs11`, outside the repo). Probe sources are kept for audit. Nothing in the repo was built or changed; the only repo write is this sheet.

## Questions asked

- **Q1** (WP-1.2a G1 / WP-1.2b G1): do the RS-03b call-table calls compile and run on plain `net8.0`? Packages needed? CA1416 warnings and silencing? `#if` symbols per TFM?
- **Q2** (WP-1.2a G2): `HttpListenerRequest` header behaviour (a)-(j) on net48 and net8.0, over a real listener with raw TcpClient requests.
- **Q3** (WP-1.2a G3): `File.Delete` of a file held open with `FileShare.None` in the same process.
- **Q4** (WP-1.2b G2): `WindowsIdentity.User` vs `.Owner` for the current process; what `PipeOptions.CurrentUserOnly` checks; when Owner differs.
- **Q5** (WP-1.2b G4, G3): (a) pipe ACE lists, plain ctor vs prescribed; (b) second create with maxInstances=1; (c) can PowerShell read a live pipe's DACL?

## Versions, tools, environment

- SDKs: .NET SDK 8.0.427, 9.0.319, 10.0.402 (`dotnet --list-sdks`). Runtimes run: .NET 8.0.33 (net8.0 and net8.0-windows), .NET Framework 4.8.9363.0 (net48).
- Probe projects (all under `rs11\`): `AclProbe` (`net48;net8.0;net8.0-windows`, contains `Rs03bProbe.cs` copied byte-for-byte from `rs03b\compile\Rs03bProbe.cs`), `PipeClientAcl` (`net48;net8.0`), `HttpProbe` (`net48;net8.0`), `DupPipe` (`net48;net8.0`), `WarnA`/`WarnB`/`WarnC` (`net8.0`), `pipe-acl-check.ps1` (Q5c).
- Build: `dotnet build <Proj>.csproj -c Debug --no-incremental` in each probe folder. Run: `.\bin\Debug\<tfm>\<Exe>.exe <args>`.
- Repo, read only: `Directory.Build.props` line 6 `<TreatWarningsAsErrors>false</TreatWarningsAsErrors>`; `tests\RvtDevHarness.Tests.Unit\RvtDevHarness.Tests.Unit.csproj` line 4 `<TargetFramework>net8.0</TargetFramework>`.
- Docs fetched with curl (raw): `raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.IO.Pipes/PipeOptions.xml`, `.../xml/System.Security.Principal/WindowsIdentity.xml`, `raw.githubusercontent.com/MicrosoftDocs/sdk-api/master/sdk-api-src/content/winnt/ns-winnt-token_owner.md`, `raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.Windows.cs` and `.../NamedPipeServerStreamAcl.cs`.
- Session: non-elevated (Q4). No Revit touched, no `netsh`, no URL ACL change, not elevated. HttpListeners bound only to `127.0.0.1` on OS-chosen ports (observed 59693, 59723; 51100/51200 excluded in code). Pipes named `rs11-*`. The live shim pipe was not connected to.

---

## Q1. Plain net8.0: compile, run, packages, CA1416, `#if` symbols

**Answer:** Yes. Every RS-03b table call compiles and runs on plain `net8.0` with no package. It emits CA1416 platform warnings (non-fatal in this repo). The unit project has no silencing today.

- Build of `AclProbe` (verbatim summary): net8.0 `    53 Warning(s)` / `    0 Error(s)`; net48 and net8.0-windows 0 warnings each (`--no-incremental`, per-TFM counts from the build log). Sample verbatim lines: `Rs03bProbe.cs(35,26): warning CA1416: This call site is reachable on all platforms. 'FileSystemAccessRule' is only supported on: 'windows'.` and `Rs03bProbe.cs(75,16): warning CA1416: ... 'NamedPipeServerStreamAcl.Create(string, PipeDirection, int, PipeTransmissionMode, PipeOptions, int, int, PipeSecurity?, HandleInheritability, PipeAccessRights)' is only supported on: 'windows'.` Source: `AclProbe\Rs03bProbe.cs#L75`.
- Runtime, same calls, all three TFMs (`AclProbe.exe acl <root>` and `AclProbe.exe pipeacl`): `FileSecurity` + `SetOwner` + `AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow))` + `SetAccessRuleProtection(true,false)` ran (`AclProbe\Rs03bProbe.cs#L31-L36`); `new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs)` ran on net8 (`#L42`; net48 uses `new FileStream(...)`, `#L38`); `new FileInfo(path).GetAccessControl()` ran (`AclProbe\Program.cs#L67-L77`); `WindowsIdentity.GetCurrent().User` ran (`Rs03bProbe.cs#L22-L28`); `NamedPipeServerStreamAcl.Create(..., PipeOptions.CurrentUserOnly, 4096, 4096, null)` ran on net8.0 and net8.0-windows (`Rs03bProbe.cs#L75`; net48 uses the explicit ctor, `#L73`); `PipeStream.GetAccessControl()` / `ps.GetAccessRules` ran (`Program.cs#L111-L122`).
- Packages: none needed. `AclProbe.csproj` has no `PackageReference`. The net8.0 reference pack lists `System.IO.FileSystem.AccessControl.dll`, `System.IO.Pipes.AccessControl.dll`, `System.Security.AccessControl.dll`, `System.Security.Principal.Windows.dll` under `C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref\8.0.33\ref\net8.0\` (directory listing, this session). The types live in the `System.IO.Pipes` namespace (`PipeSecurity`, `PipeAccessRule`, `NamedPipeServerStreamAcl`), as RS-03b already noted.
- CA1416 silencing, all verified by build:
  - `WarnA` (no suppression, `Rs03bProbe.cs` only): `20 Warning(s)` / `0 Error(s)`.
  - `WarnB`, csproj `<NoWarn>$(NoWarn);CA1416</NoWarn>`: `0 Warning(s)`. Source `WarnB\WarnB.csproj#L5`.
  - `WarnC`, file `Platform.cs` containing `[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]`: `0 Warning(s)`. Source `WarnC\Platform.cs#L1`.
  - Unit project: `RvtDevHarness.Tests.Unit.csproj` has no `NoWarn` or `SupportedOSPlatform` (grep: 0 hits). No `*.props`/`*.targets`/`*.csproj` in the repo sets `NoWarn`, `SupportedOSPlatform` or `EnablePlatformAnalyzer` (grep: no matches). `Directory.Build.props#L6` sets `TreatWarningsAsErrors=false`, so the warnings do not break the build.
- `#if` symbols per TFM (verbatim from `PrintSymbols`, `AclProbe\Program.cs#L26`):
  - net48: `defined symbols: NETFRAMEWORK`
  - net8.0: `defined symbols: NET NET8_0_OR_GREATER`
  - net8.0-windows: `defined symbols: NET WINDOWS NET8_0_OR_GREATER`
- Version note: plain net8.0 does not define `WINDOWS`. A `#if WINDOWS` guard would be false there, so the `#else` arm (`NamedPipeServerStreamAcl`) is what plain net8.0 compiles. The RS-03b split on `NETFRAMEWORK` is the right one.

## Q2. HttpListener request headers, net48 and net8.0 (WP-1.2a G2)

**Answer:** identical on net48 and net8.0. Duplicate `X-RvtHarness-Token` arrives as ONE comma-joined value. `Origin:` with no value arrives as `[""]`. Names are case-insensitive. Leading and trailing spaces and tabs are trimmed. http.sys itself answers 400 for an absent `Host`, a duplicate `Host` and a duplicate `Content-Type`; those never reach the listener. Other `Host` values are delivered. A 401 written without reading the body gives the client `401` then EOF.

- Probe: `HttpProbe\Program.cs` (`Describe` `#L113`, `Cases` `#L182`, `RunCase` `#L225`). Command: `.\bin\Debug\net48\HttpProbe.exe` and `.\bin\Debug\net8.0\HttpProbe.exe`. Full verbatim output: `HttpProbe\out-net48.txt` and `HttpProbe\out-net8.0.txt` (both 125 lines, same results). Client: raw `TcpClient` with hand-built requests and `Connection: close`.
- (a) absent: `GetValues(X-RvtHarness-Token)=null | Headers[X-RvtHarness-Token]=null` (`out-net8.0.txt`, case `a-absent`).
- (b) once `abc`: `GetValues(X-RvtHarness-Token)=["abc"] len=1 | Headers[X-RvtHarness-Token]="abc"`.
- (c) sent twice, `abc` then `def`: `GetValues(X-RvtHarness-Token)=["abc, def"] len=1 | Headers[X-RvtHarness-Token]="abc, def"`. The collection holds ONE element, joined with `", "`. A count check cannot see duplicates. The compare still fails, because `"abc, def"` is not the secret.
- (d) one line `X-RvtHarness-Token: abc,def`: `GetValues(X-RvtHarness-Token)=["abc,def"] len=1`. Indistinguishable from (c) by count. Only the ", " joined text separates them.
- (e) `Origin:` empty: `GetValues(Origin)=[""] len=1 | Headers[Origin]=""`. Origin sent twice: `GetValues(Origin)=["http://a.example, http://b.example"] len=1`. Either way Origin count is at least 1.
- (f) `x-rvtharness-token: abc` (lower case): `GetValues(X-RvtHarness-Token)=["abc"] len=1`. Name lookup is case-insensitive.
- (g) `X-RvtHarness-Token:    abc   ` gives `["abc"]`. Tab-padded `:\tabc\t` gives `["abc"]`. Empty `X-RvtHarness-Token:` gives `[""]`. Leading and trailing whitespace is trimmed by the listener.
- (h) Host: `Host: 127.0.0.1:<P>` delivered, `GetValues(Host)=["127.0.0.1:59693"] len=1`, `UserHostName="127.0.0.1:59693"`. `Host: evil.example` delivered, `GetValues(Host)=["evil.example"]`, `UserHostName="evil.example"`. `Host: localhost:<P>` delivered. `Host: 127.0.0.1` (no port) delivered. `Host: evil:<P>` delivered. `Host:` (empty) delivered as `GetValues(Host)=[""]`, `UserHostName=""`.
  - Absent `Host` (no Host line): NOT delivered. http.sys answers `HTTP/1.1 400 Bad Request` with body `<h2>Bad Request - Invalid Hostname</h2>` and `HTTP Error 400. The request hostname is invalid.`
  - Duplicate `Host` (two identical `127.0.0.1:<P>`): NOT delivered. `HTTP/1.1 400 Bad Request`, body `<h2>Bad Request - Invalid Header</h2>` and `HTTP Error 400. The request has an invalid header name.`
- (i) `request.ContentType`: absent gives `ContentType=null | GetValues(Content-Type)=null`. `application/json; charset=utf-8` gives `ContentType="application/json; charset=utf-8" | GetValues(Content-Type)=["application/json; charset=utf-8"] len=1`. Content-Type sent twice is NOT delivered: http.sys `400 Bad Request`, `Bad Request - Invalid Header`.
- (j) early 401 without reading the body (handler sets 401 and closes):
  - `Transfer-Encoding: chunked` (listener sees `ContentLength64=-1`): client gets `HTTP/1.1 401 Unauthorized\r\nContent-Length: 0 ...\r\n\r\n` then `client end: EOF (server closed) after 135 bytes`. No reset observed.
  - `Content-Length: 1000000` with only 10 body bytes sent: same 401, then EOF.
  - `Content-Length: 2000` with all 2000 body bytes sent: same 401, then EOF.
- Version note: no net48 vs net8 difference in any row above. The probe output for both TFMs matches line for line, apart from port and date.

## Q3. File.Delete while the same process holds the file (WP-1.2a G3)

**Answer:** `System.IO.IOException` with the message below on all three TFMs. Deleting after close succeeds.

- net48: `Q3 File.Delete while held (FileShare.None): System.IO.IOException | The process cannot access the file '<scratch>\acl-<guid>\token.bin' because it is being used by another process.`
- net8.0 and net8.0-windows: same type and message text.
- After `Dispose`: `Q3 File.Delete after close: exists=False` on all three.
- Source: `AclProbe\Program.cs#L86-L102` (`Acl`). Command: `.\bin\Debug\<tfm>\AclProbe.exe acl C:\Users\MATTYC~1\AppData\Local\Temp\rs11\scratch`.

## Q4. WindowsIdentity User vs Owner (WP-1.2b G2)

**Answer:** for this NON-elevated token, `User == Owner`. The elevated case is UNVERIFIED-BY-RUN.

- Probe output, identical on net48, net8.0 and net8.0-windows (`AclProbe.exe identity`, `AclProbe\Program.cs#L45-L62`):
  ```
  User: S-1-5-21-1996476338-3004080030-3120851679-1001
  Owner: S-1-5-21-1996476338-3004080030-3120851679-1001
  User equals Owner: True
  IsInRole(Administrator): False
  ```
- Token state (`C:\Windows\System32\whoami.exe /groups`, read-only): `BUILTIN\Administrators Alias S-1-5-32-544 Group used for deny only` and `Mandatory Label\Medium Mandatory Level Label S-1-16-8192`. The account is an administrator, but the group is deny-only (filtered token) at Medium integrity, so this process is NOT elevated. S10 (`S10-prefix-interception-result.md`, Environment) recorded the same Medium label on this machine.
- `PipeOptions.CurrentUserOnly` (docs, `xml/System.IO.Pipes/PipeOptions.xml`, member block at `#L94-L110`), summary verbatim: "When used to create a `NamedPipeServerStream` instance, indicates that the pipe can only be connected to a client created by the same user. When used to create a `NamedPipeClientStream` instance, indicates that the pipe can only connect to a server created by the same user. On Windows, it verifies both the user account and elevation level."
- What the runtime does (`NamedPipeServerStream.Windows.cs`, release/8.0, fetched this session): `#L102` `if (IsCurrentUserOnly)`, `#L108` `SecurityIdentifier identifier = currentIdentity.Owner!;`, `#L116` `pipeSecurity.SetOwner(identifier);`, `#L122` `options &= ~PipeOptions.CurrentUserOnly;`. So the runtime's ACE trustee is `Owner`, not `User`.
- When Owner can differ from User: the cited docs define Owner as the default owner for new objects. `WindowsIdentity.xml#L1359`: "The SID uniquely identifies a user or group on all Windows NT implementations.  The returned SID identifies the default owner SID that will be applied to newly created objects." `WindowsIdentity.xml#L1885` (User): "The SID uniquely identifies a user or group on all Windows NT implementations." `TOKEN_OWNER` (`sdk-api-src/content/winnt/ns-winnt-token_owner.md#L63`): "The SID must be one of the user or group SIDs already in the token." None of these pages says that an elevated administrator token has Owner = Administrators. That is UNVERIFIED-BY-RUN (elevation was not allowed).
- Recommendation: `User` and `Owner` are equal for a standard token. The ACL is built on `User` for net48 (1.2b). If the elevated case matters, it needs an elevated run by a human.

## Q5. Pipe ACLs and second-instance behaviour (WP-1.2b G4, G3)

### (a) ACE lists, plain ctor vs prescribed (`AclProbe.exe pipeacl`, `AclProbe\Program.cs#L125-L170`, `DumpPipeRules#L111`)

Plain ctor `new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None)`, identical on net48, net8.0, net8.0-windows:
```
  AreAccessRulesProtected=False
  Owner=S-1-5-21-1996476338-3004080030-3120851679-1001
  ACE identity=S-1-1-0 type=Allow rights=Read, Synchronize inherited=False
  ACE identity=S-1-5-7 type=Allow rights=Read, Synchronize inherited=False
  ACE identity=S-1-5-18 type=Allow rights=2032127 inherited=False
  ACE identity=S-1-5-32-544 type=Allow rights=2032127 inherited=False
  ACE identity=S-1-5-21-1996476338-3004080030-3120851679-1001 type=Allow rights=2032127 inherited=False
```
Note: this plain pipe is readable by Everyone (S-1-1-0) and ANONYMOUS LOGON (S-1-5-7). The prescribed form removes both.

Prescribed, net48 (`Rs03bProbe.CreateOwnerOnlyPipe`, explicit `PipeSecurity`): `AreAccessRulesProtected=True`, `Owner=...-1001`, `ACE identity=S-1-5-21-...-1001 type=Allow rights=FullControl inherited=False`.

Prescribed, net8.0 and net8.0-windows (`NamedPipeServerStreamAcl.Create(..., CurrentUserOnly, ..., null)`): `AreAccessRulesProtected=False`, `Owner=...-1001`, `ACE identity=S-1-5-21-...-1001 type=Allow rights=FullControl inherited=False`.

So the net8 CurrentUserOnly DACL is one Allow FullControl ACE for the user, but it is NOT protected. The net48 explicit DACL is protected. Cross-process reads confirm this (see (c)).

### (b) Second create, same name, maxInstances = 1 (`AclProbe.exe pipeacl`; `DupPipe.exe`, `DupPipe\Program.cs#L17-L35`)

- Prescribed holder, prescribed second (`CreateOwnerOnlyPipe`), net48 and net8.0: `Q5b prescribed second create: System.IO.IOException | All pipe instances are busy.`
- Plain holder, plain second, net48 and net8.0: `Q5b plain second create: System.IO.IOException | All pipe instances are busy.`
- HRESULT of the second create (`DupPipe`, max=1 holder, max=1 second): `System.IO.IOException HResult=0x800700E7 | All pipe instances are busy.` on net48 and net8.0. 0x800700E7 is Win32 error 231 (`ERROR_PIPE_BUSY`), not 5.
- Control (`DupPipe`, max=2 holder, max=2 second): `second create OK` on both TFMs. So the failure is the first-instance rule with maxInstances = 1, not a general name clash.

### (c) Reading a live pipe's DACL from another process (WP-1.2b G3)

**Answer:** PowerShell did NOT read the DACL in any form tried. A client-side `GetAccessControl()` in a separate process DID read it.

- PowerShell (`pipe-acl-check.ps1`, server in re-listen mode, then 3 s):
  - `Get-Acl -LiteralPath '\\.\pipe\<name>'`: `A ERR after 10 attempts; last: System.InvalidOperationException: Method failed with unexpected error code 231.`
  - `[System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.FileInfo]::new('\\.\pipe\<name>'))`: `B ERR after 10 attempts; last: System.Management.Automation.MethodInvocationException: Exception calling "GetAccessControl" with "1" argument(s): "Method failed with unexpected error code 87."`
  - `[System.IO.Directory]::GetFiles('\\.\pipe\')`: `count=338 contains=True` (the name is listed, but its DACL cannot be read).
  - `icacls.exe "\\.\pipe\<name>"`: `exit=231 ... All pipe instances are busy.`
  - An earlier run printed a blank Get-Acl object. That was a bug in my helper (its output leaked into `$a`), and it is NOT evidence. The rerun above is the valid result.
- Works: `PipeClientAcl.exe <name>` (`PipeClientAcl\Program.cs#L19-L20`) connects with `NamedPipeClientStream(".", name, PipeDirection.InOut)` and calls `client.GetAccessControl()` on the client handle. Server and client TFM matrix (each combination on a fresh pipe):
  - server net48, client net48: `client-handle AreAccessRulesProtected=True`, `client-handle Owner=S-1-5-21-...-1001`, `ACE identity=S-1-5-21-...-1001 type=Allow rights=FullControl inherited=False`.
  - server net48, client net8.0: same as above.
  - server net8.0, client net48: `client-handle AreAccessRulesProtected=False`, same ACE.
  - server net8.0, client net8.0: `client-handle AreAccessRulesProtected=False`, same ACE.
- Caveat for H1: a connecting client occupies the single instance (maxInstances = 1). The probe server had to re-listen, and a stray connection blocks the shim. Any H1 check must disconnect promptly.

---

## Call table deltas vs RS-03b

- No spelling change for any RS-03b row. Rows 1-6 are now also compile-verified and run-verified on plain `net8.0`. Row 4a takes its `#else` arm there (no `WINDOWS` symbol).
- New: the plain net8.0 column emits CA1416 for every row (`53 Warning(s)` for AclProbe). RS-03b reported 0 warnings only for net48 and net8.0-windows.
- New: row 4a on net8 (`CurrentUserOnly` + null) yields an UNPROTECTED DACL (`AreAccessRulesProtected=False`). RS-03b did not state this.
- New: the plain-ctor pipe grants read to Everyone (S-1-1-0) and ANONYMOUS LOGON (S-1-5-7). RS-03b did not tabulate it.
- Changed: RS-03b s5 quoted the Win32 doc for a second instance as ERROR_ACCESS_DENIED. Observed HRESULT is 0x800700E7 (231), surfaced as `IOException` "All pipe instances are busy.".
- New: a client-process `GetAccessControl()` reads the live pipe's DACL (RS-03b only had the server-handle read).
- Confirmed: row 6 (`WindowsIdentity.GetCurrent().User`) and `Owner` are equal on this non-elevated token.

## Contradictions with WP-1.2a / WP-1.2b

1. **WP-1.2b s5.1.4 (narrative):** "Win32 doc: next instance fails with ERROR_ACCESS_DENIED." Observed: `IOException`, HRESULT 0x800700E7 (231), message "All pipe instances are busy." on net48 and net8.0. The behaviour (second create fails; the preflight `catch (Exception)` fails closed) holds. The error code and exception type in the spec do not. Do NOT assert `UnauthorizedAccessException` or 5 in test 7 (s6.7).
2. **WP-1.2b s9 deferred item and s10 G3:** the spec hopes `Get-Acl -LiteralPath '\\.\pipe\<name>'` may work. It does not (231). Replace the H1 plan with a client-process `GetAccessControl()` (see Q5c), with the disconnect caveat.
3. **WP-1.2a s5.2.3:** "two headers (even two correct ones) ... not authed" is enforced by `tokenValues.Count == 1`. In production the listener delivers duplicates as ONE joined value (Q2c), so `Count` is always 1 for a duplicated token. The 401 still happens, because `"abc, def"` never equals the secret. The rule is correct in effect but the Count check does not detect duplicates. Keep the value compare as the real guard; the unit test that passes two list entries does not model the wire.
4. **WP-1.2a s8 threat row and s5.2.1:** "Duplicate/absent/empty Host -> 400" with `ErrorCodes.Denied` JSON. Real behaviour: absent and duplicate `Host` get http.sys's HTML 400 (`Bad Request - Invalid Hostname` / `Invalid Header`); the listener is never invoked and no JSON body is returned. Empty `Host:` does reach `Evaluate` and gets the JSON 400.
5. **WP-1.2a s8 threat row:** "Missing/other Content-Type -> 415." A DUPLICATE `Content-Type` never reaches the listener; http.sys answers 400 HTML. It is not 415.
6. **WP-1.2a s6 (chunked, no token -> 401, stub calls 0):** confirmed (Q2j). No contradiction.

## Version notes

- **net48 vs net8.0 (plain) vs net8.0-windows:** API spelling identical for every call in RS-03b. Differences are the `#if` split (NETFRAMEWORK only) and CA1416 warnings (net8.0 only). `PipeOptions.CurrentUserOnly` and `NamedPipeServerStreamAcl` do not exist on net48 (RS-03b, reconfirmed by the `#if` split).
- **HttpListener:** identical behaviour on net48 and net8.0 in every case (Q2).
- **Pipe DACL shape:** net48 explicit form is protected; net8 `CurrentUserOnly` is not protected (Q5a).

## Unverified / could not find

- **Q4 elevated token, Owner vs User:** UNVERIFIED-BY-RUN (no elevation allowed). The fetched docs (`WindowsIdentity.xml#L1359`, `ns-winnt-token_owner.md#L63`) do not state that an elevated administrator's default owner is Administrators. This still blocks the s8 residual in WP-1.2b.
- **Q5b, different descriptor on a second create:** not run. Only the same-name, same-maxInstances case was run.
- **Q5b, NamedPipeServerStreamAcl with `PipeOptions.None` + explicit PipeSecurity on net8.0** (RS-03b row 4a alternative): not run. Source-only, as RS-03b said.
- **Q5c, PowerShell read of a live pipe DACL:** no working command. Tried `Get-Acl -LiteralPath`, `FileSystemAclExtensions.GetAccessControl` on a `FileInfo` for the pipe path, `Directory.GetFiles('\\.\pipe\')`, and `icacls`. The only working method is a client-process `PipeStream.GetAccessControl()`.
- **Q2 early-401 reset:** only EOF was observed on loopback for payloads up to 2000 bytes. Not tested: a client that keeps writing after the 401, payloads larger than 2000 bytes, HTTP/1.0 or `Expect: 100-continue`. Reset behaviour is therefore not excluded in general.
- **Q2 duplicate-token with identical values** (`tok` then `tok`): not run; by construction the listener would deliver `"tok, tok"`, which fails the compare. Not observed.
- **CA1416 suppression via a class- or method-level `[SupportedOSPlatform("windows")]`:** not tested. Assembly-level and csproj-level suppression were tested (`WarnB`, `WarnC`).
- **The live shim pipe and HTTP listener were not probed** (human-owned Revit session; boundary rule). All checks used probe-owned names and ports.
- **Installed Revit-linked `System.Security.AccessControl` version (net48 binding):** not checked; probes ran on the default framework binding.
