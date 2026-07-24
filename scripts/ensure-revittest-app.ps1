# Makes the ricaun.RevitTest in-Revit listener load at every Revit 2024 startup.
#
# Why this exists: the RevitTest console installs the listener as an ephemeral
# ApplicationPlugins bundle at the START of every test run and DELETES it at the END,
# so a human-started Revit session normally has no listener and every test times out.
# Post-startup loading is impossible (the listener's OnStartup subscribes to events
# and creates ribbon UI, both restricted to real add-in startup), so this script installs a
# PERMANENT .addin manifest pointing at the repo-vendored listener DLL.
#
# THIS REPO'S DEPLOY MODEL: unlike a normal manifest-loaded add-in (e.g. FamilyDiff, which
# deploys the listener into %APPDATA%\...\Addins\2024\FamilyDiff\ and uses a RELATIVE Assembly
# path), RvtDevHarness has NO add-in folder under Addins\2024 - the shim is installed by
# install-shim and the sample is hot-loaded. So this script's manifest points at the vendored
# DLL by its ABSOLUTE repo path (tests\RvtDevHarness.Tests.Revit\vendor\...), which is checked
# into the repo and always present - no build/deploy step is needed to place the listener.
#
# SHARED-LISTENER RULE (fixed AddInId): the ricaun listener has a fixed AddInId. Other repos on
# this machine (FamilyDiff, PowerBuilder) install a manifest for the SAME AddInId, and TWO
# manifests with the same AddInId make Revit FAIL to load the add-in at startup. So this script
# first scans %APPDATA%\...\Addins\2024 for ANY existing manifest (any filename) that references
# this AddInId and points at a valid DLL of the matching version - if one exists it is treated as
# satisfied and RvtDevHarness's own manifest is NOT installed (and any stale RvtDevHarness-owned
# manifest is removed). RvtDevHarness installs its own manifest only when no valid manifest exists.
# All repos vendor the identical signed 1.11.1 DLL, so whichever manifest wins loads the same code.
#
# run-revit-tests.ps1 calls this in preflight and post-run; run it manually if the manifest or the
# vendored DLL path changed, BEFORE the human opens Revit.
param(
    [switch]$Quiet
)
$ErrorActionPreference = "Stop"

function Say([string]$msg) { if (-not $Quiet) { Write-Host $msg } }

$AddInId     = "65f304b3-8efb-464d-b08a-12cfd61a1986"   # ricaun.RevitTest.Application, fixed
$addinsDir   = Join-Path $env:APPDATA "Autodesk\Revit\Addins\2024"
New-Item -ItemType Directory -Force $addinsDir | Out-Null

# RvtDevHarness's own manifest name (distinct from FamilyDiff's so the two files never overwrite
# each other) and the repo-vendored listener DLL it points at (ABSOLUTE path - see header).
$ownManifest    = Join-Path $addinsDir "RvtDevHarness.ricaun.RevitTest.Application.addin"
$ownListenerDll = (Resolve-Path "$PSScriptRoot\..\tests\RvtDevHarness.Tests.Revit\vendor\ricaun.RevitTest.Application.dll" -ErrorAction SilentlyContinue)
if ($ownListenerDll) { $ownListenerDll = $ownListenerDll.Path }
else { $ownListenerDll = Join-Path $PSScriptRoot "..\tests\RvtDevHarness.Tests.Revit\vendor\ricaun.RevitTest.Application.dll" }

# Version pin: the listener must match the TestAdapter version the tests reference.
$csproj = Resolve-Path "$PSScriptRoot\..\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj"
if ((Get-Content $csproj -Raw) -notmatch 'ricaun\.RevitTest\.TestAdapter"\s+Version="([\d.]+)"') {
    Write-Error "Could not find ricaun.RevitTest.TestAdapter version in $csproj"
}
$adapterVersion = $Matches[1]

function Get-DllVersion([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    # Strip the 4th octet so "1.11.1.0" compares equal to the package "1.11.1".
    return [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -replace '\.\d+$', ''
}

# --- Scan existing manifests for the ricaun listener AddInId --------------------------
$existing = @()
foreach ($m in (Get-ChildItem $addinsDir -Filter *.addin -ErrorAction SilentlyContinue)) {
    try { [xml]$xml = Get-Content $m.FullName -Raw } catch { continue }
    if (-not $xml.RevitAddIns) { continue }
    foreach ($addin in @($xml.RevitAddIns.AddIn)) {
        $id = "$($addin.AddInId)".Trim().ToLower()
        if ($id -ne $AddInId) { continue }
        $asm = "$($addin.Assembly)".Trim()
        if ([string]::IsNullOrWhiteSpace($asm)) { continue }
        $dll = if ([System.IO.Path]::IsPathRooted($asm)) { $asm } else { Join-Path $addinsDir $asm }
        $ver = Get-DllVersion $dll
        $existing += [pscustomobject]@{
            Manifest = $m.FullName
            IsOurs   = ($m.FullName -ieq $ownManifest)
            Dll      = $dll
            Version  = $ver
            Valid    = ($ver -eq $adapterVersion)
        }
    }
}

$validExternal = @($existing | Where-Object { $_.Valid -and -not $_.IsOurs })
$validOwn      = @($existing | Where-Object { $_.Valid -and $_.IsOurs })

if ($validExternal.Count -gt 0) {
    # Another repo already provides a valid listener manifest. Do NOT add a second manifest
    # for the same AddInId; remove any stale RvtDevHarness-owned one so it can never collide.
    if (Test-Path $ownManifest) {
        Remove-Item $ownManifest -Force
        Say "Removed RvtDevHarness's own listener manifest - a valid external one exists (avoids duplicate AddInId)."
    }
    $src = $validExternal[0]
    Say "RevitTest listener already satisfied by existing manifest: $($src.Manifest) -> $($src.Dll) ($($src.Version))."
}
elseif ($validOwn.Count -gt 0) {
    # Our manifest is present and points at a valid DLL - nothing to do.
    Say "RevitTest listener $($validOwn[0].Version) ready (RvtDevHarness manifest + vendored DLL) - safe to start Revit."
}
else {
    # No valid manifest anywhere -> install RvtDevHarness's own, pointing at the vendored DLL by
    # absolute path. The DLL is checked into the repo, so it is always present.
    if (-not (Test-Path $ownListenerDll)) {
        Write-Error ("Vendored listener not found at $ownListenerDll. " +
            "It is committed under tests\RvtDevHarness.Tests.Revit\vendor\ - restore it from source control.")
    }
    $dllVersion = Get-DllVersion $ownListenerDll
    if ($dllVersion -ne $adapterVersion) {
        Write-Warning "Vendored listener is $dllVersion but RvtDevHarness.Tests.Revit.csproj pins TestAdapter $adapterVersion - see tests\RvtDevHarness.Tests.Revit\vendor\README.md to update the vendored DLL."
    }

    # Remove any broken/mismatched manifests for this AddInId first, so installing ours
    # never leaves two manifests loading the same AddInId at startup.
    foreach ($bad in $existing) {
        if (Test-Path $bad.Manifest) {
            Remove-Item $bad.Manifest -Force
            Say "Removed broken/mismatched listener manifest (DLL '$($bad.Dll)' v'$($bad.Version)'): $($bad.Manifest)"
        }
    }

    # Assembly is the ABSOLUTE path to the repo-vendored DLL (Revit accepts a rooted Assembly path).
    $manifestXml = @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>ricaun.RevitTest.Application</Name>
    <Assembly>$ownListenerDll</Assembly>
    <AddInId>$AddInId</AddInId>
    <FullClassName>ricaun.RevitTest.Application.Revit.App</FullClassName>
    <VendorId>ricaun</VendorId>
    <VendorDescription>ricaun</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
    Set-Content -Path $ownManifest -Value $manifestXml -Encoding UTF8
    Say "Installed RvtDevHarness RevitTest listener manifest: $ownManifest"
    Say "RevitTest listener $dllVersion ready (RvtDevHarness manifest + vendored DLL) - safe to start Revit."
}

# Clear ApplicationPlugins bundle leftovers (from a crashed/interrupted run) so Revit
# doesn't see the same AddInId twice at startup. The console reinstalls its bundle
# during every run and normally deletes it again; only touch this while Revit is closed.
$bundleDir = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\ricaun.RevitTest.Application.bundle"
if ((Test-Path $bundleDir) -and -not (Get-Process Revit -ErrorAction SilentlyContinue)) {
    try { Remove-Item $bundleDir -Recurse -Force; Say "Removed leftover listener bundle (console reinstalls it per run)." }
    catch { Write-Warning "Could not remove leftover bundle ${bundleDir}: $_" }
}

exit 0
