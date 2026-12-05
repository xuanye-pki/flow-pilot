<#
.SYNOPSIS
Starts only the calibrated Flow Pilot instrument simulator.

.PARAMETER Port
Loopback TCP port used by the simulator. Defaults to 7000.

.EXAMPLE
.\scripts\start-simulator.ps1 -Port 17000
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 7000
)

$ErrorActionPreference = 'Stop'
Get-Command dotnet -ErrorAction Stop | Out-Null

$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    dotnet run --no-launch-profile --project 'tools\FlowPilot.InstrumentSimulator.Cli' -- `
        --bind 127.0.0.1 --port $Port --profile lambda35-0.4.5.18 --pre-calibrated
    if ($LASTEXITCODE -ne 0) {
        throw "Simulator exited with code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}
