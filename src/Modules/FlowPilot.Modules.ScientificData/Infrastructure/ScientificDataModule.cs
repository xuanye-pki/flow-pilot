using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificData.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowPilot.Modules.ScientificData;

public static class ScientificDataModule
{
    public static IServiceCollection AddScientificDataModule(this IServiceCollection services)
    {
        services.TryAddSingleton<ISpSpectrumCodec, SpSpectrumCodec>();
        return services;
    }

    public static IServiceCollection AddScientificDataManagedStorage(
        this IServiceCollection services,
        ManagedStorageOptions options,
        bool allowDevelopmentUnverifiedWindowsPublication = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.StorageRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);

        services.AddScientificDataModule();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IWindowsDurabilityProbe, UnverifiedWindowsDurabilityProbe>();
        services.TryAddSingleton<IScientificDataCommitObserver>(NoOpScientificDataCommitObserver.Instance);
        services.TryAddSingleton<IDurableFilePublisher>(sp =>
        {
            var storageOptions = sp.GetRequiredService<ManagedStorageOptions>();
            if (OperatingSystem.IsLinux())
            {
                return new LinuxDurableFilePublisher();
            }

            return new WindowsDurableFilePublisher(
                storageOptions,
                sp.GetRequiredService<IWindowsDurabilityProbe>(),
                allowDevelopmentUnverifiedWindowsPublication);
        });
        services.TryAddSingleton<IManagedSpectrumStorage, ManagedSpectrumStorage>();
        return services;
    }
}
