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
        services.TryAddSingleton<IFormulaValidationService, FormulaValidationService>();
        services.TryAddSingleton<ICalculationEvidenceVerifier, CalculationEvidenceVerifier>();
        services.TryAddSingleton<IMethodEquationPreview, MethodEquationPreviewService>();
        services.TryAddSingleton<ISpectralFilterPreview, SpectralFilterPreviewService>();
        services.TryAddSingleton<IRecordedSpectrumPreview>(provider =>
            new PreviewRecordedSpectrumHandler(provider.GetRequiredService<ISpectralFilterPreview>()));
        return services;
    }

    public static IServiceCollection AddScientificCalculations(this IServiceCollection services, string connectionString) =>
        RegisterScientificCalculations(services, connectionString, SequentialPipeline.Current);

    // Narrow test seam: registers an empty processor pipeline so frozen steps fail as unavailable
    // without exposing Infrastructure types via InternalsVisibleTo.
    public static IServiceCollection AddScientificCalculationsWithoutProcessors(
        this IServiceCollection services,
        string connectionString) =>
        RegisterScientificCalculations(services, connectionString, new SequentialPipeline([]));

    private static IServiceCollection RegisterScientificCalculations(
        IServiceCollection services,
        string connectionString,
        SequentialPipeline pipeline)
    {
        services.AddScientificProcessingModule();
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "scientific_processing";
        return services.AddSingleton<IScientificCalculations>(provider => new PostgresScientificCalculations(
            settings.ConnectionString, provider.GetRequiredService<ICalculationSpectrumSource>(),
            provider.GetRequiredService<ICalculationArtifactStore>(),
            pipeline,
            provider.GetRequiredService<ICalculationEvidenceVerifier>()));
    }
}
