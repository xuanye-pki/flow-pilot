namespace FlowPilot.Modules.Workflow.Contracts;

public sealed record ChiantiStep(string Id, string Name);
public sealed record ChiantiScanPlan(int StartWavelengthNm, int EndWavelengthNm, int IntervalNm, uint ScanSpeedCode);
public sealed record ChiantiBinding(
    string SpectrumStepId, string SpectrumOutput, double PathLengthMm, int[] WavelengthsNm, string AlgorithmVersion);
public sealed record ChiantiPlan(
    string Name, ChiantiStep[] Steps, ChiantiScanPlan Scan, ChiantiBinding Binding, string SimulatorSource);
public sealed record ChiantiVersion(Guid VersionId, int Revision, DateTimeOffset PublishedAtUtc, ChiantiPlan Plan);
public sealed record ChiantiDefinition(ChiantiPlan Draft, ChiantiVersion? Published);
public sealed record ChiantiSampleSnapshot(Guid SampleId, string Number, string Name);

public sealed record ChiantiPreparation(
    Guid WaitId, string Reason, DateTimeOffset WaitingSinceUtc, DateTimeOffset? ConfirmedAtUtc = null, string? OperatorName = null);

public sealed record ChiantiResult(
    Guid ResultId, Guid CalculationId, Guid AcquisitionId, Guid ArtifactId, Guid OperationId, string ContentSha256,
    string SimulatorSource, int PointCount,
    double PathLengthMm, string AlgorithmVersion, double ColourIntensity, DateTimeOffset RegisteredAtUtc);

public sealed record ChiantiStepExecution(ChiantiStep Step, string State);
public sealed record ChiantiRegistration(Guid ResultId, DateTimeOffset RegisteredAtUtc);
public sealed record ChiantiSavedSpectrum(Guid AcquisitionId, Guid ArtifactId, Guid OperationId, int PointCount);
public sealed record ChiantiScanOutput(string StepId, string Port, string SimulatorSource, ChiantiSavedSpectrum Spectrum);

public sealed record ChiantiRun(
    Guid RunId, ChiantiSampleSnapshot Sample, ChiantiVersion Workflow, ChiantiPreparation Preparation, Guid CalculationId,
    string State, Guid? AcquisitionId = null, ChiantiRegistration? Registration = null, string? FailureReason = null,
    ChiantiScanOutput? ScanOutput = null)
{
    public ChiantiResult? Result { get; init; }
    public IReadOnlyList<ChiantiStepExecution> Steps => Workflow.Plan.Steps.Select(step => new ChiantiStepExecution(
        step, step.Id switch
        {
            "preparation" => Preparation.ConfirmedAtUtc is null ? "Waiting" : "Completed",
            "visible-scan" when State == "Scanning" && AcquisitionId is null => "Starting",
            "visible-scan" when State == "Scanning" => "Running",
            "visible-scan" when ScanOutput is not null => "Completed",
            "visible-scan" when State is "Calculating" or "Completed" => "Completed",
            "colour-intensity" when State == "Calculating" => "Running",
            "colour-intensity" or "register-result" when State == "Completed" => "Completed",
            _ => "Pending",
        })).ToArray();
}

public sealed record ChiantiHistoryItem(
    Guid ResultId, Guid RunId, ChiantiSampleSnapshot Sample, int Revision, DateTimeOffset RegisteredAtUtc);

public interface IChiantiReplay
{
    Task<ChiantiDefinition> GetDefinitionAsync(CancellationToken ct);
    Task<ChiantiVersion> PublishAsync(CancellationToken ct);
    Task<ChiantiRun> StartAsync(ChiantiSampleSnapshot sample, ChiantiVersion version, CancellationToken ct);
    Task<ChiantiRun?> ConfirmPreparationAsync(Guid runId, string operatorName, CancellationToken ct);
    Task<ChiantiRun?> GetRunAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<ChiantiHistoryItem>> ListResultsAsync(CancellationToken ct);
    Task<ChiantiRun?> GetResultAsync(Guid id, CancellationToken ct);
    Task AdvanceAsync(CancellationToken ct);
}

public sealed record ChiantiScanStart(Guid? AcquisitionId, string? Failure);
public sealed record ChiantiScanStatus(ChiantiSavedSpectrum? Spectrum, string? Failure);
public sealed record ChiantiCalculation(
    Guid AcquisitionId, Guid ArtifactId, Guid OperationId, string ContentSha256,
    int PointCount, double PathLengthMm, string AlgorithmVersion, double ColourIntensity);

public interface IChiantiReplayActivities
{
    Task<ChiantiScanStart> StartScanAsync(Guid runId, ChiantiScanPlan plan, string sampleNumber, CancellationToken ct);
    Task<ChiantiScanStatus> ObserveScanAsync(Guid acquisitionId, CancellationToken ct);
    Task CalculateAsync(Guid calculationId, ChiantiSavedSpectrum spectrum, ChiantiPlan plan, CancellationToken ct);
    Task<ChiantiCalculation?> ReadCalculationAsync(Guid calculationId, CancellationToken ct);
}
