<#
.SYNOPSIS
Starts the Flow Pilot development processes (Server, DeviceHost, Vite) in this console.

.DESCRIPTION
Builds the solution once, then runs every process with --no-build so parallel runs do not
contend for shared build outputs. Press Ctrl+C to stop all processes gracefully; leftovers are
force-stopped after 15 s. Supply PGPASSWORD through the environment and start PostgreSQL separately.

.PARAMETER Simulator
Also start the calibrated Lambda 35 simulator and point both hosts at it.

.PARAMETER SimulatorPort
TCP port shared by the simulator and DeviceHost. Requires -Simulator or -ChiantiReplay.

.PARAMETER ChiantiReplay
Start the dedicated simulator with the Chianti 1 fixture and enable the replay workflow.

.EXAMPLE
.\scripts\start-develop-host.ps1 -Simulator
#>
[CmdletBinding()]
param(
    [switch]$Simulator,
    [switch]$ChiantiReplay,
    [ValidateRange(1, 65535)]
    [int]$SimulatorPort = 7000
)

$ErrorActionPreference = 'Stop'

if ($PSBoundParameters.ContainsKey('SimulatorPort') -and -not ($Simulator -or $ChiantiReplay)) {
    throw '-SimulatorPort requires -Simulator or -ChiantiReplay.'
}

$root = Split-Path -Parent $PSScriptRoot
Get-Command dotnet, pnpm.cmd -ErrorAction Stop | Out-Null
if (-not (Test-Path (Join-Path $root 'web\flow-pilot-web\node_modules'))) {
    throw 'Frontend dependencies are missing. Run: pnpm --dir web\flow-pilot-web install --frozen-lockfile'
}

# Environment variables override appsettings*.json; restored in finally because they live in this session.
$devEnvironment = [ordered]@{
    DOTNET_ENVIRONMENT     = 'Development'
    ASPNETCORE_ENVIRONMENT = 'Development'
}
$spikeBuild = @()
$spikeFrontend = @()
if ($ChiantiReplay) {
    $replayEnvironment = & (Join-Path $root 'spike\chianti\environment.ps1') -SimulatorPort $SimulatorPort
    foreach ($name in $replayEnvironment.Keys) {
        $devEnvironment[$name] = $replayEnvironment[$name]
    }
    $spikeBuild = @('-p:FlowPilotChiantiSpike=true', '--artifacts-path', 'spike\chianti\artifacts')
    $spikeFrontend = @('--config', '../../spike/chianti/web/vite.config.mts')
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
        dotnet build FlowPilot.sln --nologo -v q @spikeBuild
    }
    finally {
        Pop-Location
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)." }

    $launches = @()
    if ($Simulator -or $ChiantiReplay) {
        $simulatorMode = if ($ChiantiReplay) {
            @('--chianti-replay')
        } else {
            @('--profile', 'lambda35-0.4.5.18', '--pre-calibrated')
        }
        $launches += @{ Name = 'Simulator'; File = 'dotnet'; Args = @(
            'run', '--no-build', '--no-launch-profile', '--project', 'tools\FlowPilot.InstrumentSimulator.Cli') +
            $spikeBuild + @('--', '--bind', '127.0.0.1', '--port', "$SimulatorPort") + $simulatorMode }
    }
    $launches += @{ Name = 'Server'; File = 'dotnet'; Args = @(
        'run', '--no-build', '--no-launch-profile', '--project', 'src\Hosts\FlowPilot.Server') +
        $spikeBuild + @('--', '--urls=http://127.0.0.1:5100') }
    $launches += @{ Name = 'DeviceHost'; File = 'dotnet'; Args = @(
        'run', '--no-build', '--no-launch-profile', '--project', 'src\Hosts\FlowPilot.DeviceHost') + $spikeBuild }
    $launches += @{ Name = 'Frontend'; File = 'pnpm.cmd'; Args = @(
        '--dir', 'web\flow-pilot-web', 'dev', '--host', '127.0.0.1', '--port', '5173', '--strictPort') + $spikeFrontend }

    foreach ($launch in $launches) {
        $process = Start-Process -FilePath $launch.File -ArgumentList $launch.Args -WorkingDirectory $root `
            -NoNewWindow -PassThru
        $processes += [pscustomobject]@{ Name = $launch.Name; Process = $process }
        Write-Host "[$($launch.Name)] started (PID $($process.Id))" -ForegroundColor Cyan
    }

    $url = if ($ChiantiReplay) { 'http://127.0.0.1:5173/chianti-replay' } else { 'http://127.0.0.1:5173' }
    Write-Host "Open $url once all processes are ready. Press Ctrl+C to stop." -ForegroundColor Green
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
            # dotnet run and pnpm spawn child processes; stop the whole tree.
            & taskkill.exe /T /F /PID $entry.Process.Id 2>&1 | Out-Null
            Write-Warning "[$($entry.Name)] did not stop within 15 s and was force-stopped."
        }
    }
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name])
    }
}
