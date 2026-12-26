#requires -Version 5.1
<#
.SYNOPSIS
    Runs the RvtDevHarness unit test suite and writes TRX results under logs\dev\testresults.

.PARAMETER Net10
    Runs the same net8.0 test build on the .NET 10 runtime (needs .NET 10 installed). Revit 2025.5 and
    2026.5 host our net8.0 builds on .NET 10, so run this as well when a change touches a loader, a
    transport or serialization.
#>

param(
    [string]$filter,
    [string]$project,
    [switch]$Net10
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$testProject = if ($project) { Join-Path $repoRoot $project } else { Join-Path $repoRoot 'tests\RvtDevHarness.Tests.Unit' }
$resultsDir = Join-Path $repoRoot 'logs\dev\testresults'

$trxName = if ($Net10) { 'unit-latest-net10.trx' } else { 'unit-latest.trx' }
$testArgs = @($testProject, '-c', 'Debug', '--logger', "trx;LogFileName=$trxName", '--results-directory', $resultsDir)
if ($Net10) {
    if (-not (dotnet --list-runtimes | Select-String -Quiet '^Microsoft\.NETCore\.App 10\.')) {
        Write-Host 'ERROR: -Net10 needs the .NET 10 runtime, which is not installed.'
        exit 2
    }
    $testArgs += @('-e', 'DOTNET_ROLL_FORWARD=LatestMajor')
}
if ($filter) { $testArgs += @('--filter', $filter) }
dotnet test @testArgs
$exitCode = $LASTEXITCODE

$trxPath = Join-Path $resultsDir $trxName
Write-Host "TRX results: $trxPath"

exit $exitCode
