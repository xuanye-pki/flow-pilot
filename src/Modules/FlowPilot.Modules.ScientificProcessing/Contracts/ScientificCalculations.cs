namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record IndependentCalculationRequest(Guid RequestId, Guid ArtifactId, string ConfigId, double PathLengthMm);

public sealed record WorkflowCalculationOrigin(Guid RunId, string CalculationNodeId, Guid AcquisitionId,
    Guid OperationId, int PointCount, string InstrumentId);

public sealed record CalculationInput(Guid ArtifactId, Guid AcquisitionId, Guid OperationId, string ContentSha256,
    int PointCount, double PathLengthMm);

public sealed record ScalarBinding(string Name, string Source, string Unit, int? WavelengthNm = null);

public sealed record FunctionVersion(string Name, int Arity, string Version);

public sealed record ExpressionStepSnapshot(string ProcessorId, string ProcessorVersion, string FormulaRevision,
    string Formula, string ParserVersion, string ExpressionSemanticsVersion, IReadOnlyList<FunctionVersion> Functions,
    IReadOnlyList<ScalarBinding> Bindings, string Output, string OutputUnit);

public sealed record ProcessingConfigSnapshot(string ConfigId, string FormulaRevision, string NumericPolicy,
    double ReferencePathLengthMm, IReadOnlyList<ExpressionStepSnapshot> Steps);

public sealed record CalculationReading(int WavelengthNm, double Absorbance, double NormalizedAbsorbance);

public sealed record CalculationResult(double Value, string Unit, IReadOnlyList<CalculationReading> Readings,
    IReadOnlyDictionary<string, double> ScalarValues);

public sealed record CalculationResultManifest(Guid ArtifactId, string FormatId, string ContentSha256, long ByteLength);

public sealed record CalculationDiagnostic(string Code, string Message);

public sealed record CalculationExecution(Guid CalculationId, Guid? RequestId, WorkflowCalculationOrigin? Workflow,
    CalculationInput Input, ProcessingConfigSnapshot Config, string Status, CalculationResult? Result = null,
    CalculationResultManifest? ResultManifest = null, CalculationDiagnostic? Diagnostic = null);

public interface IScientificCalculations
{
    Task<CalculationExecution> AcceptAsync(IndependentCalculationRequest request, WorkflowCalculationOrigin? workflow,
        CancellationToken ct = default);
    Task<CalculationExecution> ResumeAsync(Guid calculationId, CancellationToken ct = default);
    Task<CalculationExecution?> GetAsync(Guid calculationId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct = default);
}

public sealed class CalculationRequestException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class CalculationRequestConflictException() : Exception("请求身份已绑定到其他科学输入或配置。");

public sealed record FrozenSpectrum(CalculationInput Input, string WavelengthUnit, string SignalUnit,
    IReadOnlyList<double> Wavelengths, IReadOnlyList<double> Signal);

// Server connects these ports to the public Scientific Data contracts without linking the modules.
public interface ICalculationSpectrumSource
{
    Task<FrozenSpectrum> ReadAsync(Guid artifactId, double pathLengthMm, WorkflowCalculationOrigin? workflow,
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
