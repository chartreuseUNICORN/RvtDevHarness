# Vendored ricaun.RevitTest.Application listener

`ricaun.RevitTest.Application.dll` is the in-Revit test listener from ricaun.RevitTest
**1.11.1** (the net48 build serving Revit 2021-2024). It is Authenticode-signed by ricaun.

**Provenance:** copied byte-for-byte from FamilyDiff's vendored copy
(`FamilyDiff\FamilyDiff\ReferenceFiles\RevitTest\ricaun.RevitTest.Application.dll`),
which was itself extracted from the `ricaun_RevitTest_Application_bundle` resource embedded
in `ricaun.RevitTest.Console.exe` (the console the TestAdapter downloads per run). File
version `1.11.1.0`.

**Why vendored:** the TestAdapter's own copy is an ephemeral `%APPDATA%\...\ApplicationPlugins`
bundle that the console DELETES after every run, so a human-started Revit would have no
listener and every test would time out. Loading it after startup is impossible (its
`OnStartup` subscribes to Idling/ApplicationInitialized and builds ribbon UI, all restricted
to real add-in startup). Instead `scripts\ensure-revittest-app.ps1` installs a permanent
`.addin` manifest in `%APPDATA%\Autodesk\Revit\Addins\2024\` pointing at THIS DLL by its
absolute repo path, so Revit loads the listener natively at every startup.

**Version pin:** this DLL's version MUST equal the `ricaun.RevitTest.TestAdapter` version in
`..\RvtDevHarness.Tests.Revit.csproj` (currently 1.11.1). `scripts\ensure-revittest-app.ps1`
parses the csproj and warns on mismatch. When bumping the adapter: run one test run to refresh
the adapter cache, re-extract the DLL from the cached console exe under
`%LOCALAPPDATA%\Temp\ricaun.RevitTest.TestAdapter\`, and replace this file.

**Shared-listener note (fixed AddInId):** the ricaun listener has a fixed AddInId
`65f304b3-8efb-464d-b08a-12cfd61a1986`. Other repos on this machine (FamilyDiff, PowerBuilder)
install a manifest for the SAME AddInId, and two manifests for one AddInId make Revit fail to
load the add-in at startup. `scripts\ensure-revittest-app.ps1` therefore stands down when it
finds any other valid manifest for this AddInId (all point at the identical signed 1.11.1 DLL),
and only installs its own when none exists. See that script's header for the full arbitration.
