#requires -Version 5.1
<#
.SYNOPSIS
    Runs the RvtDevHarness unit test suite and writes TRX results under logs\dev\testresults.
#>

param(
    [string]$filter,
    [string]$project
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$testProject = if ($project) { Join-Path $repoRoot $project } else { Join-Path $repoRoot 'tests\RvtDevHarness.Tests.Unit' }
$resultsDir = Join-Path $repoRoot 'logs\dev\testresults'

$testArgs = @($testProject, '-c', 'Debug', '--logger', 'trx;LogFileName=unit-latest.trx', '--results-directory', $resultsDir)
if ($filter) { $testArgs += @('--filter', $filter) }
dotnet test @testArgs
$exitCode = $LASTEXITCODE

$trxPath = Join-Path $resultsDir 'unit-latest.trx'
Write-Host "TRX results: $trxPath"

exit $exitCode
