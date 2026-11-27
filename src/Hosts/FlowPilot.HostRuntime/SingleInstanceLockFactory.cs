using Microsoft.Extensions.Logging;

namespace FlowPilot.HostRuntime;

public static class SingleInstanceLockFactory
{
    public static ISingleInstanceLock Acquire(SingleInstanceLockOptions options, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.LockName);

        if (OperatingSystem.IsLinux())
        {
            return LinuxSingleInstanceLock.Acquire(options, logger);
        }

        if (OperatingSystem.IsWindows())
        {
            return WindowsSingleInstanceLock.Acquire(options, logger);
        }

        throw new PlatformNotSupportedException("Flow Pilot single-instance locks are only supported on Linux and Windows.");
    }
}
