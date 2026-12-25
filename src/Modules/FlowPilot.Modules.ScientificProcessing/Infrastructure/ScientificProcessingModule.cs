using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing;

public static class ScientificProcessingModule
{
    public static IServiceCollection AddScientificProcessingModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IFormulaValidationService, FormulaValidationService>();
        services.TryAddSingleton<ICalculationEvidenceVerifier, CalculationEvidenceVerifier>();
        services.TryAddSingleton<IMethodEquationPreview, MethodEquationPreviewService>();
        services.TryAddSingleton<ISpectralFilterPreview, SpectralFilterPreviewService>();
        services.TryAddSingleton<IRecordedSpectrumPreview>(provider =>
            new PreviewRecordedSpectrumHandler(provider.GetRequiredService<ISpectralFilterPreview>()));
        return services;
    }

    public static IServiceCollection AddScientificProcessingPersistence(
        this IServiceCollection services,
        ScientificProcessingPersistenceOptions options) =>
        RegisterScientificCalculations(services, options, SequentialPipeline.Current);

    // Narrow test seam: registers an empty processor pipeline so frozen steps fail as unavailable
    // without exposing Infrastructure types via InternalsVisibleTo.
    public static IServiceCollection AddScientificCalculationsWithoutProcessors(
        this IServiceCollection services,
        string connectionString) =>
        RegisterScientificCalculations(
            services,
            new ScientificProcessingPersistenceOptions { ConnectionString = connectionString },
            new SequentialPipeline([]));

    private static IServiceCollection RegisterScientificCalculations(
        IServiceCollection services,
        ScientificProcessingPersistenceOptions options,
        SequentialPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DefaultSchema);

        services.AddScientificProcessingModule();
        var settings = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        settings.SearchPath ??= options.DefaultSchema;
        return services.AddSingleton<IScientificCalculations>(provider => new PostgresScientificCalculations(
            settings.ConnectionString, provider.GetRequiredService<ICalculationSpectrumSource>(),
            provider.GetRequiredService<ICalculationArtifactStore>(),
            pipeline,
            provider.GetRequiredService<ICalculationEvidenceVerifier>()));
    }
}
