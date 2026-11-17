# RS-15 GetLastInputInfo fact sheet (2026-11-16)

Questions: Q1 signature/struct/errors; Q2 dwTime base and wrap; Q3 Environment.TickCount net48/net8 and wrap-safe compare; Q4 synthetic input; Q5 DllImport; Q6 repo use. Spec: `.claude\worklog\wp\WP-1.10.md` L21, L61. Sources: Learn raw markdown (`MicrosoftDocs/sdk-api`, branch `docs`) and Learn HTML syntax blocks (approx lines); `dotnet/dotnet-api-docs` main; `dotnet/runtime` main, `release/8.0`, `release/10.0`; `microsoft/referencesource` main; `wine-mirror/wine` master (mirror, not official).

## Q1 Signature, struct, return, errors
- Syntax (Learn HTML, approx L823-826): `BOOL GetLastInputInfo( [out] PLASTINPUTINFO plii );`, C# `bool GetLastInputInfo(ref LASTINPUTINFO plii)`. - https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo
- Struct (Learn HTML, approx L803-805): `typedef struct tagLASTINPUTINFO { UINT cbSize; DWORD dwTime; } LASTINPUTINFO, *PLASTINPUTINFO;`. cbSize: "This member must be set to `sizeof(LASTINPUTINFO)`." dwTime: "The tick count when the last input event was received." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/ns-winuser-lastinputinfo.md#L63-L71
- Return: "If the function succeeds, the return value is nonzero. If the function fails, the return value is zero." No GetLastError guidance. - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-getlastinputinfo.md#L75-L77
- Header `winuser.h`, `User32.lib`, `User32.dll`, min Windows 2000 desktop. - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-getlastinputinfo.md#L11-L14 ; mirror: https://raw.githubusercontent.com/wine-mirror/wine/master/include/winuser.h#L4227
- UNVERIFIED: GetLastError value after failure (page is silent).

## Q2 dwTime time base and wrap
- dwTime is "the tick count"; the page links to GetTickCount for tick-count detail. - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/ns-winuser-lastinputinfo.md#L75
- GetTickCount: "up to 49.7 days"; "the time will wrap around to zero if the system is run continuously for 49.7 days ... check for an overflow condition when comparing times." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/sysinfoapi/nf-sysinfoapi-gettickcount.md#L65,#L78
- Not monotone: "not guaranteed to be incremental ... the value might be less than the tick count of a prior event." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-getlastinputinfo.md#L83
- Derived: unsigned modular subtraction is wrap-safe while the true gap is under 2^31 ms (about 24.9 days). UNVERIFIED: the docs never state in plain words that the two clocks are identical; only the "see GetTickCount" link.

## Q3 Environment.TickCount on net48 and net8
- Correction to the brief: on .NET 8, `TickCount` calls native `GetTickCount`, not `GetTickCount64`. Managed: `public static extern int TickCount { [MethodImpl(MethodImplOptions.InternalCall)] get; }`. - https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/coreclr/System.Private.CoreLib/src/System/Environment.CoreCLR.cs#L88-L92
- Native (.NET 8): `FCIMPL0(UINT32, SystemNative::GetTickCount) { ... return ::GetTickCount(); }`; `TickCount64` uses `::GetTickCount64()` (#L44-L48). - https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/coreclr/classlibnative/bcltype/system.cpp#L36-L48
- Result on net8: the same 32-bit tick base as GetTickCount, read as Int32 (derived: same bits, negative after 24.9 days). Docs: "increments from zero to Int32.MaxValue for approximately 24.9 days, then jumps to Int32.MinValue." - https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System/Environment.xml#L2359
- Newer runtimes differ: main `TickCount64` uses `QueryUnbiasedInterruptTime` (excludes sleep; #L402, #L406); release/10.0 uses `GetTickCount64` (#L380). Docs: "On Windows, in .NET 10 and earlier versions, the elapsed time includes non-awake time." - https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Private.CoreLib/src/System/Environment.Windows.cs#L388-L409 ; https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System/Environment.xml#L2407
- .NET Framework 4.8: managed `public static extern int TickCount { [InternalCall] get; }`. - https://raw.githubusercontent.com/microsoft/referencesource/main/mscorlib/system/environment.cs#L271-L276. UNVERIFIED: native base and wrap on 4.8 (native source not public).
- Wrap-safe compare (derived; matches spec L56): `uint stamp = unchecked((uint)Environment.TickCount);` then `bool afterStamp = unchecked((int)(input - stamp)) > 0;` (input = dwTime).

## Q4 Does GetLastInputInfo count synthetic input?
- Indirect only: "an event raised by SendInput, which supplies its own tick count" can make dwTime non-monotone. This implies SendInput events are timestamped on that clock; it does not say they update the value. - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-getlastinputinfo.md#L83
- SendInput `time`: "If this parameter is 0, the system will provide its own time stamp." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/ns-winuser-mouseinput.md#L120 ; https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/ns-winuser-keybdinput.md#L134
- `keybd_event` and `mouse_event`: "This function has been superseded. Use SendInput instead." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-keybd_event.md#L57 ; https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-mouse_event.md#L61
- Per-session, not per-process (documented): "session-specific user input information for only the session that invoked the function." - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/winuser/nf-winuser-getlastinputinfo.md#L81
- UNVERIFIED: UIA `InvokePattern.Invoke`; posted `WM_COMMAND` or `PostMessage` mouse messages (postmessage.md#L109 is UIPI only); journal playback. Tried: nf-winuser-postmessagew.md, nc-winuser-hookproc.md (no journal text).

## Q5 Declaration (no official sample found; derived from the C signature)
```csharp
[StructLayout(LayoutKind.Sequential)]
internal struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

[DllImport("user32.dll", SetLastError = true)]
internal static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
```
- Types: UINT and DWORD to uint (ns-winuser-lastinputinfo.md#L63,#L69). `ref` for `[out] PLASTINPUTINFO`. cbSize: `(uint)Marshal.SizeOf<LASTINPUTINFO>()` (8, derived). `Sequential` is the default for structs: https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Runtime.InteropServices/StructLayoutAttribute.xml#L63
- `SetLastError = true`: error info is cleared before the call and read via `Marshal.GetLastWin32Error`: https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Runtime.InteropServices/DllImportAttribute.xml#L521. Choice, not required: the Win32 page gives no error codes.
- UNVERIFIED: whether `[return: MarshalAs(UnmanagedType.Bool)]` is needed.

## Q6 Repo and zero-dependency rule
- `src\` has no DllImport or extern (Grep, no matches). Existing P/Invoke is test-only: `tests/RvtDevHarness.Tests.Unit/TestCommandTests.cs#L182`, `#L185`; `tests/h1-fixtures/impl/H1Fixtures.Impl/GateCommands.cs#L86`; `UnloadCommands.cs#L197`.
- Wrap-safe analog: `src/RvtDevHarness.Shim/PreviewOverlayServer.cs#L461-L462`.
- Compatible with the CLAUDE.md zero-dependency rule (derived): user32.dll ships with Windows; DllImport adds no PackageReference and copies nothing into bin.

## Version notes
- net48 vs net8: same managed `int TickCount`; native base confirmed for net8 only.
- .NET 10 and earlier `TickCount64` includes sleep; main excludes it. Relevant only if the TFM changes.
- Revit 2024 (net48) and Revit 2025 (net8): no per-Revit API difference found.

## Unverified / could not find
- GetLastError after failure; whether SendInput updates GetLastInputInfo (only implied, Q4); UIA, WM_COMMAND/PostMessage, journal playback.
- .NET Framework 4.8 native TickCount base and wrap; official P/Invoke sample (none found; dotnet/runtime code search returns 401 unauthenticated).

## GetTickCount (added by WP-1.10a)
Orchestrator decision: the WP-1.10a input rule takes its stamp from `kernel32!GetTickCount`, not `Environment.TickCount` (RS-15 Q3: net48 native base UNVERIFIED). `GetLastInputInfo.dwTime` is documented against this same function, so stamp and `dwTime` share one base by construction on both TFMs.
- Syntax (Learn HTML, curled 2026-11-16, line 831): `DWORD GetTickCount();` Parameters: none. Return: "The return value is the number of milliseconds that have elapsed since the system was started." - https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount
- Library/DLL: `Kernel32.lib` / `Kernel32.dll` (header `sysinfoapi.h`, min Windows 2000). - https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/docs/sdk-api-src/content/sysinfoapi/nf-sysinfoapi-gettickcount.md#L25-L26
- Wrap: "stored as a DWORD value ... will wrap around to zero if the system is run continuously for 49.7 days ... check for an overflow condition when comparing times." (same file, #L78). Resolution about 10-16 ms (#L75).
- C# declaration (derived: DWORD -> `uint`, no parameters, same mapping as RS-15 Q5): `[DllImport("kernel32.dll")] internal static extern uint GetTickCount();`. No `SetLastError` (the function cannot fail and has no error contract).
- Wrap-safe compare is unchanged: `unchecked((int)(input - stamp)) > 0` on `uint` values.
