using System.Text.Json.Serialization;

namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record IndependentCalculationRequest(Guid RequestId, Guid ArtifactId, string ConfigId, double PathLengthMm);

public sealed record WorkflowCalculationOrigin(Guid RunId, string CalculationNodeId, Guid AcquisitionId,
    Guid OperationId, int PointCount, string InstrumentId);

public sealed record CalculationInput(Guid ArtifactId, Guid AcquisitionId, Guid OperationId, string ContentSha256,
    int PointCount, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? PathLengthMm,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CalculationSampleInput? SampleInput = null);

public sealed record CalculationSampleField(string Name, string Type, string? Unit);
public sealed record CalculationSampleValue(string Name, string? Unit, double Value);
public sealed record CalculationSampleInput(Guid AnalysisScopeId, Guid RowId, Guid InputRevisionId,
    IReadOnlyList<CalculationSampleValue> Fields);
public sealed record CalculationSpectrumDeclaration(string Name, string Type, string Unit, string SourceNodeId, string SourcePortId);

public sealed record ScalarBinding(string Name, string Source, string Unit, int? WavelengthNm = null);

public sealed record FunctionVersion(string Name, int Arity, string Version);

public sealed record ExpressionStepSnapshot(string ProcessorId, string ProcessorVersion, string FormulaRevision,
    string Formula, string ParserVersion, string ExpressionSemanticsVersion, IReadOnlyList<FunctionVersion> Functions,
    IReadOnlyList<ScalarBinding> Bindings, string Output, string? OutputUnit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RegisterResult = null);

public sealed record MethodProcessingSource(
    string BindingMode,
    Guid MethodRevisionId,
    Guid MethodId,
    string MethodName,
    int MethodRevisionNumber,
    string InstrumentModel,
    string MethodType);

public sealed record ProcessingConfigSnapshot(string ConfigId, string FormulaRevision, string NumericPolicy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ReferencePathLengthMm,
    IReadOnlyList<ExpressionStepSnapshot> Steps,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FormatVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CalculationSpectrumDeclaration? Spectrum = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CalculationSampleField>? SampleFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodProcessingSource? MethodSource = null);

public sealed record CalculationReading(int WavelengthNm, double Absorbance, double NormalizedAbsorbance);

public sealed record CalculationResult(double Value, string? Unit, IReadOnlyList<CalculationReading> Readings,
    IReadOnlyDictionary<string, double> ScalarValues, CalculationProvenance? Provenance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CalculationOutput>? Outputs = null);

public sealed record CalculationOutput(int StepNumber, string VariableName, string? Unit, double Value);

public sealed record CalculationProvenance(Guid CalculationId, Guid AttemptId, string NumericPolicy,
    IReadOnlyList<ExecutedStepVersion> Steps);

public sealed record ExecutedStepVersion(string ProcessorId, string ProcessorVersion, string ParserVersion,
    string ExpressionSemanticsVersion, IReadOnlyList<FunctionVersion> Functions);

public sealed record CalculationResultManifest(Guid ArtifactId, string FormatId, string ContentSha256, long ByteLength);

public sealed record CalculationDiagnostic(string Code, string Message);

public sealed record CalculationRecovery(string State, CalculationDiagnostic Diagnostic);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CalculationArtifactState>))]
public enum CalculationArtifactState { Available, NotPublished, Missing, Corrupt }

public sealed record CalculationArtifactDownload(CalculationArtifactState State,
    CalculationResultManifest? Manifest = null, byte[]? Content = null);

public sealed record CalculationExecution(Guid CalculationId, Guid? RequestId, WorkflowCalculationOrigin? Workflow,
    CalculationInput Input, ProcessingConfigSnapshot Config, string Status, CalculationResult? Result = null,
    CalculationResultManifest? ResultManifest = null, CalculationDiagnostic? Diagnostic = null,
    CalculationRecovery? Recovery = null, CalculationArtifactState? ArtifactState = null,
    CalculationProvenance? Provenance = null);

public sealed record PublishedProcessingConfigSummary(
    string ConfigId,
    string DisplayName,
    string FormulaRevision,
    string OutputUnit,
    double ReferencePathLengthMm);

public interface IScientificCalculations
{
    IReadOnlyList<PublishedProcessingConfigSummary> ListPublishedConfigs();
    PublishedProcessingConfigSummary? FindPublishedConfig(string configId);
    Task<CalculationExecution> AcceptAsync(IndependentCalculationRequest request, WorkflowCalculationOrigin? workflow,
        CancellationToken ct = default);
    Task<CalculationExecution> AcceptWorkflowFormulaAsync(Guid artifactId, WorkflowCalculationOrigin origin,
        ProcessingConfigSnapshot config, CalculationSampleInput? sampleInput, CancellationToken ct = default);
    Task<CalculationExecution?> FindWorkflowCalculationAsync(Guid runId, string nodeId, CancellationToken ct = default);
    Task<CalculationExecution> ResumeAsync(Guid calculationId, CancellationToken ct = default);
    Task<CalculationExecution?> GetAsync(Guid calculationId, CancellationToken ct = default);
    Task<CalculationArtifactDownload> DownloadAsync(Guid calculationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListPendingIndependentAsync(CancellationToken ct = default);
}

public sealed class CalculationRequestException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class CalculationRequestConflictException() : Exception("请求身份已绑定到其他科学输入或配置。");

public sealed class CalculationInputIntegrityException(string message, Exception cause) : Exception(message, cause);

public sealed record FrozenSpectrum(CalculationInput Input, string WavelengthUnit, string SignalUnit,
    IReadOnlyList<double> Wavelengths, IReadOnlyList<double> Signal, FormulaSpectrum? PhoenixSamplingGrid = null);

// Server connects these ports to the public Scientific Data contracts without linking the modules.
public interface ICalculationSpectrumSource
{
    Task<FrozenSpectrum> ReadAsync(Guid artifactId, double? pathLengthMm, WorkflowCalculationOrigin? workflow,
        CancellationToken ct);
}

public interface ICalculationArtifactStore
{
    Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid calculationId, CancellationToken ct);
    Task<CalculationResultManifest> CommitAsync(Guid calculationId, byte[] content, CancellationToken ct);
}

// Compatibility projection for the existing Chianti result endpoint.
public sealed record ColourIntensityInput(Guid RunId, string CalculationNodeId, Guid AcquisitionId, Guid ArtifactId,
    Guid OperationId, string ContentSha256, int PointCount, double PathLengthMm);

public sealed record ColourIntensityCalculation(Guid CalculationId, ColourIntensityInput Input, string AlgorithmVersion,
    double ReferencePathLengthMm, IReadOnlyList<CalculationReading> Readings, double Value,
    ProcessingConfigSnapshot Config, CalculationResultManifest ResultManifest);
