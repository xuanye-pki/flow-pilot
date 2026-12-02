[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$SimulatorPort = 7000
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot '..\..\scripts\start-develop-host.ps1') -ChiantiReplay -SimulatorPort $SimulatorPort
