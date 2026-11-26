using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowPilot.HostRuntime;

public sealed class SingleInstanceLockWatchdog : BackgroundService
{
    private readonly ISingleInstanceLock _heldLock;
    private readonly RuntimeGateState _gateState;
    private readonly TimeSpan _interval;
    private readonly ILogger<SingleInstanceLockWatchdog> _logger;

    public SingleInstanceLockWatchdog(
        ISingleInstanceLock heldLock,
        RuntimeGateState gateState,
        SingleInstanceLockOptions options,
        ILogger<SingleInstanceLockWatchdog> logger)
    {
        _heldLock = heldLock ?? throw new ArgumentNullException(nameof(heldLock));
        _gateState = gateState ?? throw new ArgumentNullException(nameof(gateState));
        ArgumentNullException.ThrowIfNull(options);
        _interval = options.WatchdogInterval > TimeSpan.Zero ? options.WatchdogInterval : TimeSpan.FromSeconds(1);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public LockIntegrityCheckResult CheckNow()
    {
        var result = _heldLock.VerifyIntegrity();
        if (!result.IsValid)
        {
            var reason = result.Reason ?? "Single-instance lock integrity check failed.";
            if (!_gateState.IsExclusivityLost)
            {
                _logger.LogCritical(
                    "Single-instance lock '{LockName}' lost integrity ({Reason}). Permanently latching CanAcceptNewWork = false until process restart.",
                    _heldLock.LockName,
                    reason);
            }

            _gateState.TripExclusivityLoss(reason);
        }

        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            CheckNow();
            if (_gateState.IsExclusivityLost)
            {
                // Latch is irreversible for the process lifetime; stop polling.
                return;
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
