using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;
using FlowPilot.Modules.ScientificData.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace FlowPilot.Modules.ScientificData;

public static class ScientificDataModule
{
    public static ISpSpectrumCodec CreateSpSpectrumCodec() => new SpSpectrumCodec();

    public static IServiceCollection AddScientificDataModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISpSpectrumCodec, SpSpectrumCodec>();
        return services;
    }

    public static IServiceCollection AddCalculationArtifactStorage(
        this IServiceCollection services,
        CalculationArtifactStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DefaultSchema);

        services.AddScientificDataModule();
        var settings = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        settings.SearchPath ??= options.DefaultSchema;
        return services.AddSingleton<ICalculationArtifactStorage>(
            new PostgresCalculationArtifactStorage(settings.ConnectionString));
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
        services.TryAddSingleton<IWindowsDurabilityProbe, WritableStorageRootProbe>();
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
