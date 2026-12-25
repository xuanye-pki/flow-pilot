using FlowPilot.Modules.Methods.Application;
using FlowPilot.Modules.Methods.Application.Archive;
using FlowPilot.Modules.Methods.Application.Drafts;
using FlowPilot.Modules.Methods.Application.Library;
using FlowPilot.Modules.Methods.Application.Lifecycle;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace FlowPilot.Modules.Methods;

public static class MethodsModule
{
    public static IEnumerable<MethodCapability> Capabilities(string model, string tier) =>
        Domain.MethodProcessingRules.Capabilities(model, tier, DefaultMethodInstrumentCatalog.Instance);

    public static IServiceCollection AddMethodsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMethodCapabilities, MethodCapabilitiesService>();
        services.TryAddSingleton<IMethodValidation, MethodValidationService>();
        services.TryAddSingleton<IMethodAcquisitionCompatibility, MethodAcquisitionCompatibilityService>();
        return services;
    }

    public static IServiceCollection AddMethodsPersistence(
        this IServiceCollection services,
        MethodsPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DefaultSchema);

        var settings = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        settings.SearchPath ??= options.DefaultSchema;

        services.AddMethodsModule();
        services.TryAddSingleton<IMethodInstrumentCatalog>(DefaultMethodInstrumentCatalog.Instance);

        services.AddSingleton<IMethodsUnitOfWork>(_ => new PostgresMethodsUnitOfWork(settings.ConnectionString));
        services.AddSingleton<IMethodReadQueries>(_ => new PostgresMethodReadQueries(settings.ConnectionString));
        services.AddSingleton<IMethodQueries>(sp => new MethodQueriesService(sp.GetRequiredService<IMethodReadQueries>()));

        services.AddSingleton(sp => new CreateMethodHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>(),
            sp.GetRequiredService<IMethodInstrumentCatalog>()));
        services.AddSingleton(sp => new SaveMethodDraftHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>(),
            sp.GetRequiredService<IMethodReadQueries>()));
        services.AddSingleton(sp => new PublishMethodHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton(sp => new EditMethodRevisionHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton(sp => new DiscardMethodDraftHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton<IMethodDrafts>(sp => new MethodDraftsService(
            sp.GetRequiredService<CreateMethodHandler>(),
            sp.GetRequiredService<SaveMethodDraftHandler>(),
            sp.GetRequiredService<PublishMethodHandler>(),
            sp.GetRequiredService<EditMethodRevisionHandler>(),
            sp.GetRequiredService<DiscardMethodDraftHandler>(),
            sp.GetRequiredService<IMethodReadQueries>()));

        services.AddSingleton<IMethodLifecycle>(sp => new TransitionMethodLifecycleHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));

        services.AddSingleton(sp => new PreviewMethodArchiveHandler(
            sp.GetRequiredService<IMethodReadQueries>(),
            sp.GetRequiredService<IWorkflowMethodReferenceReader>()));
        services.AddSingleton(sp => new ArchiveMethodHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>(),
            sp.GetRequiredService<IMethodReadQueries>(),
            sp.GetRequiredService<IWorkflowMethodReferenceReader>()));
        services.AddSingleton(sp => new RestoreMethodHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton(sp => new DeleteUnpublishedMethodHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton<IMethodArchive>(sp => new MethodArchiveService(
            sp.GetRequiredService<PreviewMethodArchiveHandler>(),
            sp.GetRequiredService<ArchiveMethodHandler>(),
            sp.GetRequiredService<RestoreMethodHandler>(),
            sp.GetRequiredService<DeleteUnpublishedMethodHandler>()));

        services.AddSingleton(sp => new ManageMethodFoldersHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>(),
            sp.GetRequiredService<IMethodReadQueries>()));
        services.AddSingleton(sp => new MoveMethodsHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton(sp => new SetMethodFavoriteHandler(
            sp.GetRequiredService<IMethodsUnitOfWork>()));
        services.AddSingleton<IMethodLibrary>(sp => new MethodLibraryService(
            sp.GetRequiredService<ManageMethodFoldersHandler>(),
            sp.GetRequiredService<MoveMethodsHandler>(),
            sp.GetRequiredService<SetMethodFavoriteHandler>()));

        return services;
    }

    private sealed class DefaultMethodInstrumentCatalog : IMethodInstrumentCatalog
    {
        public static DefaultMethodInstrumentCatalog Instance { get; } = new();

        private static readonly IReadOnlyList<MethodInstrumentProduct> Products = Array.AsReadOnly<MethodInstrumentProduct>(
        [
            new("Lambda 35 Peak", "mid-range"),
            new("Lambda 365", "mid-range"),
            new("Lambda 365+", "mid-range"),
        ]);

        public IReadOnlyList<MethodInstrumentProduct> GetProducts() => Products;
    }
}
