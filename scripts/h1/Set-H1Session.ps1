#Requires -Version 7.3
<#
.SYNOPSIS
    H1 live-verification session variables and helpers (docs\h1-verification-guide.md, section 4).

.DESCRIPTION
    Dot-source this script once per Revit session, from any directory:

        . C:\path\to\RvtDevHarness\scripts\h1\Set-H1Session.ps1            # exactly one Revit running
        . C:\path\to\RvtDevHarness\scripts\h1\Set-H1Session.ps1 -RevitPid 1234
        . C:\path\to\RvtDevHarness\scripts\h1\Set-H1Session.ps1 -NoSession  # paths and helpers only (Step 0)

    It reads the session stamp (%LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json) and the owner-only token file
    (sessions\<pid>.token) of ONE running Revit into variables. It never prints the token, never sets the
    RVTHARNESS_TOKEN environment variable and never writes a file.

    Variables set in the caller's scope:
        $repo, $rvtExe, $sessionDir, $logDir, $log, $clef, $auditDir, $revitPid, $revitVersion,
        $stampPath, $tokPath, $httpPort, $mcpPort, $tok
    Functions:
        rvtharness          the CLI built in Step 0, run from the repo root (hotreload.json is found from there)
        Update-H1McpPort    re-reads mcpPort from the stamp (it is 0 until the ribbon "MCP Server" is ON)
        Set-H1LogMark       remembers the current end of shim.log and shim.clef
        Find-Log            searches shim.log (or -Clef) for this Revit session's lines
        Test-H1TokenIn      counts exact occurrences of the token in files; prints paths and line numbers only
        Get-H1Journal       the newest Revit journal file for this session's Revit version
#>
param(
    [int]$RevitPid = 0,
    [switch]$NoSession
)

if ($MyInvocation.InvocationName -ne '.') {
    Write-Warning 'Dot-source this script (". path\Set-H1Session.ps1"), otherwise the variables are lost when it returns.'
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$rvtExe = Join-Path $repo 'src\RvtDevHarness.Cli\bin\Debug\net8.0\rvtharness.exe'
$sessionDir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\sessions'
$logDir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\logs'
$log = Join-Path $logDir 'shim.log'
$clef = Join-Path $logDir 'shim.clef'
$auditDir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\audit'

function rvtharness {
    # Runs the CLI built in Step 0 from the repo root and passes every argument through unchanged.
    if (-not (Test-Path -LiteralPath $rvtExe)) {
        Write-Warning "CLI not built: $rvtExe (Step 0, build the CLI)."
        $global:LASTEXITCODE = 1
        return
    }
    Push-Location -LiteralPath $repo
    try { & $rvtExe @args } finally { Pop-Location }
}

function Update-H1McpPort {
    # Re-reads mcpPort from this session's stamp. Run it after toggling the ribbon "MCP Server" button.
    if (-not $stampPath -or -not (Test-Path -LiteralPath $stampPath)) {
        Write-Warning 'No session stamp loaded.'
        return
    }
    $s = Get-Content -LiteralPath $stampPath -Raw | ConvertFrom-Json
    Set-Variable -Name mcpPort -Value ([int]$s.mcpPort) -Scope 1
    "mcpPort = $($s.mcpPort)"
}

function Set-H1LogMark {
    # Remembers how many lines shim.log and shim.clef have now; Find-Log -SinceMark then reads only newer lines.
    $global:H1LogMark = if (Test-Path -LiteralPath $log) { @(Get-Content -LiteralPath $log).Count } else { 0 }
    $global:H1ClefMark = if (Test-Path -LiteralPath $clef) { @(Get-Content -LiteralPath $clef).Count } else { 0 }
    "log mark set: shim.log line $global:H1LogMark, shim.clef line $global:H1ClefMark"
}

function Find-Log {
    # Lines of shim.log (default) or shim.clef (-Clef) that match -Pattern (a regex; -SimpleMatch for plain text).
    # Only this Revit session's lines unless -AllSessions; only lines after Set-H1LogMark with -SinceMark.
    param(
        [Parameter(Mandatory, Position = 0)][string]$Pattern,
        [switch]$Clef,
        [switch]$SimpleMatch,
        [switch]$AllSessions,
        [switch]$SinceMark,
        [int]$Last = 0
    )
    $path = if ($Clef) { Join-Path $logDir 'shim.clef' } else { $log }
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Warning "No log file: $path"
        return
    }
    $lines = Get-Content -LiteralPath $path
    if ($SinceMark) {
        $skip = if ($Clef) { [int]$global:H1ClefMark } else { [int]$global:H1LogMark }
        $lines = $lines | Select-Object -Skip $skip
    }
    if (-not $AllSessions -and $revitPid) {
        $lines = if ($Clef) {
            $lines | Where-Object { $_ -match ('"Session":\s*' + $revitPid + '\b') }
        } else {
            $lines | Where-Object { $_.Contains("(S$revitPid/") }
        }
    }
    $hits = if ($SimpleMatch) { $lines | Where-Object { $_.Contains($Pattern) } } else { $lines | Where-Object { $_ -match $Pattern } }
    if ($Last -gt 0) { $hits | Select-Object -Last $Last } else { $hits }
}

function Test-H1TokenIn {
    # Counts exact occurrences of the session token in the given files. Never prints a matching line.
    param([Parameter(Mandatory, Position = 0)][string[]]$Path)
    if (-not $tok) {
        Write-Warning 'No token loaded in $tok; nothing to compare.'
        return
    }
    $hits = @(Select-String -Path $Path -SimpleMatch -Pattern $tok -ErrorAction SilentlyContinue)
    "token occurrences: $($hits.Count)"
    $hits | ForEach-Object { "  $($_.Path):$($_.LineNumber)" }
}

function Get-H1Journal {
    # The newest Revit journal for this session's Revit version (default 2024).
    $v = if ($revitVersion) { $revitVersion } else { '2024' }
    $dir = Join-Path $env:LOCALAPPDATA "Autodesk\Revit\Autodesk Revit $v\Journals"
    Get-ChildItem -LiteralPath $dir -Filter 'journal*.txt' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
}

$requestedRevitPid = $RevitPid
$revitPid = 0
$revitVersion = ''
$stampPath = ''
$tokPath = ''
$httpPort = 0
$mcpPort = 0
$tok = $null

if ($NoSession) {
    "H1 paths and helpers loaded (no session). repo=$repo"
    "CLI: $rvtExe (exists: $(Test-Path -LiteralPath $rvtExe))"
    return
}

if ($requestedRevitPid -le 0) {
    $procs = @(Get-Process -Name Revit -ErrorAction SilentlyContinue)
    if ($procs.Count -ne 1) {
        Write-Warning "Found $($procs.Count) Revit processes. Pass -RevitPid (ids: $($procs.Id -join ', '))."
        return
    }
    $RevitPid = $procs[0].Id
} else {
    $RevitPid = $requestedRevitPid
}

$revitPid = $RevitPid
$stampPath = Join-Path $sessionDir "$revitPid.json"
$tokPath = Join-Path $sessionDir "$revitPid.token"

if (Test-Path -LiteralPath $stampPath) {
    $stamp = Get-Content -LiteralPath $stampPath -Raw | ConvertFrom-Json
    $revitVersion = [string]$stamp.revitVersion
    $httpPort = [int]$stamp.httpPort
    $mcpPort = [int]$stamp.mcpPort
} else {
    Write-Warning "No session stamp at $stampPath (is the shim loaded?)."
}

if (Test-Path -LiteralPath $tokPath) {
    $tok = [System.IO.File]::ReadAllText($tokPath)
    if ($tok -cnotmatch '^[0-9a-f]{64}$') {
        $tok = $null
        Write-Warning 'The token file is not 64 lower-case hex characters; $tok left empty.'
    }
} else {
    Write-Warning "No token file at $tokPath; `$tok left empty."
}

"revitPid=$revitPid  revitVersion=$revitVersion  httpPort=$httpPort  mcpPort=$mcpPort"
"token: $(if ($tok) { 'loaded (64 lower-case hex characters, not shown)' } else { 'NOT loaded' })"
"log=$log"
