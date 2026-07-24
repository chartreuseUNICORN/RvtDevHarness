# Preflight VERIFIER for the RvtDevHarness shim in a consumer repo. It checks that the
# machine-wide shim for a given Revit version is deployed and its .addin manifest points at
# the deployed DLL - and does NOTHING ELSE. It never installs, redeploys, or edits anything.
#
# WHY READ-ONLY (do not "fix" this by making it install): the shim is a SINGLE machine-wide
# install per Revit version (%LOCALAPPDATA%\RvtDevHarness\shim\<V>\ + one fixed-AddInId manifest
# in %APPDATA%\...\Addins\<V>\), SHARED by every consumer repo on this machine. A running Revit
# session has that shim DLL loaded and locked. If a consumer-repo preflight silently redeployed
# it, it could (a) clobber a DLL another repo's live session holds, or (b) change the shim hash
# out from under a session, forcing a human restart nobody asked for. Installing the shim is the
# job of `rvtharness install-shim` (run once, from the harness repo, with Revit CLOSED) - never a
# per-repo preflight. This script's contract is: tell the truth about the current state and, when
# something is missing, print the exact human steps. It writes nothing.
#
# Exit codes: 0 = shim present and manifest consistent; 1 = missing or mismatched (message says
# what to do). Call this at the top of your own dev-loop scripts before `rvtharness run/reload-run`.
param(
    # Revit version to verify. Defaults to the repo's hotreload.json "revitVersion" when present.
    [string]$RevitVersion,
    [switch]$Quiet
)
$ErrorActionPreference = "Stop"

function Say([string]$msg)  { if (-not $Quiet) { Write-Host $msg } }
function Fail([string]$msg) { Write-Host $msg -ForegroundColor Yellow }

# --- Resolve the target Revit version -------------------------------------------------
# Default from this repo's hotreload.json (searched from the script dir upward) when -RevitVersion
# was not passed. Reading the config is the only file access here besides the two existence checks.
if ([string]::IsNullOrWhiteSpace($RevitVersion)) {
    $dir = $PSScriptRoot
    while ($dir -and -not (Test-Path (Join-Path $dir "hotreload.json"))) {
        $dir = Split-Path $dir -Parent
    }
    if ($dir) {
        try {
            $cfg = Get-Content (Join-Path $dir "hotreload.json") -Raw | ConvertFrom-Json
            if ($cfg.revitVersion) { $RevitVersion = "$($cfg.revitVersion)".Trim() }
        } catch {
            # A malformed hotreload.json is not this script's problem - `rvtharness config --validate`
            # reports that. Just fall through to the missing-version error below.
        }
    }
}

if ([string]::IsNullOrWhiteSpace($RevitVersion)) {
    Fail "No Revit version to verify. Pass -RevitVersion <V> (e.g. -RevitVersion 2024), or add a"
    Fail "'revitVersion' field to this repo's hotreload.json."
    exit 1
}

# --- The two things the shim install produces -----------------------------------------
$shimDll  = Join-Path $env:LOCALAPPDATA "RvtDevHarness\shim\$RevitVersion\RvtDevHarness.Shim.dll"
$manifest = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitVersion\RvtDevHarness.Shim.addin"

$installHint = @(
    "To install the shim for Revit ${RevitVersion} (do this from the HARNESS repo, ONCE):",
    "  1. Close Revit $RevitVersion.",
    "  2. Run:  rvtharness install-shim --revit-version $RevitVersion",
    "  3. Start Revit $RevitVersion and approve the security dialog once ('Always Load')."
)

# 1. Deployed DLL must exist.
if (-not (Test-Path $shimDll)) {
    Fail "MISSING shim DLL for Revit ${RevitVersion}: $shimDll"
    $installHint | ForEach-Object { Fail $_ }
    exit 1
}

# 2. Manifest must exist.
if (-not (Test-Path $manifest)) {
    Fail "MISSING shim manifest for Revit ${RevitVersion}: $manifest"
    Fail "(The shim DLL is deployed but Revit has no manifest to load it from.)"
    $installHint | ForEach-Object { Fail $_ }
    exit 1
}

# 3. Manifest's <Assembly> must point at the deployed DLL (an install-shim writes an absolute path).
try {
    [xml]$xml = Get-Content $manifest -Raw
} catch {
    Fail "UNREADABLE manifest ${manifest}: $_"
    $installHint | ForEach-Object { Fail $_ }
    exit 1
}

$assembly = $null
foreach ($addin in @($xml.RevitAddIns.AddIn)) {
    if ("$($addin.FullClassName)".Trim() -eq "RvtDevHarness.Shim.ShimApp") {
        $assembly = "$($addin.Assembly)".Trim()
        break
    }
}

if ([string]::IsNullOrWhiteSpace($assembly)) {
    Fail "Manifest $manifest has no RvtDevHarness.Shim.ShimApp <AddIn>/<Assembly> entry."
    $installHint | ForEach-Object { Fail $_ }
    exit 1
}

# Compare canonicalized full paths so trailing separators / casing differences don't false-alarm.
$manifestTarget = if ([System.IO.Path]::IsPathRooted($assembly)) {
    [System.IO.Path]::GetFullPath($assembly)
} else {
    # A relative Assembly path is resolved against the Addins\<V> folder, per Revit's manifest rules.
    [System.IO.Path]::GetFullPath((Join-Path (Split-Path $manifest -Parent) $assembly))
}
$expected = [System.IO.Path]::GetFullPath($shimDll)

if (-not $manifestTarget.Equals($expected, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "MISMATCH: manifest for Revit $RevitVersion points at a different DLL than the deployed shim."
    Fail "  manifest <Assembly>: $manifestTarget"
    Fail "  deployed shim DLL:   $expected"
    Fail "Re-install the shim so the manifest and deployed DLL agree:"
    $installHint | ForEach-Object { Fail $_ }
    exit 1
}

Say "OK: RvtDevHarness shim for Revit $RevitVersion is installed ($expected) and its manifest matches."
exit 0
