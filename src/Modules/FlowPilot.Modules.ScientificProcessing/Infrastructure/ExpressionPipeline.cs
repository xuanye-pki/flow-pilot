using FlowPilot.Modules.ScientificProcessing.Contracts;
using NCalc;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal static class PublishedProcessingConfigs
{
    private sealed record PublishedConfigEntry(ProcessingConfigSnapshot Snapshot, PublishedProcessingConfigSummary Summary);

    private static readonly IReadOnlyList<PublishedConfigEntry> Entries =
    [
        Entry("wine-colour-intensity/v1", "红酒色强 (v1)",
            new("wine-colour-intensity/v1", "wine-colour-intensity/v1",
                SequentialPipeline.NumericPolicy, 10,
                [new(ExpressionProcessor.Id, ExpressionProcessor.Version, "wine-colour-intensity/v1",
                    // Preserve the legacy binary64 sum, including addition to the initial positive zero.
                    "0 + [A420] * ([reference] / [path]) + [A520] * ([reference] / [path]) + [A620] * ([reference] / [path])",
                    ExpressionEngine.ParserVersion, ExpressionEngine.SemanticsVersion, [],
                    [new("A420", "absorbance", "Abs", 420), new("A520", "absorbance", "Abs", 520),
                        new("A620", "absorbance", "Abs", 620), new("reference", "referencePath", "mm"),
                        new("path", "actualPath", "mm")], "value", "Abs")])),
        Entry("wine-hue/v1", "红酒色调 (v1)",
            new("wine-hue/v1", "wine-hue/v1",
                SequentialPipeline.NumericPolicy, 10,
                [new(ExpressionProcessor.Id, ExpressionProcessor.Version, "wine-hue/v1",
                    "[A420] / [A520]", ExpressionEngine.ParserVersion, ExpressionEngine.SemanticsVersion, [],
                    [new("A420", "absorbance", "Abs", 420), new("A520", "absorbance", "Abs", 520)], "value", "1")])),
    ];

    private static readonly IReadOnlyDictionary<string, PublishedConfigEntry> ById =
        Entries.ToDictionary(entry => entry.Snapshot.ConfigId, StringComparer.Ordinal);

    private static readonly IReadOnlyList<PublishedProcessingConfigSummary> Summaries =
        Entries.Select(entry => entry.Summary).ToArray();

    private static PublishedConfigEntry Entry(string configId, string displayName, ProcessingConfigSnapshot snapshot) =>
        new(snapshot, new(configId, displayName, snapshot.FormulaRevision, snapshot.Steps[^1].OutputUnit!,
            snapshot.ReferencePathLengthMm!.Value));

    public static ProcessingConfigSnapshot? Find(string configId) => ById.GetValueOrDefault(configId)?.Snapshot;

    public static IReadOnlyList<PublishedProcessingConfigSummary> ListSummaries() => Summaries;

    public static PublishedProcessingConfigSummary? FindSummary(string configId) => ById.GetValueOrDefault(configId)?.Summary;
}

internal interface IScientificProcessor
{
    string ProcessorId { get; }
    string ProcessorVersion { get; }
    PreparedStep Prepare(ExpressionStepSnapshot step);
}

internal sealed record PreparedStep(ExecutedStepVersion Version,
    Func<IReadOnlyDictionary<string, double>, string?, ExactSpectrum?, double> Execute);

internal sealed class ExpressionProcessor(FunctionRegistry functions) : IScientificProcessor
{
    public const string Id = "expression";
    public const string Version = "1";

    public string ProcessorId => Id;
    public string ProcessorVersion => Version;

    public PreparedStep Prepare(ExpressionStepSnapshot step)
    {
        if (step.ParserVersion != ExpressionEngine.ParserVersion ||
            step.ExpressionSemanticsVersion != ExpressionEngine.SemanticsVersion)
        {
            throw new CalculationRequestException("FrozenVersionUnavailable", "冻结的表达式引擎版本不可用。");
        }

        var allowed = new List<TrustedFunction>(step.Functions.Count);
        foreach (var identity in step.Functions)
        {
            var function = functions.ResolveVersion(identity.Name, identity.Arity, identity.Version);
            allowed.Add(function ?? throw new CalculationRequestException(
                "FrozenVersionUnavailable", $"冻结的函数版本 {identity.Name}/{identity.Version} 不可用。"));
        }

        var registry = new FunctionRegistry(allowed);
        var engine = new ExpressionEngine(registry);
        var parsed = ExpressionEngine.Parse(step.Formula);
        return new(new(ProcessorId, ProcessorVersion, ExpressionEngine.ParserVersion, ExpressionEngine.SemanticsVersion,
            UsedFunctions(step, parsed)),
            (scalars, spectrumName, spectrum) => engine.Evaluate(parsed, scalars, spectrumName, spectrum));
    }

    internal static IReadOnlyList<FunctionVersion> UsedFunctions(ExpressionStepSnapshot step, LogicalExpression parsed) =>
        step.RegisterResult is null ? step.Functions :
        ExpressionEngine.FunctionSignatures(parsed).Distinct().OrderBy(key => key.Name, StringComparer.Ordinal)
            .ThenBy(key => key.Arity).Select(key =>
                step.Functions.Where(function => function.Name == key.Name && function.Arity == key.Arity).ToArray() is [var match]
                    ? match
                    : throw new CalculationRequestException("FrozenVersionUnavailable", $"缺少唯一的冻结函数 {key.Name}/{key.Arity}。")).ToArray();
}

internal sealed class SequentialPipeline(IEnumerable<IScientificProcessor> processors)
{
    public const string NumericPolicy = "finite-binary64/as-written/v1";
    public static SequentialPipeline Current { get; } = new([new ExpressionProcessor(FunctionRegistry.FormulaFunctions)]);

    private readonly Dictionary<(string, string), IScientificProcessor> registered =
        processors.ToDictionary(processor => (processor.ProcessorId, processor.ProcessorVersion));

    public Func<FrozenSpectrum, CalculationResult> Prepare(Guid calculationId, ProcessingConfigSnapshot config)
    {
        if (config.NumericPolicy != NumericPolicy)
        {
            throw new CalculationRequestException("FrozenVersionUnavailable", "冻结的数值策略不可用。");
        }
        if (config.Spectrum is not null && (config.FormatVersion != 2 || config.SampleFields is null ||
            !config.Steps.Any(step => step.RegisterResult == true)))
            throw new CalculationRequestException("FrozenVersionUnavailable", "冻结的工作流处理配置格式不可用。");

        var prepared = config.Steps.Select(step =>
            registered.TryGetValue((step.ProcessorId, step.ProcessorVersion), out var processor)
                ? processor.Prepare(step)
                : throw new CalculationRequestException("FrozenVersionUnavailable", "冻结的 Processor 版本不可用。")).ToArray();
        return spectrum =>
        {
            var attemptId = Guid.NewGuid();
            return (config.Spectrum is { } declaration ? ExecuteFormula(config, spectrum, declaration, prepared) :
                Execute(config, spectrum, prepared)) with
            {
                Provenance = new(calculationId, attemptId, NumericPolicy, prepared.Select(step => step.Version).ToArray()),
            };
        };
    }

    private static CalculationResult ExecuteFormula(ProcessingConfigSnapshot config, FrozenSpectrum spectrum,
        CalculationSpectrumDeclaration declaration, PreparedStep[] prepared)
    {
        if (spectrum.WavelengthUnit != "nm" || spectrum.SignalUnit != declaration.Unit)
            throw new InvalidDataException($"正式原谱的坐标单位与冻结声明 nm/{declaration.Unit} 不一致。");
        if (spectrum.Wavelengths.Count != spectrum.Input.PointCount || spectrum.Signal.Count != spectrum.Input.PointCount)
            throw new InvalidDataException("原谱实际点数与登记的点数不一致。");

        var input = new ExactSpectrum(spectrum.Wavelengths, spectrum.Signal, spectrum.PhoenixSamplingGrid);
        var variables = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var field in spectrum.Input.SampleInput?.Fields ?? [])
            variables.Add(field.Name, field.Value);
        var intermediate = new Dictionary<string, double>(StringComparer.Ordinal);
        var outputs = new List<CalculationOutput>();
        for (var index = 0; index < prepared.Length; index++)
        {
            var step = config.Steps[index];
            var value = prepared[index].Execute(variables, declaration.Name, input);
            variables.Add(step.Output, value);
            intermediate.Add(step.Output, value);
            if (step.RegisterResult == true)
                outputs.Add(new(index + 1, step.Output, step.OutputUnit, value));
        }

        var first = outputs[0];
        return new(first.Value, first.Unit, [], intermediate, Outputs: outputs);
    }

    private static CalculationResult Execute(ProcessingConfigSnapshot config, FrozenSpectrum spectrum, PreparedStep[] prepared)
    {
        if (spectrum.WavelengthUnit != "nm" || spectrum.SignalUnit != "Abs")
        {
            throw new InvalidDataException("正式原谱需要以 nm 表示波长并包含吸光度。");
        }

        if (spectrum.Input.PathLengthMm is not double path || config.ReferencePathLengthMm is not double reference ||
            !double.IsFinite(path) || path <= 0 || !double.IsFinite(reference / path))
        {
            throw new InvalidDataException("正式计算需要有效的实际光程。");
        }

        if (spectrum.Wavelengths.Count != spectrum.Input.PointCount || spectrum.Signal.Count != spectrum.Input.PointCount)
        {
            throw new InvalidDataException("原谱实际点数与登记的点数不一致。");
        }

        var readings = new Dictionary<int, CalculationReading>();
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        double value = 0;
        for (var index = 0; index < prepared.Length; index++)
        {
            var step = config.Steps[index];
            var scalars = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var binding in step.Bindings)
            {
                var scalar = binding switch
                {
                    { Source: "absorbance", Unit: "Abs", WavelengthNm: int wavelength } => Read(wavelength),
                    { Source: "referencePath", Unit: "mm" } => reference,
                    { Source: "actualPath", Unit: "mm" } => path,
                    _ => throw new InvalidDataException($"变量 {binding.Name} 的标量绑定无效。"),
                };
                scalars.Add(binding.Name, scalar);
                values.Add($"{step.Output}.{binding.Name}", scalar);
            }

            value = prepared[index].Execute(scalars, null, null);
        }

        return new(value, config.Steps[^1].OutputUnit, readings.Values.ToArray(), values);

        double Read(int wavelength)
        {
            if (readings.TryGetValue(wavelength, out var cached))
            {
                return cached.Absorbance;
            }

            CalculationReading? reading = null;
            for (var index = 0; index < spectrum.Wavelengths.Count; index++)
            {
                if (spectrum.Wavelengths[index] != wavelength)
                {
                    continue;
                }

                var raw = spectrum.Signal[index];
                var normalized = raw * (reference / path);
                if (reading is not null || !double.IsFinite(raw) || !double.IsFinite(normalized))
                {
                    throw new InvalidDataException($"正式原谱在 {wavelength} nm 处没有唯一的有效吸光度。");
                }

                reading = new(wavelength, raw, normalized);
            }

            readings.Add(wavelength, reading ?? throw new InvalidDataException($"正式原谱缺少 {wavelength} nm 处的有效吸光度。"));
            return readings[wavelength].Absorbance;
        }
    }
}
