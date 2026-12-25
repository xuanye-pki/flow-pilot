using System.Text.Json;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Server.Integration;

internal sealed class ManagedCalculationSpectrumSource(IManagedSpectrumStorage storage, ISpSpectrumCodec codec)
    : ICalculationSpectrumSource
{
    private static readonly JsonSerializerOptions MethodJson = new(JsonSerializerDefaults.Web);

    public async Task<FrozenSpectrum> ReadAsync(Guid artifactId, double? pathLengthMm, WorkflowCalculationOrigin? workflow,
        CancellationToken ct)
    {
        (ArtifactRecord Artifact, byte[] Content)? published;
        try
        {
            published = await storage.ReadArtifactBytesAsync(artifactId, ct);
        }
        catch (InvalidDataException ex)
        {
            throw new CalculationInputIntegrityException("正式原谱的完整性校验失败。", ex);
        }

        if (published is not { } source || source.Artifact.ArtifactId != artifactId)
        {
            if (workflow is null)
            {
                throw new CalculationRequestException("SpectrumNotFound", "未找到指定的正式原谱。");
            }
            throw new CalculationRequestException("SpectrumNotFound", "未找到与扫描节点交接记录一致的正式原谱。");
        }

        if (source.Artifact.IsPartial || source.Artifact.FormatId != ManagedStorageOptions.DefaultArtifactFormatId ||
            (workflow is not null && (source.Artifact.CommitOperationId != workflow.OperationId ||
                source.Artifact.PointCount != workflow.PointCount)))
        {
            throw new InvalidDataException("正式原谱不完整、格式错误或与扫描节点交接记录不一致。");
        }

        SpSpectrumDocument document;
        try
        {
            document = codec.Decode(source.Content);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("无法解码正式原谱。", ex);
        }

        var metadata = document.AcquisitionMetadata;
        if (metadata is null || metadata.IsPartial ||
            !Guid.TryParse(metadata.AcquisitionId, out var acquisitionId) || acquisitionId == Guid.Empty ||
            !Guid.TryParse(metadata.OperationId, out var operationId) || operationId != source.Artifact.CommitOperationId ||
            metadata.ReceivedPointCount != source.Artifact.PointCount ||
            (workflow is not null && (metadata.InstrumentId != workflow.InstrumentId || acquisitionId != workflow.AcquisitionId)))
        {
            throw new InvalidDataException("正式原谱的采集来源与登记信息或扫描节点交接记录不一致。");
        }

        var input = new CalculationInput(artifactId, acquisitionId, operationId, source.Artifact.ContentSha256,
            source.Artifact.PointCount, pathLengthMm);
        if (!document.DSets.TryGetValue(SpDSetNames.Spectrum, out var spectrum))
        {
            return new(input, "", "", [], []);
        }

        var unit = spectrum.Y.UnitType switch
        {
            SpUnitType.Absorbance => "Abs",
            SpUnitType.PercentTransmittance => "%T",
            SpUnitType.Intensity => "Energy",
            _ => spectrum.Y.UnitType.ToString(),
        };
        return new(input, spectrum.X.UnitType == SpUnitType.Nanometer ? "nm" : spectrum.X.UnitType.ToString(),
            unit, spectrum.X.Values, spectrum.Y.Values, workflow is null ? null : ReadPhoenixGrid(metadata, unit));
    }

    private static FormulaSpectrum? ReadPhoenixGrid(SpAcquisitionMetadata metadata, string unit)
    {
        if (metadata.WavelengthEncoding is null)
            return null;
        if (metadata.WavelengthEncoding != SpAcquisitionMetadata.PhoenixBinary32WavelengthEncoding)
            throw new InvalidDataException("正式原谱包含不支持的波长坐标编码。");

        try
        {
            if (metadata.MethodSnapshotJson is { } json &&
                JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(json, MethodJson) is { } method &&
                method.StartWavelengthNm is >= 190 and <= 1100 && method.EndWavelengthNm is >= 190 and <= 1100 &&
                method.IntervalNm is >= 0.05 and <= 10)
                return new(method.StartWavelengthNm, method.EndWavelengthNm, method.IntervalNm, unit);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("正式 Phoenix 原谱的冻结采样网格无法读取。", ex);
        }

        throw new InvalidDataException("正式 Phoenix 原谱缺少有效的冻结采样网格。");
    }
}

internal sealed class ManagedCalculationArtifactStore(ICalculationArtifactStorage storage) : ICalculationArtifactStore
{
    public async Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid calculationId, CancellationToken ct) =>
        await storage.ReadAsync(calculationId, ct) is { } published ? (Map(published.Artifact), published.Content) : null;

    public async Task<CalculationResultManifest> CommitAsync(Guid calculationId, byte[] content, CancellationToken ct) =>
        Map(await storage.CommitAsync(calculationId, content, ct));

    private static CalculationResultManifest Map(CalculationArtifact artifact) =>
        new(artifact.ArtifactId, artifact.FormatId, artifact.ContentSha256, artifact.ByteLength);
}

internal sealed class ScientificCalculationRecovery(IScientificCalculations calculations,
    ILogger<ScientificCalculationRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                foreach (var id in await calculations.ListPendingIndependentAsync(stoppingToken))
                {
                    try
                    {
                        await calculations.ResumeAsync(id, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Could not recover scientific calculation {CalculationId}.", id);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not find pending scientific calculations.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
