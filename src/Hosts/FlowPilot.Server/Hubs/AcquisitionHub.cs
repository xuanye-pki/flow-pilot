using System.Text.Json.Serialization;
using FlowPilot.Modules.Measurement.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace FlowPilot.Server.Hubs;

public static class AcquisitionHubServiceCollectionExtensions
{
    public static ISignalRServerBuilder AddFlowPilotSignalR(this IServiceCollection services) =>
        services.AddSignalR().AddJsonProtocol(options =>
        {
            if (!options.PayloadSerializerOptions.Converters.OfType<JsonStringEnumConverter>().Any())
            {
                options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            }
        });
}

public static class AcquisitionHubGroups
{
    public static string ForInstrument(string instrumentId) =>
        $"instrument:{instrumentId.Trim()}";

    public static string ForAcquisition(Guid acquisitionId) =>
        $"acquisition:{acquisitionId:D}";
}

public static class AcquisitionHubEvents
{
    public const string AcquisitionUpdated = "AcquisitionUpdated";
    public const string SpectrumChunkStaged = "SpectrumChunkStaged";
    public const string SystemStatusChanged = "SystemStatusChanged";
    public const string InstrumentTelemetryUpdated = "InstrumentTelemetryUpdated";
}

public sealed record AcquisitionUpdatedHubEvent(
    Guid AcquisitionId,
    string InstrumentId,
    AcquisitionState State,
    string StateName,
    SpectrumCoverageState CoverageState,
    string CoverageStateName,
    int ReceivedPointCount,
    int ExpectedPointCount,
    Guid? ArtifactId,
    string? FailureReason,
    string? SampleLabel,
    long Version,
    DateTimeOffset UpdatedAtUtc);

public sealed record SpectrumPointJsonDto(
    double WavelengthNm,
    double? SignalValue);

public sealed record SpectrumChunkStagedHubEvent(
    Guid AcquisitionId,
    int StartIndex,
    IReadOnlyList<SpectrumPointJsonDto> Points,
    int TotalReceivedPoints,
    string? YUnit = null);

public sealed record SystemStatusChangedHubEvent(
    string InstrumentId,
    string GateState,
    string? Reason,
    DateTimeOffset TimestampUtc);

public sealed record InstrumentTelemetryUpdatedHubEvent(
    string InstrumentId,
    InstrumentTelemetryDto? Telemetry,
    DateTimeOffset TimestampUtc);

public sealed record InstrumentCellChangerTelemetryDto(
    int? Position,
    string? Model);

public sealed record InstrumentTelemetryAccessoriesDto(
    InstrumentCellChangerTelemetryDto? CellChanger = null);

public sealed record InstrumentTelemetryDto(
    double? WavelengthNm,
    double? MeasurementValue,
    string OrdinateUnit,
    int? SampleAdc,
    int? ReferenceAdc,
    double? SlitWidthNm,
    string SlitUnit,
    bool? UvLampOn,
    bool? VisibleLampOn,
    InstrumentTelemetryAccessoriesDto? Accessories = null,
    DateTimeOffset? ObservedAtUtc = null);

/// <summary>
/// Non-authoritative real-time SignalR hub (WebSocket transport) for acquisition progress,
/// discrete wavelength preview deltas, and instrument runtime gate changes.
/// </summary>
public sealed class AcquisitionHub : Hub
{
    public async Task SubscribeInstrument(string instrumentId)
    {
        if (string.IsNullOrWhiteSpace(instrumentId))
        {
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, AcquisitionHubGroups.ForInstrument(instrumentId))
            .ConfigureAwait(false);
    }

    public async Task UnsubscribeInstrument(string instrumentId)
    {
        if (string.IsNullOrWhiteSpace(instrumentId))
        {
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AcquisitionHubGroups.ForInstrument(instrumentId))
            .ConfigureAwait(false);
    }

    public async Task SubscribeAcquisition(Guid acquisitionId)
    {
        if (acquisitionId == Guid.Empty)
        {
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, AcquisitionHubGroups.ForAcquisition(acquisitionId))
            .ConfigureAwait(false);
    }

    public async Task UnsubscribeAcquisition(Guid acquisitionId)
    {
        if (acquisitionId == Guid.Empty)
        {
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AcquisitionHubGroups.ForAcquisition(acquisitionId))
            .ConfigureAwait(false);
    }
}
