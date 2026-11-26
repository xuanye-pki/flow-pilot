using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace FlowPilot.HostRuntime;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSingleInstanceLock : ISingleInstanceLock
{
    private readonly Mutex _mutex;
    private int _disposed;

    private WindowsSingleInstanceLock(string lockName, Mutex mutex, bool recoveredFromAbandoned)
    {
        LockName = lockName;
        _mutex = mutex;
        RecoveredFromAbandonedLock = recoveredFromAbandoned;
    }

    public string LockName { get; }

    public string? LockFilePath => null;

    public bool RecoveredFromAbandonedLock { get; }

    internal static WindowsSingleInstanceLock Acquire(SingleInstanceLockOptions options, ILogger? logger)
    {
        var runtimeDirectory = string.IsNullOrWhiteSpace(options.LockDirectory)
            ? SingleInstanceLockIdentity.ResolveDefaultLockDirectory()
            : Path.GetFullPath(options.LockDirectory);

        EnsureControlledWindowsRuntimeDirectory(runtimeDirectory);

        var globalMutexName = $@"Global\{options.LockName}";
        Mutex? mutex = null;

        try
        {
            mutex = new Mutex(initiallyOwned: false, name: globalMutexName);
            bool acquired;
            bool abandoned = false;

            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // OS transferred ownership after the previous process crashed unexpectedly.
                acquired = true;
                abandoned = true;
                logger?.LogWarning(
                    "Acquired abandoned Windows Global Mutex '{MutexName}'. Previous instance terminated abnormally; startup reconciliation is required.",
                    globalMutexName);
            }

            if (!acquired)
            {
                throw new SingleInstanceLockException(
                    $"Another instance already holds Windows Global Mutex '{globalMutexName}'.");
            }

            logger?.LogInformation("Acquired Windows single-instance Global Mutex '{MutexName}'.", globalMutexName);

            var result = new WindowsSingleInstanceLock(options.LockName, mutex, abandoned);
            mutex = null;
            return result;
        }
        catch (SingleInstanceLockException)
        {
            mutex?.Dispose();
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            mutex?.Dispose();
            throw new SingleInstanceLockException(
                $"Access denied while acquiring Windows Global Mutex '{globalMutexName}'.",
                ex);
        }
    }

    private static void EnsureControlledWindowsRuntimeDirectory(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            var attributes = File.GetAttributes(directoryPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new SingleInstanceLockException(
                    $"Windows runtime directory '{directoryPath}' must not be a symlink or reparse point.");
            }
        }
        catch (SingleInstanceLockException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new SingleInstanceLockException(
                $"Unable to access controlled Windows runtime directory '{directoryPath}'.",
                ex);
        }
    }

    public LockIntegrityCheckResult VerifyIntegrity()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return LockIntegrityCheckResult.Invalid("Windows Global Mutex has been disposed.");
        }

        var handle = _mutex.SafeWaitHandle;
        if (handle.IsClosed || handle.IsInvalid)
        {
            return LockIntegrityCheckResult.Invalid("Windows Global Mutex handle is closed or invalid.");
        }

        return LockIntegrityCheckResult.Valid;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if disposed on a different thread during shutdown; closing handle releases kernel mutex.
            }

            _mutex.Dispose();
        }
    }
}
