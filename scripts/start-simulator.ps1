<#
.SYNOPSIS
Starts only the calibrated Flow Pilot instrument simulator.

.PARAMETER Port
Loopback TCP port used by the simulator. Defaults to 7000.

.PARAMETER SampleSpectraDir
Directory of sample spectra (.csv, .sp) selectable by sample name.
Defaults to tests\fixtures\simulator\samples in the repository. Pass '' to disable sample spectra.

.EXAMPLE
.\scripts\start-simulator.ps1 -Port 17000

.EXAMPLE
.\scripts\start-simulator.ps1 -SampleSpectraDir D:\spectra\wine
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 7000,

    [string]$SampleSpectraDir
)

$ErrorActionPreference = 'Stop'
Get-Command dotnet -ErrorAction Stop | Out-Null

$root = Split-Path -Parent $PSScriptRoot
if (-not $PSBoundParameters.ContainsKey('SampleSpectraDir')) {
    $SampleSpectraDir = Join-Path $root 'tests\fixtures\simulator\samples'
}

$simulatorArgs = @('--bind', '127.0.0.1', '--port', $Port, '--profile', 'lambda35-0.4.5.18', '--pre-calibrated')
if ($SampleSpectraDir) {
    $simulatorArgs += @('--sample-spectra-dir', (Resolve-Path -LiteralPath $SampleSpectraDir).Path)
}

Push-Location -LiteralPath $root
try {
    dotnet run --no-launch-profile --project 'tools\FlowPilot.InstrumentSimulator.Cli' -- @simulatorArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Simulator exited with code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}
