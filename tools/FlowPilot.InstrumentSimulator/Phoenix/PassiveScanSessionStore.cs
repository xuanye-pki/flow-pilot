using System.Collections.Concurrent;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Phoenix;

public enum PassiveScanKind
{
    Wavelength = 0,
    Time = 1,
}

public enum PassiveAppendOutcome
{
    Accepted = 0,
    BufferFull = 1,
    Rejected = 2,
}

public enum PassiveReadOutcome
{
    MoreData = 0,
    Complete = 1,
    NoSession = 2,
    ModeMismatch = 3,
    StartIndexInvalid = 4,
}

public readonly record struct PassiveBufferedPoint(
    uint Index,
    float? WavelengthNm,
    int SampleAdc,
    int ReferenceAdc);

public sealed record PassiveScanReadSnapshot(
    PassiveReadOutcome Outcome,
    uint StartIndex,
    IReadOnlyList<PassiveBufferedPoint> Points)
{
    public bool IsInvalidParameter => Outcome is PassiveReadOutcome.NoSession
        or PassiveReadOutcome.ModeMismatch
        or PassiveReadOutcome.StartIndexInvalid;

    public PhoenixResponseType ToResponseType() => Outcome switch
    {
        PassiveReadOutcome.MoreData => PhoenixResponseType.MoreData,
        PassiveReadOutcome.Complete => PhoenixResponseType.Success,
        _ => PhoenixResponseType.InvalidParameter,
    };
}

internal sealed class PassiveScanSessionStore
{
    public const int MaxPointsPerRead = PhoenixPayloadCodec.MaxScanBatchPoints;
    public const int DefaultMaxUnreadBacklog = MaxPointsPerRead * 20;

    private sealed class SessionBuffer
    {
        public ulong Generation { get; init; }
        public PassiveScanKind Kind { get; init; }
        public uint NextIndex { get; set; }
        public uint DeletedBeforeIndex { get; set; }
        public bool FillComplete { get; set; }
        public List<PassiveBufferedPoint> Points { get; } = [];
        public Lock Sync { get; } = new();
    }

    private readonly int _maxUnreadBacklog;
    private readonly ConcurrentDictionary<string, SessionBuffer> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _clearedByCancelKeys = new(StringComparer.Ordinal);
    private readonly Lock _lifecycleLock = new();
    private ulong _generationSequence;

    public PassiveScanSessionStore(int maxUnreadBacklog = DefaultMaxUnreadBacklog)
    {
        _maxUnreadBacklog = maxUnreadBacklog;
    }

    public ulong BeginSession(string sessionKey, PassiveScanKind kind)
    {
        lock (_lifecycleLock)
        {
            _clearedByCancelKeys.TryRemove(sessionKey, out _);
            var generation = ++_generationSequence;
            _sessions[sessionKey] = new SessionBuffer
            {
                Generation = generation,
                Kind = kind,
            };
            return generation;
        }
    }

    public PassiveAppendOutcome TryAppend(
        string sessionKey,
        ulong generation,
        float? wavelengthNm,
        int sampleAdc,
        int referenceAdc)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
        {
            return PassiveAppendOutcome.Rejected;
        }

        lock (session.Sync)
        {
            if (session.Generation != generation || session.FillComplete)
            {
                return PassiveAppendOutcome.Rejected;
            }

            if (session.Points.Count >= _maxUnreadBacklog)
            {
                return PassiveAppendOutcome.BufferFull;
            }

            session.Points.Add(new PassiveBufferedPoint(session.NextIndex, wavelengthNm, sampleAdc, referenceAdc));
            session.NextIndex++;
            return PassiveAppendOutcome.Accepted;
        }
    }

    public void MarkFillComplete(string sessionKey, ulong generation)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
        {
            return;
        }

        lock (session.Sync)
        {
            if (session.Generation == generation)
            {
                session.FillComplete = true;
            }
        }
    }

    public PassiveScanReadSnapshot Read(string sessionKey, PassiveScanKind expectedKind, uint startIndex, int maxCount = MaxPointsPerRead)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
        {
            return new PassiveScanReadSnapshot(PassiveReadOutcome.NoSession, startIndex, []);
        }

        lock (session.Sync)
        {
            if (session.Kind != expectedKind)
            {
                return new PassiveScanReadSnapshot(PassiveReadOutcome.ModeMismatch, startIndex, []);
            }

            if (startIndex < session.DeletedBeforeIndex)
            {
                return new PassiveScanReadSnapshot(PassiveReadOutcome.StartIndexInvalid, startIndex, []);
            }

            session.DeletedBeforeIndex = startIndex;
            session.Points.RemoveAll(p => p.Index < startIndex);

            var takeCount = Math.Min(maxCount, session.Points.Count);
            var points = takeCount <= 0
                ? (IReadOnlyList<PassiveBufferedPoint>)[]
                : session.Points.GetRange(0, takeCount);

            var hasMore = session.Points.Count > takeCount;
            var outcome = session.FillComplete && !hasMore
                ? PassiveReadOutcome.Complete
                : PassiveReadOutcome.MoreData;

            return new PassiveScanReadSnapshot(outcome, startIndex, points);
        }
    }

    public bool WasClearedByCancel(string sessionKey) => _clearedByCancelKeys.ContainsKey(sessionKey);

    public void Clear(string sessionKey, bool clearedByCancel = false)
    {
        lock (_lifecycleLock)
        {
            _sessions.TryRemove(sessionKey, out _);
            if (clearedByCancel)
            {
                _clearedByCancelKeys[sessionKey] = 1;
            }
            else
            {
                _clearedByCancelKeys.TryRemove(sessionKey, out _);
            }
        }
    }

    public void ClearAll()
    {
        lock (_lifecycleLock)
        {
            _sessions.Clear();
            _clearedByCancelKeys.Clear();
        }
    }
}
