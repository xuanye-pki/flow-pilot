using System.Collections.Concurrent;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Faults;

public sealed class SamplingBarrierHandle
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int TargetPointIndex { get; }

    internal SamplingBarrierHandle(int targetPointIndex)
    {
        TargetPointIndex = targetPointIndex;
    }

    public Task WaitUntilReachedAsync(CancellationToken cancellationToken = default)
        => _reached.Task.WaitAsync(cancellationToken);

    public void Release() => _released.TrySetResult();

    internal void SignalReached() => _reached.TrySetResult();

    internal Task WaitUntilReleasedAsync(CancellationToken cancellationToken)
        => _released.Task.WaitAsync(cancellationToken);
}

public sealed record FrameInterferenceRule(
    bool DropAck = false,
    bool ReturnNack = false,
    bool CorruptResponseCrc = false,
    TimeSpan? ResponseDelay = null,
    int RemainingCount = 1);

public sealed record CommandFaultRule(
    PhoenixResponseType? OverrideResponse = null,
    bool DropSilently = false,
    bool DisconnectAfterAck = false,
    int RemainingCount = 1,
    byte[]? OverridePayload = null,
    int SkipMatches = 0);

public sealed record AutoSamplerFaultRule(
    string? ErrorResponse = null,
    bool DropSilently = false,
    TimeSpan? ExtraDelay = null,
    int RemainingCount = 1);

public sealed record PassiveReadValueMutationRule(
    uint? TargetStartIndex = null,
    int ReadOrdinal = 2,
    int PointOffsetInBatch = 0,
    float WavelengthDeltaNm = 0f,
    int SampleAdcDelta = 0,
    int ReferenceAdcDelta = 0,
    int RemainingCount = 1);

/// <summary>
/// Deterministic programmable fault injector covering ADR-0001's 5 fault primitives
/// for FT-08/09/13/14/15/17 verification.
/// </summary>
public sealed class SimulatorFaultController
{
    private readonly ConcurrentDictionary<PhoenixCommandId, FrameInterferenceRule> _frameRules = new();
    private readonly ConcurrentDictionary<PhoenixCommandId, CommandFaultRule> _commandRules = new();
    private readonly ConcurrentDictionary<string, AutoSamplerFaultRule> _autoSamplerRules = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _stateLock = new();
    private SamplingBarrierHandle? _passiveScanBarrier;
    private int? _disconnectBeforePassiveReadOrdinal;
    private int _passiveReadCounter;
    private PassiveReadValueMutationRule? _passiveReadMutationRule;
    private int _passiveReadMutationMatchCounter;
    private bool _linearAccessorySilentDrop;

    // 1. Frame / ACK interference
    public void InjectFrameInterference(PhoenixCommandId commandId, FrameInterferenceRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _frameRules[commandId] = rule;
    }

    // 2. Passive Scan sampling barrier (pause background fill at point N)
    public SamplingBarrierHandle ArmPassiveScanBarrier(int pauseAtPointIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pauseAtPointIndex);
        lock (_stateLock)
        {
            _passiveScanBarrier = new SamplingBarrierHandle(pauseAtPointIndex);
            return _passiveScanBarrier;
        }
    }

    // 3. Mid-operation disconnect (before N-th passive read, 1-based)
    public void InjectDisconnectBeforePassiveRead(int readOrdinal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readOrdinal);
        lock (_stateLock)
        {
            _disconnectBeforePassiveReadOrdinal = readOrdinal;
            _passiveReadCounter = 0;
        }
    }

    // 4. Protocol error / busy / silent timeout / disconnect-after-ack
    public void InjectCommandFault(PhoenixCommandId commandId, CommandFaultRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentOutOfRangeException.ThrowIfNegative(rule.SkipMatches);
        _commandRules[commandId] = rule;
    }

    // 5. Accessory faults (Linear Cell Changer silent drop; AutoSampler error/timeout)
    public void SetLinearAccessorySilentDrop(bool enabled)
    {
        lock (_stateLock)
        {
            _linearAccessorySilentDrop = enabled;
        }
    }

    public void InjectAutoSamplerFault(string commandId, AutoSamplerFaultRule rule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        ArgumentNullException.ThrowIfNull(rule);
        _autoSamplerRules[commandId] = rule;
    }

    // 6. Passive scan read value mutation (deterministic same-index conflicting value injection for W5)
    public void InjectPassiveReadValueMutation(PassiveReadValueMutationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rule.ReadOrdinal);
        ArgumentOutOfRangeException.ThrowIfNegative(rule.PointOffsetInBatch);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rule.RemainingCount);

        lock (_stateLock)
        {
            _passiveReadMutationRule = rule;
            _passiveReadMutationMatchCounter = 0;
        }
    }

    public void Reset()
    {
        _frameRules.Clear();
        _commandRules.Clear();
        _autoSamplerRules.Clear();
        lock (_stateLock)
        {
            _passiveScanBarrier?.Release();
            _passiveScanBarrier = null;
            _disconnectBeforePassiveReadOrdinal = null;
            _passiveReadCounter = 0;
            _passiveReadMutationRule = null;
            _passiveReadMutationMatchCounter = 0;
            _linearAccessorySilentDrop = false;
        }
    }

    internal FrameInterferenceRule? ConsumeFrameInterference(PhoenixCommandId commandId)
    {
        if (!_frameRules.TryGetValue(commandId, out var rule))
        {
            return null;
        }

        if (rule.RemainingCount <= 1)
        {
            _frameRules.TryRemove(commandId, out _);
        }
        else
        {
            _frameRules[commandId] = rule with { RemainingCount = rule.RemainingCount - 1 };
        }

        return rule;
    }

    private int _observedPassiveScanCommands;

    public int ObservedPassiveScanCommands => Volatile.Read(ref _observedPassiveScanCommands);

    internal CommandFaultRule? ConsumeCommandFault(PhoenixCommandId commandId)
    {
        if (commandId == PhoenixCommandIds.ScanPassive)
        {
            Interlocked.Increment(ref _observedPassiveScanCommands);
        }

        if (!_commandRules.TryGetValue(commandId, out var rule))
        {
            return null;
        }

        if (rule.SkipMatches > 0)
        {
            _commandRules[commandId] = rule with { SkipMatches = rule.SkipMatches - 1 };
            return null;
        }

        if (rule.RemainingCount <= 1)
        {
            _commandRules.TryRemove(commandId, out _);
        }
        else
        {
            _commandRules[commandId] = rule with { RemainingCount = rule.RemainingCount - 1 };
        }

        return rule;
    }

    internal AutoSamplerFaultRule? ConsumeAutoSamplerFault(string commandId)
    {
        if (!_autoSamplerRules.TryGetValue(commandId, out var rule))
        {
            return null;
        }

        if (rule.RemainingCount <= 1)
        {
            _autoSamplerRules.TryRemove(commandId, out _);
        }
        else
        {
            _autoSamplerRules[commandId] = rule with { RemainingCount = rule.RemainingCount - 1 };
        }

        return rule;
    }

    internal bool IsLinearAccessorySilentDropEnabled()
    {
        lock (_stateLock)
        {
            return _linearAccessorySilentDrop;
        }
    }

    internal bool ShouldDisconnectBeforePassiveRead()
    {
        lock (_stateLock)
        {
            if (_disconnectBeforePassiveReadOrdinal is null)
            {
                return false;
            }

            _passiveReadCounter++;
            if (_passiveReadCounter == _disconnectBeforePassiveReadOrdinal.Value)
            {
                _disconnectBeforePassiveReadOrdinal = null;
                return true;
            }

            return false;
        }
    }

    internal PassiveReadValueMutationRule? ConsumePassiveReadValueMutation(uint startIndex, int pointCount)
    {
        if (pointCount <= 0)
        {
            return null;
        }

        lock (_stateLock)
        {
            var rule = _passiveReadMutationRule;
            if (rule is null)
            {
                return null;
            }

            if (rule.TargetStartIndex is { } targetStart && targetStart != startIndex)
            {
                return null;
            }

            _passiveReadMutationMatchCounter++;
            if (_passiveReadMutationMatchCounter < rule.ReadOrdinal)
            {
                return null;
            }

            if (rule.RemainingCount <= 1)
            {
                _passiveReadMutationRule = null;
                _passiveReadMutationMatchCounter = 0;
            }
            else
            {
                _passiveReadMutationRule = rule with { RemainingCount = rule.RemainingCount - 1 };
            }

            return rule;
        }
    }

    internal async Task WaitAtPassiveScanPointIfArmedAsync(int pointIndex, CancellationToken cancellationToken)
    {
        SamplingBarrierHandle? barrier;
        lock (_stateLock)
        {
            barrier = _passiveScanBarrier is not null && _passiveScanBarrier.TargetPointIndex == pointIndex
                ? _passiveScanBarrier
                : null;
        }

        if (barrier is null)
        {
            return;
        }

        barrier.SignalReached();
        await barrier.WaitUntilReleasedAsync(cancellationToken).ConfigureAwait(false);
    }
}
