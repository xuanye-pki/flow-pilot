using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Endpoints;

public sealed record WorkflowRegisteredAcquisition(
    string ScanNodeId,
    string ScanNodeTitle,
    Guid AcquisitionId,
    Guid RequestId,
    Guid? OperationId,
    string InstrumentId,
    Guid? ArtifactId,
    int ReceivedPointCount,
    int ExpectedPointCount,
    PassiveScanMethodSnapshot MethodSnapshot);

public sealed record WorkflowRegisteredResult(
    string CalculationNodeId,
    string CalculationNodeTitle,
    Guid CalculationId,
    CalculationInput Input,
    ProcessingConfigSnapshot Config,
    CalculationResult Result,
    CalculationResultManifest ResultManifest,
    CalculationProvenance? Provenance,
    int? StepNumber = null,
    string? VariableName = null);

public sealed record WorkflowRegisteredConfirmation(
    string NodeId,
    string NodeTitle,
    string Role,
    string Instruction,
    Guid WaitId,
    Guid ResponseKey,
    string OperatorName,
    DateTimeOffset ConfirmedAtUtc,
    string NextNodeId);

public sealed record WorkflowRegistrationRecord(
    Guid RunId,
    WorkflowSampleSnapshot Sample,
    WorkflowRevisionSummary Revision,
    string WorkflowTitle,
    string RegistrationNodeId,
    DateTimeOffset RegisteredAtUtc,
    IReadOnlyList<WorkflowRegisteredAcquisition> Acquisitions,
    IReadOnlyList<WorkflowRegisteredResult> Results,
    IReadOnlyList<WorkflowRegisteredConfirmation> Confirmations);

internal sealed record ScanTargetResponse(WorkflowScanTarget? Target);
internal sealed record BeginScanRequest(string? InstrumentId);
internal sealed record CreateSampleRequest(string? Name);
internal sealed record StartWorkflowRunRequest(Guid SampleId, Guid RevisionId);
internal sealed record ConfirmPreparationRequest(
    Guid ResponseKey,
    string? OperatorName,
    string? InstrumentId = null,
    WorkflowSampleInputSubmission? SampleInput = null);
