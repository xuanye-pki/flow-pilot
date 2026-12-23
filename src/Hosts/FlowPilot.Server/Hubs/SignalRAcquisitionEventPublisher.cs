using FlowPilot.Modules.Measurement.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace FlowPilot.Server.Hubs;

/// <summary>
/// Best-effort, non-authoritative SignalR implementation of <see cref="IAcquisitionEventPublisher"/>.
/// Dropped or failed pushes are logged and swallowed so they can never affect authoritative
/// persistence or the background advancement loop.
/// </summary>
public sealed class SignalRAcquisitionEventPublisher(
    IHubContext<AcquisitionHub> hubContext,
    ILogger<SignalRAcquisitionEventPublisher> logger) : IAcquisitionEventPublisher
{
    private static readonly TimeSpan PushTimeout = TimeSpan.FromSeconds(2);

    private readonly IHubContext<AcquisitionHub> _hubContext = hubContext ?? throw new ArgumentNullException(nameof(hubContext));
    private readonly ILogger<SignalRAcquisitionEventPublisher> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async ValueTask PublishAcquisitionUpdatedAsync(
        AcquisitionRecord acquisition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(acquisition);

        var payload = new AcquisitionUpdatedHubEvent(
            AcquisitionId: acquisition.AcquisitionId,
            InstrumentId: acquisition.InstrumentId,
            State: acquisition.State,
            StateName: acquisition.State.ToString(),
            CoverageState: acquisition.CoverageState,
            CoverageStateName: acquisition.CoverageState.ToString(),
            ReceivedPointCount: acquisition.ReceivedPointCount,
            ExpectedPointCount: acquisition.ExpectedPointCount,
            ArtifactId: acquisition.ArtifactId,
            FailureReason: acquisition.FailureReason,
            SampleLabel: acquisition.SampleLabel,
            Version: acquisition.Version,
            UpdatedAtUtc: acquisition.UpdatedAtUtc);

        var groups = new[]
        {
            AcquisitionHubGroups.ForAcquisition(acquisition.AcquisitionId),
            AcquisitionHubGroups.ForInstrument(acquisition.InstrumentId),
        };

        await SendBestEffortAsync(
            ct => _hubContext.Clients.Groups(groups).SendAsync(AcquisitionHubEvents.AcquisitionUpdated, payload, ct),
            AcquisitionHubEvents.AcquisitionUpdated,
            acquisition.AcquisitionId.ToString("D"),
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask PublishSpectrumChunkStagedAsync(
        Guid acquisitionId,
        int startIndex,
        IReadOnlyList<SpectrumPointDto> points,
        int totalReceivedPoints,
        string? yUnit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(points);

        var jsonPoints = new SpectrumPointJsonDto[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            jsonPoints[i] = new SpectrumPointJsonDto(
                pt.WavelengthNm,
                double.IsFinite(pt.SignalValue) ? pt.SignalValue : null);
        }

        var payload = new SpectrumChunkStagedHubEvent(
            AcquisitionId: acquisitionId,
            StartIndex: startIndex,
            Points: jsonPoints,
            TotalReceivedPoints: totalReceivedPoints,
            YUnit: yUnit);

        var group = AcquisitionHubGroups.ForAcquisition(acquisitionId);

        await SendBestEffortAsync(
            ct => _hubContext.Clients.Group(group).SendAsync(AcquisitionHubEvents.SpectrumChunkStaged, payload, ct),
            AcquisitionHubEvents.SpectrumChunkStaged,
            acquisitionId.ToString("D"),
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask PublishSystemStatusChangedAsync(
        string instrumentId,
        string gateState,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(instrumentId))
        {
            return;
        }

        var payload = new SystemStatusChangedHubEvent(
            InstrumentId: instrumentId.Trim(),
            GateState: gateState,
            Reason: reason,
            TimestampUtc: DateTimeOffset.UtcNow);

        await SendBestEffortAsync(
            ct => _hubContext.Clients.All.SendAsync(AcquisitionHubEvents.SystemStatusChanged, payload, ct),
            AcquisitionHubEvents.SystemStatusChanged,
            instrumentId,
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask PublishInstrumentTelemetryUpdatedAsync(
        string instrumentId,
        object? telemetry,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(instrumentId))
        {
            return;
        }

        var payload = new InstrumentTelemetryUpdatedHubEvent(
            InstrumentId: instrumentId.Trim(),
            Telemetry: telemetry as InstrumentTelemetryDto,
            TimestampUtc: DateTimeOffset.UtcNow);

        await SendBestEffortAsync(
            ct => _hubContext.Clients.All.SendAsync(AcquisitionHubEvents.InstrumentTelemetryUpdated, payload, ct),
            AcquisitionHubEvents.InstrumentTelemetryUpdated,
            instrumentId,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task SendBestEffortAsync(
        Func<CancellationToken, Task> sendAction,
        string eventName,
        string targetKey,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(PushTimeout);
            await sendAction(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex,
                "Non-authoritative SignalR push '{EventName}' for '{TargetKey}' failed and was dropped.",
                eventName,
                targetKey);
        }
    }
}
