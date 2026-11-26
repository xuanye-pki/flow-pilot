using FlowPilot.Modules.Measurement.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowPilot.Modules.Measurement.Infrastructure;

/// <summary>
/// Single Server background advancement loop combining in-memory Channel wakeup
/// with PeriodicTimer rescanning (default 2 s, page limit 50, per-item failure isolation).
/// </summary>
internal sealed class AcquisitionAdvancementWorker : BackgroundService
{
    private readonly IMeasurementAcquisitionService _acquisitionService;
    private readonly AdvancementSignalChannel _signalChannel;
    private readonly MeasurementAdvancementOptions _options;
    private readonly ILogger<AcquisitionAdvancementWorker> _logger;

    public AcquisitionAdvancementWorker(
        IMeasurementAcquisitionService acquisitionService,
        AdvancementSignalChannel signalChannel,
        MeasurementAdvancementOptions options,
        ILogger<AcquisitionAdvancementWorker>? logger = null)
    {
        _acquisitionService = acquisitionService ?? throw new ArgumentNullException(nameof(acquisitionService));
        _signalChannel = signalChannel ?? throw new ArgumentNullException(nameof(signalChannel));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<AcquisitionAdvancementWorker>.Instance;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableBackgroundWorker)
        {
            return;
        }

        var rescanInterval = _options.RescanInterval > TimeSpan.Zero
            ? _options.RescanInterval
            : TimeSpan.FromSeconds(2);
        var activeDelay = _options.ActivePollDelay > TimeSpan.Zero
            ? _options.ActivePollDelay
            : TimeSpan.FromMilliseconds(50);

        using var timer = new PeriodicTimer(rescanInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            int pendingCount = 0;
            try
            {
                pendingCount = await _acquisitionService.AdvancePendingAcquisitionsOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during acquisition advancement pass.");
            }

            if (pendingCount > 0)
            {
                // Active work in flight: drain any queued wakeup signals and poll again after short bounded delay.
                while (_signalChannel.Reader.TryRead(out _))
                {
                }

                try
                {
                    await Task.Delay(activeDelay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            // Idle: wait for EITHER an in-memory Channel wakeup OR PeriodicTimer rescan tick.
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var signalTask = _signalChannel.Reader.WaitToReadAsync(waitCts.Token).AsTask();
            var timerTask = timer.WaitForNextTickAsync(waitCts.Token).AsTask();

            var completed = await Task.WhenAny(signalTask, timerTask).ConfigureAwait(false);
            await waitCts.CancelAsync().ConfigureAwait(false);

            // Observe fault/cancellation on the losing task to avoid unobserved exceptions.
            try
            {
                await Task.WhenAll(signalTask, timerTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected for the cancelled wait task.
            }

            if (ReferenceEquals(completed, signalTask))
            {
                while (_signalChannel.Reader.TryRead(out _))
                {
                }
            }
        }
    }
}
