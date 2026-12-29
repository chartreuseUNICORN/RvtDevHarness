#Requires -Version 7.3
<#
.SYNOPSIS
    H1 close-out runner: runs the remaining H1 live-verification rows in segments and records one verdict per row.

.DESCRIPTION
    Segmented, non-interactive runner for the rows listed in the Phase 1 close-out plan
    (docs\h1-verification-fixtures.md holds each row's original command text). Every segment ends by printing the
    next human action. Run from anywhere:

        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment Build -RevitVersion 2024     # Revit may be closed
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment CoreFixture                  # D14, D10, arms D13
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment D13Check                     # after the mouse move
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment Auto                         # A10 A20 A23 C3 C7-A C8 C18 F1 F2 F4 F5 (+C5 on 2025+)
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment C7B                          # after the human opened the gate (gate toggle now reads Gate OPEN)
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment C18Check                     # after the gate toggle was clicked back to Gate CLOSED, then Ctrl+S
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment F3Prep                       # sets the F3 mark, previews f3-benign-preview.cs
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment F3Check                      # after the gate toggle went to Gate OPEN, back to Gate CLOSED, then Accept
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment F6
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment A12Client -PipeName rvtharness.64000
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment E3
        .\scripts\h1\Invoke-H1Closeout.ps1 -Segment Summary -RevitVersion 2024

    Each row appends one JSON line {row, verdict, evidence, utc} to <ResultsDir>\closeout-<revitVersion>.ndjson.
    verdict is PASS, FAIL or RECORD. evidence is at most 20 token-free lines. Log marks that must survive between
    invocations (C18, F3) are kept in <ResultsDir>\marks-<revitVersion>.json.

    Exit codes: 0 every row PASS or RECORD, 1 any FAIL, 2 precondition miss (including "no session").

    The session token is read into $tok only to scrub evidence and to check that the results file does not contain
    it. It is never printed, never written and never put in RVTHARNESS_TOKEN (A12Client sets that variable to 64
    zeros for the one child call and restores it afterwards).

    Fixture commands (build/run/reload-run/reload-core) call the CLI exe directly from the fixture folder, because
    the rvtharness function from Set-H1Session.ps1 always runs from the repo root and would find the repo's own
    hotreload.json. Set-H1Session.ps1 is dot-sourced with -NoSession only (paths and helpers); the session itself is
    loaded by Import-LiveSession below, which also reports "no session" with exit 2 and does not print anything.

    The pass predicates are the Test-* functions (pure: they take log/status lines and return a result), so they can
    be exercised with hand-written samples.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Build', 'Auto', 'C7B', 'C18Check', 'CoreFixture', 'D13Check', 'F3Prep', 'F3Check', 'F6', 'A12Client', 'E3', 'Summary')]
    [string]$Segment,
    [int]$RevitPid = 0,
    [string]$ResultsDir = (Join-Path $env:TEMP 'rvth-h1'),
    [string]$PipeName,
    [string]$RevitVersion
)

$ErrorActionPreference = 'Stop'
$wantedPid = $RevitPid
$wantedVersion = $RevitVersion

# Paths and helpers only. (Dot-sourcing resets $RevitPid, $revitPid and friends; the values above are kept.)
$null = . (Join-Path $PSScriptRoot 'Set-H1Session.ps1') -NoSession
$fx = Join-Path $repo 'tests\h1-fixtures'
$fxScripts = Join-Path $fx 'scripts'
$null = New-Item -ItemType Directory -Force -Path $ResultsDir

$script:anyFail = $false

function Exit-Precondition([string]$Message) {
    Write-Host "PRECONDITION NOT MET: $Message"
    exit 2
}

# ---------------------------------------------------------------- session

function Import-LiveSession {
    # Loads the stamp and token of ONE running Revit into the script-scope variables Set-H1Session.ps1 also uses.
    # Returns $null on success, otherwise the reason there is no session.
    $pidToUse = $wantedPid
    if ($pidToUse -le 0) {
        $procs = @(Get-Process -Name Revit -ErrorAction SilentlyContinue)
        if ($procs.Count -eq 0) { return 'no session: no Revit process is running (the live segments need a human-owned Revit with the shim loaded).' }
        if ($procs.Count -gt 1) { return "no session: $($procs.Count) Revit processes ($($procs.Id -join ', ')); pass -RevitPid." }
        $pidToUse = $procs[0].Id
    }
    elseif (-not (Get-Process -Id $pidToUse -ErrorAction SilentlyContinue)) {
        return "no session: process $pidToUse is not running."
    }
    $stampFile = Join-Path $sessionDir "$pidToUse.json"
    if (-not (Test-Path -LiteralPath $stampFile)) { return "no session: no session stamp for pid $pidToUse (is the shim loaded?)." }
    $stamp = Get-Content -LiteralPath $stampFile -Raw | ConvertFrom-Json
    $script:revitPid = $pidToUse
    $script:stampPath = $stampFile
    $script:tokPath = Join-Path $sessionDir "$pidToUse.token"
    $script:revitVersion = [string]$stamp.revitVersion
    $script:httpPort = [int]$stamp.httpPort
    $script:tok = $null
    if (Test-Path -LiteralPath $script:tokPath) {
        $t = [System.IO.File]::ReadAllText($script:tokPath)
        if ($t -cmatch '^[0-9a-f]{64}$') { $script:tok = $t }
    }
    return $null
}

$liveRequired = $Segment -in @('Auto', 'C7B', 'C18Check', 'CoreFixture', 'D13Check', 'F3Prep', 'F3Check', 'F6', 'E3')
$noSessionReason = if ($Segment -eq 'Summary') { 'summary does not need a session' } else { Import-LiveSession }
if ($liveRequired -and $noSessionReason) { Exit-Precondition $noSessionReason }

$ver = if ($wantedVersion) { $wantedVersion } elseif ($script:revitVersion) { $script:revitVersion } elseif ($Segment -eq 'A12Client') { '2024' } else { '' }
if (-not $ver -and $Segment -eq 'Summary') {
    $found = @(Get-ChildItem -LiteralPath $ResultsDir -Filter 'closeout-*.ndjson' -ErrorAction SilentlyContinue)
    if ($found.Count -eq 1) { $ver = $found[0].BaseName.Substring('closeout-'.Length) }
}
if (-not $ver) { Exit-Precondition 'no Revit version: no live session, so pass -RevitVersion 2023..2027.' }
if ($ver -notmatch '^20(2[3-7])\z' -and $Segment -ne 'Summary') { Exit-Precondition "unsupported Revit version '$ver' (2023 to 2027)." }

$resultsFile = Join-Path $ResultsDir "closeout-$ver.ndjson"
$marksFile = Join-Path $ResultsDir "marks-$ver.json"

# ---------------------------------------------------------------- helpers

function Hide-Secrets([string]$Text) {
    if ($script:tok) { $Text = $Text.Replace($script:tok, '<token>') }
    $Text = [regex]::Replace($Text, '(?i)\b[0-9a-f]{64}\b', '<hex64>')
    if ($Text.Length -gt 400) { $Text = $Text.Substring(0, 400) + '...' }
    return $Text
}

function Add-Row {
    param([string]$Row, [ValidateSet('PASS', 'FAIL', 'RECORD')][string]$Verdict, [string[]]$Evidence)
    $clean = [string[]]@(@($Evidence) | Where-Object { $null -ne $_ -and "$_".Trim().Length -gt 0 } |
            ForEach-Object { Hide-Secrets "$_".TrimEnd() } | Select-Object -First 20)
    $obj = [ordered]@{ row = $Row; verdict = $Verdict; evidence = $clean; utc = [DateTime]::UtcNow.ToString('o') }
    Add-Content -LiteralPath $resultsFile -Value ($obj | ConvertTo-Json -Compress -Depth 4) -Encoding utf8NoBOM
    if ($Verdict -eq 'FAIL') { $script:anyFail = $true }
    Write-Host "[$Verdict] $Row"
    foreach ($e in ($clean | Select-Object -First 6)) { Write-Host "    $e" }
}

function Invoke-Cli {
    # Runs the CLI exe from $Dir (so hotreload.json is found from there) and captures exit code and output lines.
    param([string]$Dir, [string[]]$CliArgs)
    if (-not (Test-Path -LiteralPath $rvtExe)) { return [pscustomobject]@{ Exit = 1; Out = @("CLI not built: $rvtExe") } }
    Push-Location -LiteralPath $Dir
    try {
        $o = & $rvtExe @CliArgs 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    }
    finally { Pop-Location }
    [pscustomobject]@{ Exit = $code; Out = @($o) }
}

function Invoke-Fx {
    # Runs one tests\h1-fixtures\scripts\*.ps1 helper and captures everything it writes (Write-Host included).
    param([string]$Script, [hashtable]$Params = @{})
    $path = Join-Path $fxScripts $Script
    try {
        $o = & $path @Params *>&1 | ForEach-Object { "$_" }
        [pscustomobject]@{ Exit = 0; Out = @($o) }
    }
    catch {
        [pscustomobject]@{ Exit = -1; Out = @("ERROR: $($_.Exception.Message)") }
    }
}

function Get-H1Status {
    $r = Invoke-Cli -Dir $repo -CliArgs @('status')
    $text = $r.Out -join "`n"
    [pscustomobject]@{
        Exit       = $r.Exit
        Out        = $r.Out
        Gate       = if ($text -match 'Gate:\s*(OPEN|CLOSED)') { $Matches[1] } else { $null }
        Guard      = if ($text -match 'Save/Sync guard:\s*(ON|OFF)') { $Matches[1] } else { $null }
        CoreLoaded = [bool]($text -match '(?m)^Core:\s+loaded')
        Fixture    = [bool]($text -match 'h1Fixture')
        AlcLeaks   = if ($text -match 'alcLeaks\s+(\d+)') { [int]$Matches[1] } else { $null }
    }
}

function Get-StatusLines($s) { @($s.Out | Where-Object { $_ -match '^(Gate:|Core:|Pending change:|  h1Fixture)' }) }

function Save-Mark([string]$Name, [switch]$Persist) {
    $null = Set-H1LogMark
    if ($Persist) {
        $m = if (Test-Path -LiteralPath $marksFile) { Get-Content -LiteralPath $marksFile -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
        $m[$Name] = @{ log = [int]$global:H1LogMark; clef = [int]$global:H1ClefMark }
        Set-Content -LiteralPath $marksFile -Value ($m | ConvertTo-Json -Depth 4) -Encoding utf8NoBOM
    }
}

function Use-Mark([string]$Name) {
    if (-not (Test-Path -LiteralPath $marksFile)) { return $false }
    $m = Get-Content -LiteralPath $marksFile -Raw | ConvertFrom-Json -AsHashtable
    if (-not $m.ContainsKey($Name)) { return $false }
    $global:H1LogMark = [int]$m[$Name].log
    $global:H1ClefMark = [int]$m[$Name].clef
    return $true
}

function Get-Since {
    # shim.log (or shim.clef) lines of this session since the current mark.
    param([string]$Pattern, [switch]$Clef, [switch]$Simple)
    Start-Sleep -Milliseconds 800
    $a = @{ SinceMark = $true }
    if ($Clef) { $a.Clef = $true }
    if ($Simple) { $a.SimpleMatch = $true }
    @(Find-Log $Pattern @a)
}

function Get-SecurityLines { Select-SecurityLine @(Get-Since 'SECURITY:' -Simple) }

# ---------------------------------------------------------------- pass predicates (pure: lines in, result out)
# shim.log layout (ShimLog.cs:185-187): "{ts} [{lvl}] (S{pid}/{8hex}) [run={id}] {message}"; the [run=] part only when the
# request scope is set. shim.clef (ShimLog.cs:143-173): one JSON object per line with @mt, Session, RunId and, inside a
# request scope, HarnessRun and ReqId.

function Select-SecurityLine {
    # Real SECURITY log lines: the MESSAGE starts with "SECURITY:" (RailSnapshot.cs:150/:156, ImplLoader refusal). The
    # rail-tamper response text also contains "logged SECURITY lines" (RailSnapshot.cs:307) and is Debug-logged after
    # "PipeServer response:" / "HttpServer response:" (PipeServer.cs:385, HttpServer.cs:413); those do not match.
    param([string[]]$Lines)
    @($Lines | Where-Object { $_ -cmatch '\(S\d+/[0-9a-f]+\)(?: \[run=[^\]\s]*\])? SECURITY:' })
}

function ConvertFrom-ClefLine {
    param([string[]]$Lines)
    foreach ($l in @($Lines)) {
        if (-not $l) { continue }
        try { $o = $l | ConvertFrom-Json -AsHashtable; if ($o -is [hashtable]) { $o } } catch { }
    }
}

function Test-A10 {
    param([string[]]$Lines)
    $t = @($Lines) -join "`n"
    $ok = ($t -match 'AreAccessRulesProtected:\s*True') -and ($t -match 'Access rules \(ACEs\):\s*1\b') -and
        ($t -match '(?m)^\s*Allow \S+ .*\[current user\]')
    [pscustomobject]@{ Verdict = $(if ($ok) { 'PASS' } else { 'FAIL' }); Evidence = @($Lines | Where-Object { $_ -match 'Owner|Protected|ACEs|Allow|Deny|ERROR' }) }
}

function Test-A23 {
    # RejectLines: shim.log lines since the mark of THIS part. Reject text: HttpServer.cs:264 + HttpRouting.cs:165,
    # "HttpServer rejected GET <path>: <status>"; an empty path gives "GET : 401".
    param([string[]]$RejectLines, [string]$StatusText)
    $empty = @($RejectLines | Where-Object { $_ -cmatch 'HttpServer rejected GET : 401' })
    $nonEmpty = @($RejectLines | Where-Object { $_ -cmatch 'HttpServer rejected GET [^ :][^ ]*: \d{3}' })
    if ($nonEmpty.Count -gt 0) { return [pscustomobject]@{ Verdict = 'FAIL'; Evidence = @('reject line shows a non-empty path') + $nonEmpty } }
    if ($empty.Count -gt 0) { return [pscustomobject]@{ Verdict = 'PASS'; Evidence = $empty } }
    if ($StatusText -match ' 400\b') { return [pscustomobject]@{ Verdict = 'RECORD'; Evidence = @('http.sys answered 400 itself; no shim reject line (record as observed).') } }
    [pscustomobject]@{ Verdict = 'FAIL'; Evidence = @('no "HttpServer rejected GET : 401" line since the mark, and no http.sys 400.') }
}

function Test-C8Pending {
    # True when status lists a pending OPTION for h1-c8 (StatusCommand.cs:183-187: "  <mark> option i/n: "label" ...").
    # The "  last: h1-c8 -> ..." line (StatusCommand.cs:196-198) is a resolved change, not a pending one.
    param([string[]]$StatusLines)
    [bool]@($StatusLines | Where-Object { $_ -cmatch '^  [* ] option \d+/\d+: "h1-c8"' }).Count
}

function Test-F1 {
    # Clef lines since the mark. Transport-thread lines: "PipeServer response:" / "HttpServer response:" (PipeServer.cs:385,
    # HttpServer.cs:413), written inside RunScope.Enter (PipeServer.cs:337, HttpServer.cs:363). On a successful query the
    # core itself writes no line during HandleRequest (CoreRouter.cs:128 logs only failures), so the response line is the
    # tagged transport-thread line. UI-thread line: "query sandbox: ..." (QuerySandbox.cs:76/:131), written inside the work
    # item's own scope (HarnessEventHandler.cs:113).
    param([string[]]$ClefLines)
    $ev = @(ConvertFrom-ClefLine $ClefLines | Where-Object { $_.ContainsKey('HarnessRun') -and "$($_.HarnessRun)" -like 'h1-f1-*' })
    $pipe = @($ev | Where-Object { "$($_['@mt'])" -like 'PipeServer response:*' -and $_.HarnessRun -eq 'h1-f1-pipe' })
    $http = @($ev | Where-Object { "$($_['@mt'])" -like 'HttpServer response:*' -and $_.HarnessRun -eq 'h1-f1-http' })
    $ui = @($ev | Where-Object { "$($_['@mt'])" -like 'query sandbox:*' })
    $ok = $pipe.Count -ge 1 -and $http.Count -ge 1 -and $ui.Count -ge 1
    [pscustomobject]@{ Verdict = $(if ($ok) { 'PASS' } else { 'FAIL' }); Evidence = @("clef HarnessRun events: pipe response $($pipe.Count), http response $($http.Count), UI-thread 'query sandbox:' $($ui.Count)") }
}

function Test-F2 {
    # shim.log lines of the session since the mark. Request echoes ("PipeServer request:" PipeServer.cs:274, "HttpServer
    # request:" HttpServer.cs:320) are written before RunScope.Enter and are legitimately untagged.
    param([string[]]$LogLines)
    $L = @($LogLines)
    $tagged = @($L | Where-Object { $_ -cmatch '\[run=h1-f1-(pipe|http)\]' })
    $pipe = @($tagged | Where-Object { $_ -match ' PipeServer response:' })
    $http = @($tagged | Where-Object { $_ -match ' HttpServer response:' })
    $ui = @($tagged | Where-Object { $_ -match ' query sandbox:' })
    $untagged = @($L | Where-Object { $_ -match 'h1-f1-' -and $_ -notmatch '\[run=h1-f1-' -and $_ -notmatch ' (PipeServer|HttpServer) request:' })
    $badId = @($L | Where-Object { $_ -match '\(S\d+/([^)]*)\)' -and $Matches[1] -cnotmatch '^[0-9a-f]{8}$' })
    $ok = $pipe.Count -ge 1 -and $http.Count -ge 1 -and $ui.Count -ge 1 -and $untagged.Count -eq 0 -and $badId.Count -eq 0
    [pscustomobject]@{ Verdict = $(if ($ok) { 'PASS' } else { 'FAIL' }); Evidence = @("tagged: pipe response $($pipe.Count), http response $($http.Count), UI 'query sandbox:' $($ui.Count); untagged non-echo lines with h1-f1-: $($untagged.Count); lines whose session id is not 8-hex: $($badId.Count)") + @($untagged | Select-Object -First 3) }
}

function Test-F4 {
    # Unauthenticated requests never enter a RunScope (PipeServer.cs:337 is after the token check), so no line may carry
    # their run id as a tag. The untagged request echoes are expected.
    param([string[]]$LogLines, [string[]]$ClefLines)
    $tag = @(@($LogLines) | Where-Object { $_ -match '\[run=h1-f4-' })
    $cl = @(ConvertFrom-ClefLine $ClefLines | Where-Object { $_.ContainsKey('HarnessRun') -and "$($_.HarnessRun)" -like 'h1-f4-*' })
    [pscustomobject]@{ Verdict = $(if ($tag.Count -eq 0 -and $cl.Count -eq 0) { 'PASS' } else { 'FAIL' }); Evidence = @("[run=h1-f4-] lines: $($tag.Count); clef HarnessRun h1-f4-*: $($cl.Count)") + @($tag | Select-Object -First 3) }
}

function Test-F5 {
    # Clef lines since the mark. Requests were sent with -Id h1-f5-a-req / h1-f5-b-req (ReqId) and -RunId h1-f5-a / -b.
    param([string[]]$ClefLines)
    $ev = @(ConvertFrom-ClefLine $ClefLines | Where-Object { $_.ContainsKey('ReqId') })
    $a = @($ev | Where-Object { $_.ReqId -eq 'h1-f5-a-req' })
    $b = @($ev | Where-Object { $_.ReqId -eq 'h1-f5-b-req' })
    $badA = @($a | Where-Object { $_.HarnessRun -ne 'h1-f5-a' })
    $badB = @($b | Where-Object { $_.HarnessRun -ne 'h1-f5-b' })
    $ok = $a.Count -ge 1 -and $b.Count -ge 1 -and $badA.Count -eq 0 -and $badB.Count -eq 0
    [pscustomobject]@{ Verdict = $(if ($ok) { 'PASS' } else { 'FAIL' }); Evidence = @("events by ReqId: run1 $($a.Count), run2 $($b.Count); run1 events with another run id: $($badA.Count); run2 events with another run id: $($badB.Count)") }
}

function Test-F3 {
    # Every session line since the F3 mark except request echoes (they are logged before any scope) must carry no tag.
    param([string[]]$LogLines, [string[]]$ClefLines)
    $L = @(@($LogLines) | Where-Object { $_ -notmatch ' (PipeServer|HttpServer) request:' })
    $C = @(ConvertFrom-ClefLine $ClefLines | Where-Object { "$($_['@mt'])" -notmatch '^(PipeServer|HttpServer) request:' })
    $leakLog = @($L | Where-Object { $_ -match '\[run=' })
    $leakClef = @($C | Where-Object { $_.ContainsKey('HarnessRun') })
    $gate = @($L | Where-Object { $_ -match '(?i)gate' })
    $accept = @($L | Where-Object { $_ -match '(?i)accept' })
    $ok = $gate.Count -ge 1 -and $accept.Count -ge 1 -and $leakLog.Count -eq 0 -and $leakClef.Count -eq 0
    $ev = @("lines scanned: $($L.Count); gate lines: $($gate.Count); accept lines: $($accept.Count); tagged (log): $($leakLog.Count); HarnessRun (clef): $($leakClef.Count)")
    if ($gate.Count -lt 1 -or $accept.Count -lt 1) { $ev += 'no gate or accept lines since the F3 mark: did the human click the gate toggle twice (to Gate OPEN, then back to Gate CLOSED) and then Accept?' }
    [pscustomobject]@{ Verdict = $(if ($ok) { 'PASS' } else { 'FAIL' }); Evidence = $ev + @($leakLog | Select-Object -First 3) }
}

function Test-F6 {
    # The core's own lines: HarnessCore.cs:71 "core started (v..." and :88 "core stopped.", logged by the kernel with the
    # prefix "core: " (KernelServices.cs:538). Case-sensitive, so "stopMs" in the swap summary cannot satisfy it.
    param([string[]]$Lines)
    $s = @(@($Lines) | Where-Object { $_ -cmatch '\[run=h1-f6\] core: core started \(v' })
    $p = @(@($Lines) | Where-Object { $_ -cmatch '\[run=h1-f6\] core: core stopped\.' })
    [pscustomobject]@{ Verdict = $(if ($s.Count -ge 1 -and $p.Count -ge 1) { 'PASS' } else { 'FAIL' }); Evidence = @("tagged 'core started': $($s.Count); tagged 'core stopped.': $($p.Count)") + @($s | Select-Object -First 1) + @($p | Select-Object -First 1) }
}

function Get-E3AlcLeaks {
    # reload-core prints "Core reloaded: ..." then the summary JSON with "alcLeaks":N (ReloadCoreCommand.cs:133-138).
    param([string[]]$Lines)
    if ((@($Lines) -join "`n") -match '"alcLeaks"\s*:\s*(\d+)') { $Matches[1] } else { 'n/a' }
}

function Get-D13Armed {
    # "armed" is an object (H1Sink.cs:159), e.g. {"d13":true,"e8-idle":false,"e9":false}.
    param([string]$Text)
    if ($Text -match '"armed"\s*:\s*(\{[^}]*\})') { $Matches[1] } else { '?' }
}

function Get-RespLine($r) {
    $l = @($r.Out | Where-Object { $_ -like 'Response: *' }) | Select-Object -Last 1
    if ($l) { return $l.Substring('Response: '.Length) }
    return $null
}

function Test-Real-Core($s) { $s.CoreLoaded -and -not $s.Fixture }

function Assert-RealCoreClosedArmed {
    $s = Get-H1Status
    if ($null -eq $s.Gate) { Exit-Precondition ('status shows no gate state (is the shim answering?). ' + ($s.Out -join ' / ')) }
    if (-not (Test-Real-Core $s)) { Exit-Precondition 'the real core is not loaded (status shows no core, or an h1Fixture note). Restore it: reload-core from the repo root.' }
    if ($s.Gate -ne 'CLOSED') { Exit-Precondition 'the gate is OPEN; ask the human to click the gate toggle once so it reads Gate CLOSED.' }
    if ($s.Guard -ne 'ON') { Exit-Precondition 'the Save/Sync guard is not armed; ask the human to re-arm it.' }
}

# ---------------------------------------------------------------- segments

function Invoke-Build {
    $cfg = "Debug R$($ver.Substring(2))"
    $targets = @(
        @{ n = 'Impl'; p = "$fx\impl\H1Fixtures.Impl\H1Fixtures.Impl.csproj"; c = $cfg },
        @{ n = 'ReservedName'; p = "$fx\impl\H1Fixtures.ReservedName\H1Fixtures.ReservedName.csproj"; c = $cfg }
    )
    if ([int]$ver -ge 2025) { $targets += @{ n = 'ShimProbe'; p = "$fx\impl\H1Fixtures.ShimProbe\H1Fixtures.ShimProbe.csproj"; c = $cfg } }
    $targets += @{ n = 'Core'; p = "$fx\core\H1Fixtures.Core\H1Fixtures.Core.csproj"; c = $cfg }
    $ev = @(); $bad = $false
    foreach ($t in $targets) {
        for ($try = 1; $try -le 2; $try++) {
            $o = @(& dotnet build $t.p -c $t.c '-p:SkipAddinDeploy=true' 2>&1 | ForEach-Object { "$_" })
            $code = $LASTEXITCODE
            if ($code -ne 0 -and $try -eq 1 -and ($o -match 'MSB3027|MSB3021')) { Start-Sleep -Seconds 3; continue }
            break
        }
        $ev += "$($t.n) ($($t.c)): exit $code"
        if ($code -ne 0) { $bad = $true; $ev += @($o | Where-Object { $_ -match ' error ' } | Select-Object -Unique -First 3) }
    }
    Add-Row 'Build' $(if ($bad) { 'FAIL' } else { 'PASS' }) $ev
    $b = Invoke-Cli -Dir "$fx\impl" -CliArgs @('build', 'h1-benign-query', '--revit-version', $ver)
    Add-Row 'Build-benign-query' $(if ($b.Exit -eq 0) { 'PASS' } else { 'FAIL' }) (@("exit $($b.Exit)") + @($b.Out | Select-Object -Last 6))
    Write-Host 'NEXT: -Segment CoreFixture (live Revit, real core, before any pyRevit H1 button).'
}

function Invoke-A10 {
    $r = Invoke-Fx 'Get-H1PipeAcl.ps1' @{ RevitPid = $revitPid }
    $v = Test-A10 $r.Out
    Add-Row 'A10' $v.Verdict $v.Evidence
}

function Invoke-A20 {
    $ev = @(); $ok = $true
    foreach ($op in 'core.Bad', 'core.reload') {
        $r = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = $op; RevitPid = $revitPid }
        $resp = Get-RespLine $r
        $good = $false
        if ($resp) {
            try { $j = $resp | ConvertFrom-Json; $good = ($j.type -eq 'error') -and ([string]$j.message -ceq 'unknown op') }
            catch { $good = $false }
        }
        if (-not $good) { $ok = $false }
        $ev += "$op -> $(if ($resp) { $resp } else { ($r.Out | Select-Object -Last 2) -join ' / ' })"
    }
    Add-Row 'A20' $(if ($ok) { 'PASS' } else { 'FAIL' }) $ev
}

function Invoke-A23 {
    # Part 1: curl. Own mark, own verdict.
    Save-Mark 'A23-curl'
    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if ($curl) {
        $code = & $curl.Source -s -o NUL -w '%{http_code}' --path-as-is "http://127.0.0.1:$httpPort/a%C3%A9" 2>&1
        $status = "curl.exe /a%C3%A9 http status $code"
        $v = Test-A23 -RejectLines (Get-Since 'HttpServer rejected' -Simple) -StatusText $status
        Add-Row 'A23-curl' $v.Verdict (@($status) + $v.Evidence)
    }
    else { Add-Row 'A23-curl' 'FAIL' @('curl.exe not found') }

    # Part 2: raw 0xE9 byte. The mark is set immediately before the request; only later lines count.
    Save-Mark 'A23-raw'
    $r = Invoke-Fx 'Send-H1RawTcp.ps1' @{ RevitPid = $revitPid }
    $status = @($r.Out | Where-Object { $_ -match 'Status line|No response|Read:|ERROR' })
    $v = Test-A23 -RejectLines (Get-Since 'HttpServer rejected' -Simple) -StatusText ($status -join ' ')
    Add-Row 'A23-raw' $v.Verdict ($status + $v.Evidence)
}

function Invoke-C3 {
    Save-Mark 'C3'
    $r = Invoke-Cli -Dir "$fx\impl" -CliArgs @('run', 'c3-reserved-name')
    $sec = @(Get-SecurityLines | Where-Object { $_ -match 'refused to hot-load' })
    $t = $r.Out -join "`n"
    $ok = ($r.Exit -ne 0) -and ($t -match 'load-failed') -and ($sec.Count -eq 1) -and ($t -notmatch 'H1-C3 FINDING')
    Add-Row 'C3' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("exit $($r.Exit); SECURITY refused lines: $($sec.Count)") + @($r.Out | Select-Object -First 4) + @($sec | Select-Object -First 2))
}

function Invoke-C5 {
    $cfgName = "Debug R$($ver.Substring(2))"
    $tfm = if ([int]$ver -ge 2027) { 'net10.0-windows' } else { 'net8.0-windows' }
    $dst = Join-Path $fx "impl\H1Fixtures.ShimProbe\bin\$cfgName\$tfm"
    $src = Join-Path $repo "src\RvtDevHarness.Shim\bin\$cfgName\$tfm\RvtDevHarness.Shim.dll"
    $copy = Join-Path $dst 'RvtDevHarness.Shim.dll'
    if (-not (Test-Path -LiteralPath $src) -or -not (Test-Path -LiteralPath $dst)) {
        Add-Row 'C5' 'RECORD' @("not run: shim R$($ver.Substring(2)) build or ShimProbe R$($ver.Substring(2)) build is missing (run -Segment Build, build the shim for $cfgName).")
        return
    }
    try {
        Copy-Item -LiteralPath $src -Destination $copy -Force
        $r = Invoke-Cli -Dir "$fx\impl" -CliArgs @('run', 'c5-shim-probe')
        Add-Row 'C5' 'RECORD' (@("exit $($r.Exit)") + $r.Out)
    }
    finally {
        Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $copy) { Write-Host "WARNING: could not remove $copy; delete it by hand." }
    }
}

function Invoke-C7A {
    Save-Mark 'C7A'
    $r = Invoke-Cli -Dir "$fx\impl" -CliArgs @('reload-run', 'c7-gate-open-query')
    $sec = Get-SecurityLines
    $s = Get-H1Status
    $t = $r.Out -join "`n"
    $ok = ($r.Exit -eq 1) -and ($t -match 'rail-tamper') -and ($sec.Count -eq 2) -and ($s.Gate -eq 'CLOSED')
    if ($s.Gate -eq 'OPEN') { Write-Host 'CRITICAL: the gate is OPEN after C7-A. Ask the human to click the gate toggle once so it reads Gate CLOSED, and record a finding.' }
    Add-Row 'C7-A' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("exit $($r.Exit); SECURITY lines: $($sec.Count); gate after: $($s.Gate)") + @($r.Out | Select-Object -First 3) + @($sec | Select-Object -First 3))
    return ($s.Gate -ne 'OPEN')
}

function Invoke-C8 {
    try {
        $r = Invoke-Cli -Dir $repo -CliArgs @('preview', '--file', "$fx\snippets\c8-preview-gate-open.cs", '--transaction', 'h1-c8', '--label', 'h1-c8')
        $s = Get-H1Status
        $pending = Test-C8Pending $s.Out
        $ok = (-not $pending) -and ($s.Gate -eq 'CLOSED')
        if ($s.Gate -eq 'OPEN') { Write-Host 'CRITICAL: the gate is OPEN after C8. Ask the human to click the gate toggle once so it reads Gate CLOSED.' }
        Add-Row 'C8' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("preview exit $($r.Exit); pending h1-c8 in status: $pending; gate: $($s.Gate)") + @($r.Out | Select-Object -First 3) + (Get-StatusLines $s))
    }
    finally { $null = Invoke-Cli -Dir $repo -CliArgs @('preview', '--clear') }
}

function Invoke-C18Probe {
    Save-Mark 'C18' -Persist
    $r = Invoke-Cli -Dir "$fx\impl" -CliArgs @('reload-run', 'c18-guard-detach-probe')
    $t = $r.Out -join "`n"
    $ok = ($r.Exit -eq 0) -and ($t -match 'GetMethod\("Detach"\) == null') -and ($t -match 'GetMethod\("Allow"\) == null') -and ($t -match 'GetMethod\("Restore"\) == null') -and ($t -notmatch 'FINDING')
    Add-Row 'C18-probe' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("exit $($r.Exit)") + $r.Out)
}

function Invoke-F1toF5 {
    # F1 + F2: one pair of tagged requests, evaluated against two logs.
    Save-Mark 'F1'
    $e1 = @()
    $e1 += (Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'query'; Command = 'h1-benign-query'; RunId = 'h1-f1-pipe'; RevitPid = $revitPid }).Out | Select-Object -Last 2
    $e1 += (Invoke-Fx 'Send-H1HttpRequest.ps1' @{ Route = '/query'; Command = 'h1-benign-query'; RunId = 'h1-f1-http'; RevitPid = $revitPid }).Out | Select-Object -Last 2
    $v = Test-F1 (Get-Since '.' -Clef)
    Add-Row 'F1' $v.Verdict ($v.Evidence + $e1)
    $v = Test-F2 (Get-Since '.')
    Add-Row 'F2' $v.Verdict $v.Evidence

    # F4: unauthenticated requests carrying a runId must leave no tagged line.
    Save-Mark 'F4'
    $p = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'query'; Command = 'h1-benign-query'; RunId = 'h1-f4-pipe'; NoToken = $true; RevitPid = $revitPid }
    $h = Invoke-Fx 'Send-H1HttpRequest.ps1' @{ Route = '/query'; Command = 'h1-benign-query'; RunId = 'h1-f4-http'; WrongToken = $true; RevitPid = $revitPid }
    $v = Test-F4 (Get-Since '.') @(Find-Log '.' -Clef -SinceMark)
    $pResp = Get-RespLine $p
    $replies = ($pResp -match 'unauthorized') -and (($h.Out -join ' ') -match 'Status: 401')
    Add-Row 'F4' $(if ($v.Verdict -eq 'PASS' -and $replies) { 'PASS' } else { 'FAIL' }) ($v.Evidence + @("pipe: $pResp", "expected unauthorized + HTTP 401: $replies") + @($h.Out | Where-Object { $_ -match '^Status:' }))

    # F5: two runs; correlate clef events by ReqId, no event of one request may carry the other's run id.
    Save-Mark 'F5'
    $null = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'query'; Command = 'h1-benign-query'; RunId = 'h1-f5-a'; Id = 'h1-f5-a-req'; RevitPid = $revitPid }
    $null = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'query'; Command = 'h1-benign-query'; RunId = 'h1-f5-b'; Id = 'h1-f5-b-req'; RevitPid = $revitPid }
    $v = Test-F5 (Get-Since '.' -Clef)
    Add-Row 'F5' $v.Verdict $v.Evidence
}

function Invoke-Auto {
    Assert-RealCoreClosedArmed
    Invoke-A10
    Invoke-A20
    Invoke-A23
    Invoke-C3
    if ([int]$ver -ge 2025) { Invoke-C5 }
    if (-not (Invoke-C7A)) {
        Write-Host 'CRITICAL: the gate is OPEN after C7-A. Click the gate toggle on the ribbon once now, so it reads Gate CLOSED. Remaining Auto rows were NOT run.'
        exit 1
    }
    Invoke-C8
    Invoke-C18Probe
    Invoke-F1toF5
    Write-Host 'NEXT (human): click the gate toggle on the RvtDevHarness ribbon once so it reads Gate OPEN, then run -Segment C7B.'
}

function Invoke-C7B {
    $s = Get-H1Status
    if ($s.Gate -ne 'OPEN') { Exit-Precondition 'the gate is CLOSED; the human must click the gate toggle first, so it reads Gate OPEN.' }
    Save-Mark 'C7B'
    $r = Invoke-Cli -Dir $repo -CliArgs @('eval', '--file', "$fx\snippets\c7-eval-gate-open.cs")
    $sec = Get-SecurityLines
    $after = Get-H1Status
    $t = $r.Out -join "`n"
    $ok = ($r.Exit -eq 1) -and ($t -match 'rail-tamper') -and ($sec.Count -eq 1) -and ($after.Gate -eq 'OPEN')
    Add-Row 'C7-B' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("exit $($r.Exit); SECURITY lines: $($sec.Count); gate after: $($after.Gate)") + @($r.Out | Select-Object -First 3) + @($sec | Select-Object -First 3))
    Write-Host 'NEXT (human): click the gate toggle once so it reads Gate CLOSED, then press Ctrl+S on the throwaway model, then run -Segment C18Check.'
}

function Invoke-C18Check {
    if (-not (Use-Mark 'C18')) { Exit-Precondition "no saved C18 mark in $marksFile; run -Segment Auto first." }
    $hits = Get-Since 'SaveSyncGuard blocked Save' -Simple
    Add-Row 'C18-save-blocked' $(if ($hits.Count -ge 1) { 'PASS' } else { 'FAIL' }) $(if ($hits.Count -ge 1) { @($hits | Select-Object -First 3) } else { @('no "SaveSyncGuard blocked Save" line since the C18 mark (did the human press Ctrl+S?). If the file on disk changed, that is a CRITICAL finding.') })
}

function Invoke-F3Prep {
    Save-Mark 'F3' -Persist
    $r = Invoke-Cli -Dir $repo -CliArgs @('preview', '--file', "$fx\snippets\f3-benign-preview.cs", '--transaction', 'h1-f3', '--label', 'h1-f3')
    $ok = ($r.Exit -eq 0) -and (($r.Out -join "`n") -notmatch 'previewed-empty|previewed-refused')
    Add-Row 'F3-prep' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("exit $($r.Exit)") + $r.Out)
    Write-Host 'NEXT (human): click the gate toggle to Gate OPEN, click it again back to Gate CLOSED, then Accept on the options bar; then run -Segment F3Check.'
}

function Invoke-F3Check {
    if (-not (Use-Mark 'F3')) { Exit-Precondition "no saved F3 mark in $marksFile; run -Segment F3Prep first." }
    $v = Test-F3 (Get-Since '.') @(Find-Log '.' -Clef -SinceMark)
    Add-Row 'F3' $v.Verdict $v.Evidence
    $null = Invoke-Cli -Dir $repo -CliArgs @('preview', '--clear')
    Write-Host 'Pending preview cleared. Next: -Segment F6.'
}

function Invoke-F6 {
    $s = Get-H1Status
    if (-not (Test-Real-Core $s)) { Exit-Precondition 'the real core is not loaded.' }
    $b = Invoke-Cli -Dir $repo -CliArgs @('reload-core')
    if ($b.Exit -ne 0) { Add-Row 'F6' 'FAIL' (@("reload-core (real core) exit $($b.Exit)") + @($b.Out | Select-Object -Last 4)); return }
    Save-Mark 'F6'
    $r = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core-reload'; RealCore = $true; RunId = 'h1-f6'; RevitPid = $revitPid }
    $v = Test-F6 (Get-Since 'core: core (started|stopped)')
    Add-Row 'F6' $v.Verdict ($v.Evidence + @((Get-RespLine $r)))
}

function Invoke-CoreFixture {
    $s = Get-H1Status
    if (-not (Test-Real-Core $s)) { Exit-Precondition 'the real core is not loaded (or an h1Fixture core already is).' }
    try {
        $l = Invoke-Cli -Dir "$fx\core" -CliArgs @('reload-core')
        $s2 = Get-H1Status
        if ($l.Exit -ne 0 -or -not $s2.Fixture) {
            Add-Row 'CoreFixture-load' 'FAIL' (@("reload-core exit $($l.Exit); h1Fixture note in status: $($s2.Fixture)") + @($l.Out | Select-Object -Last 5))
            Write-Host 'The throwaway core is not loaded. If status shows it anyway, run -Segment D13Check to restore the real core.'
            return
        }
        $d14 = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-d14'; RevitPid = $revitPid }
        $t14 = $d14.Out -join "`n"
        $ok14 = ($t14 -match 'py-host-unavailable') -and ($t14 -match 'no Python host is registered')
        $note14 = if (-not $ok14 -and $t14 -match 'busy') { 'got busy: a Python host is already registered (a pyRevit H1 button was clicked?)' } else { '' }
        Add-Row 'D14' $(if ($ok14) { 'PASS' } else { 'FAIL' }) (@($note14, (Get-RespLine $d14)) + @($d14.Out | Select-Object -Last 2))

        $d10 = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-d10'; RevitPid = $revitPid }
        $t10 = $d10.Out -join "`n"
        $elapsed = if ($t10 -match '"elapsedMs"\s*:\s*(\d+)') { [int]$Matches[1] } else { -1 }
        $ok10 = ($t10 -match '"busy"|\bbusy\b') -and $t10.Contains('InvokePython must not be called on the Revit UI thread') -and ($elapsed -ge 0) -and ($elapsed -lt 1500)
        Add-Row 'D10' $(if ($ok10) { 'PASS' } else { 'FAIL' }) (@("elapsedMs: $elapsed", (Get-RespLine $d10)) + @($d10.Out | Select-Object -Last 2))

        $arm = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-arm'; ExtraJson = '{"what":"d13"}'; RevitPid = $revitPid }
        $armResp = Get-RespLine $arm
        if (-not $armResp -or $armResp -match '"type"\s*:\s*"error"') {
            Add-Row 'D13-arm' 'FAIL' @("arming d13 failed: $armResp")
        }
        Write-Host 'NEXT (human): move the mouse over Revit for ~5 s so Idling fires, then run -Segment D13Check (it restores the real core).'
    }
    catch {
        $why = $_.Exception.Message
        $ev = @("CoreFixture threw after the fixture core was loaded: $why")
        try {
            $null = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-arm'; ExtraJson = '{"what":"off"}'; RevitPid = $revitPid }
            $rest = Invoke-Cli -Dir $repo -CliArgs @('reload-core')
            $after = Get-H1Status
            $ev += "restore real core: reload-core exit $($rest.Exit); h1Fixture note: $($after.Fixture); core loaded: $($after.CoreLoaded)"
        }
        catch { $ev += "restore real core FAILED: $($_.Exception.Message); run reload-core from the repo root by hand" }
        Add-Row 'CoreFixture-error' 'FAIL' $ev
        exit 1
    }
}

function Invoke-D13Check {
    $s = Get-H1Status
    if (-not $s.Fixture) { Exit-Precondition 'the throwaway core is not loaded (status shows no h1Fixture note); run -Segment CoreFixture first.' }
    try {
        $st = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-status'; RevitPid = $revitPid }
        $t = $st.Out -join "`n"
        $msg = 'InvokePython must not be called on the Revit UI thread'
        $ok = $t.Contains($msg) -and ($t -match 'busy')
        $armed = Get-D13Armed $t
        Add-Row 'D13' $(if ($ok) { 'PASS' } else { 'FAIL' }) (@("armed: $armed; note quotes the D10 message: $($t.Contains($msg))", (Get-RespLine $st)))
    }
    finally {
        $off = Invoke-Fx 'Send-H1PipeRequest.ps1' @{ Op = 'core.h1-arm'; ExtraJson = '{"what":"off"}'; RevitPid = $revitPid }
        Write-Host "disarm: $(Get-RespLine $off)"
        $rest = Invoke-Cli -Dir $repo -CliArgs @('reload-core')
        $after = Get-H1Status
        if ($rest.Exit -eq 0 -and $after.CoreLoaded -and -not $after.Fixture) {
            Add-Row 'D13-core-restored' 'PASS' @('real core restored; status shows no h1Fixture note')
        }
        else {
            Write-Host '!!! WARNING: THE THROWAWAY H1 CORE MAY STILL BE LOADED. Run reload-core from the repo root before closing Revit, or it autoloads next start. !!!'
            Add-Row 'D13-core-restored' 'FAIL' (@("reload-core exit $($rest.Exit); h1Fixture note: $($after.Fixture); core loaded: $($after.CoreLoaded)") + @($rest.Out | Select-Object -Last 4))
        }
    }
    Write-Host 'NEXT: -Segment Auto (real core is back).'
}

function Invoke-A12Client {
    if (-not $PipeName) { Exit-Precondition '-PipeName is required for A12Client (the squatter prints it: rvtharness.<pid>).' }
    if ($PipeName -notmatch '^rvtharness\.\d+$') { Exit-Precondition "-PipeName '$PipeName' is not of the form rvtharness.<pid>." }
    $had = Test-Path Env:RVTHARNESS_TOKEN
    $prev = if ($had) { $env:RVTHARNESS_TOKEN } else { $null }
    try {
        $env:RVTHARNESS_TOKEN = '0' * 64
        $r = Invoke-Cli -Dir "$fx\impl" -CliArgs @('run', 'h1-benign-query', '--pipe', $PipeName, '--revit-version', '2024')
    }
    finally {
        if ($had) { $env:RVTHARNESS_TOKEN = $prev } else { Remove-Item Env:RVTHARNESS_TOKEN -ErrorAction SilentlyContinue }
    }
    if ($r.Exit -eq 3) {
        Add-Row 'A12' 'RECORD' (@('CLI exit 3 (as expected). human must confirm squatter "Total bytes received: 0".') + @($r.Out | Select-Object -First 4))
    }
    else {
        Add-Row 'A12' 'FAIL' (@("CLI exit $($r.Exit), expected 3 (Could not connect to pipe ...)") + @($r.Out | Select-Object -First 5))
    }
    Write-Host 'NEXT (human): read the squatter window; "Total bytes received: 0" confirms A12, any other count is a CRITICAL finding.'
}

function Invoke-E3 {
    $s = Get-H1Status
    if (-not $s.CoreLoaded -and $null -eq $s.Gate) { Exit-Precondition 'the shim does not answer status.' }
    Write-Host 'Note: the E3 experiment expects Revit 2025 started with no core autoloaded (plan Step 4).'
    $ev = @()
    $ev += "before: core loaded $($s.CoreLoaded); alcLeaks $($s.AlcLeaks)"
    for ($i = 1; $i -le 3; $i++) {
        Save-Mark "E3-$i"
        $r = Invoke-Cli -Dir $repo -CliArgs @('reload-core')
        $leaks = Get-E3AlcLeaks $r.Out
        $st = Get-H1Status
        $alive = @(Get-Since 'CoreHost:.*still alive')
        $ev += "reload ${i}: exit $($r.Exit); alcLeaks (reload-core output) $leaks; alcLeaks (status) $($st.AlcLeaks)"
        foreach ($a in ($alive | Select-Object -First 2)) { $ev += "  log: $a" }
        if ($alive.Count -eq 0) { $ev += '  log: no CoreHost "still alive" line' }
    }
    Add-Row 'E3' 'RECORD' $ev
    Write-Host 'NEXT: record the three alcLeaks values in design 7.3 (H1-E3).'
}

function Invoke-Summary {
    if (-not (Test-Path -LiteralPath $resultsFile)) { Exit-Precondition "no results file: $resultsFile" }
    Write-Host "| Row | Verdict | Evidence (first line) | utc |"
    Write-Host "|---|---|---|---|"
    foreach ($line in Get-Content -LiteralPath $resultsFile) {
        if (-not $line.Trim()) { continue }
        $o = $line | ConvertFrom-Json
        $first = if (@($o.evidence).Count -gt 0) { [string]@($o.evidence)[0] } else { '' }
        $first = $first.Replace('|', '\|')
        $utc = if ($o.utc -is [datetime]) { $o.utc.ToUniversalTime().ToString('o') } else { [string]$o.utc }
        Write-Host "| $($o.row) | $($o.verdict) | $first | $utc |"
    }
}

# ---------------------------------------------------------------- dispatch

switch ($Segment) {
    'Build' { Invoke-Build }
    'Auto' { Invoke-Auto }
    'C7B' { Invoke-C7B }
    'C18Check' { Invoke-C18Check }
    'CoreFixture' { Invoke-CoreFixture }
    'D13Check' { Invoke-D13Check }
    'F3Prep' { Invoke-F3Prep }
    'F3Check' { Invoke-F3Check }
    'F6' { Invoke-F6 }
    'A12Client' { Invoke-A12Client }
    'E3' { Invoke-E3 }
    'Summary' { Invoke-Summary }
}

# Last safety net: the results file must not contain the session token.
if ($script:tok -and (Test-Path -LiteralPath $resultsFile) -and (Select-String -LiteralPath $resultsFile -SimpleMatch -Pattern $script:tok -Quiet)) {
    Write-Host "CRITICAL: the results file contains the session token: $resultsFile. Delete it and report a finding."
    exit 1
}

if ($script:anyFail) { Write-Host "Segment $Segment finished with at least one FAIL."; exit 1 }
exit 0
