namespace FlowPilot.HostRuntime;

/// <summary>
/// Tracks process-level work acceptance gates, separating recoverable communication gates
/// from the one-way irreversible exclusivity-loss latch (ADR-0003).
/// </summary>
public sealed class RuntimeGateState
{
    private readonly Lock _sync = new();
    private bool _isStartupReconciled;
    private bool _isCommunicationHealthy = true;
    private bool _requiresOperatorConfirmation;
    private bool _isExclusivityLost;
    private string? _exclusivityLossReason;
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

    public bool IsExclusivityLost
    {
        get { lock (_sync) return _isExclusivityLost; }
    }

    public string? ExclusivityLossReason
    {
        get { lock (_sync) return _exclusivityLossReason; }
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
                       !_requiresOperatorConfirmation &&
                       !_isExclusivityLost;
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

    public void TripCommunicationGate(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_sync)
        {
            _isCommunicationHealthy = false;
            _requiresOperatorConfirmation = true;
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
            // Exclusivity loss is one-way and irreversible for the process lifetime.
            if (_isExclusivityLost || !_isStartupReconciled || !_isCommunicationHealthy)
            {
                return false;
            }

            _requiresOperatorConfirmation = false;
            _lastConfirmedBy = operatorName;
            _lastConfirmedAtUtc = DateTimeOffset.UtcNow;
            return true;
        }
    }

    public void TripExclusivityLoss(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        lock (_sync)
        {
            if (!_isExclusivityLost)
            {
                _isExclusivityLost = true;
                _exclusivityLossReason = reason;
            }
        }
    }

    public RuntimeGateSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new RuntimeGateSnapshot(
                CanAcceptNewWork: _isStartupReconciled && _isCommunicationHealthy && !_requiresOperatorConfirmation && !_isExclusivityLost,
                IsStartupReconciled: _isStartupReconciled,
                IsCommunicationHealthy: _isCommunicationHealthy,
                RequiresOperatorConfirmation: _requiresOperatorConfirmation,
                IsExclusivityLost: _isExclusivityLost,
                ExclusivityLossReason: _exclusivityLossReason,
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
    bool IsExclusivityLost,
    string? ExclusivityLossReason,
    string? CommunicationGateReason,
    string? LastConfirmedBy,
    DateTimeOffset? LastConfirmedAtUtc);
