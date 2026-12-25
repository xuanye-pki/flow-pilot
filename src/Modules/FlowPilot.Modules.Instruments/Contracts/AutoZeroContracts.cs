namespace FlowPilot.Modules.Instruments.Contracts;

public enum AutoZeroExecutionOutcome
{
    Completed = 0,
    Accepted = 1,
    Conflict = 2,
}

public sealed record AutoZeroExecutionRequest(
    string? InstrumentId,
    DeviceAutoZeroMode Mode,
    string? IdempotencyKey,
    bool UseManagedSelection,
    string? ActiveSelectionInstrumentId,
    bool ProcessGateOpen,
    string? ProcessGateReason,
    Func<string, string, string> ComputeDigest);

public sealed record AutoZeroExecutionResult(
    AutoZeroExecutionOutcome Outcome,
    string? OperationId,
    string? DeviceCommandId,
    string Mode,
    string Status,
    string ExecutionState,
    string? Detail);

public interface IInstrumentAutoZeroService
{
    Task<AutoZeroExecutionResult> ExecuteAsync(
        AutoZeroExecutionRequest request,
        CancellationToken cancellationToken = default);
}

public static class AutoZeroModeParser
{
    public static bool TryParse(string? raw, out DeviceAutoZeroMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = DeviceAutoZeroMode.Percent100;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "sample":
                mode = DeviceAutoZeroMode.Sample;
                return true;
            case "percent100":
                mode = DeviceAutoZeroMode.Percent100;
                return true;
            case "percent0":
                mode = DeviceAutoZeroMode.Percent0;
                return true;
            default:
                mode = default;
                return false;
        }
    }
}
