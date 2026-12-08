using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Modules.Methods;

public static class MethodsModule
{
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
