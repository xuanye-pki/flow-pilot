using System.ComponentModel.DataAnnotations;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Server.Hubs;

namespace FlowPilot.Server.Endpoints;

internal sealed record StartAcquisitionHttpRequest
{
    public string? IdempotencyKey { get; init; }
    public string? InstrumentId { get; init; }
    [Required] public double StartWavelengthNm { get; init; }
    [Required] public double EndWavelengthNm { get; init; }
    [Required] public double IntervalNm { get; init; }
    public uint? ScanSpeedCode { get; init; }
    public string? SampleLabel { get; init; }
    public Guid? MethodRevisionId { get; init; }
}

internal sealed record StopAcquisitionHttpRequest
{
    public string? Reason { get; init; }
}

internal sealed record ConfirmRecoveryHttpRequest
{
    public string? InstrumentId { get; init; }
    [Required] public string OperatorName { get; init; } = string.Empty;
    [Required] public string Reason { get; init; } = string.Empty;
    [Required] public long ExpectedRuntimeVersion { get; init; }
    public IReadOnlyList<Guid>? ConfirmedOperationIds { get; init; }
}

internal sealed record RebuildInstrumentSessionHttpRequest
{
    public string? InstrumentId { get; init; }
    public string? Reason { get; init; }
}

internal sealed record StopAcquisitionHttpResponse(
    string Status,
    string? Detail,
    AcquisitionRecord? Acquisition);

internal sealed record ConfirmRecoveryHttpResponse(
    Guid? ConfirmationId,
    string Status,
    InstrumentRuntimeSnapshot? Runtime,
    IReadOnlyList<Guid> ConfirmedOperationIds,
    DateTimeOffset? ConfirmedAtUtc);

internal sealed record RebuildInstrumentSessionHttpResponse(
    bool Accepted,
    bool Succeeded,
    string? ConnectionSessionId,
    long ConnectionGeneration,
    string InstrumentLinkState,
    string? Detail);

internal sealed record SystemStatusHttpResponse(
    string InstrumentId,
    bool CanAcceptNewWork,
    ServerPermitHttpResponse ServerPermit,
    DeviceHostReadinessHttpResponse DeviceHostReadiness,
    WorkstationInstrumentSelection? InstrumentSelection = null,
    CurrentInstrumentHttpResponse? CurrentInstrument = null,
    InstrumentTelemetryDto? Telemetry = null);

internal sealed record CurrentInstrumentHttpResponse(string? DisplayName, string SerialNumber);

internal sealed record ServerPermitHttpResponse(
    bool CanAcceptNewWork,
    bool PersistenceConfigured,
    string GateState,
    string? GateReason,
    bool IsStartupReconciled,
    bool IsCommunicationHealthy,
    bool RequiresOperatorConfirmation,
    bool HasUnknownOperation,
    long AuthorityEpoch,
    long? RuntimeVersion,
    string? ActiveOperationId,
    bool CanSubmitConfirmation,
    IReadOnlyList<PendingConfirmationOperationHttpDto> PendingConfirmationOperations,
    LatestConfirmationHttpDto? LatestConfirmation);

internal sealed record PendingConfirmationOperationHttpDto(
    Guid OperationId,
    Guid DeviceCommandId,
    string ActionType,
    long AuthorityEpoch,
    long HostGeneration,
    long ConnectionGeneration,
    string State,
    string? StatusDetail,
    DateTimeOffset UpdatedAtUtc,
    Guid? AcquisitionId = null,
    string? SampleLabel = null,
    string? CoverageState = null,
    int? ReceivedPointCount = null,
    int? ExpectedPointCount = null);

internal sealed record LatestConfirmationHttpDto(
    Guid ConfirmationId,
    string OperatorName,
    string Reason,
    long ResultingRuntimeVersion,
    DateTimeOffset ConfirmedAtUtc);

internal sealed record DeviceHostReadinessHttpResponse(
    string? DeviceHostId,
    string? HostSessionId,
    long HostGeneration,
    string? ConnectionSessionId,
    long ConnectionGeneration,
    long AccessGeneration,
    string? AccessSessionId,
    long AuthorityEpoch,
    bool ControlStreamConnected,
    bool SpectrumStreamConnected,
    string? ControlConnectionId,
    string? SpectrumConnectionId,
    string InstrumentLinkState,
    string InstrumentState,
    uint? InstrumentErrorCode,
    DeviceHardwareIdentity? HardwareIdentity,
    bool CanExecuteNewScan,
    uint PendingSpoolChunks,
    string? ActiveOperationId,
    IReadOnlyList<HostBlockingReasonHttpDto> BlockingReasons);

internal sealed record HostBlockingReasonHttpDto(
    string Code,
    string Summary,
    string NextStep);

internal sealed record ArtifactInfoHttpResponse(
    Guid ArtifactId,
    string FormatId,
    string ContentSha256,
    long ByteLength,
    bool IsPartial,
    int PointCount,
    string FileName,
    string DownloadUrl,
    DateTimeOffset CreatedAtUtc);

internal sealed record MethodCompatibilityIssueHttpDto(
    string Code,
    string Message,
    string? Field = null);

internal sealed record MethodCheckTargetInstrumentHttpDto(
    string? InstrumentId,
    string? DisplayName,
    string? Model,
    string? ProtocolModel,
    string? SerialNumber,
    bool IsEnabled,
    bool IsVerified,
    string InstrumentLinkState,
    string InstrumentState,
    bool CanAcceptNewWork);

internal sealed record AcquisitionMethodCheckHttpResponse(
    bool IsCompatible,
    bool CanStartAcquisition,
    MethodCheckTargetInstrumentHttpDto TargetInstrument,
    WavelengthScanMethodRevision Revision,
    IReadOnlyList<MethodCompatibilityIssueHttpDto> CompatibilityIssues,
    IReadOnlyList<MethodCompatibilityIssueHttpDto> ReadinessBlockingReasons);

internal sealed record AcquisitionSpectrumHttpResponse(
    Guid AcquisitionId,
    Guid? ArtifactId,
    bool IsPartial,
    int PointCount,
    string XUnit,
    string YUnit,
    IReadOnlyList<SpectrumPointJsonDto> Points);
