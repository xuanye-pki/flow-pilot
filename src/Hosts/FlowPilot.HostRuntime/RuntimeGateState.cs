namespace FlowPilot.HostRuntime;

/// <summary>
/// Tracks process-level work acceptance gates for startup reconciliation,
/// communication health, and operator recovery confirmation (ADR-0003).
/// </summary>
public sealed class RuntimeGateState
{
    private readonly Lock _sync = new();
    private bool _isStartupReconciled;
    private bool _isCommunicationHealthy = true;
    private bool _requiresOperatorConfirmation;
    private string? _communicationGateReason;
    private string? _lastConfirmedBy;
    private DateTimeOffset? _lastConfirmedAtUtc;

    public bool IsStartupReconciled
    {
        get { lock (_sync) return _isStartupReconciled; }
    }

    public bool IsCommunicationHealthy
    {
        get { lock (_sync) return _isCommunicationHealthy; }
    }

    public bool RequiresOperatorConfirmation
    {
        get { lock (_sync) return _requiresOperatorConfirmation; }
    }

    public string? CommunicationGateReason
    {
        get { lock (_sync) return _communicationGateReason; }
    }

    public bool CanAcceptNewWork
    {
        get
        {
            lock (_sync)
            {
                return _isStartupReconciled &&
                       _isCommunicationHealthy &&
                       !_requiresOperatorConfirmation;
            }
        }
    }

    public void MarkStartupReconciled(bool requiresOperatorConfirmation)
    {
        lock (_sync)
        {
            _isStartupReconciled = true;
            if (requiresOperatorConfirmation)
            {
                _requiresOperatorConfirmation = true;
            }
        }
    }

    public void TripCommunicationGate(string reason, bool requiresOperatorConfirmation = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_sync)
        {
            _isCommunicationHealthy = false;
            _requiresOperatorConfirmation |= requiresOperatorConfirmation;
            _communicationGateReason = reason;
        }
    }

    public void NotifyCommunicationRecovered()
    {
        lock (_sync)
        {
            _isCommunicationHealthy = true;
            _communicationGateReason = null;
        }
    }

    public bool ApplyOperatorConfirmation(string operatorName, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorName);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_sync)
        {
            if (!_isStartupReconciled || !_isCommunicationHealthy)
            {
                return false;
            }

            _requiresOperatorConfirmation = false;
            _lastConfirmedBy = operatorName;
            _lastConfirmedAtUtc = DateTimeOffset.UtcNow;
            return true;
        }
    }

    public RuntimeGateSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new RuntimeGateSnapshot(
                CanAcceptNewWork: _isStartupReconciled && _isCommunicationHealthy && !_requiresOperatorConfirmation,
                IsStartupReconciled: _isStartupReconciled,
                IsCommunicationHealthy: _isCommunicationHealthy,
                RequiresOperatorConfirmation: _requiresOperatorConfirmation,
                CommunicationGateReason: _communicationGateReason,
                LastConfirmedBy: _lastConfirmedBy,
                LastConfirmedAtUtc: _lastConfirmedAtUtc);
        }
    }
}

public sealed record RuntimeGateSnapshot(
    bool CanAcceptNewWork,
    bool IsStartupReconciled,
    bool IsCommunicationHealthy,
    bool RequiresOperatorConfirmation,
    string? CommunicationGateReason,
    string? LastConfirmedBy,
    DateTimeOffset? LastConfirmedAtUtc);
