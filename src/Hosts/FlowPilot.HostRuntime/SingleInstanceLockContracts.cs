namespace FlowPilot.HostRuntime;

public sealed class SingleInstanceLockOptions
{
    public required string LockName { get; init; }

    public string? LockDirectory { get; init; }

    public TimeSpan WatchdogInterval { get; init; } = TimeSpan.FromSeconds(1);
}

public sealed class SingleInstanceLockException : Exception
{
    public SingleInstanceLockException(string message)
        : base(message)
    {
    }

    public SingleInstanceLockException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public readonly record struct LockIntegrityCheckResult(bool IsValid, string? Reason)
{
    public static LockIntegrityCheckResult Valid => new(true, null);

    public static LockIntegrityCheckResult Invalid(string reason) => new(false, reason);
}

public interface ISingleInstanceLock : IDisposable
{
    string LockName { get; }

    string? LockFilePath { get; }

    bool RecoveredFromAbandonedLock { get; }

    LockIntegrityCheckResult VerifyIntegrity();
}
