#requires -Version 5.1
<#
.SYNOPSIS
    Runs the RvtDevHarness unit test suite and writes TRX results under logs\dev\testresults.
#>

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$testProject = Join-Path $repoRoot 'tests\RvtDevHarness.Tests.Unit'
$resultsDir = Join-Path $repoRoot 'logs\dev\testresults'

dotnet test $testProject -c Debug --logger "trx;LogFileName=unit-latest.trx" --results-directory $resultsDir
$exitCode = $LASTEXITCODE

$trxPath = Join-Path $resultsDir 'unit-latest.trx'
Write-Host "TRX results: $trxPath"

exit $exitCode
