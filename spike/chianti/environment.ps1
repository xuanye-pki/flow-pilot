param([int]$SimulatorPort)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($env:FLOWPILOT_CHIANTI_POSTGRES)) {
    throw 'Set FLOWPILOT_CHIANTI_POSTGRES to a dedicated Chianti development database connection string.'
}

$replayState = Join-Path $PSScriptRoot 'artifacts\runtime'
$simulatorSerial = 'SIM-CHIANTI-0001'
@{
    ConnectionStrings__FlowPilot = $env:FLOWPILOT_CHIANTI_POSTGRES
    FlowPilot__Storage__RootPath = Join-Path $replayState 'storage'
    FlowPilot__DeviceHost__Transport = 'uds'
    FlowPilot__DeviceHost__UdsSocketPath = Join-Path $replayState 'host.sock'
    FlowPilot__DeviceHost__LocalAdminUdsPath = Join-Path $replayState 'admin.sock'
    FlowPilot__DeviceHost__JournalPath = Join-Path $replayState 'journal.db'
    FlowPilot__Instrument__Host = '127.0.0.1'
    FlowPilot__Instrument__Port = "$SimulatorPort"
    FlowPilot__Instrument__ExpectedModel = 'GA'
    FlowPilot__Instrument__ExpectedSerialNumber = $simulatorSerial
    FlowPilot__Instruments__DefaultModel = 'GA'
    FlowPilot__Instruments__DefaultSerialNumber = $simulatorSerial
    FlowPilot__ChiantiReplay__Enabled = 'true'
    FlowPilot__Instrument__UseFixedTarget = 'true'
}
