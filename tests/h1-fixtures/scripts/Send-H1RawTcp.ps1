# H1 LIVE-VERIFICATION FIXTURE HELPER - DELIBERATELY ADVERSARIAL TEST TOOL. NOT FOR NORMAL USE.
# Row: H1-A23 (raw-byte part): an HTTP request whose request-target carries a raw non-ASCII byte that curl
# cannot send (default: "/a" followed by the single byte 0xE9, which is not valid UTF-8).
# Guide: docs\h1-verification-fixtures.md.
#
# Opens ONE TCP connection to 127.0.0.1:<httpPort> (resolved from %LOCALAPPDATA%\RvtDevHarness\sessions\
# <pid>.json, or -Port), writes the raw bytes, prints the hex it sent and the status line it got back.
# Sends NO token (the expected outcome is a 401 reject whose shim.log line shows an empty path). Loopback
# only. Reads no token file. Writes nothing.
#
# Examples:
#   .\Send-H1RawTcp.ps1                          # GET /a<0xE9>
#   .\Send-H1RawTcp.ps1 -PathHex 2F61C3A9        # GET /a<0xC3 0xA9> (valid UTF-8, unescaped)

[CmdletBinding()]
param(
    [string]$PathHex = '2F61E9',
    [string]$Method = 'GET',
    [int]$RevitPid,
    [int]$Port,
    [int]$ReadTimeoutSeconds = 5
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-H1HttpPort {
    param([int]$WantedPid)
    $dir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\sessions'
    if (-not (Test-Path -LiteralPath $dir)) { throw "No sessions folder at '$dir' (is Revit running with the shim?)." }
    $live = @()
    foreach ($s in Get-ChildItem -LiteralPath $dir -Filter '*.json' -File) {
        $n = 0
        if ([int]::TryParse($s.BaseName, [ref]$n) -and (Get-Process -Id $n -ErrorAction SilentlyContinue)) { $live += $s }
    }
    if ($WantedPid) { $live = @($live | Where-Object { $_.BaseName -eq "$WantedPid" }) }
    if ($live.Count -ne 1) { throw "Found $($live.Count) live harness session(s) in '$dir'; pass -RevitPid <pid> or -Port." }
    $stamp = Get-Content -LiteralPath $live[0].FullName -Raw | ConvertFrom-Json
    if (-not $stamp.PSObject.Properties['httpPort']) { throw 'This session published no httpPort; pass -Port.' }
    return [int]$stamp.httpPort
}

if ($PathHex -notmatch '^([0-9A-Fa-f]{2})+$') { throw '-PathHex must be an even number of hex digits.' }
$pathBytes = [byte[]]::new($PathHex.Length / 2)
for ($i = 0; $i -lt $pathBytes.Length; $i++) { $pathBytes[$i] = [Convert]::ToByte($PathHex.Substring($i * 2, 2), 16) }
if ($pathBytes -contains 0x0D -or $pathBytes -contains 0x0A -or $pathBytes -contains 0x20) { throw '-PathHex must not contain CR, LF or space.' }

$httpPort = if ($Port) { $Port } else { Resolve-H1HttpPort -WantedPid $RevitPid }

$ascii = [System.Text.Encoding]::ASCII
$head = $ascii.GetBytes($Method + ' ')
$tail = $ascii.GetBytes(" HTTP/1.1`r`nHost: 127.0.0.1:$httpPort`r`nConnection: close`r`nContent-Length: 0`r`n`r`n")
$all = [byte[]]::new($head.Length + $pathBytes.Length + $tail.Length)
[Array]::Copy($head, 0, $all, 0, $head.Length)
[Array]::Copy($pathBytes, 0, $all, $head.Length, $pathBytes.Length)
[Array]::Copy($tail, 0, $all, $head.Length + $pathBytes.Length, $tail.Length)

Write-Host ("Target 127.0.0.1:$httpPort; request-target bytes (hex): " + (($pathBytes | ForEach-Object { $_.ToString('X2') }) -join ' '))

$tcp = [System.Net.Sockets.TcpClient]::new()
try {
    $tcp.Connect('127.0.0.1', $httpPort)
    $stream = $tcp.GetStream()
    $stream.ReadTimeout = $ReadTimeoutSeconds * 1000
    $stream.Write($all, 0, $all.Length)
    $stream.Flush()
    $buf = [byte[]]::new(8192)
    $got = 0
    try { $got = $stream.Read($buf, 0, $buf.Length) } catch { Write-Host ('Read: ' + $_.Exception.Message) }
    if ($got -gt 0) {
        $text = $ascii.GetString($buf, 0, $got)
        Write-Host ('Status line: ' + ($text -split "`r`n")[0])
    }
    else {
        Write-Host 'No response bytes (connection closed or timed out).'
    }
}
finally {
    $tcp.Dispose()
}
Write-Host "Now read shim.log for the 'HttpServer rejected' line of this request (see the guide)."
