using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Tests.Host;

/// <summary>
/// Test-only Windows durability probe override for Host E2E tests so full .sp artifact
/// publication is exercised regardless of the storage root write probe used in production
/// (ADR-0005, 2026-12-01 revision).
/// </summary>
internal sealed class TestVerifiedWindowsDurabilityProbe : IWindowsDurabilityProbe
{
    public ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(true);
}
