# Windows and .NET traps (not Revit-specific)

Read when writing validators, PowerShell scripts, NUnit tests on net8 or JSON logs, or when something
"cannot happen".

- Anchor .NET regex validators with `\z`, not `$`. `$` matches before a trailing `\n`, so
  `^[...]{1,200}$` accepts `"Foo\n"`.
- PowerShell `-File`: a value starting with `-` is taken as the next parameter name; reject leading
  `-` in values. Variable names are case-insensitive (`$RevitPid` and `$revitPid` are one variable; a
  `[switch]$Clef` shadowed a `$clef` path). Under StrictMode, reading a missing PSCustomObject
  property throws; use `$o.PSObject.Properties['name']`.
- NUnit `[Timeout(ms)]` throws on net8 (`TargetFramework doesn't support timeout on tests`). Wrap a
  possibly hanging call in `Task.Run(...).Wait(TimeSpan)` and assert the result.
- `System.Text.Json`'s default encoder writes `<`, `>`, `&`, `+`, `'` and non-ASCII as `\uXXXX`, so
  greps miss them. Use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` for log and NDJSON files (not
  inside Revit on net48; see the JSON rule in [loading-and-dependencies.md](loading-and-dependencies.md)).
- `AssemblyName.GetAssemblyName(string)` reads an assembly's simple name without loading it; it
  opens and closes the file on net48 and uses MetadataReader on net8.
- Checklist when something "cannot happen": stale build artifacts (impossible casts, missing
  methods), culture (pass `CultureInfo.InvariantCulture` to `Parse`/`ToString`), CRLF, the
  case-insensitive filesystem, file locks and NTFS size lag, and timing bugs that vanish under a
  debugger. UNVERIFIED (checklist, not a measured case).
