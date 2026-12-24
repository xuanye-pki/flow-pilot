using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.Methods;

public static class MethodsModule
{
    public static IEnumerable<MethodCapability> Capabilities(string model, string tier) =>
        tier == "mid-range" && model is "Lambda 35 Peak" or "Lambda 365" or "Lambda 365+"
            ? Domain.MethodProcessingRules.Capabilities(model, tier) : [];

    public static IServiceCollection AddMethodsModule(this IServiceCollection services)
    {
        return services;
    }

    public static IServiceCollection AddMethodsPersistence(this IServiceCollection services, string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath ??= "methods";
        services.AddSingleton<IWavelengthScanMethods>(_ => new PostgresWavelengthScanMethods(settings.ConnectionString));
        return services;
    }
}
