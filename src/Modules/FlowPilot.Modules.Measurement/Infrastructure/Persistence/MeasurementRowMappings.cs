using System.Text.Json;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Measurement.Domain;

namespace FlowPilot.Modules.Measurement.Infrastructure.Persistence;

internal static class MeasurementRowMappings
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal const string AcquisitionColumns =
        """
        acquisition_id AS AcquisitionId,
        request_id AS RequestId,
        instrument_id AS InstrumentId,
        operation_id AS OperationId,
        sample_label AS SampleLabel,
        method_snapshot_json::text AS MethodSnapshotJson,
        coverage_state AS CoverageState,
        received_point_count AS ReceivedPointCount,
        expected_point_count AS ExpectedPointCount,
        artifact_id AS ArtifactId,
        state AS State,
        failure_reason AS FailureReason,
        version AS Version,
        created_at_utc AS CreatedAtUtc,
        updated_at_utc AS UpdatedAtUtc,
        method_id AS MethodId,
        method_revision_id AS MethodRevisionId,
        method_revision_number AS MethodRevisionNumber,
        measurement_mode AS MeasurementMode,
        result_unit AS ResultUnit,
        device_evidence_json::text AS DeviceEvidenceJson
        """;

    internal static AcquisitionRecord MapAcquisition(AcquisitionRow row)
    {
        var snapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(row.MethodSnapshotJson, JsonOptions)
            ?? throw new InvalidOperationException($"Invalid method_snapshot_json for acquisition '{row.AcquisitionId:D}'.");

        var sourceKind = string.IsNullOrWhiteSpace(snapshot.SourceKind)
            ? (row.MethodRevisionId.HasValue ? "PublishedMethod" : "Manual")
            : snapshot.SourceKind;
        var measurementMode = !string.IsNullOrWhiteSpace(row.MeasurementMode)
            ? row.MeasurementMode
            : !string.IsNullOrWhiteSpace(snapshot.MeasurementMode)
                ? snapshot.MeasurementMode
                : string.Equals(sourceKind, "Manual", StringComparison.Ordinal)
                    ? "Absorbance"
                    : throw new InvalidDataException($"Acquisition '{row.AcquisitionId:D}' is missing MeasurementMode.");
        var resultUnit = !string.IsNullOrWhiteSpace(row.ResultUnit)
            ? row.ResultUnit
            : !string.IsNullOrWhiteSpace(snapshot.ResultUnit)
                ? snapshot.ResultUnit
                : PassiveScanMethodRules.ResolveResultUnit(measurementMode, sourceKind);
        var normalizedSnapshot = snapshot with
        {
            SourceKind = sourceKind,
            ScanSpeedNmPerMin = snapshot.ScanSpeedNmPerMin ?? PassiveScanMethodRules.ResolveSpeedNmPerMin(snapshot.ScanSpeedCode),
            MeasurementMode = measurementMode,
            ResultUnit = resultUnit,
        };

        var deviceEvidence = !string.IsNullOrWhiteSpace(row.DeviceEvidenceJson)
            ? JsonSerializer.Deserialize<OpticalVerificationEvidence>(row.DeviceEvidenceJson, JsonOptions)
            : null;

        return new AcquisitionRecord(
            row.AcquisitionId,
            row.RequestId,
            row.InstrumentId,
            row.OperationId,
            row.SampleLabel,
            normalizedSnapshot,
            Enum.Parse<SpectrumCoverageState>(row.CoverageState, ignoreCase: false),
            row.ReceivedPointCount,
            row.ExpectedPointCount,
            row.ArtifactId,
            Enum.Parse<AcquisitionState>(row.State, ignoreCase: false),
            row.FailureReason,
            row.Version,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            RecoveryConfirmation: null,
            MethodId: row.MethodId ?? normalizedSnapshot.MethodId,
            MethodCode: normalizedSnapshot.MethodCode,
            MethodName: normalizedSnapshot.MethodName,
            MethodRevisionId: row.MethodRevisionId ?? normalizedSnapshot.MethodRevisionId,
            MethodRevisionNumber: row.MethodRevisionNumber ?? normalizedSnapshot.MethodRevisionNumber,
            MeasurementMode: measurementMode,
            ResultUnit: resultUnit,
            DeviceEvidence: deviceEvidence);
    }

    internal sealed class RequestRow
    {
        public Guid RequestId { get; init; }
        public string IdempotencyKey { get; init; } = string.Empty;
        public string InstrumentId { get; init; } = string.Empty;
        public string? SampleLabel { get; init; }
        public string MethodSnapshotJson { get; init; } = string.Empty;
        public string State { get; init; } = string.Empty;
        public long Version { get; init; }
    }

    internal sealed class AcquisitionRow
    {
        public Guid AcquisitionId { get; init; }
        public Guid RequestId { get; init; }
        public string InstrumentId { get; init; } = string.Empty;
        public Guid? OperationId { get; init; }
        public string? SampleLabel { get; init; }
        public string MethodSnapshotJson { get; init; } = string.Empty;
        public string CoverageState { get; init; } = string.Empty;
        public int ReceivedPointCount { get; init; }
        public int ExpectedPointCount { get; init; }
        public Guid? ArtifactId { get; init; }
        public string State { get; init; } = string.Empty;
        public string? FailureReason { get; init; }
        public long Version { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
        public Guid? MethodId { get; init; }
        public Guid? MethodRevisionId { get; init; }
        public int? MethodRevisionNumber { get; init; }
        public string? MeasurementMode { get; init; }
        public string? ResultUnit { get; init; }
        public string? DeviceEvidenceJson { get; init; }
    }
}
