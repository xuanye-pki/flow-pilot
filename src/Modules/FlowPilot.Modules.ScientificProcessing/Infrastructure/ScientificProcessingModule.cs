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
        return services;
    }

    public static IServiceCollection AddScientificCalculations(this IServiceCollection services, string connectionString)
    {
        services.AddScientificProcessingModule();
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "scientific_processing";
        return services.AddSingleton<IScientificCalculations>(provider => new PostgresScientificCalculations(
            settings.ConnectionString, provider.GetRequiredService<ICalculationSpectrumSource>(),
            provider.GetRequiredService<ICalculationArtifactStore>(),
            SequentialPipeline.Current,
            provider.GetRequiredService<ICalculationEvidenceVerifier>()));
    }
}
