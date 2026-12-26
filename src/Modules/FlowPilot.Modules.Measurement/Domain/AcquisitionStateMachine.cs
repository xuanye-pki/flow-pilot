using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Domain;

/// <summary>
/// Pure domain state-machine predicates and status-mapping invariants for acquisitions.
/// </summary>
internal static class AcquisitionStateMachine
{
    public static bool IsTerminal(AcquisitionState state) =>
        state is AcquisitionState.Completed
            or AcquisitionState.Interrupted
            or AcquisitionState.Failed
            or AcquisitionState.Unknown
            or AcquisitionState.Rejected;

    public static bool IsTerminalOperation(PortOperationExecutionState state) =>
        state is PortOperationExecutionState.Completed
            or PortOperationExecutionState.Interrupted
            or PortOperationExecutionState.Failed
            or PortOperationExecutionState.Unknown
            or PortOperationExecutionState.NotExecuted;

    public static StartAcquisitionStatus MapArmFailureStatus(PortArmStatus status) => status switch
    {
        PortArmStatus.GateClosed => StartAcquisitionStatus.GateClosed,
        PortArmStatus.InstrumentBusy => StartAcquisitionStatus.InstrumentBusy,
        PortArmStatus.UnknownOperationBlocking => StartAcquisitionStatus.UnknownOperationBlocking,
        PortArmStatus.InstrumentNotFound => StartAcquisitionStatus.InstrumentNotFound,
        PortArmStatus.IdempotencyConflict => StartAcquisitionStatus.IdempotencyConflict,
        _ => StartAcquisitionStatus.GateClosed,
    };

    public static AcquisitionState MapOperationStateToAcquisitionState(PortOperationExecutionState state) => state switch
    {
        PortOperationExecutionState.Completed => AcquisitionState.Completed,
        PortOperationExecutionState.Interrupted => AcquisitionState.Interrupted,
        PortOperationExecutionState.Failed or PortOperationExecutionState.NotExecuted => AcquisitionState.Failed,
        _ => AcquisitionState.Unknown,
    };

    public static SpectrumCoverageState ComputeCoverage(int receivedPointCount, int expectedPointCount)
    {
        if (receivedPointCount <= 0)
        {
            return SpectrumCoverageState.None;
        }

        return receivedPointCount >= expectedPointCount
            ? SpectrumCoverageState.Full
            : SpectrumCoverageState.Partial;
    }
}
