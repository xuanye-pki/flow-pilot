namespace FlowPilot.HostRuntime;

public sealed class SingleInstanceLockOptions
{
    public required string LockName { get; init; }

    public string? LockDirectory { get; init; }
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

public interface ISingleInstanceLock : IDisposable
{
    string LockName { get; }

    string? LockFilePath { get; }

    bool RecoveredFromAbandonedLock { get; }
}
