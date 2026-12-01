using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificData.Infrastructure.Storage;

namespace FlowPilot.Tests.ScientificData;

public sealed class WindowsStorageRootProbeTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), $"fp-win-probe-{Guid.NewGuid():N}");

    public WindowsStorageRootProbeTests() => Directory.CreateDirectory(_workDir);

    public void Dispose()
    {
        if (Directory.Exists(_workDir))
        {
            Directory.Delete(_workDir, recursive: true);
        }
    }

    [Fact]
    public async Task WritableStorageRootIsVerifiedAndLeavesNoProbeFiles()
    {
        var storageRoot = Path.Combine(_workDir, "storage");

        var verified = await new WritableStorageRootProbe().ProbeDirectoryDurabilityAsync(storageRoot);

        Assert.True(verified);
        Assert.True(Directory.Exists(storageRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(storageRoot));
    }

    [Fact]
    public async Task StorageRootOccupiedByFileIsNotVerified()
    {
        var storageRoot = Path.Combine(_workDir, "storage");
        await File.WriteAllTextAsync(storageRoot, "not a directory");

        var verified = await new WritableStorageRootProbe().ProbeDirectoryDurabilityAsync(storageRoot);

        Assert.False(verified);
    }

    [Fact]
    public async Task WindowsPublisherWithWritableRootPublishesFilesWithoutDatabaseStaging()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var storageRoot = Path.Combine(_workDir, "storage");
        var publisher = new WindowsDurableFilePublisher(
            new ManagedStorageOptions { StorageRoot = storageRoot, ConnectionString = "Host=localhost" },
            new WritableStorageRootProbe());

        var readiness = await publisher.GetFormalPublicationReadinessAsync();
        Assert.True(readiness.IsReady);
        Assert.False(publisher.Capabilities.RequiresDatabaseStagingFallback);

        var tempPath = Path.Combine(storageRoot, "artifact.sp.tmp");
        var finalPath = Path.Combine(storageRoot, "artifact.sp");
        await publisher.WriteAtOffsetDurableAsync(tempPath, 0, "spectrum"u8.ToArray());

        Assert.Equal(DurablePublishOutcome.Published, await publisher.PublishNoReplaceAsync(tempPath, finalPath));
        Assert.Equal("spectrum", await File.ReadAllTextAsync(finalPath));
        Assert.False(File.Exists(tempPath));

        // A second publication to an existing formal file must never overwrite it.
        await publisher.WriteAtOffsetDurableAsync(tempPath, 0, "replacement"u8.ToArray());
        Assert.Equal(DurablePublishOutcome.AlreadyExists, await publisher.PublishNoReplaceAsync(tempPath, finalPath));
        Assert.Equal("spectrum", await File.ReadAllTextAsync(finalPath));
    }
}
