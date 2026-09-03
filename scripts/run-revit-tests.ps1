param(
    [string]$Filter = "",                # NUnit test filter, e.g. "FullyQualifiedName~HotLoad"
    [string]$Project = "$PSScriptRoot\..\tests\RvtDevHarness.Tests.Revit\RvtDevHarness.Tests.Revit.csproj",
    [switch]$AllowColdStart,             # let the RevitTest console launch Revit itself (default: human owns Revit startup)
    [int]$TimeoutMinutes = 0             # override the adapter's 10-min timeout (0 = adapter default)
)
$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path "$PSScriptRoot\.."
$LogDir = Join-Path $RepoRoot "logs\dev"
New-Item -ItemType Directory -Force $LogDir | Out-Null

$ExpectedTestCount = 6   # DogfoodTests: Hello / StaticState / Throw / Canary / ShimCoexistence(pipe) / ShimCoexistence(http ping)

# Kill a zombie Revit (running but not responding) before launching a run against it
$revit = Get-Process Revit -ErrorAction SilentlyContinue
if ($revit -and -not $revit.Responding) {
    Write-Warning "Revit is running but not responding - killing PID $($revit.Id)"
    Stop-Process -Id $revit.Id -Force
    Start-Sleep -Seconds 3
    $revit = $null
}

# --- Preflight: fail fast instead of burning the 10-minute RevitTest timeout ---
# The in-Revit test listener (ricaun.RevitTest.Application) only exists in sessions that started
# while its manifest/bundle was on disk; the console deletes its bundle after every run.
$revitProcs = @(Get-Process Revit -ErrorAction SilentlyContinue)
if ($revitProcs.Count -eq 0) {
    & "$PSScriptRoot\ensure-revittest-app.ps1"
    if (-not $AllowColdStart) {
        Write-Host "No Revit is running. The RevitTest listener manifest is installed - ask the HUMAN to start"
        Write-Host "Revit 2024, approve the security dialog(s), then rerun this script. (Or pass -AllowColdStart"
        Write-Host "to let the RevitTest console launch Revit itself.)"
        exit 2
    }
} else {
    # A session with the listener loaded exposes a named pipe "ricaun.Revit.<pid>"
    $attached = $revitProcs | Where-Object { [System.IO.File]::Exists("\\.\pipe\ricaun.Revit.$($_.Id)") }
    if (-not $attached) {
        & "$PSScriptRoot\ensure-revittest-app.ps1"
        Write-Host "Revit is running (PID $($revitProcs.Id -join ',')) WITHOUT the RevitTest listener - every test"
        Write-Host "would fail at the timeout. The manifest has been reinstalled: ask the HUMAN to close and reopen"
        Write-Host "Revit, approve the security dialog(s), then rerun this script."
        exit 3
    }
}

# Timestamp marker for log filtering (ISO 8601 UTC, matches CLEF @t)
(Get-Date).ToUniversalTime().ToString("o") | Set-Content (Join-Path $LogDir "last-revit-run-start.txt")

# Build the sample impl the dogfood tests hot-load (Revit 2024 / net48), then the test project.
# SkipAddinDeploy keeps test-loop builds from overwriting DLLs the open Revit session holds locked
# (every deploy mechanism in these csprojs must honor the flag; neither project deploys today, but
# passing it keeps the contract if one is ever added).
dotnet build "$RepoRoot\samples\RvtDevHarness.SampleAddin\RvtDevHarness.SampleAddin.csproj" -c "Debug R24" -p:SkipAddinDeploy=true
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet build $Project -c Debug -p:SkipAddinDeploy=true
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($TimeoutMinutes -gt 0) { $env:RICAUN_REVITTEST_TESTADAPTER_NUNIT_TIMEOUT = $TimeoutMinutes }

$testArgs = @("test", $Project, "--no-build", "-c", "Debug",
              "--logger", "trx;LogFileName=revit-latest.trx",
              "--results-directory", (Join-Path $LogDir "testresults"))
if ($Filter) { $testArgs += @("--filter", $Filter) }
dotnet @testArgs
$exit = $LASTEXITCODE

# Exit-code hardening: `dotnet test` has been observed returning 0 with Failed>0 in the TRX. The TRX
# counters are authoritative - cross-check them, but only when the TRX was written by THIS run.
$trxPath = Join-Path $LogDir "testresults\revit-latest.trx"
$runStart = [DateTime]::Parse((Get-Content (Join-Path $LogDir "last-revit-run-start.txt")), $null,
    [System.Globalization.DateTimeStyles]::RoundtripKind)
if (Test-Path $trxPath) {
    $trxItem = Get-Item $trxPath
    if ($trxItem.LastWriteTimeUtc -ge $runStart.ToUniversalTime()) {
        [xml]$trx = Get-Content $trxPath
        $counters = $trx.TestRun.ResultSummary.Counters
        $total   = [int]$counters.total
        $passed  = [int]$counters.passed
        $failed  = [int]$counters.failed
        $outcome = $trx.TestRun.ResultSummary.outcome
        if (($failed -gt 0 -or $outcome -eq "Failed") -and $exit -eq 0) {
            Write-Warning "dotnet test exited 0 but the TRX reports failed=$failed outcome=$outcome - forcing exit 1"
            $exit = 1
        }
        # TRX-total sanity (skill rule): a "N passed" with a silently vanished test is a FAIL.
        Write-Host "TRX totals: total=$total passed=$passed failed=$failed (expected total=$ExpectedTestCount)"
        if ($total -ne $ExpectedTestCount) {
            Write-Warning "TRX total=$total does not match the expected $ExpectedTestCount dogfood tests - a fixture may have vanished mid-run. Check the Revit journal."
            if ($exit -eq 0) { $exit = 1 }
        }
    }
} else {
    Write-Warning "No TRX at $trxPath - the run did not produce results (Revit crash or listener never answered)."
    if ($exit -eq 0) { $exit = 1 }
}

if ($exit -ne 0) {
    $journalDir = "$env:LOCALAPPDATA\Autodesk\Revit\Autodesk Revit 2024\Journals"
    $journal = Get-ChildItem $journalDir -Filter "journal*.txt" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($journal) { Write-Host "Newest Revit journal (check last ~50 lines if Revit crashed): $($journal.FullName)" }
}

# Self-heal: the console just deleted its bundle from ApplicationPlugins; re-run ensure so the NEXT
# human-started Revit session loads the test listener. Wait briefly for the console to finish its
# cleanup so it can't delete our reinstall.
try {
    $console = Get-Process "ricaun.RevitTest.Console" -ErrorAction SilentlyContinue
    if ($console) { $console | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
    & "$PSScriptRoot\ensure-revittest-app.ps1" -Quiet
} catch {
    Write-Warning "Post-run listener self-heal failed (run scripts/ensure-revittest-app.ps1 before next Revit start): $_"
}
exit $exit
