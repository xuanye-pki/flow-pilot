using System.Text.Json;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Server.Integration;

/// <summary>
/// Implements Measurement's IAcquisitionScientificDataPort using ScientificData's public Contracts ONLY.
/// </summary>
internal sealed class ScientificDataAcquisitionPortAdapter(
    IManagedSpectrumStorage storage,
    IDurableFilePublisher durableFilePublisher) : IAcquisitionScientificDataPort
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ArtifactPublicationReadiness> GetArtifactPublicationReadinessAsync(
        CancellationToken cancellationToken = default)
    {
        var readiness = await durableFilePublisher
            .GetFormalPublicationReadinessAsync(cancellationToken)
            .ConfigureAwait(false);
        return new ArtifactPublicationReadiness(readiness.IsReady, readiness.Reason);
    }

    public async Task EnsureCommitOperationAsync(
        Guid commitOperationId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        await storage.EnsureCommitOperationAsync(
            new BeginCommitOperationRequest(commitOperationId, operationId),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<StageChunkOutcome> StageChunkAsync(
        StageChunkCommand command,
        CancellationToken cancellationToken = default)
    {
        var points = new SpectrumChunkPoint[command.Points.Count];
        for (var i = 0; i < command.Points.Count; i++)
        {
            points[i] = new SpectrumChunkPoint(command.Points[i].WavelengthNm, command.Points[i].SignalValue);
        }

        var result = await storage.ReceiveChunkAsync(
            new ReceiveSpectrumChunkRequest(
                command.CommitOperationId,
                command.OperationId,
                command.StreamId,
                command.ChunkIndex,
                command.StartIndex,
                points),
            cancellationToken).ConfigureAwait(false);

        var durableAck = result.Status is ChunkReceiveStatus.Accepted or ChunkReceiveStatus.IdempotentReplay
            && result.Ack is { AckLevel: ChunkAckLevel.StagingDurable };

        return new StageChunkOutcome(
            DurableAckGranted: durableAck,
            ConflictQuarantined: result.Status == ChunkReceiveStatus.ConflictQuarantined,
            PointCount: result.Ack?.PointCount ?? 0,
            DiagnosticMessage: result.DiagnosticMessage);
    }

    public async Task<PublishArtifactOutcome> SealAndPublishAsync(
        PublishArtifactCommand command,
        CancellationToken cancellationToken = default)
    {
        var (yDimensionName, yUnitType) = ResolveYDimension(
            command.MethodSnapshot.MeasurementMode,
            command.MethodSnapshot.SourceKind);
        var metadata = new SealSpectrumMetadata
        {
            SpectrumId = command.AcquisitionId.ToString("D"),
            Alias = string.IsNullOrWhiteSpace(command.SampleLabel)
                ? $"Scan-{command.AcquisitionId:N}"
                : command.SampleLabel,
            Technique = SpTechnique.UV,
            IsCopyrighted = false,
            SavePermission = SpSavePermission.Given,
            IncludeEsChecksum = true,
            XDimensionName = "Wavelength",
            XUnitType = SpUnitType.Nanometer,
            YDimensionName = yDimensionName,
            YUnitType = yUnitType,
            AcquisitionMetadata = new SpAcquisitionMetadata
            {
                WavelengthEncoding = SpAcquisitionMetadata.PhoenixBinary32WavelengthEncoding,
                IsPartial = command.IsPartial,
                ExpectedPointCount = command.MethodSnapshot.ExpectedPointCount,
                NominalStartWavelengthNm = command.MethodSnapshot.StartWavelengthNm,
                NominalEndWavelengthNm = command.MethodSnapshot.EndWavelengthNm,
                InstrumentId = command.InstrumentId,
                AcquisitionId = command.AcquisitionId.ToString("D"),
                OperationId = command.OperationId.ToString("D"),
                MethodSnapshotJson = JsonSerializer.Serialize(command.MethodSnapshot, SnapshotJsonOptions),
                MethodSnapshotSummary = BuildMethodSnapshotSummary(command.MethodSnapshot),
                AcquiredAtUtc = command.AcquiredAtUtc,
            },
        };

        var result = await storage.SealAndPublishAsync(
            new SealAndPublishRequest(
                command.CommitOperationId,
                command.StreamId,
                command.IsPartial,
                metadata,
                ExpectedPointCount: command.IsPartial ? null : command.MethodSnapshot.ExpectedPointCount),
            cancellationToken).ConfigureAwait(false);

        var committed = result.Status is SealAndPublishStatus.Committed or SealAndPublishStatus.IdempotentReplay
            && result.Receipt is not null;

        return new PublishArtifactOutcome(
            Committed: committed,
            ArtifactId: result.Receipt?.Artifact.ArtifactId,
            PointCount: result.Receipt?.Artifact.PointCount ?? 0,
            IsPartial: result.Receipt?.Artifact.IsPartial ?? command.IsPartial,
            ContentSha256: result.Receipt?.Artifact.ContentSha256,
            DiagnosticMessage: result.DiagnosticMessage,
            PublicationDeferred: result.Status == SealAndPublishStatus.DeferredDurabilityUnavailable);
    }

    public async Task CloseFailedAsync(
        Guid commitOperationId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        await storage.CloseFailedAsync(
            new CloseFailedRequest(commitOperationId, Reason: reason),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ReadSpectrumOutcome?> ReadArtifactSpectrumAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default)
    {
        var artifact = await storage.GetArtifactAsync(artifactId, cancellationToken).ConfigureAwait(false);
        if (artifact is null)
        {
            return null;
        }

        var doc = await storage.ReadArtifactSpectrumAsync(artifactId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!doc.DSets.TryGetValue("Spectrum", out var dset))
        {
            dset = doc.DSets.Values.FirstOrDefault();
        }

        if (dset is null)
        {
            var fallbackYUnit = ResolveSnapshotResultUnit(doc.AcquisitionMetadata?.MethodSnapshotJson);
            return new ReadSpectrumOutcome(artifactId, artifact.IsPartial, "nm", fallbackYUnit, []);
        }

        var xs = dset.X.Values;
        var ys = dset.Y.Values;
        var count = Math.Min(xs.Length, ys.Length);
        var points = new SpectrumPointDto[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = new SpectrumPointDto(xs[i], ys[i]);
        }

        return new ReadSpectrumOutcome(
            artifactId,
            artifact.IsPartial,
            MapSpUnit(dset.X.UnitType),
            MapSpUnit(dset.Y.UnitType),
            points);
    }

    public async Task<IReadOnlyList<SpectrumPointDto>> ReadStagedSpectrumPointsAsync(
        Guid commitOperationId,
        string streamId,
        CancellationToken cancellationToken = default)
    {
        var staged = await storage.ReadStagedSpectrumPointsAsync(commitOperationId, streamId, cancellationToken).ConfigureAwait(false);
        var result = new SpectrumPointDto[staged.Count];
        for (var i = 0; i < staged.Count; i++)
        {
            result[i] = new SpectrumPointDto(staged[i].WavelengthNm, staged[i].SignalValue);
        }

        return result;
    }

    public async Task<ArtifactDownloadResult?> ReadArtifactBytesAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default)
    {
        var loaded = await storage.ReadArtifactBytesAsync(artifactId, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return null;
        }

        var (artifact, content) = loaded.Value;
        return new ArtifactDownloadResult(
            artifact.ArtifactId,
            $"{artifact.ArtifactId:D}.sp",
            artifact.ContentSha256,
            content);
    }

    private static string BuildMethodSnapshotSummary(PassiveScanMethodSnapshot snapshot)
    {
        var baseSummary =
            $"{snapshot.StartWavelengthNm:G}-{snapshot.EndWavelengthNm:G} nm, step {snapshot.IntervalNm:G} nm, speed code {snapshot.ScanSpeedCode}, mode {snapshot.MeasurementMode} ({snapshot.ResultUnit})";

        if (snapshot.MethodRevisionId is null)
        {
            return baseSummary;
        }

        var methodPart = !string.IsNullOrWhiteSpace(snapshot.MethodCode)
            ? $"{snapshot.MethodCode} V{snapshot.MethodRevisionNumber}"
            : $"V{snapshot.MethodRevisionNumber}";
        var slitPart = snapshot.SlitBandwidthNm.HasValue ? $", slit {snapshot.SlitBandwidthNm:G} nm" : string.Empty;
        var lampPart = (snapshot.UvLampEnabled, snapshot.VisibleLampEnabled) switch
        {
            (true, true) => $", UV+Vis (switch {snapshot.EffectiveLampSwitchWavelengthNm} nm)",
            (true, false) => ", UV only",
            (false, true) => ", Vis only",
            _ => string.Empty,
        };
        return $"{methodPart}: {baseSummary}{slitPart}{lampPart}";
    }

    private static (string YDimensionName, SpUnitType YUnitType) ResolveYDimension(string? measurementMode, string? sourceKind)
    {
        if (string.IsNullOrWhiteSpace(measurementMode))
        {
            if (string.Equals(sourceKind, "Manual", StringComparison.Ordinal))
            {
                return ("Absorbance", SpUnitType.Absorbance);
            }

            throw new ArgumentOutOfRangeException(
                nameof(measurementMode),
                measurementMode,
                "MeasurementMode is required to seal formal spectrum artifact.");
        }

        return measurementMode switch
        {
            PhoenixSpectrumQuantityConverter.AbsorbanceMode => ("Absorbance", SpUnitType.Absorbance),
            PhoenixSpectrumQuantityConverter.PercentTransmittanceMode => ("Transmittance", SpUnitType.PercentTransmittance),
            _ => throw new ArgumentOutOfRangeException(
                nameof(measurementMode),
                measurementMode,
                $"Unsupported measurement mode '{measurementMode}'."),
        };
    }

    private static string MapSpUnit(SpUnitType unitType) => unitType switch
    {
        SpUnitType.Nanometer => "nm",
        SpUnitType.Absorbance => "A",
        SpUnitType.PercentTransmittance => "%T",
        SpUnitType.PercentReflectance => "%R",
        _ => unitType.ToString(),
    };

    private static string ResolveSnapshotResultUnit(string? methodSnapshotJson)
    {
        if (string.IsNullOrWhiteSpace(methodSnapshotJson))
        {
            throw new InvalidDataException("Artifact spectrum dataset is missing and method snapshot metadata is absent.");
        }

        var snapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(methodSnapshotJson, SnapshotJsonOptions)
            ?? throw new InvalidDataException("Artifact method snapshot JSON deserialized to null.");

        if (!string.IsNullOrWhiteSpace(snapshot.ResultUnit))
        {
            return snapshot.ResultUnit;
        }

        if (string.IsNullOrWhiteSpace(snapshot.MeasurementMode))
        {
            if (string.Equals(snapshot.SourceKind, "Manual", StringComparison.Ordinal))
            {
                return "A";
            }

            throw new InvalidDataException("Artifact method snapshot is missing both ResultUnit and MeasurementMode.");
        }

        return snapshot.MeasurementMode switch
        {
            PhoenixSpectrumQuantityConverter.AbsorbanceMode => "A",
            PhoenixSpectrumQuantityConverter.PercentTransmittanceMode => "%T",
            _ => throw new ArgumentOutOfRangeException(
                nameof(methodSnapshotJson),
                snapshot.MeasurementMode,
                $"Unsupported measurement mode '{snapshot.MeasurementMode}' in artifact method snapshot."),
        };
    }
}
