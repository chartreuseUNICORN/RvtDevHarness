# .NET Secrets, Current-User File ACL and Current-User Pipe ACL (net48 / net8)
**Fact Sheet** | .NET Framework 4.8 and .NET 8 (Windows) | **Date:** 2026-11-09

## Questions Addressed
1. Cryptographic random 32 bytes: a single call that compiles on both TFMs
2. `CryptographicOperations.FixedTimeEquals`: which TFMs have it, length semantics
3. Protected DACL granting only the current user; create-with-security; reading the ACL back
4. Current user SID: `WindowsIdentity.GetCurrent().User` availability; in-box status of `System.Security.Principal.Windows`
5. Named pipe restricted to the current user: net48 ctor, net8 `NamedPipeServerStreamAcl.Create`, `PipeOptions.CurrentUserOnly`, `PipeAccessRule`/`PipeAccessRights`
6. `File.Delete` caveats on a restricted DACL

## Versions and sources consulted
- Local: `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj`, `src\RvtDevHarness.Shim\PipeServer.cs`, `src\RvtDevHarness.Shim\CoreHost.cs`
- Local shared framework: `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\` (8.0.32, 8.0.33 present) and `C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\` (8.0.32, 8.0.33 present)
- Local net48 reference assemblies and their XML docs: `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\` (mscorlib.dll/.xml, System.dll, System.Core.dll/.xml)
- dotnet/runtime `main` branch sources (raw.githubusercontent.com). Tag cross-check: `FileSystemAclExtensions.cs` at tag `v8.0.3` has the same `Create` signature at line 134.
- dotnet/dotnet-api-docs `main` XML (raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/...)
- No NuGet packages were consulted or are needed. The net8 APIs below are all in `Microsoft.NETCore.App`.

---

## Shim project facts (local)

- TFMs: net48 for Revit 2024, net8.0-windows for Revit 2025 and 2026.
  - `<TargetFramework>net48</TargetFramework>` — `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj#L28`
  - `<TargetFramework>net8.0-windows</TargetFramework>` — `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj#L34` (R25) and `#L40` (R26)
- WPF is on for both TFMs: `<UseWPF>true</UseWPF>` — `src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj#L23`. The csproj comment says the WPF assemblies are framework references, and no DLL is copied to bin (`#L18-L22`). `UseWindowsForms` is not set.
- The only PackageReferences are the Revit API and AdWindows packages, all with `<ExcludeAssets>runtime</ExcludeAssets>` (`#L55-L69`, `#L72-L86`, `#L89-L103`). No `System.Security.*` or `System.IO.*` package is referenced, so the ACL and crypto APIs below come from the framework.
- Current pipe construction, `src\RvtDevHarness.Shim\PipeServer.cs#L92-L97`:
  ```
  using var server = new NamedPipeServerStream(
      _pipeName,
      PipeDirection.InOut,
      1,
      PipeTransmissionMode.Byte,
      PipeOptions.None);
  ```
  It uses `maxNumberOfServerInstances = 1` and `PipeOptions.None`, with no PipeSecurity.
- Session dir / stamp file: `grep -i session` over `src\RvtDevHarness.Shim` (*.cs, excluding obj) finds NO session directory or session stamp file writer. The only hits are comments and words such as "session" in prose (e.g. `AllowSaveAndSyncCommand.cs:24`, `CoreHost.cs:11`). The closest existing file-write pattern is the core autoload record, `last-core.json` (`src\RvtDevHarness.Shim\CoreHost.cs#L622`: `SafeError("CoreHost: could not write '" + LastCoreFilePath + "'; ...")`). Any token file would be new code; there is no existing ACL-on-file precedent in the shim.

## Shared-framework listing (local, in-box question)

Output of `ls` on `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.33\` and `\8.0.32\` (both present):
- `System.IO.Pipes.AccessControl.dll` — present in 8.0.32 and 8.0.33
- `System.IO.FileSystem.AccessControl.dll` — present in 8.0.32 and 8.0.33
- `System.Security.Principal.Windows.dll` — present in 8.0.32 and 8.0.33
- `System.Security.AccessControl.dll` — present in 8.0.32 and 8.0.33
- `System.Security.Cryptography.dll` — present in 8.0.32 and 8.0.33

`Microsoft.WindowsDesktop.App\8.0.x\` does NOT contain these five DLLs (checked with `ls`; "No such file or directory"). They are therefore in the base shared framework, not the WindowsDesktop framework. Conclusion: all of them are in-box on .NET 8 without a NuGet package. (Installed runtime: 8.0.32 and 8.0.33 are the 8.0 patch versions present on this machine.)

---

## 1. Cryptographic random bytes

**net48 (in-box, mscorlib):**
- `public static RandomNumberGenerator Create()` — `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.xml#L76583` (member `M:System.Security.Cryptography.RandomNumberGenerator.Create`)
- `public abstract void GetBytes(byte[] data)` — `mscorlib.xml#L76600` (member `M:System.Security.Cryptography.RandomNumberGenerator.GetBytes(System.Byte[])`)
- The v4.8 XML contains no `RandomNumberGenerator.Fill` member and no static `GetBytes(int)` overload (grep over `v4.8\*.xml` for `RandomNumberGenerator.Fill`, `RandomNumberGenerator.GetBytes` returned only the byte[] and byte[]/int/int overloads). Local evidence, not a runtime test.

**net8:**
- `public abstract void GetBytes (byte[] data);` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.Cryptography/RandomNumberGenerator.xml#L425`
- `public static void Fill(Span<byte> data)` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/RandomNumberGenerator.cs#L98` (doc XML: `RandomNumberGenerator.xml#L382`, `public static void Fill (Span<byte> data);`)
- `public static byte[] GetBytes(int count)` — `RandomNumberGenerator.cs#L159` (doc XML: `RandomNumberGenerator.xml#L490`, `public static byte[] GetBytes (int count);`)
- `public static RandomNumberGenerator Create()` — `RandomNumberGenerator.cs#L16` (`=> RandomNumberGeneratorImplementation.s_singleton;`)

**Single call that compiles on both:** `using var rng = RandomNumberGenerator.Create(); rng.GetBytes(buffer);` with `byte[] buffer = new byte[32];`. The instance `GetBytes(byte[])` overload exists on both (net48 `mscorlib.xml#L76600`; net8 `RandomNumberGenerator.xml#L425`). `Fill` and static `GetBytes(int)` are net8-only in the sources above.

## 2. Constant-time comparison

- net8: `public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/CryptographicOperations.cs#L37`; doc XML `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.Cryptography/CryptographicOperations.xml#L85` (`public static bool FixedTimeEquals (ReadOnlySpan<byte> left, ReadOnlySpan<byte> right);`)
- net8 semantics (quoted from the source remarks, `CryptographicOperations.cs` doc comment before L37): "This method will short-circuit and return `false` only if `left` and `right` have different lengths." and "Fixed-time behavior is guaranteed in all other cases, including if `left` and `right` reference the same address."
- net8 also has `FixedTimeEquals(ReadOnlySpan<byte> source, byte value)` (`CryptographicOperations.cs` L80; doc XML `CryptographicOperations.xml#L52`).
- net48: `CryptographicOperations` is NOT in the v4.8 reference assemblies. A binary grep for the string `CryptographicOperations` across every `*.dll` in `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\` found no hit, and `FixedTimeEquals` appears only in `System.IdentityModel.dll` (unrelated type). The v4.8 `*.xml` docs contain no `CryptographicOperations` member. So a hand-rolled XOR-accumulate comparison is needed on net48. (Local binary grep; not a compile test.)
- Hand-rolled net48 pattern (no source citation; design only): check lengths first (the same short-circuit that net8 documents), then `int diff = 0; for (...) diff |= a[i] ^ b[i]; return diff == 0;`.

## 3. Protected DACL granting only the current user

**net48 (in-box, mscorlib):**
- `FileSecurity` and `FileSystemAccessRule` are in `mscorlib.dll` on net48 (binary grep of v4.8 `mscorlib.dll` finds both type names; the v4.8 `mscorlib.xml` documents `FileSecurity`).
- `public FileStream(string path, FileMode mode, FileSystemRights rights, FileShare share, int bufferSize, FileOptions options, FileSecurity fileSecurity)` — `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.xml#L33836` and `#L33868` (both `M:System.IO.FileStream.#ctor(...)` overloads; the FileSecurity one is one of these two, line not resolved further)
- `public void SetAccessRuleProtection(bool isProtected, bool preserveInheritance)` is defined on `ObjectSecurity` — `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.xml#L72758` (member `M:System.Security.AccessControl.ObjectSecurity.SetAccessRuleProtection(System.Boolean,System.Boolean)`). It is inherited by `FileSecurity`.
- `FileSecurity` constructors: `public FileSecurity ();` and `public FileSecurity (string fileName, AccessControlSections includeSections);` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.AccessControl/FileSecurity.xml#L69` and `#L110`.
- `new FileSystemAccessRule(IdentityReference identity, FileSystemRights fileSystemRights, AccessControlType type)` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.AccessControl/FileSystemAccessRule.xml#L64` (the overload with `System.Security.Principal.IdentityReference`).
- `File.SetAccessControl`: not verified this session (not fetched). See Unverified.

**net8:**
- `FileSystemAclExtensions` is in `System.IO.FileSystem.AccessControl` (source: `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.FileSystem.AccessControl/src/System/IO/FileSystemAclExtensions.cs`). Assembly in-box: `System.IO.FileSystem.AccessControl.dll` in `Microsoft.NETCore.App\8.0.32` and `8.0.33` (local listing above).
- `public static FileStream Create(this FileInfo fileInfo, FileMode mode, FileSystemRights rights, FileShare share, int bufferSize, FileOptions options, FileSecurity? fileSecurity)` — `FileSystemAclExtensions.cs#L134` (the same at tag `v8.0.3`, `https://raw.githubusercontent.com/dotnet/runtime/v8.0.3/src/libraries/System.IO.FileSystem.AccessControl/src/System/IO/FileSystemAclExtensions.cs#L134`). Its doc remark says it "was added to .NET Core to bring the functionality that was provided by the ... `FileStream.#ctor(System.String,System.IO.FileMode,System.Security.AccessControl.FileSystemRights,System.IO.FileShare,System.Int32,System.IO.FileOptions,System.Security.AccessControl.FileSecurity)` .NET Framework constructor."
- Its body validates `mode` (CreateNew..Append), `share`, `bufferSize > 0`, rights-vs-mode combinations, then calls `CreateFileHandle(fileInfo.FullName, mode, rights, share, options, fileSecurity)` and wraps the handle in `new FileStream(handle, GetFileAccessFromRights(rights), bufferSize, ...)` (`FileSystemAclExtensions.cs#L134-L200` approx). The ACL is handed to `CreateFileHandle`; the Windows-specific partial that defines `CreateFileHandle` was not fetched (see Unverified).
- `public static FileSecurity GetAccessControl(this FileInfo fileInfo)` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.IO.FileSystem.AccessControl/FileSystemAclExtensions.xml#L256`; `public static void SetAccessControl(this FileInfo fileInfo, FileSecurity fileSecurity)` — `FileSystemAclExtensions.cs#L49`.
- `FileSecurity` type: `System.Security.AccessControl.dll` (in-box on net8, local listing). `SetAccessRuleProtection (bool isProtected, bool preserveInheritance)` on `ObjectSecurity` / `CommonObjectSecurity` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.AccessControl/ObjectSecurity.xml#L1345` (`public void SetAccessRuleProtection (bool isProtected, bool preserveInheritance);`) and (`https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.AccessControl/CommonObjectSecurity.xml` code sample at `#L421` (doc sample, not source).

**Create-with-security (never world-readable):** the net8 `Create(... FileSecurity)` extension is the create-with-security path; the net48 `FileStream(..., FileSecurity)` constructor is the same idea. Both pass the security descriptor at file creation, so there is no window where the file exists with inherited ACLs. Use `FileMode.CreateNew` so an existing (possibly stale) file is refused rather than overwritten. The "create then SetAccessControl" alternative leaves a window with inherited ACLs; avoid it. (The "no window" claim is by design of the API, the Windows `CreateFileHandle` body is not verified, see Unverified.)

**Read back for a test:**
- net48: the read-back call is NOT verified this session (see Unverified).
- net8: `FileSecurity fs = new FileInfo(path).GetAccessControl();` — `FileSystemAclExtensions.xml#L256`. Then `fs.GetAccessRules(true, true, typeof(SecurityIdentifier))` — `GetAccessRules` signature not fetched (see Unverified).

## 4. Current user SID

- net48: `public static WindowsIdentity GetCurrent()` and `public SecurityIdentifier User { get; }` are in `mscorlib.dll`. Local evidence: `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.xml#L84602` (`P:System.Security.Principal.WindowsIdentity.User`). Also `System.dll` contains `WindowsIdentity` (binary grep).
- net8: `public static System.Security.Principal.WindowsIdentity GetCurrent ();` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.Principal/WindowsIdentity.xml#L860`
- net8: `public System.Security.Principal.SecurityIdentifier? User { get; }` — `WindowsIdentity.xml#L1846` (FrameworkAlternate `net-10.0;net-11.0;net-8.0;net-9.0;windowsdesktop-5.0`), nullable in net8 docs. Non-nullable `SecurityIdentifier User { get; }` is the `windowsdesktop-3.0;windowsdesktop-3.1` signature (`WindowsIdentity.xml#L1852`).
- The dotnet/runtime pipe code uses `currentIdentity.Owner!` (`https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.Windows.cs#L106-L110`). `Owner` is the owner SID; for a normal user token it equals `User` (not verified this session; see Unverified).
- In-box: `System.Security.Principal.Windows.dll` is in `Microsoft.NETCore.App\8.0.32` and `8.0.33` (local listing). It is NOT in WindowsDesktop. `WindowsIdentity` is in-box on net8 with no package.

## 5. Named pipe restricted to the current user

**net48 (in-box, System.Core):**
- `public NamedPipeServerStream(string pipeName, PipeDirection direction, int maxNumberOfServerInstances, PipeTransmissionMode transmissionMode, PipeOptions options, int inBufferSize, int outBufferSize, PipeSecurity pipeSecurity)` — `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Core.xml#L2586` (member `M:System.IO.Pipes.NamedPipeServerStream.#ctor(System.String,System.IO.Pipes.PipeDirection,System.Int32,System.IO.Pipes.PipeTransmissionMode,System.IO.Pipes.PipeOptions,System.Int32,System.Int32,System.IO.Pipes.PipeSecurity)`).
- `PipeSecurity` and `PipeAccessRule` are in `System.Core` on net48. Members: `M:System.IO.Pipes.PipeAccessRule.#ctor(System.Security.Principal.IdentityReference,System.IO.Pipes.PipeAccessRights,System.Security.AccessControl.AccessControlType)` — `System.Core.xml#L2728`; `M:System.IO.Pipes.PipeSecurity.#ctor` — `System.Core.xml#L2746`.
- `PipeOptions` on net48 has ONLY `None`, `Asynchronous`, `WriteThrough`: `System.Core.xml#L17800`, `#L17803`, `#L17806` (`F:System.IO.Pipes.PipeOptions.None`, `.WriteThrough`, `.Asynchronous`). There is NO `CurrentUserOnly` on net48.

**net8 (in-box, System.IO.Pipes.AccessControl):**
- `public static NamedPipeServerStream Create(string pipeName, PipeDirection direction, int maxNumberOfServerInstances, PipeTransmissionMode transmissionMode, PipeOptions options, int inBufferSize, int outBufferSize, PipeSecurity? pipeSecurity, HandleInheritability inheritability = HandleInheritability.None, PipeAccessRights additionalAccessRights = default)` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStreamAcl.cs#L35` (class `public static class NamedPipeServerStreamAcl` at L6). The file lives in the `System.IO.Pipes` source directory; the `System.IO.Pipes.AccessControl` project compiles it.
- Assembly: `System.IO.Pipes.AccessControl.dll` is in `Microsoft.NETCore.App\8.0.32` and `8.0.33` (local listing). In-box on net8.
- Remark (doc comment before L35): "If `options` contains `CurrentUserOnly`, the passed `pipeSecurity` is ignored and the returned `NamedPipeServerStream` object is created using a custom `PipeSecurity` instance assigned to the current Windows user as its only owner with full control of the pipe."
- `PipeOptions.CurrentUserOnly` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeOptions.cs#L14` (`CurrentUserOnly = unchecked((int)0x20000000),`). Doc XML: `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.IO.Pipes/PipeOptions.xml#L95`.
- What it enforces on Windows (`https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.Windows.cs#L102-L122`): when `IsCurrentUserOnly`, it takes `WindowsIdentity.GetCurrent()`, sets `identifier = currentIdentity.Owner!`, adds a `PipeAccessRule(identifier, PipeAccessRights.FullControl, AccessControlType.Allow)`, sets the owner to that SID, and then clears the `CurrentUserOnly` bit before `CreateNamedPipe`. Its comment: "Grant full control to the owner so multiple servers can be opened."
- Passing `pipeSecurity` with `CurrentUserOnly` throws: `NamedPipeServerStream.Windows.cs#L37-L39` (`if (pipeSecurity != null && IsCurrentUserOnly) throw new ArgumentException(..., nameof(pipeSecurity))`). Combining them is therefore not allowed through the `NamedPipeServerStreamAcl.Create` path either (it ignores the argument, per the remark above). Do not pass a non-null PipeSecurity with CurrentUserOnly.
- Multiple instances: `FILE_FLAG_FIRST_PIPE_INSTANCE` is added only when `maxNumberOfServerInstances == 1` (`NamedPipeServerStream.Windows.cs`, the `openMode` expression at approximately L124-L126). `CurrentUserOnly` itself does not limit instance count: the owner has FullControl, which the comment says exists "so multiple servers can be opened."
- net8 ctor (no PipeSecurity overload): `NamedPipeServerStream.cs` constructors at L18-L43 (`NamedPipeServerStream(string pipeName, ..., PipeOptions options, int inBufferSize, int outBufferSize)` is the highest-arity public ctor; no `PipeSecurity` parameter). `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.cs#L43`. Also line 104 validates options and line 126-128 sets `IsCurrentUserOnly` when the flag is set.

**PipeAccessRule / PipeAccessRights (net8):**
- `public PipeAccessRule(string identity, PipeAccessRights rights, AccessControlType type)` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeAccessRule.cs#L14`; `public PipeAccessRule(IdentityReference identity, PipeAccessRights rights, AccessControlType type)` — `PipeAccessRule.cs#L19`.
- `PipeAccessRights` values: `CreateNewInstance = 0x000004, // AppendData` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeAccessRights.cs#L24`. `FullControl = ReadData | WriteData | ReadAttributes | ReadExtendedAttributes | ...` (`PipeAccessRights.cs#L34`). `ReadWrite = Read | Write` (`PipeAccessRights.cs#L41`).
- A server that creates several instances needs `CreateNewInstance` (AppendData, 0x4) on the rule that applies to it. The owner rule written by `CurrentUserOnly` is `FullControl` (includes it). For a hand-built PipeSecurity, grant `PipeAccessRights.FullControl` to the current user (same as the runtime does), not just `ReadWrite`. (The "needs CreateNewInstance" wording is from the enum comment and the runtime comment above; not tested.)
- Enum on net48: `PipeAccessRights` and `PipeAccessRule` are in `System.Core.dll` (`System.Core.xml#L2728`).

**Read a pipe ACL back (net8):** `PipesAclExtensions.GetAccessControl(this PipeStream stream)` returns `PipeSecurity`, `SetAccessControl(this PipeStream, PipeSecurity)` — `https://raw.githubusercontent.com/dotnet/runtime/main/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipesAclExtensions.cs` (lines 11 and 20 approx). Then `GetAccessRules(...)` on the `PipeSecurity` (signature not fetched; see Unverified). The net48 read-back method is not verified this session.

## 6. Deleting the token file and stale-file risk

- `public static void Delete(string path)` — `https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.IO/File.xml#L2014`.
- Remarks (quoted, `File.xml#L2061` onwards): "If the file to be deleted does not exist, no exception is thrown." Nothing in the remarks about DACLs, owner rights or open handles.
- Local net48 documentation `mscorlib.xml#L32195` (`M:System.IO.File.Delete(System.String)`), no additional remarks checked.
- The shim has no existing token file (see Shim project facts). A stale token is the risk: if the shim dies without deleting, the next start must overwrite the file. Use `FileMode.Create` or delete-then-create with the same ACL pattern, never reuse an old file's contents. (Design note; not a documented API caveat.)

---

## Version notes

- **net48:** `CryptographicOperations` absent (local grep). `RandomNumberGenerator.Fill` and static `GetBytes(int)` absent (local `v4.8\*.xml` grep). `PipeOptions.CurrentUserOnly` absent (`System.Core.xml#L17800-L17806`). `NamedPipeServerStream` ctor with `PipeSecurity` present (`System.Core.xml#L2586`). `FileSecurity`, `FileSystemAccessRule`, `ObjectSecurity.SetAccessRuleProtection`, `WindowsIdentity.User` present in `mscorlib` (see line refs above). `FileStream` ctor with `FileSecurity` present (`mscorlib.xml#L33836`/`#L33868`).
- **net8:** `RandomNumberGenerator.Fill`, static `GetBytes(int)` present (`RandomNumberGenerator.cs#L98`, `#L159`). `CryptographicOperations.FixedTimeEquals` present (`CryptographicOperations.cs#L37`). `FileSystemAclExtensions.Create` present (`FileSystemAclExtensions.cs#L134`). `NamedPipeServerStreamAcl.Create` present (`NamedPipeServerStreamAcl.cs#L35`). `PipeOptions.CurrentUserOnly` present (`PipeOptions.cs#L14`). The net8 `NamedPipeServerStream` has no `PipeSecurity` ctor (`NamedPipeServerStream.cs#L18-L43`).
- **WindowsDesktop:** the five ACL / principal / crypto assemblies are NOT in `Microsoft.WindowsDesktop.App` (local listing). WPF and WinForms are unrelated to these APIs.

---

## Recommended calls per TFM

| Need | net48 (Revit 2024) | net8 (Revit 2025 / 2026) | Cited |
|---|---|---|---|
| 32 random bytes | `using var rng = RandomNumberGenerator.Create(); rng.GetBytes(buf);` | `RandomNumberGenerator.Fill(buf)` (or same code as net48) | mscorlib.xml#L76583, #L76600; RandomNumberGenerator.xml#L425; RandomNumberGenerator.cs#L98 |
| Constant-time compare | hand-rolled XOR loop after length check | `CryptographicOperations.FixedTimeEquals(a, b)` | CryptographicOperations.cs#L37; CryptographicOperations.xml#L85; local grep (absent on net48) |
| Create token file with current-user-only DACL | `new FileStream(path, FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fileSecurity)` with `FileSecurity` (SetAccessRuleProtection(true,false)) | `new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fileSecurity)` | mscorlib.xml#L33836; FileSystemAclExtensions.cs#L134; ObjectSecurity.xml#L1345 |
| Current user SID | `WindowsIdentity.GetCurrent().User` | same, nullable on net8 (`SecurityIdentifier?`) | mscorlib.xml#L84602; WindowsIdentity.xml#L1846 |
| Current-user-only pipe | `new NamedPipeServerStream(name, PipeDirection.InOut, n, Byte, PipeOptions.None, 4096, 4096, pipeSecurity)` with PipeSecurity owner+FullControl for current user | `NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, n, Byte, PipeOptions.CurrentUserOnly, 4096, 4096, null)` | System.Core.xml#L2586; NamedPipeServerStreamAcl.cs#L35; PipeOptions.cs#L14 |
| Several pipe instances | max instances `n`; grant FullControl (includes CreateNewInstance) | same with CurrentUserOnly; FIRST_PIPE_INSTANCE only when n == 1 | NamedPipeServerStream.Windows.cs (approx L102-L126); PipeAccessRights.cs#L24 |

Note on the net8 `null` pipeSecurity: the runtime remark says it is ignored when `CurrentUserOnly` is set, and the Windows ctor throws if a non-null PipeSecurity is combined with `CurrentUserOnly` (`NamedPipeServerStream.Windows.cs#L37-L39`). Pass `null`.

---

## Unverified / could not find

- **net48 `File.SetAccessControl` / read-back:** the net48 side of `FileInfo.GetAccessControl` and `SetAccessControl` was not fetched or confirmed locally; no net48 signature is given for them.
- **`FileSecurity.AddAccessRule` signature** (ObjectSecurity / AuthorizationRule overloads): not fetched on either TFM.
- **`GetAccessRules(bool, bool, Type)` signature** on `ObjectSecurity`/`CommonObjectSecurity`: not fetched. (Test read-back is therefore unverified.)
- **`CreateFileHandle` (Windows partial of `FileSystemAclExtensions`)**: the Windows-specific body that passes the `FileSecurity` into `CreateFile`/`SECURITY_ATTRIBUTES` was not fetched. The "no world-readable window" claim rests on API design and the public signature, not on the implementation. The raw Windows partial path was not located via the GitHub contents API (only `FileSystemAclExtensions.cs` was listed).
- **net48 `NamedPipeServerStream(...PipeSecurity)` exact XML doc text and remarks**: signature confirmed from the local XML doc (`System.Core.xml#L2586`), but the net48 source/behavior of the ACL application was not read.
- **net48 `NamedPipeServerStream` ctor line number** in `System.Core.xml` is the member element line; the ctor is confirmed, the exact 8-parameter arity is taken from the member name string.
- **`WindowsIdentity.Owner` vs `User`** equality for a normal user token: not verified (the runtime uses `Owner!`; `User` is the token user SID).
- **`PipesAclExtensions.GetAccessControl` / `SetAccessControl` line numbers**: approximate; file path not separately fetched beyond the one raw download attempt.
- **`RandomNumberGenerator.Create()` and `GetBytes(byte[])` obsolescence on net8**: no `[Obsolete]` attribute was checked in the fetched sources for these members. Not confirmed absent.
- **File.Delete on a file with a restricted DACL owned by the same user**: no documented caveat found in `File.xml` remarks (the file has no DACL-specific text). Behaviour when another process holds the file open (no `FILE_SHARE_DELETE`) was not checked. Not verified.
- **Whether `Microsoft.WindowsDesktop.App` on net8 re-exports any of these five assemblies**: local `ls` shows none of the five DLLs there; did not check the Microsoft.WindowsDesktop.App manifest/deps.json for forwarding.
- **Session dir / stamp file in the shim**: not found (grep for `session` in `src\RvtDevHarness.Shim`). If a session stamp file exists in another path (e.g. under `Mcp` or the CLI), it was not searched.
