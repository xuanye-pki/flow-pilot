using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Tests.Host;

/// <summary>
/// Test-only Windows durability probe override for Host E2E tests so full .sp artifact
/// publication can be exercised on Windows while production keeps UnverifiedWindowsDurabilityProbe
/// fail-closed per ADR-0005.
/// </summary>
internal sealed class TestVerifiedWindowsDurabilityProbe : IWindowsDurabilityProbe
{
    public ValueTask<bool> ProbeDirectoryDurabilityAsync(string storageRoot, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(true);
}
