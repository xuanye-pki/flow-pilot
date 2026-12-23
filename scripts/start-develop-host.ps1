<#
.SYNOPSIS
Starts the Flow Pilot development stack and, optionally, its Windows desktop window.

.DESCRIPTION
Builds the .NET solution once, then runs the .NET processes with --no-build so parallel runs do not
contend for shared build outputs. Press Ctrl+C to stop all processes gracefully; leftovers are
force-stopped after 15 s. Supply PGPASSWORD through the environment and start PostgreSQL separately.

.PARAMETER Simulator
Also start the calibrated Lambda 35 simulator and point both hosts at it.
The simulator loads sample spectra from tests\fixtures\simulator\samples, and DeviceHost forwards the
measurement sample name so a matching sample spectrum is used.

.PARAMETER SimulatorPort
TCP port shared by the simulator and DeviceHost. Requires -Simulator.

.PARAMETER Desktop
Also start the Wails desktop host after Vite is ready. Requires Go and WebView2 Runtime.

.EXAMPLE
.\scripts\start-develop-host.ps1 -Simulator

.EXAMPLE
.\scripts\start-develop-host.ps1 -Desktop -Simulator
#>
[CmdletBinding()]
param(
    [switch]$Simulator,
    [ValidateRange(1, 65535)]
    [int]$SimulatorPort = 7000,
    [switch]$Desktop
)

$ErrorActionPreference = 'Stop'

if ($PSBoundParameters.ContainsKey('SimulatorPort') -and -not $Simulator) {
    throw '-SimulatorPort requires -Simulator.'
}

$root = Split-Path -Parent $PSScriptRoot
$frontendRoot = Join-Path $root 'web\flow-pilot-web'
$frontendUrl = 'http://127.0.0.1:5173/'
Get-Command dotnet -ErrorAction Stop | Out-Null
$frontendCommand = Get-Command pnpm.cmd -ErrorAction SilentlyContinue
$frontendArgs = @()
if (-not $frontendCommand) {
    $frontendCommand = Get-Command corepack.cmd -ErrorAction Stop
    $frontendArgs += 'pnpm'
}
if (-not (Test-Path (Join-Path $frontendRoot 'node_modules'))) {
    throw 'Frontend dependencies are missing. From web\flow-pilot-web, run: corepack pnpm install --frozen-lockfile'
}
if ($Desktop) {
    $desktopCommand = Get-Command go.exe -ErrorAction Stop
    $desktopRoot = Join-Path $frontendRoot 'desktop'
    if (-not (Test-Path (Join-Path $desktopRoot 'go.mod'))) {
        throw 'The Wails desktop project is missing from web\flow-pilot-web\desktop.'
    }
}

# Environment variables override appsettings*.json; restored in finally because they live in this session.
$devEnvironment = [ordered]@{
    DOTNET_ENVIRONMENT     = 'Development'
    ASPNETCORE_ENVIRONMENT = 'Development'
}
$sampleNameEnvVar = 'FlowPilot__Instrument__SendSimulatorScanSampleName'
if ($Simulator) {
    # DeviceHost forwards the measurement sample name so the simulator can select a sample spectrum.
    $devEnvironment[$sampleNameEnvVar] = 'true'
}
else {
    $existingSampleName = [Environment]::GetEnvironmentVariable($sampleNameEnvVar)
    if ($null -ne $existingSampleName -and [string]::IsNullOrWhiteSpace($existingSampleName)) {
        # Clear empty leftovers written by older versions of this script when restoring $null env vars.
        [Environment]::SetEnvironmentVariable($sampleNameEnvVar, [NullString]::Value)
    }
}

$processes = @()
$savedEnvironment = @{}
try {
    foreach ($name in $devEnvironment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $devEnvironment[$name])
    }

    Push-Location $root
    try {
        dotnet build FlowPilot.sln --nologo -v q
    }
    finally {
        Pop-Location
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)." }

    $launches = @()
    if ($Simulator) {
        $launches += @{ Name = 'Simulator'; File = 'dotnet'; Args = @(
            'run', '--no-build', '--no-launch-profile', '--project', 'tools\FlowPilot.InstrumentSimulator.Cli',
            '--', '--bind', '127.0.0.1', '--port', "$SimulatorPort", '--profile', 'lambda35-0.4.5.18', '--pre-calibrated',
            '--sample-spectra-dir', 'tests\fixtures\simulator\samples') }
    }
    $launches += @{ Name = 'Server'; File = 'dotnet'; Args = @(
        'run', '--no-build', '--no-launch-profile', '--project', 'src\Hosts\FlowPilot.Server',
        '--', '--urls=http://127.0.0.1:5100') }
    $launches += @{ Name = 'DeviceHost'; File = 'dotnet'; Args = @(
        'run', '--no-build', '--no-launch-profile', '--project', 'src\Hosts\FlowPilot.DeviceHost') }
    $launches += @{ Name = 'Frontend'; File = $frontendCommand.Source; WorkingDirectory = $frontendRoot; Args = (
        $frontendArgs + @('dev', '--host', '127.0.0.1', '--port', '5173', '--strictPort')) }

    foreach ($launch in $launches) {
        $directory = if ($launch.WorkingDirectory) { $launch.WorkingDirectory } else { $root }
        $process = Start-Process -FilePath $launch.File -ArgumentList $launch.Args -WorkingDirectory $directory `
            -NoNewWindow -PassThru
        if ($launch.Name -eq 'Frontend') { $frontendProcess = $process }
        $processes += [pscustomobject]@{ Name = $launch.Name; Process = $process }
        Write-Host "[$($launch.Name)] started (PID $($process.Id))" -ForegroundColor Cyan
    }

    if ($Desktop) {
        Write-Host '[Desktop] Waiting for Vite before opening the desktop window.' -ForegroundColor Cyan
        $wait = [Diagnostics.Stopwatch]::StartNew()
        $ready = $false
        while (-not $frontendProcess.HasExited -and $wait.Elapsed.TotalSeconds -lt 30) {
            try {
                $response = Invoke-WebRequest -Uri $frontendUrl -UseBasicParsing -TimeoutSec 2
                if ($response.StatusCode -eq 200) {
                    $ready = $true
                    break
                }
            } catch {
                # Vite may not be listening yet.
            }
            Start-Sleep -Milliseconds 250
        }
        if ($ready -and -not $frontendProcess.HasExited) {
            $desktopProcess = Start-Process -FilePath $desktopCommand.Source -ArgumentList @('run', '-mod=readonly', '.') `
                -WorkingDirectory $desktopRoot -NoNewWindow -PassThru
            $processes += [pscustomobject]@{ Name = 'Desktop'; Process = $desktopProcess }
            Write-Host "[Desktop] started (PID $($desktopProcess.Id))" -ForegroundColor Cyan
        } else {
            Write-Warning '[Desktop] Not started: Vite did not become ready or its process exited.'
        }
    }

    Write-Host "Browser: $frontendUrl once ready. Press Ctrl+C to stop." -ForegroundColor Green
    $reported = @{}
    while ($processes | Where-Object { -not $_.Process.HasExited }) {
        foreach ($entry in $processes | Where-Object { $_.Process.HasExited -and -not $reported[$_.Name] }) {
            $reported[$entry.Name] = $true
            Write-Warning "[$($entry.Name)] exited (code $($entry.Process.ExitCode)). Others keep running; press Ctrl+C to stop all."
        }
        Start-Sleep -Milliseconds 500
    }
}
finally {
    # Ctrl+C reaches every process in this console for a graceful shutdown; force-stop only leftovers.
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and ($processes | Where-Object { -not $_.Process.HasExited })) {
        Start-Sleep -Milliseconds 250
    }
    foreach ($entry in $processes) {
        if (-not $entry.Process.HasExited) {
            # The launchers can spawn child processes; stop the whole tree.
            & taskkill.exe /T /F /PID $entry.Process.Id 2>&1 | Out-Null
            Write-Warning "[$($entry.Name)] did not stop within 15 s and was force-stopped."
        }
    }
    foreach ($name in $savedEnvironment.Keys) {
        $previous = $savedEnvironment[$name]
        if ($null -eq $previous) {
            # PowerShell coerces $null to "" for string parameters, leaving the variable empty instead of removing it.
            [Environment]::SetEnvironmentVariable($name, [NullString]::Value)
        }
        else {
            [Environment]::SetEnvironmentVariable($name, $previous)
        }
    }
}
