#requires -Version 5.1
<#
.SYNOPSIS
    Builds the Shim, Core and SampleAddin projects for every supported Revit year and enforces the
    shim's zero-dependency bin allow-list.

.DESCRIPTION
    For each project (Shim, Core, Sample) and each year (2023..2027) this runs
    `dotnet build <csproj> -c "Debug R<yy>" -p:SkipAddinDeploy=true`.

    A project whose csproj <Configurations> list does not declare "Debug R<yy>" is recorded as SKIPPED
    (SampleAddin R23/R27 arrive with WP-MV.3); SKIPPED never fails the run.

    After every successful Shim build the Shim bin folder
    (src\RvtDevHarness.Shim\bin\<config>\<tfm>\) is listed recursively and compared, case-insensitively,
    against the allow-list below. Any other file is an ALLOWLIST-FAIL ("ALLOW-LIST VIOLATION: <path>"):
    the shim must stay zero-dependency (Revit API + RvtDevHarness.Protocol only), so a new Revit year
    must not smuggle a runtime copy of Revit API / AdWindows / Serilog / System.* into bin. The check is
    read-only: the script never deletes, never cleans and writes nothing beyond what `dotnet build` does.
    Core is NOT allow-listed (its extra files are hot-load payload).

    Summary: `n built` counts OK rows; `f failed` counts FAILED plus ALLOWLIST-FAIL rows.

.PARAMETER Years
    Revit years to build, each in 2023..2027. Default: all five. Accepts an array or a single
    comma-separated string (`pwsh -File ... -Years 2023,2027` delivers one string, so it is split here).

.PARAMETER Projects
    Subset of Shim, Core, Sample. Default: all three.

.NOTES
    Exit codes: 0 = no FAILED and no ALLOWLIST-FAIL; 1 = at least one of those; 2 = bad argument.
#>

param(
    [string[]]$Years = @('2023', '2024', '2025', '2026', '2027'),
    [string[]]$Projects = @('Shim', 'Core', 'Sample')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')

$projectCsproj = [ordered]@{
    'Shim'   = 'src\RvtDevHarness.Shim\RvtDevHarness.Shim.csproj'
    'Core'   = 'src\RvtDevHarness.Core\RvtDevHarness.Core.csproj'
    'Sample' = 'samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj'
}

$yearTfm = @{
    2023 = 'net48'
    2024 = 'net48'
    2025 = 'net8.0-windows'
    2026 = 'net8.0-windows'
    2027 = 'net10.0-windows'
}

# Shim bin allow-list (lower-cased file names at the bin root; anything else is a violation).
$shimAllowList = @(
    'rvtdevharness.shim.dll',
    'rvtdevharness.shim.pdb',
    'rvtdevharness.shim.addin',
    'rvtdevharness.shim.deps.json',
    'rvtdevharness.protocol.dll',
    'rvtdevharness.protocol.pdb',
    'rvtdevharness.protocol.deps.json'
)

# ---- argument validation (exit 2) ----
$yearList = @()
foreach ($y in $Years) {
    foreach ($part in ([string]$y -split '[,;\s]+')) {
        if ($part -eq '') { continue }
        $parsed = 0
        if (-not [int]::TryParse($part, [ref]$parsed) -or -not $yearTfm.ContainsKey($parsed)) {
            Write-Host "ERROR: year '$part' is not supported; use 2023..2027."
            exit 2
        }
        if ($yearList -notcontains $parsed) { $yearList += $parsed }
    }
}
$projectList = @()
foreach ($p in $Projects) {
    foreach ($part in ([string]$p -split '[,;\s]+')) {
        if ($part -eq '') { continue }
        $match = @($projectCsproj.Keys | Where-Object { $_ -ieq $part })
        if ($match.Count -eq 0) {
            Write-Host "ERROR: project '$part' is not supported; use Shim, Core or Sample."
            exit 2
        }
        if ($projectList -notcontains $match[0]) { $projectList += $match[0] }
    }
}
if ($yearList.Count -eq 0 -or $projectList.Count -eq 0) {
    Write-Host 'ERROR: -Years and -Projects must each name at least one value.'
    exit 2
}

$results = @()

foreach ($project in $projectList) {
    $csproj = Join-Path $repoRoot $projectCsproj[$project]
    $csprojText = [System.IO.File]::ReadAllText($csproj)
    $declared = @()
    if ($csprojText -match '<Configurations>([^<]*)</Configurations>') {
        $declared = @($Matches[1] -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
    }

    foreach ($year in $yearList) {
        $yy = $year % 100
        $config = "Debug R$yy"

        if ($declared -notcontains $config) {
            Write-Host "NOTE: $project does not declare `"$config`" (SampleAddin R23/R27 arrive with WP-MV.3)"
            $results += [pscustomobject]@{ Project = $project; Config = $config; Result = 'SKIPPED' }
            continue
        }

        Write-Host "=== dotnet build $project -c `"$config`" ==="
        dotnet build $csproj -c $config -p:SkipAddinDeploy=true
        if ($LASTEXITCODE -ne 0) {
            Write-Host "FAILED: $project $config (dotnet build exit $LASTEXITCODE)"
            $results += [pscustomobject]@{ Project = $project; Config = $config; Result = 'FAILED' }
            continue
        }

        $result = 'OK'
        if ($project -eq 'Shim') {
            $binDir = Join-Path $repoRoot ("src\RvtDevHarness.Shim\bin\{0}\{1}" -f $config, $yearTfm[$year])
            if (-not (Test-Path -LiteralPath $binDir)) {
                Write-Host "FAILED: shim bin folder missing: $binDir"
                $result = 'FAILED'
            }
            else {
                $binFull = (Resolve-Path -LiteralPath $binDir).Path.TrimEnd('\') + '\'
                # -Force: hidden/system files are deployed by install-shim too (Directory.EnumerateFiles).
                $files = @(Get-ChildItem -LiteralPath $binDir -Recurse -File -Force)
                $relPaths = @($files | ForEach-Object { $_.FullName.Substring($binFull.Length) })
                if (@($relPaths | Where-Object { $_ -ieq 'RvtDevHarness.Shim.dll' }).Count -eq 0) {
                    Write-Host "FAILED: RvtDevHarness.Shim.dll missing from $binDir"
                    $result = 'FAILED'
                }
                else {
                    foreach ($rel in $relPaths) {
                        if ($shimAllowList -notcontains $rel.ToLowerInvariant()) {
                            Write-Host "ALLOW-LIST VIOLATION: $rel"
                            $result = 'ALLOWLIST-FAIL'
                        }
                    }
                }
            }
        }
        $results += [pscustomobject]@{ Project = $project; Config = $config; Result = $result }
    }
}

# ---- summary ----
Write-Host ''
Write-Host ('{0,-8} {1,-10} {2}' -f 'Project', 'Config', 'Result')
Write-Host ('{0,-8} {1,-10} {2}' -f '-------', '------', '------')
foreach ($r in $results) {
    Write-Host ('{0,-8} {1,-10} {2}' -f $r.Project, $r.Config, $r.Result)
}

$built = @($results | Where-Object { $_.Result -eq 'OK' }).Count
$skipped = @($results | Where-Object { $_.Result -eq 'SKIPPED' }).Count
$failed = @($results | Where-Object { $_.Result -eq 'FAILED' -or $_.Result -eq 'ALLOWLIST-FAIL' }).Count
Write-Host ''
Write-Host "build-matrix: $built built, $skipped skipped, $failed failed"

if ($failed -gt 0) { exit 1 }
exit 0
