# H1 LIVE-VERIFICATION FIXTURE HELPER - TEST TOOL. NOT FOR NORMAL USE.
# Row: H1-A10. Reads the security descriptor of the harness pipe \\.\pipe\rvtharness.<pid> through a
# CLIENT handle (Get-Acl cannot read a pipe), as the WP-1.2b audit did:
#   Add-Type -AssemblyName System.IO.Pipes.AccessControl
#   [System.IO.Pipes.PipesAclExtensions]::GetAccessControl($client)
# then disconnects at once without sending a byte (the shim ignores an empty connection).
# Guide: docs\h1-verification-fixtures.md.
#
# Self-contained: resolves the live pid from %LOCALAPPDATA%\RvtDevHarness\sessions\*.json (or -RevitPid).
# Reads no token file. Sends nothing. Writes nothing.

[CmdletBinding()]
param(
    [int]$RevitPid
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $RevitPid) {
    $dir = Join-Path $env:LOCALAPPDATA 'RvtDevHarness\sessions'
    $live = @()
    foreach ($s in Get-ChildItem -LiteralPath $dir -Filter '*.json' -File) {
        $n = 0
        if ([int]::TryParse($s.BaseName, [ref]$n) -and (Get-Process -Id $n -ErrorAction SilentlyContinue)) { $live += $n }
    }
    if ($live.Count -ne 1) { throw "Found $($live.Count) live harness session(s) in '$dir'; pass -RevitPid <pid>." }
    $RevitPid = $live[0]
}

$pipeName = "rvtharness.$RevitPid"
Add-Type -AssemblyName System.IO.Pipes.AccessControl

$client = [System.IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::None)
try {
    $client.Connect(5000)
    $sec = [System.IO.Pipes.PipesAclExtensions]::GetAccessControl($client)
}
finally {
    $client.Dispose()
}

$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
Write-Host "Pipe:                    \\.\pipe\$pipeName"
Write-Host ("Owner:                   " + $sec.GetOwner([System.Security.Principal.SecurityIdentifier]).Value + $(if ($sec.GetOwner([System.Security.Principal.SecurityIdentifier]) -eq $me) { '  (= current user)' } else { '  (NOT the current user)' }))
Write-Host ("AreAccessRulesProtected: " + $sec.AreAccessRulesProtected)
$rules = @($sec.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
Write-Host ("Access rules (ACEs):     " + $rules.Count)
foreach ($r in $rules) {
    $name = try { $r.IdentityReference.Translate([System.Security.Principal.NTAccount]).Value } catch { '?' }
    Write-Host ("  " + $r.AccessControlType + ' ' + $r.IdentityReference.Value + ' (' + $name + ') rights=' + $r.PipeAccessRights + ' inherited=' + $r.IsInherited + $(if ($r.IdentityReference -eq $me) { '  [current user]' } else { '' }))
}
Write-Host ("SDDL:                    " + $sec.GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]::Access -bor [System.Security.AccessControl.AccessControlSections]::Owner))
