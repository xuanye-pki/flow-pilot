namespace FlowPilot.Server.Endpoints;

internal sealed record SelectInstrumentHttpRequest(string? InstrumentId = null);

internal sealed record AutoZeroInstrumentHttpRequest
{
    public string? InstrumentId { get; init; }
    public string? Mode { get; init; }
    public string? IdempotencyKey { get; init; }
    public string? RequestId { get; init; }
}

internal sealed record AutoZeroInstrumentHttpResponse(
    string? OperationId,
    string? DeviceCommandId,
    string Mode,
    string Status,
    string ExecutionState,
    string? Detail);
