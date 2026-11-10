# RS-03b: ACL, Pipe ACL, Identity and RNG Signatures (net48 / net8.0-windows)
**Fact Sheet** | .NET Framework 4.8 and .NET 8 (Windows) | **Date:** 2026-11-09 | Follows RS-03 (closes its Unverified items)

## Questions Addressed
1. `FileSystemAccessRule` constructors and `FileSystemRights` member names (owner read/write/delete)
2. `FileSystemSecurity.AddAccessRule` / `SetAccessRule`, `ObjectSecurity.SetOwner`, `SetAccessRuleProtection`, `CommonObjectSecurity.GetAccessRules`, rule read-back members, `AreAccessRulesProtected`
3. Reading a file ACL on net48 and net8; whether one spelling compiles on both
4. Creating a file with its security descriptor at creation (net48 ctor and net8 `Create` extension), with source lines
5. Pipes: `PipeAccessRule`, `PipeAccessRights`, `PipeSecurity.AddAccessRule`, `GetAccessControl`, net8 `NamedPipeServerStreamAcl.Create`, `PipeOptions.CurrentUserOnly` + null vs `PipeOptions.None` + explicit `PipeSecurity` with N instances, second-instance security behaviour
6. `WindowsIdentity.GetCurrent().User` vs `.Owner`: docs quotes and which is the ACE trustee
7. `[Obsolete]` on net8 for `RandomNumberGenerator.Create()` and instance `GetBytes(byte[])`

## Versions and sources consulted
- Local net48 reference assemblies and XML docs: `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\` (`mscorlib.xml`, `System.Core.xml`). Cited below as `R48\mscorlib.xml`, `R48\System.Core.xml`.
- Local net8 shared runtime: `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\` 8.0.32 and 8.0.33 (listed in RS-03). Local targeting packs: `C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref\8.0.33` and `Microsoft.WindowsDesktop.App.Ref\8.0.33` exist.
- dotnet/runtime **release/8.0** raw sources and public API reference files (`src/libraries/.../ref/*.cs`), `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/...`. Cited as `rt8/...`.
- microsoft/referencesource **main** (net48 framework source), `https://raw.githubusercontent.com/microsoft/referencesource/main/...`. Cited as `refsrc/...`.
- dotnet/dotnet-api-docs `main` XML and MicrosoftDocs/sdk-api `master` (CreateNamedPipeA page).
- Throwaway compile checks under `%TEMP%\rs03b\` (positive: `compile\`; negative: `negative\`). SDK 10.0.402.
- Scratch downloads: `%TEMP%\rs03b\src\`. Nothing in the repo was built or changed.

Local line refs below use the file path plus `#L<n>`. Rule: "ref" means the public API reference file, "src" means implementation source.

---

## 1. FileSystemAccessRule constructors and FileSystemRights names

- net8 `public FileSystemAccessRule(System.Security.Principal.IdentityReference identity, System.Security.AccessControl.FileSystemRights fileSystemRights, System.Security.AccessControl.AccessControlType type)` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/ref/System.IO.FileSystem.AccessControl.cs#L60`
- net8 string overload `FileSystemAccessRule(string identity, FileSystemRights fileSystemRights, AccessControlType type)` — same file `#L62`. The same file has a 5-arg overload with `InheritanceFlags, PropagationFlags` at `#L61` and `#L63`.
- net48 `FileSystemAccessRule(IdentityReference, FileSystemRights, AccessControlType)` — `R48\mscorlib.xml#L71655`; string overload `R48\mscorlib.xml#L71679`. Same parameter order.
- Net8 `FileSystemRights` values (ref): `ListDirectory=1, ReadData=1, CreateFiles=2, WriteData=2, AppendData=4, ..., ReadAttributes = 128, WriteAttributes = 256, Write = 278, Delete = 65536, ReadPermissions = 131072, Read = 131209, ReadAndExecute = 131241, Modify = 197055, ChangePermissions = 262144, TakeOwnership = 524288, Synchronize = 1048576, FullControl = 2032127` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/ref/System.IO.FileSystem.AccessControl.cs#L75-L100` (approx range).
- net48 member names: `FileSystemRights.Delete`, `.FullControl`, `.Read`, `.ReadData`, `.Write`, `.WriteData`, `.Modify`, `.ReadPermissions`, etc. — `R48\mscorlib.xml#L71756-L71822`. Net48 XML does not give the values; use the net8 values only as the same enum (the Win32 mask values are the same in both, but that equality is not quoted; treat as UNVERIFIED on net48).
- Owner read/write/delete: `FileSystemRights.FullControl` (2032127) includes the `Delete` bit (65536 = 0x10000; 2032127 = 0x1F01FF) per the net8 values above. Explicit minimal form: `FileSystemRights.Read | FileSystemRights.Write | FileSystemRights.Delete` (Read/Write/Delete values from the same ref). Whether `Delete` alone is sufficient to delete a file under a protected DACL is not verified (see Unverified).

## 2. Rule and security-object members

- `FileSystemSecurity.AddAccessRule(FileSystemAccessRule rule)` — net8 `public void AddAccessRule(System.Security.AccessControl.FileSystemAccessRule rule)` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/ref/System.IO.FileSystem.AccessControl.cs#L108`; implementation `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/src/System/Security/AccessControl/FileSystemSecurity.cs` (not quoted further).
- net48 `M:System.Security.AccessControl.FileSystemSecurity.AddAccessRule(System.Security.AccessControl.FileSystemAccessRule)` — `R48\mscorlib.xml#L71852`.
- `SetAccessRule(FileSystemAccessRule)`: net8 `public void SetAccessRule(System.Security.AccessControl.FileSystemAccessRule rule)` — `...System.IO.FileSystem.AccessControl.cs#L118`; net48 `R48\mscorlib.xml#L71921`. Note: `SetAccessRule` replaces matching rules; use it when rules must be exactly one.
- `ObjectSecurity.SetOwner(IdentityReference identity)`: net8 `public void SetOwner(System.Security.Principal.IdentityReference identity) { }` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.Security.AccessControl/ref/System.Security.AccessControl.cs#L407`; net48 `M:System.Security.AccessControl.ObjectSecurity.SetOwner(System.Security.Principal.IdentityReference)` — `R48\mscorlib.xml#L72778`.
- `SetAccessRuleProtection(bool isProtected, bool preserveInheritance)` (restated): net8 `public void SetAccessRuleProtection(bool isProtected, bool preserveInheritance) { }` — `rt8 ref System.Security.AccessControl.cs#L404`; net48 `R48\mscorlib.xml#L72758`.
- `CommonObjectSecurity.GetAccessRules(bool includeExplicit, bool includeInherited, Type targetType)`: net8 `public System.Security.AccessControl.AuthorizationRuleCollection GetAccessRules(bool includeExplicit, bool includeInherited, System.Type targetType) { throw null; }` — `rt8 ref System.Security.AccessControl.cs#L165`; net48 `M:System.Security.AccessControl.CommonObjectSecurity.GetAccessRules(System.Boolean,System.Boolean,System.Type)` — `R48\mscorlib.xml#L70641` (net48 return type is not named in the XML member; the `<returns>` element describes the collection; net48 type name is from the net8 ref, see Unverified).
- Class chain (net8): `NativeObjectSecurity : CommonObjectSecurity` — `rt8 ref System.Security.AccessControl.cs#L322`; `FileSystemSecurity : NativeObjectSecurity` — `rt8 ref System.IO.FileSystem.AccessControl.cs#L101`; `PipeSecurity : NativeObjectSecurity` — `rt8 ref System.IO.Pipes.AccessControl.cs#L50`. So `GetAccessRules` is available on `FileSecurity` and `PipeSecurity` on net8.
- Rule read-back (net8 ref): `AuthorizationRule.IdentityReference { get; }` — `rt8 ref System.Security.AccessControl.cs#L127`; `AuthorizationRule.IsInherited { get; }` — `#L129`; `AccessRule.AccessControlType { get; }` — `#L43`; `FileSystemAccessRule.FileSystemRights { get; }` — `rt8 ref System.IO.FileSystem.AccessControl.cs#L64`. Net48: `P:System.Security.AccessControl.AuthorizationRule.IdentityReference` `R48\mscorlib.xml#L70511`; `...IsInherited` `#L70519`; `P:...AccessRule.AccessControlType` `#L70259`; `P:...FileSystemAccessRule.FileSystemRights` `#L71701`.
- `ObjectSecurity.AreAccessRulesProtected { get; }`: net8 `public bool AreAccessRulesProtected { get { throw null; } }` — `rt8 ref System.Security.AccessControl.cs#L376`; net48 `P:System.Security.AccessControl.ObjectSecurity.AreAccessRulesProtected` — `R48\mscorlib.xml#L72604`.
- `AuthorizationRuleCollection` is a `ReadOnlyCollectionBase` of `AuthorizationRule` — `rt8 ref System.Security.AccessControl.cs#L132`. Cast each item to `FileSystemAccessRule` (or `PipeAccessRule`) to read `FileSystemRights`/`PipeAccessRights`.

## 3. Reading a file ACL

- net48 instance method `FileInfo.GetAccessControl()` returns `FileSecurity` (summary: "Gets a FileSecurity object that encapsulates the access control list (ACL) entries for the file described by the current FileInfo object") — `R48\mscorlib.xml#L33223`. Also `File.GetAccessControl(string path)` returns `FileSecurity` — `R48\mscorlib.xml#L32244`.
- net8 `public static System.Security.AccessControl.FileSecurity GetAccessControl(this System.IO.FileInfo fileInfo) { throw null; }` — `rt8 ref System.IO.FileSystem.AccessControl.cs#L16`; implementation `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/src/System/IO/FileSystemAclExtensions.cs#L35`.
- net8 `File.GetAccessControl` does NOT exist: `System.Runtime` ref (which defines `public static partial class File` at `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.Runtime/ref/System.Runtime.cs#L9639`) contains no `GetAccessControl` member (grep over the whole file: 0 hits). Confirmed by compile: `error CS1929: 'File' does not contain a definition for 'GetAccessControl'` (see Compile check).
- **One spelling compiles on both:** `FileSecurity fs = new FileInfo(path).GetAccessControl();` with `using System.IO; using System.Security.AccessControl;`. On net48 it is an instance method (`R48\mscorlib.xml#L33223`); on net8 it is the extension above. No `#if` needed for the read. Compile-verified on both TFMs (`compile\Rs03bProbe.cs`, method `ReadFileAclBack`).

## 4. Creating a file with its security descriptor at creation

- net48 ctor: `public FileStream(string path, FileMode mode, FileSystemRights rights, FileShare share, int bufferSize, FileOptions options, FileSecurity fileSecurity)` — `R48\mscorlib.xml#L33868`; source `https://raw.githubusercontent.com/microsoft/referencesource/main/mscorlib/system/io/filestream.cs#L564-L568`: `Win32Native.SECURITY_ATTRIBUTES secAttrs = GetSecAttrs(share, fileSecurity, out pinningHandle); ... Init(path, mode, (FileAccess)0, (int)rights, true, share, bufferSize, options, secAttrs, ...)`.
- net48 `GetSecAttrs` (same file, `#L1095-L1112`): `// For ACL's, get the security descriptor from the FileSecurity.` then `byte[] sd = fileSecurity.GetSecurityDescriptorBinaryForm(); ... secAttrs.pSecurityDescriptor = pSecDescriptor;`.
- net48 `Init` passes that structure to the native create: `_handle = Win32Native.SafeCreateFile(tempPath, fAccess, share, secAttrs, mode, flagsAndAttributes, IntPtr.Zero);` — same file, `#L845`. So the descriptor is in the `CreateFile` call itself, not applied afterwards.
- net8 `public static System.IO.FileStream Create(this System.IO.FileInfo fileInfo, System.IO.FileMode mode, System.Security.AccessControl.FileSystemRights rights, System.IO.FileShare share, int bufferSize, System.IO.FileOptions options, System.Security.AccessControl.FileSecurity? fileSecurity) { throw null; }` — `rt8 ref System.IO.FileSystem.AccessControl.cs#L12`. Its remarks say it was added "to bring the functionality that was provided by the ... FileStream.#ctor(...FileSecurity) .NET Framework constructor" — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.FileSystem.AccessControl/src/System/IO/FileSystemAclExtensions.cs#L134` (remarks block just above).
- net8 implementation, quoted: `if (security != null) { fixed (byte* pSecurityDescriptor = security.GetSecurityDescriptorBinaryForm()) { ... handle = CreateFileHandleInternal(fullPath, mode, rights, share, flagsAndAttributes, &secAttrs);` (`FileSystemAclExtensions.cs#L276-L287`, approx) and inside it `handle = Interop.Kernel32.CreateFile(fullPath, (int)rights, (share & ~FileShare.Inheritable), secAttrs, mode, flagsAndAttributes, IntPtr.Zero);` (`#L300`). The descriptor reaches `CreateFile` through the `SECURITY_ATTRIBUTES` argument, at creation.
- Conclusion (quoted lines support it): both TFMs pass the descriptor into the single `CreateFile` call. No create-then-SetAccessControl step is involved. Per-file `FileMode.CreateNew` refuses an existing file.
- Net8 `Create` takes `FileSecurity?` (nullable); net48 ctor takes `FileSecurity` (null allowed by `GetSecAttrs`, `#L1095`).
- The net8 `FileStream` has NO ctor taking `FileSecurity` (`rt8 ref System.Runtime.cs`: the FileStream ctors do not mention `FileSecurity`; grep count 0). Compile-verified: `error CS1729: 'FileStream' does not contain a constructor that takes 7 arguments` on net8 (negative build).

## 5. Pipes

- net8 `PipeAccessRule`: `public PipeAccessRule(System.Security.Principal.IdentityReference identity, System.IO.Pipes.PipeAccessRights rights, System.Security.AccessControl.AccessControlType type)` and `public PipeAccessRule(string identity, System.IO.Pipes.PipeAccessRights rights, System.Security.AccessControl.AccessControlType type)` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes.AccessControl/ref/System.IO.Pipes.AccessControl.cs#L40-L41`. Property `PipeAccessRights { get; }` at `#L42`.
- net48: `M:System.IO.Pipes.PipeAccessRule.#ctor(System.Security.Principal.IdentityReference,System.IO.Pipes.PipeAccessRights,System.Security.AccessControl.AccessControlType)` — `R48\System.Core.xml#L2722`; string overload `R48\System.Core.xml#L2728`.
- `PipeAccessRights` (net8 ref values): `ReadData=1, WriteData=2, CreateNewInstance=4, ..., ReadWrite=131483, FullControl=2032031, AccessSystemSecurity=16777216` — `rt8 ref System.IO.Pipes.AccessControl.cs#L18-L37` (the enum is in the `System.IO.Pipes` namespace, `ref-PipesAC` line 7). Net48 names: `F:System.IO.Pipes.PipeAccessRights.CreateNewInstance` `R48\System.Core.xml#L17746`, `.FullControl` `#L17764`, `.ReadWrite` `#L17773`, `.Read` `#L17767`, `.Write` `#L17770`. Net48 summary for CreateNewInstance: "Specifies the right to create a new pipe. Setting this right also sets the Synchronize right." (`R48\System.Core.xml#L17747`).
- Net8 source comment: `CreateNewInstance = 0x000004, // AppendData` (`https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeAccessRights.cs#L24`) and `FullControl = ReadData | WriteData | ReadAttributes | ReadExtendedAttributes | WriteAttributes | WriteExtendedAttributes | CreateNewInstance | ...` (`#L34-L35`). So `FullControl` includes `CreateNewInstance`.
- `PipeSecurity.AddAccessRule(PipeAccessRule rule)`: net8 `public void AddAccessRule(System.IO.Pipes.PipeAccessRule rule) { }` — `rt8 ref System.IO.Pipes.AccessControl.cs#L57`; net48 `M:System.IO.Pipes.PipeSecurity.AddAccessRule(System.IO.Pipes.PipeAccessRule)` — `R48\System.Core.xml#L2767`.
- `PipeSecurity.SetAccessRule(PipeAccessRule)`: net8 `#L68`; net48 `R48\System.Core.xml#L2833`. `SetAccessRuleProtection` and `SetOwner` are inherited from `ObjectSecurity` (see section 2).
- `GetAccessControl` on the pipe stream:
  - net48 `public PipeSecurity GetAccessControl()` on `PipeStream` (inherited by `NamedPipeServerStream`) — `R48\System.Core.xml#L2940`; source `https://raw.githubusercontent.com/microsoft/referencesource/main/System.Core/System/IO/Pipes/PipeStream.cs#L962-L973`.
  - net8 `public static System.IO.Pipes.PipeSecurity GetAccessControl(this System.IO.Pipes.PipeStream stream) { throw null; }` — `rt8 ref System.IO.Pipes.AccessControl.cs#L73` (namespace `System.IO.Pipes`, `#L7`). Source: `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipesAclExtensions.cs#L7`.
  - Same spelling works on both: `PipeSecurity ps = server.GetAccessControl();` (compile-verified, method `ReadPipeAcl`).
- **net8 `NamedPipeServerStreamAcl.Create`** full parameter list, in order (ref): `public static System.IO.Pipes.NamedPipeServerStream Create(string pipeName, System.IO.Pipes.PipeDirection direction, int maxNumberOfServerInstances, System.IO.Pipes.PipeTransmissionMode transmissionMode, System.IO.Pipes.PipeOptions options, int inBufferSize, int outBufferSize, System.IO.Pipes.PipeSecurity? pipeSecurity, System.IO.HandleInheritability inheritability = System.IO.HandleInheritability.None, System.IO.Pipes.PipeAccessRights additionalAccessRights = default)` — `rt8 ref System.IO.Pipes.AccessControl.cs#L15`. Source `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStreamAcl.cs#L34-L47` (`<remarks>` at `#L34`, `Create` at `#L35`).
- Net8 `CurrentUserOnly` + `null` (the RS-03 call): the remark quoted in source: "If `options` contains CurrentUserOnly, the passed `pipeSecurity` is ignored and the returned NamedPipeServerStream object is created using a custom PipeSecurity instance assigned to the current Windows user as its only owner with full control of the pipe." (`NamedPipeServerStreamAcl.cs#L34`). Windows path (`https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/NamedPipeServerStream.Windows.cs#L37-L39`): `if (pipeSecurity != null && IsCurrentUserOnly) throw new ArgumentException(SR.NotSupported_PipeSecurityIsCurrentUserOnly, nameof(pipeSecurity));`. So `CurrentUserOnly` requires `null`.
- The owner-only build with `CurrentUserOnly` (`NamedPipeServerStream.Windows.cs#L102-L118`): `Debug.Assert(pipeSecurity == null);` then `SecurityIdentifier identifier = currentIdentity.Owner!;` then `PipeAccessRule rule = new PipeAccessRule(identifier, PipeAccessRights.FullControl, AccessControlType.Allow); pipeSecurity = new PipeSecurity(); pipeSecurity.AddAccessRule(rule); pipeSecurity.SetOwner(identifier);`. Then `options &= ~PipeOptions.CurrentUserOnly;` (`#L122`).
- Net8 explicit form (`PipeOptions.None` + explicit `PipeSecurity`): `NamedPipeServerStreamAcl.Create(...)` passes `pipeSecurity` through to `new NamedPipeServerStream(..., pipeSecurity, inheritability, additionalAccessRights)` (`NamedPipeServerStreamAcl.cs#L47`); the Windows path builds the descriptor from it (`GetSecAttrs(inheritability, pipeSecurity, ref pinningHandle)`, `NamedPipeServerStream.Windows.cs#L142`). Source-based only; this exact call is NOT compile-tested.
- `PipeOptions` net8: `CurrentUserOnly = unchecked((int)0x20000000)` — `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeOptions.cs#L14`; ref `rt8 ref System.IO.Pipes.cs#L96`. Net48 has NO `CurrentUserOnly`: `R48\System.Core.xml` contains `F:System.IO.Pipes.PipeOptions.None` (`#L17800`), `.WriteThrough` (`#L17803`), `.Asynchronous` (`#L17806`) only; grep for `PipeOptions.CurrentUserOnly` = 0 hits. Compile-verified negative: `error CS0117: 'PipeOptions' does not contain a definition for 'CurrentUserOnly'` (net48).
- net8 `NamedPipeServerStream` has NO ctor taking `PipeSecurity`; highest public arity is 7 (`rt8 ref System.IO.Pipes.cs#L74`: `(string, PipeDirection, int, PipeTransmissionMode, PipeOptions, int inBufferSize, int outBufferSize)`). Compile-verified negative: `error CS1729: 'NamedPipeServerStream' does not contain a constructor that takes 8 arguments` (net8).
- net48 ctor with `PipeSecurity`: `public NamedPipeServerStream(string pipeName, PipeDirection direction, int maxNumberOfServerInstances, PipeTransmissionMode transmissionMode, PipeOptions options, int inBufferSize, int outBufferSize, PipeSecurity pipeSecurity)` — `R48\System.Core.xml#L2586`. Source `https://raw.githubusercontent.com/microsoft/referencesource/main/System.Core/System/IO/Pipes/Pipe.cs#L430-L432` (ctor delegates to the 10-arg one) and `#L473`/`#L515`: `PipeStream.GetSecAttrs(inheritability, pipeSecurity, out pinningHandle)` then `CreateNamedPipe(..., secAttrs)` at `#L581`.
- net48 `PipeSecurity` with `PipeOptions.None` and N>1 instances: `FILE_FLAG_FIRST_PIPE_INSTANCE` is set only when `maxNumberOfServerInstances == 1` (`Pipe.cs#L569`); `GetSecAttrs` passes the descriptor (`PipeStream.cs#L1182-L1200`, `pipeSecurity.GetSecurityDescriptorBinaryForm()`).
- net8 analogue: `FILE_FLAG_FIRST_PIPE_INSTANCE` only when `maxNumberOfServerInstances == 1` (`NamedPipeServerStream.Windows.cs#L126`). Same rule on both TFMs.
- **Second instance with a different or absent descriptor:** Microsoft's CreateNamedPipe page (`https://raw.githubusercontent.com/MicrosoftDocs/sdk-api/master/sdk-api-src/content/winbase/nf-winbase-createnamedpipea.md`, the ANSI page; the W page was not fetched):
  - `FILE_FLAG_FIRST_PIPE_INSTANCE`: "If you attempt to create multiple instances of a pipe with this flag, creation of the first instance succeeds, but creation of the next instance fails with ERROR_ACCESS_DENIED." (`#L145`)
  - `lpSecurityAttributes`: "...specifies a security descriptor for the new named pipe..." and, if NULL, "the named pipe gets a default security descriptor" (`#L389`).
  - Instances must match: "All instances of a named pipe must specify the same pipe type (byte-type or message-type), pipe access (duplex, inbound, or outbound), instance count, and time-out value. If different values are used, this function fails and GetLastError returns ERROR_ACCESS_DENIED." (`#L403`). The page does NOT say what happens to `lpSecurityAttributes` on a later instance. Result: UNVERIFIED for the descriptor-mismatch case (see Unverified).

## 6. WindowsIdentity.User vs Owner

- net8 `public SecurityIdentifier? User { get; }` and `public SecurityIdentifier? Owner { get; }` — `rt8 ref System.Security.Principal.Windows.cs#L257` (Owner), `#L259` (User). Runtime source: `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.Security.Principal.Windows/src/System/Security/Principal/WindowsIdentity.cs#L596` (Owner) and `#L616` (User); both return `null` only when the token handle is invalid (anonymous special case).
- net48: `P:System.Security.Principal.WindowsIdentity.Owner` (`R48\mscorlib.xml#L84573`, summary "Gets the security identifier (SID) for the token owner.") and `P:System.Security.Principal.WindowsIdentity.User` (`R48\mscorlib.xml#L84602`, summary "Gets the security identifier (SID) for the user."). The net48 XML does not show the nullable type; the net8 ref shows `SecurityIdentifier?`.
- Docs, net8 `Owner` (`https://raw.githubusercontent.com/dotnet/dotnet-api-docs/main/xml/System.Security.Principal/WindowsIdentity.xml#L1319`), remarks quoted: "The SID uniquely identifies a user or group on all Windows NT implementations. The returned SID identifies the default owner SID that will be applied to newly created objects."
- Docs, net8 `User` (same file, `#L1845`), remarks quoted: "The SID uniquely identifies a user or group on all Windows NT implementations." and note: "This property gets `null` for an anonymous user represented by the ... object returned by the ... method; it does not get the SID representing an anonymous Windows user."
- Runtime's own pipe owner-only rule uses `Owner`: `NamedPipeServerStream.Windows.cs#L108` (`SecurityIdentifier identifier = currentIdentity.Owner!;`) with comment "Grant full control to the owner so multiple servers can be opened."
- Recommendation for "only the current user": use `User` as the ACE trustee (the docs describe it as the user's SID; the `Owner` docs describe a default-owner SID for new objects). Use `Owner` only if you want byte-for-byte parity with the runtime's `CurrentUserOnly` rule. Whether they are equal for a standard, non-elevated token is NOT verified here; the sources do not state it. Handle `null` on both TFMs (`?? throw`).

## 7. [Obsolete] status on net8 (release/8.0)

- `RandomNumberGenerator.Create()` (parameterless): `https://raw.githubusercontent.com/dotnet/runtime/release/8.0/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/RandomNumberGenerator.cs#L15` — `public static RandomNumberGenerator Create() => RandomNumberGeneratorImplementation.s_singleton;`, no attribute on the line above (`#L14` is blank). The `[Obsolete(Obsoletions.CryptoStringFactoryMessage, ...)]` at `#L17` belongs to the overload `Create(string rngName)` at `#L19`, not to `Create()`. Ref: `rt8 ref System.Security.Cryptography.cs#L1802` (no attribute above it).
- Instance `public abstract void GetBytes(byte[] data);`: `RandomNumberGenerator.cs#L33`, no `[Obsolete]` above it. Ref: `rt8 ref System.Security.Cryptography.cs#L1809`.
- Compile evidence (both TFMs): the probe calling `RandomNumberGenerator.Create()` and `GetBytes(buf)` reports `0 Warning(s)` on net48 and net8.0-windows. An obsolescence warning would surface as a build warning.
- net48: the v4.8 XML docs carry no attribute information (`R48\mscorlib.xml#L76583`, `#L76600`), so net48 obsolescence is UNVERIFIED by source; the 0-warning compile is the only evidence.
- `CryptographicOperations.FixedTimeEquals` is in net8 ref `rt8 ref System.Security.Cryptography.cs#L544`; not in net48 (RS-03 local grep).

---

## Compile check (verbatim build output)

Project: `%TEMP%\rs03b\compile\Rs03bProbe.csproj`, `<TargetFrameworks>net48;net8.0-windows</TargetFrameworks>`, `<OutputType>Library</OutputType>`, no PackageReference. Source: `Rs03bProbe.cs` (methods `RandomBytes`, `CurrentUserSid`, `CreateOwnerOnlyFile`, `ReadFileAclBack`, `CreateOwnerOnlyPipe`, `ReadPipeAcl`; `#if NETFRAMEWORK` branches where the TFMs differ). Methods are compiled, never run. No file or pipe was created.

```
Determining projects to restore...
  All projects are up-to-date for restore.
  Rs03bProbe -> ...\compile\bin\Debug\net8.0-windows\Rs03bProbe.dll
  Rs03bProbe -> ...\compile\bin\Debug\net48\Rs03bProbe.dll

Build succeeded.
    0 Warning(s)
    0 Error(s)
```
(Paths shortened to `...`. Full paths are under `C:\Users\mattycakes\AppData\Local\Temp\rs03b\compile\`.)

Negative probe (`%TEMP%\rs03b\negative\Neg.cs`), each line expected to fail on one TFM, errors verbatim (`sort -u`, paths shortened):

```
Neg.cs(9,33): error CS1501: No overload for method 'Create' takes 6 arguments  [net48]
  -> FileInfo.Create(6 args) does not exist on net48
Neg.cs(10,17): error CS1929: 'File' does not contain a definition for 'GetAccessControl' and the best extension method overload 'FileSystemAclExtensions.GetAccessControl(DirectoryInfo, AccessControlSections)' requires a receiver of type 'System.IO.DirectoryInfo'  [net8.0-windows]
Neg.cs(11,21): error CS1729: 'FileStream' does not contain a constructor that takes 7 arguments  [net8.0-windows]
Neg.cs(12,21): error CS1729: 'NamedPipeServerStream' does not contain a constructor that takes 8 arguments  [net8.0-windows]
Neg.cs(13,29): error CS0117: 'PipeOptions' does not contain a definition for 'CurrentUserOnly'  [net48]
Neg.cs(14,17): error CS0234: The type or namespace name 'NamedPipeServerStreamAcl' does not exist in the namespace 'System.IO.Pipes' (are you missing an assembly reference?)  [net48]
```
(The `Neg.cs(9..)` line for net48 is `FileInfo.Create`; line 9 is the `var a` line. Build FAILED, exit 1.)

Note: a first attempt with `using System.IO.Pipes.AccessControl;` failed on net8 with `error CS0234: The type or namespace name 'AccessControl' does not exist in the namespace 'System.IO.Pipes'`. The namespace is `System.IO.Pipes` (`rt8 ref System.IO.Pipes.AccessControl.cs#L7`); the using was removed.

---

## 8. CALL TABLE: compiles on both TFMs

`#if` marks a cell where the spelling differs. "same" = identical text on both. Every cell is compile-verified unless marked "source-only".

| Operation | net48 call | net8.0-windows call | Same? | Cites |
|---|---|---|---|---|
| 1. Random bytes | `using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(buf);` | same | same (compile-verified, 0 warnings) | `R48\mscorlib.xml#L76583,#L76600`; `rt8 ref System.Security.Cryptography.cs#L1802,#L1809`; `RandomNumberGenerator.cs#L15,#L33` |
| 2a. Token file, owner-only DACL | `FileSecurity fs = new FileSecurity(); fs.SetOwner(sid); fs.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow)); fs.SetAccessRuleProtection(true, false);` | same | same | `R48\mscorlib.xml#L71625,#L72778,#L71852,#L71655,#L72758`; `rt8 ref FSAC#L53,#L108,#L60`; `rt8 ref SAC#L404,#L407` |
| 2b. Create the file with that ACL | `#if NETFRAMEWORK` `using (FileStream f = new FileStream(path, FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))` | `#else` `using (FileStream f = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fs))` `#endif` | **#if** (cross-use fails: negative build) | net48: `R48\mscorlib.xml#L33868`, `refsrc filestream.cs#L564-L568,#L845`; net8: `rt8 ref FSAC#L12`, `FileSystemAclExtensions.cs#L134,#L276-L300` |
| 3. Read file ACL back | `FileSecurity fs = new FileInfo(path).GetAccessControl();` then `fs.AreAccessRulesProtected`, `fs.GetAccessRules(true, true, typeof(SecurityIdentifier))` | same | same (compile-verified) | net48 `R48\mscorlib.xml#L33223`; net8 `rt8 ref FSAC#L16`, `FileSystemAclExtensions.cs#L35`; `rt8 ref SAC#L165,#L376`; `File.GetAccessControl` absent: `rt8 ref System.Runtime.cs#L9639` |
| 4a. Pipe, owner-only, N instances | `#if NETFRAMEWORK` `PipeSecurity ps = new PipeSecurity(); ps.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow)); ps.SetOwner(sid); ps.SetAccessRuleProtection(true, false); new NamedPipeServerStream(name, PipeDirection.InOut, n, PipeTransmissionMode.Byte, PipeOptions.None, 4096, 4096, ps);` | `#else` `NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, n, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly, 4096, 4096, null);` `#endif` | **#if** (net48 has no `CurrentUserOnly`/`NamedPipeServerStreamAcl`; net8 has no 8-arg ctor) | net48 `R48\System.Core.xml#L2586,#L2722,#L2767`; `refsrc Pipe.cs#L430,#L473,#L515,#L569`; net8 `rt8 ref IO.Pipes.AccessControl.cs#L15,#L40`; `NamedPipeServerStreamAcl.cs#L34-L47`; `NamedPipeServerStream.Windows.cs#L37-L39,#L102-L122,#L126` |
| 4b. Multi-instance rule | FIRST_PIPE_INSTANCE only when N==1 | same | same behaviour (source) | `refsrc Pipe.cs#L569`; `NamedPipeServerStream.Windows.cs#L126` |
| 5. Read pipe ACL back | `PipeSecurity ps = server.GetAccessControl();` | same | same (compile-verified) | net48 `R48\System.Core.xml#L2940`, `refsrc PipeStream.cs#L962`; net8 `rt8 ref IO.Pipes.AccessControl.cs#L73`, `PipesAclExtensions.cs#L7` |
| 6. Current-user SID | `SecurityIdentifier sid = WindowsIdentity.GetCurrent().User` (null-check) | same, type `SecurityIdentifier?` | same spelling; add `?? throw` (compile-verified) | `R48\mscorlib.xml#L84602`; `rt8 ref PrincipalWin#L259`; `WindowsIdentity.xml#L1845` |

Notes on the table:
- Row 2b is the only create-with-security call; there is no `SetAccessControl`-after-create step in either branch.
- Row 4a net8 uses `CurrentUserOnly` + `null` (the runtime builds the owner-only descriptor itself). Row 4a net48 and the explicit net8 alternative (`PipeOptions.None` + explicit `PipeSecurity` through `NamedPipeServerStreamAcl.Create`) are source-only for net8.
- Row 6: `User` is the recommended ACE trustee (see section 6). The runtime itself uses `Owner`.
- Row 4 needs a `#if NETFRAMEWORK` guard in the consumer (net48 is `NETFRAMEWORK`, net8 is not).

---

## Version notes

- **net48:** `File.GetAccessControl(string)` exists (`R48\mscorlib.xml#L32244`). `FileInfo.GetAccessControl()` exists as an instance method (`#L33223`). `FileStream(...FileSecurity)` exists (`#L33868`). `PipeOptions` has no `CurrentUserOnly` (`R48\System.Core.xml#L17800-L17806`). `NamedPipeServerStream(...PipeSecurity)` exists (`R48\System.Core.xml#L2586`). `PipeStream.GetAccessControl()` exists (`#L2940`). No `NamedPipeServerStreamAcl`, no `FileInfo.Create(...FileSecurity)` overload (compile-verified).
- **net8:** `File.GetAccessControl` absent (ref grep + compile error). `FileSystemAclExtensions.GetAccessControl(this FileInfo)` and `Create(this FileInfo, ..., FileSecurity?)` present. `NamedPipeServerStreamAcl.Create` present, with a `PipeSecurity?` parameter. `NamedPipeServerStream` has no `PipeSecurity` ctor. `PipeOptions.CurrentUserOnly` present (`0x20000000`). `WindowsIdentity.User`/`Owner` are `SecurityIdentifier?`. `RandomNumberGenerator.Create()` and `GetBytes(byte[])` are not obsolete on release/8.0.
- **Net48 vs net8 for `GetAccessRules`:** the same `CommonObjectSecurity.GetAccessRules(bool, bool, Type)` signature is on both TFMs. The net48 XML does not name the return type.

---

## Unverified / could not find

- **`AuthorizationRuleCollection` return type on net48** for `GetAccessRules`: `R48\mscorlib.xml#L70641` gives only the `<returns>` prose. Type taken from the net8 ref (`rt8 ref SAC#L165`). Not compile-checked on net48 with a typed local (the probe used `foreach (AuthorizationRule r in ...)`, which compiled on both).
- **`FileSystemRights.Delete` alone sufficing to delete a file under a protected DACL:** not verified. The sources give the bit values only. `FullControl` (includes Delete) is the safe choice for the owner.
- **`IsInherited` on the net48 `AuthorizationRule` property setter/getter semantics:** only the member names are quoted.
- **Net48 `FileSystemRights`/`PipeAccessRights` numeric values:** the net48 XML names the members but not the values. Values above are from net8 refs. Equality on net48 is UNVERIFIED by source.
- **net48 `[Obsolete]` on `RandomNumberGenerator.Create()` / `GetBytes(byte[])`:** the v4.8 XML has no attribute data. Only the 0-warning compile on net48 is evidence. Not checked in the binary. Tried: `R48\mscorlib.xml#L76583,#L76600`.
- **Second pipe instance with a different or absent security descriptor:** the CreateNamedPipe page (`nf-winbase-createnamedpipea.md#L145,#L389,#L403`) quotes the FIRST_PIPE_INSTANCE error and the "same type/access/instances/time-out" rule, but says nothing about `lpSecurityAttributes` on later instances. Not verified. Also not verified: whether the W-variant page says anything different (not fetched). Practical rule: create every instance of the same name with the same descriptor (the runtime does).
- **`WindowsIdentity.Owner` vs `User` equality for a non-elevated token:** no source states it. Docs quoted in section 6. Not verified.
- **Net8 explicit form `NamedPipeServerStreamAcl.Create(..., PipeOptions.None, ..., ps)`:** source-only (`NamedPipeServerStreamAcl.cs#L43-L47`, `NamedPipeServerStream.Windows.cs#L142`), not compile-tested.
- **net8 `FileSystemAclExtensions.CreateFileHandle` `#L276-L300` line numbers:** approximate (read from `sed` windows; the `fixed` line is `#L280`, `CreateFile` line `#L300`).
- **Net48 `FileStream` ctor line numbers in referencesource:** the file is the `main` branch of microsoft/referencesource. It may not match the shipped 4.8.x binary line for line. Behaviour (GetSecAttrs → SafeCreateFile) is taken from source, not from a 4.8 runtime test.
- **Runtime behaviour tests:** none run. No file or pipe was created; no ACL was read on a real file. The compile checks prove signatures only.
- **`System.IO.Pipes.AccessControl` on net48:** the namespace does not exist there; that is intended, since net48 uses `System.Core`.
- **Docs URLs not fetched for net48 `File.GetAccessControl` remarks**: only the summary (`R48\mscorlib.xml#L32244`) was read.
