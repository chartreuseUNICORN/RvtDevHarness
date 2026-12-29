#requires -Version 5.1
<#
.SYNOPSIS
    Publishes the rvtharness CLI to a stable folder and adds that folder to the user PATH.

.DESCRIPTION
    After this runs once, `rvtharness` works from any directory, in PowerShell, cmd and Git Bash, and for
    agents. Rerun it after you change the CLI. It changes only the User PATH (never the Machine PATH). It
    does not install the shim or the MCP server, and it does not touch Revit.

.PARAMETER Configuration
    The dotnet Configuration to publish. Default: Debug.

.PARAMETER Destination
    The folder the CLI is published to and that goes on PATH. Default: %LOCALAPPDATA%\RvtDevHarness\cli.
#>

param(
    [string]$Configuration = 'Debug',
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'RvtDevHarness\cli')
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$cliProject = Join-Path $repoRoot 'src\RvtDevHarness.Cli\RvtDevHarness.Cli.csproj'

dotnet publish $cliProject -c $Configuration -o $Destination --nologo
if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed (exit $LASTEXITCODE)."
    exit $LASTEXITCODE
}

$exe = Join-Path $Destination 'rvtharness.exe'
if (-not (Test-Path $exe)) {
    Write-Error "Publish finished but '$exe' is missing."
    exit 1
}

function ConvertTo-PathKey([string]$entry) {
    return [Environment]::ExpandEnvironmentVariables($entry.Trim()).TrimEnd('\').ToLowerInvariant()
}

$destinationKey = ConvertTo-PathKey $Destination
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$entries = @()
if ($userPath) { $entries = $userPath -split ';' | Where-Object { $_.Trim() } }

if ($entries | Where-Object { (ConvertTo-PathKey $_) -eq $destinationKey }) {
    Write-Host "User PATH already contains '$Destination'."
}
else {
    $newUserPath = (@($entries) + $Destination) -join ';'
    [Environment]::SetEnvironmentVariable('Path', $newUserPath, 'User')
    Write-Host "Added '$Destination' to the user PATH."
}

$sessionEntries = $env:Path -split ';' | Where-Object { $_.Trim() }
if (-not ($sessionEntries | Where-Object { (ConvertTo-PathKey $_) -eq $destinationKey })) {
    $env:Path = "$Destination;$env:Path"
}

Write-Host "Installed: $((Get-Command rvtharness).Source)"
Write-Host ''
Write-Host 'Next:'
Write-Host '  - Restart VS Code and any open terminals. Only processes started after this see the new PATH.'
Write-Host '  - Rerun this script after you change the CLI.'
Write-Host '  - Keep the CLI, the shim and the MCP server from the same build, or calls fail with exit 10.'
Write-Host '  - Run install-shim and install-mcp from inside the RvtDevHarness repo; they find their sources there.'
exit 0
