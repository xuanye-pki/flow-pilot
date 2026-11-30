using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Tests.Host;
using Microsoft.Extensions.DependencyInjection;

if (args.Length < 5)
{
    Console.Error.WriteLine("Usage: ScientificData.CrashHarness <w1|w2|w3|w4|w5> <connectionString> <storageRoot> <commitOperationId> <operationId>");
    return 2;
}

string window = args[0];
string connectionString = args[1];
string storageRoot = args[2];
Guid commitId = Guid.Parse(args[3]);
Guid operationId = Guid.Parse(args[4]);

var services = new ServiceCollection();
services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
services.AddSingleton<IScientificDataCommitObserver>(new BlockingCrashWindowObserver(window));
services.AddScientificDataManagedStorage(new ManagedStorageOptions
{
    ConnectionString = connectionString,
    StorageRoot = storageRoot,
});

using var sp = services.BuildServiceProvider();
if (OperatingSystem.IsWindows())
{
    await sp.GetRequiredService<IDurableFilePublisher>().GetFormalPublicationReadinessAsync();
}

var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

SpectrumChunkPoint[] chunk0 =
[
    new(200.01171875, 0.111),
    new(200.98828125, 0.222),
    new(202.00390625, 0.333),
];

if (window is "w1" or "w2")
{
    await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
        commitId,
        operationId,
        "primary",
        ChunkIndex: 0,
        StartIndex: 0,
        Points: chunk0));
    return 0;
}

if (window is "w3" or "w4" or "w5")
{
    await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
        commitId,
        operationId,
        "primary",
        ChunkIndex: 0,
        StartIndex: 0,
        Points: chunk0));

    await storage.SealAndPublishAsync(new SealAndPublishRequest(
        commitId,
        "primary",
        IsPartial: false,
        Metadata: new SealSpectrumMetadata { SpectrumId = $"sigkill-{window}" },
        ExpectedChunkCount: 1,
        ExpectedPointCount: 3));
    return 0;
}

Console.Error.WriteLine($"Unknown crash window '{window}'.");
return 3;

internal sealed class BlockingCrashWindowObserver(string targetWindow) : IScientificDataCommitObserver
{
    public ValueTask OnAfterChunkFileFlushedBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        MaybePauseAsync("w1", context, cancellationToken);

    public ValueTask OnAfterChunkDbCommittedBeforeAckAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        MaybePauseAsync("w2", context, cancellationToken);

    public ValueTask OnAfterTmpFlushedBeforeRenameAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        MaybePauseAsync("w3", context, cancellationToken);

    public ValueTask OnAfterRenameBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        MaybePauseAsync("w4", context, cancellationToken);

    public ValueTask OnAfterArtifactDbCommittedBeforeReceiptAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        MaybePauseAsync("w5", context, cancellationToken);

    public ValueTask OnBeforePublishDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    private async ValueTask MaybePauseAsync(
        string window,
        CommitStageContext context,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(targetWindow, window, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Console.Out.WriteLine($"READY:{window}:{context.ArtifactId?.ToString("D") ?? "none"}");
        await Console.Out.FlushAsync(cancellationToken);

        // Hold process open at exact crash boundary until parent delivers SIGKILL.
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
