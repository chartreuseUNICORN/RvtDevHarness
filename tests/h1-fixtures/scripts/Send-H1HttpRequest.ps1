# H1 LIVE-VERIFICATION FIXTURE HELPER - DELIBERATELY ADVERSARIAL TEST TOOL. NOT FOR NORMAL USE.
# Rows: H1-F1, F2, F4 (wrong-token request carrying a runId), F5 (two runs, two runIds), and any core.h1-* op
#       of the throwaway core over HTTP (/core/h1-...).
# Guide: docs\h1-verification-fixtures.md.
#
# Sends ONE hand-built HTTP POST to the shim's loopback listener http://127.0.0.1:<httpPort><Route> with a
# JSON body that carries "runId" (the CLI does not send one yet, decision 8.9). The token travels in the
# X-RvtHarness-Token header only. Self-contained: resolves the live session and port from
# %LOCALAPPDATA%\RvtDevHarness\sessions\<pid>.json and reads <pid>.token into a variable; the token is
# NEVER printed, and any echo of it in a response is replaced by <token>. -WrongToken sends 64 zeros and
# never reads the real token. No proxy is used. Writes nothing.
#
# Examples:
#   .\Send-H1HttpRequest.ps1 -Route /query -Command h1-benign-query -RunId h1-f1-http
#   .\Send-H1HttpRequest.ps1 -Route /query -Command h1-benign-query -RunId h1-f4-http -WrongToken
#   .\Send-H1HttpRequest.ps1 -Route /core/h1-status

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Route,
    [string]$Command,
    [string]$AssemblyPath,
    [string]$FullClassName,
    [string]$RunId,
    [string]$Id = ('h1-' + [guid]::NewGuid().ToString('N').Substring(0, 8)),
    [long]$TimeoutMs = 120000,
    [string]$ExtraJson,
    [switch]$WrongToken,
    [switch]$NoToken,
    [int]$RevitPid,
    [int]$Port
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
    param([string]$ConfigPath, [string]$Name, [string]$RevitVersion)
    $cfg = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
    $prop = $cfg.commands.PSObject.Properties[$Name]
    if (-not $prop) { throw "No entry '$Name' in '$ConfigPath'." }
    $entry = $prop.Value
    $rv = $RevitVersion.Substring(2)
    $tfm = if ($RevitVersion -eq '2024') { 'net48' } else { 'net8.0-windows' }
    $configuration = ([string]$entry.configuration).Replace('{rv}', $rv).Replace('{revitVersion}', $RevitVersion).Replace('{tfm}', $tfm)
    $rel = ([string]$entry.assemblyPath).Replace('{configuration}', $configuration).Replace('{rv}', $rv).Replace('{revitVersion}', $RevitVersion).Replace('{tfm}', $tfm)
    $full = [System.IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ConfigPath) $rel))
    if (-not (Test-Path -LiteralPath $full)) { throw "Built assembly not found: '$full'. Build it first (rvtharness build <name> from tests\h1-fixtures\impl)." }
    [pscustomobject]@{ AssemblyPath = $full; FullClassName = [string]$entry.fullClassName }
}

$session = Resolve-H1Session -WantedPid $RevitPid
$httpPort = if ($Port) { $Port } else { $session.HttpPort }
if ($httpPort -le 0) { throw 'This session published no httpPort; pass -Port.' }
if (-not $Route.StartsWith('/')) { $Route = '/' + $Route }

if ($Command) {
    $resolved = Resolve-H1ConfigEntry -ConfigPath (Join-Path $PSScriptRoot '..\impl\hotreload.json') -Name $Command -RevitVersion $session.RevitVersion
    if (-not $AssemblyPath) { $AssemblyPath = $resolved.AssemblyPath }
    if (-not $FullClassName) { $FullClassName = $resolved.FullClassName }
}

# The URL path decides the op on HTTP; the body's own "op" is informational only.
$opFromRoute = if ($Route.StartsWith('/core/')) { 'core.' + $Route.Substring(6) } else { $Route.Substring(1).Replace('/', '-') }
$body = [ordered]@{ v = 2; op = $opFromRoute; id = $Id }
if ($RunId) { $body.runId = $RunId }
if ($AssemblyPath) {
    $body.assemblyPath = $AssemblyPath
    $body.fullClassName = [string]$FullClassName
    $body.timeoutMs = $TimeoutMs
}
if ($ExtraJson) {
    $extra = $ExtraJson | ConvertFrom-Json -AsHashtable
    foreach ($k in $extra.Keys) { $body[$k] = $extra[$k] }
}
$json = $body | ConvertTo-Json -Compress -Depth 20

$uri = "http://127.0.0.1:$httpPort$Route"
$tokenMode = if ($NoToken) { 'no token header' } elseif ($WrongToken) { 'WRONG token header (64 zeros)' } else { 'token header (not shown)' }
Write-Host "POST $uri   [$tokenMode]"
Write-Host "Body: $json"

$token = $null
$headerValue = $null
if ($WrongToken) { $headerValue = ('0' * 64) }
elseif (-not $NoToken) { $token = Read-H1Token -Path $session.TokenPath; $headerValue = $token }

$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.UseProxy = $false
$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromMilliseconds($TimeoutMs + 15000)
try {
    $msg = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $uri)
    if ($headerValue) { [void]$msg.Headers.TryAddWithoutValidation('X-RvtHarness-Token', $headerValue) }
    $msg.Content = [System.Net.Http.StringContent]::new($json, [System.Text.UTF8Encoding]::new($false), 'application/json')
    $resp = $client.SendAsync($msg).GetAwaiter().GetResult()
    $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if ($token) { $text = $text.Replace($token, '<token>') }
    Write-Host ("Status: " + [int]$resp.StatusCode + ' ' + $resp.ReasonPhrase)
    Write-Host ("Body:   " + $text)
}
finally {
    $client.Dispose()
    $token = $null
    $headerValue = $null
}
