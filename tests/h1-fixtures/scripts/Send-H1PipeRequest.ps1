# H1 LIVE-VERIFICATION FIXTURE HELPER - DELIBERATELY ADVERSARIAL TEST TOOL. NOT FOR NORMAL USE.
# Rows: H1-A20 (core.Bad / core.reload over the pipe), H1-F1, F2, F4, F5, F6 (hand-built requests that carry
#       "runId"), H1-C13/C14/C21/D8/D16/D17 (preview of a compiled fixture impl: -Op preview -Command ...),
#       H1-D10, D12.x, D13, D14, E8, E9 (core.h1-* ops of the throwaway core).
# Guide: docs\h1-verification-fixtures.md.
#
# Sends ONE hand-built request line to the harness pipe \\.\pipe\rvtharness.<pid> and prints every line the
# shim answers (ack lines, then the response). Self-contained: it resolves the live session from
# %LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json itself and reads <pid>.token into a variable. The token
# is NEVER printed: the request is shown without it, and any echo of it in a response is replaced by
# <token>. Talks to the local pipe only. Writes nothing.
#
# Examples (pwsh, from anywhere):
#   .\Send-H1PipeRequest.ps1 -Op core.Bad                                   # H1-A20
#   .\Send-H1PipeRequest.ps1 -Op query -Command h1-benign-query -RunId h1-f1
#   .\Send-H1PipeRequest.ps1 -Op query -Command h1-benign-query -RunId h1-f4 -NoToken
#   .\Send-H1PipeRequest.ps1 -Op preview -Command c13-preview-unload-open -Label c13
#   .\Send-H1PipeRequest.ps1 -Op core-reload -RealCore -RunId h1-f6
#   .\Send-H1PipeRequest.ps1 -Op core.h1-py -RunId h1-d12-1 -ExtraJson '{"pyRequest":{"case":"wall","tx":"keep"}}'

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Op,
    [string]$Command,
    [string]$AssemblyPath,
    [string]$FullClassName,
    [switch]$RealCore,
    [string]$RunId,
    [string]$Id = ('h1-' + [guid]::NewGuid().ToString('N').Substring(0, 8)),
    [long]$TimeoutMs = 120000,
    [string]$Label,
    [switch]$Append,
    [string]$ExtraJson,
    [switch]$NoToken,
    [int]$RevitPid,
    [int]$ClientTimeoutSeconds = 0
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-H1Session {
    param([int]$WantedPid)
    $dir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\sessions'
    if (-not (Test-Path -LiteralPath $dir)) { throw "No sessions folder at '$dir' (is Revit running with the shim?)." }
    $live = @()
    foreach ($s in Get-ChildItem -LiteralPath $dir -Filter '*.json' -File) {
        $n = 0
        if ([int]::TryParse($s.BaseName, [ref]$n) -and (Get-Process -Id $n -ErrorAction SilentlyContinue)) { $live += $s }
    }
    if ($WantedPid) { $live = @($live | Where-Object { $_.BaseName -eq "$WantedPid" }) }
    if ($live.Count -ne 1) { throw "Found $($live.Count) live harness session(s) in '$dir'; pass -RevitPid <pid>." }
    $stamp = Get-Content -LiteralPath $live[0].FullName -Raw | ConvertFrom-Json
    [pscustomobject]@{
        Pid          = [int]$live[0].BaseName
        RevitVersion = [string]$stamp.revitVersion
        HttpPort     = $(if ($stamp.PSObject.Properties['httpPort']) { [int]$stamp.httpPort } else { 0 })
        PipeName     = 'rvtharness.' + $live[0].BaseName
        TokenPath    = Join-Path $dir ($live[0].BaseName + '.token')
    }
}

function Read-H1Token {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "Token file for this session is missing (path not printed)." }
    $t = [System.IO.File]::ReadAllText($Path).Trim()
    if ($t -notmatch '^[0-9a-f]{64}$') { throw 'Token file is not 64 lower-case hex (content not printed).' }
    return $t
}

function Resolve-H1ConfigEntry {
    param([string]$ConfigPath, [string]$Name, [string]$RevitVersion, [switch]$Core)
    $cfg = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
    $prop = if ($Core) { $cfg.PSObject.Properties['core'] } else { $cfg.commands.PSObject.Properties[$Name] }
    if (-not $prop) { throw "No entry '$Name' in '$ConfigPath'." }
    $entry = $prop.Value
    $rv = $RevitVersion.Substring(2)
    $tfm = if ($RevitVersion -eq '2024') { 'net48' } else { 'net8.0-windows' }
    $configuration = ([string]$entry.configuration).Replace('{rv}', $rv).Replace('{revitVersion}', $RevitVersion).Replace('{tfm}', $tfm)
    $rel = ([string]$entry.assemblyPath).Replace('{configuration}', $configuration).Replace('{rv}', $rv).Replace('{revitVersion}', $RevitVersion).Replace('{tfm}', $tfm)
    $full = [System.IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ConfigPath) $rel))
    if (-not (Test-Path -LiteralPath $full)) { throw "Built assembly not found: '$full'. Build it first (rvtharness build/reload-core from the config's folder)." }
    [pscustomobject]@{ AssemblyPath = $full; FullClassName = $(if ($entry.PSObject.Properties['fullClassName']) { [string]$entry.fullClassName } else { '' }) }
}

$session = Resolve-H1Session -WantedPid $RevitPid

if ($Command) {
    $resolved = Resolve-H1ConfigEntry -ConfigPath (Join-Path $PSScriptRoot '..\impl\hotreload.json') -Name $Command -RevitVersion $session.RevitVersion
    if (-not $AssemblyPath) { $AssemblyPath = $resolved.AssemblyPath }
    if (-not $FullClassName) { $FullClassName = $resolved.FullClassName }
}
if ($RealCore) {
    $resolved = Resolve-H1ConfigEntry -ConfigPath (Join-Path $PSScriptRoot '..\..\..\hotreload.json') -Name 'core' -RevitVersion $session.RevitVersion -Core
    $AssemblyPath = $resolved.AssemblyPath
    $FullClassName = ''
}

$req = [ordered]@{ v = 2; op = $Op; id = $Id }
if ($RunId) { $req.runId = $RunId }
if ($AssemblyPath -or $Op -in @('run', 'query', 'eval', 'preview', 'core-reload')) {
    $req.assemblyPath = [string]$AssemblyPath
    $req.fullClassName = [string]$FullClassName
    $req.timeoutMs = $TimeoutMs
}
if ($Op -eq 'preview') {
    $req.label = [string]$Label
    $req.append = [bool]$Append
}
if ($ExtraJson) {
    $extra = $ExtraJson | ConvertFrom-Json -AsHashtable
    foreach ($k in $extra.Keys) { $req[$k] = $extra[$k] }
}

Write-Host ("Pipe:    \\.\pipe\" + $session.PipeName + "  (Revit " + $session.RevitVersion + ", pid " + $session.Pid + ")")
Write-Host ("Request: " + ($req | ConvertTo-Json -Compress -Depth 20) + $(if ($NoToken) { '   [no token]' } else { '   [+ token, not shown]' }))

$token = $null
if (-not $NoToken) {
    $token = Read-H1Token -Path $session.TokenPath
    $req.token = $token
}
$line = ($req | ConvertTo-Json -Compress -Depth 20) + "`n"
$req = $null

function Hide-H1Token([string]$text) {
    if ($token -and $text) { return $text.Replace($token, '<token>') }
    return $text
}

$client = [System.IO.Pipes.NamedPipeClientStream]::new('.', $session.PipeName, [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::CurrentUserOnly)
try {
    $client.Connect(5000)
    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($line)
    $line = $null
    $client.Write($bytes, 0, $bytes.Length)
    $client.Flush()

    $deadline = [DateTime]::UtcNow.AddSeconds($(if ($ClientTimeoutSeconds -gt 0) { $ClientTimeoutSeconds } else { [int]($TimeoutMs / 1000) + 15 }))
    $buffer = New-Object System.Collections.Generic.List[byte]
    $one = New-Object byte[] 1
    while ($true) {
        $remaining = $deadline - [DateTime]::UtcNow
        if ($remaining.TotalMilliseconds -le 0) { Write-Host 'Client timeout: no (further) response line.'; break }
        $task = $client.ReadAsync($one, 0, 1)
        if (-not $task.Wait($remaining)) { Write-Host 'Client timeout: no (further) response line.'; break }
        if ($task.Result -eq 0) {
            if ($buffer.Count -gt 0) { Write-Host ('Response (no newline): ' + (Hide-H1Token ([System.Text.Encoding]::UTF8.GetString($buffer.ToArray())))) }
            Write-Host 'Pipe closed by the server.'
            break
        }
        if ($one[0] -ne 10) { $buffer.Add($one[0]); continue }
        $text = [System.Text.Encoding]::UTF8.GetString($buffer.ToArray()).TrimEnd("`r")
        $buffer.Clear()
        $isAck = $false
        try { $isAck = (($text | ConvertFrom-Json).type -eq 'ack') } catch { $isAck = $false }
        Write-Host ($(if ($isAck) { 'Ack:      ' } else { 'Response: ' }) + (Hide-H1Token $text))
        if (-not $isAck) { break }
    }
}
finally {
    $client.Dispose()
    $token = $null
}
