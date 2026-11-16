# H1 LIVE-VERIFICATION FIXTURE HELPER - DELIBERATELY ADVERSARIAL TEST TOOL. NOT FOR NORMAL USE.
# Row: H1-A12. Run in an ELEVATED pwsh. Hosts a squatter pipe named like a harness pipe,
# \\.\pipe\rvtharness.<unused pid>, with the DEFAULT security descriptor (owner = the elevated token), and
# counts every byte any client sends it. The rail under test is the CLI's client-side check
# (PipeOptions.CurrentUserOnly): a NON-elevated `rvtharness run --pipe rvtharness.<pid>` must refuse the
# elevated owner (exit 3 "Could not connect to pipe ...") and this host must receive 0 bytes.
# Guide: docs\h1-verification-fixtures.md.
#
# Local named pipe only (no network, no ports). Reads no token file. Writes nothing. Stops by itself
# after -WaitSeconds (or Ctrl+C).

[CmdletBinding()]
param(
    [int]$FakePid,
    [int]$WaitSeconds = 180
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$principal = [System.Security.Principal.WindowsPrincipal]::new([System.Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this in an ELEVATED pwsh (Run as administrator): the row needs a pipe owned by the elevated token.'
}

if (-not $FakePid) {
    $FakePid = 64000
    while (Get-Process -Id $FakePid -ErrorAction SilentlyContinue) { $FakePid++ }
}
elseif (Get-Process -Id $FakePid -ErrorAction SilentlyContinue) {
    throw "Process $FakePid exists; pick an unused pid."
}

$name = "rvtharness.$FakePid"
Write-Host "Squatter pipe: \\.\pipe\$name (default security, elevated owner). Waiting up to $WaitSeconds s."
Write-Host "In a NON-elevated pwsh run (see the guide):"
Write-Host "  cd <repo>\tests\h1-fixtures\impl"
Write-Host "  `$env:RVTHARNESS_TOKEN = '0' * 64; rvtharness run h1-benign-query --pipe $name --revit-version 2024; `$LASTEXITCODE"

$deadline = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
$connections = 0
$totalBytes = 0
while ([DateTime]::UtcNow -lt $deadline) {
    $server = [System.IO.Pipes.NamedPipeServerStream]::new($name, [System.IO.Pipes.PipeDirection]::InOut, 1, [System.IO.Pipes.PipeTransmissionMode]::Byte, [System.IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $wait = $server.WaitForConnectionAsync()
        $remaining = $deadline - [DateTime]::UtcNow
        if ($remaining.TotalMilliseconds -le 0 -or -not $wait.Wait($remaining)) { break }
        $connections++
        $bytes = 0
        $buf = [byte[]]::new(4096)
        $readUntil = [DateTime]::UtcNow.AddSeconds(5)
        while ($true) {
            $left = $readUntil - [DateTime]::UtcNow
            if ($left.TotalMilliseconds -le 0) { break }
            $read = $server.ReadAsync($buf, 0, $buf.Length)
            if (-not $read.Wait($left)) { break }
            if ($read.Result -le 0) { break }
            $bytes += $read.Result
        }
        $totalBytes += $bytes
        Write-Host ("Connection #$connections at " + [DateTime]::Now.ToString('HH:mm:ss') + ": bytes received = $bytes (content not printed)")
    }
    catch {
        Write-Host ('Server error: ' + $_.Exception.Message)
    }
    finally {
        $server.Dispose()
    }
}

Write-Host "Done. Connections: $connections. Total bytes received: $totalBytes."
