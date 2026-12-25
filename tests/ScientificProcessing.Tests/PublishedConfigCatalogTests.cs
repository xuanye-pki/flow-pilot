using System.Collections;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class PublishedConfigCatalogTests
{
    [Fact]
    public void ListsAndFindsPublishedProcessingConfigsThroughPublicContract()
    {
        var services = new MinimalServiceContainer();
        services.AddSingleton<ICalculationSpectrumSource>(new UnusedSpectrumSource());
        services.AddSingleton<ICalculationArtifactStore>(new UnusedArtifactStore());
        services.AddScientificProcessingPersistence(new ScientificProcessingPersistenceOptions
        {
            ConnectionString = "Host=127.0.0.1;Port=55433;Database=unused",
        });

        var calculations = services.Resolve<IScientificCalculations>();
        var configs = calculations.ListPublishedConfigs();

        Assert.Equal(
            [
                new PublishedProcessingConfigSummary("wine-colour-intensity/v1", "红酒色强 (v1)", "wine-colour-intensity/v1", "Abs", 10),
                new PublishedProcessingConfigSummary("wine-hue/v1", "红酒色调 (v1)", "wine-hue/v1", "1", 10),
            ],
            configs);
        Assert.Equal(configs[0], calculations.FindPublishedConfig("wine-colour-intensity/v1"));
        Assert.Equal(configs[1], calculations.FindPublishedConfig("wine-hue/v1"));
        Assert.Null(calculations.FindPublishedConfig("missing/v1"));
    }

    [Fact]
    public void PostgresScientificCalculations_RequiresEvidenceVerifier()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => new PostgresScientificCalculations(
            "Host=127.0.0.1;Port=55433;Database=unused",
            new UnusedSpectrumSource(),
            new UnusedArtifactStore(),
            SequentialPipeline.Current,
            null!));

        Assert.Equal("evidenceVerifier", ex.ParamName);
    }

    [Fact]
    public void AddScientificCalculationsWithoutProcessors_RegistersCalculationsThroughPublicSeam()
    {
        var services = new MinimalServiceContainer();
        services.AddSingleton<ICalculationSpectrumSource>(new UnusedSpectrumSource());
        services.AddSingleton<ICalculationArtifactStore>(new UnusedArtifactStore());
        services.AddScientificCalculationsWithoutProcessors("Host=127.0.0.1;Port=55433;Database=unused");

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IScientificCalculations));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);

        var calculations = services.Resolve<IScientificCalculations>();
        Assert.NotEmpty(calculations.ListPublishedConfigs());
    }

    [Fact]
    public void AddScientificProcessingModule_RegistersCapabilityInterfacesAsSingletons()
    {
        var services = new MinimalServiceContainer();
        services.AddScientificProcessingModule();

        foreach (var serviceType in new[]
        {
            typeof(IFormulaValidationService),
            typeof(ICalculationEvidenceVerifier),
            typeof(IMethodEquationPreview),
            typeof(ISpectralFilterPreview),
            typeof(IRecordedSpectrumPreview),
        })
        {
            var descriptor = Assert.Single(services, d => d.ServiceType == serviceType);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        }
    }

    [Fact]
    public void AddScientificProcessingModule_RejectsNullServices()
    {
        Assert.Throws<ArgumentNullException>(() => ScientificProcessingModule.AddScientificProcessingModule(null!));
        Assert.Throws<ArgumentNullException>(() => ScientificProcessingModule.AddScientificProcessingPersistence(null!, null!));
    }

    private sealed class MinimalServiceContainer : List<ServiceDescriptor>, IServiceCollection, IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            var descriptor = this.LastOrDefault(d => d.ServiceType == serviceType);
            if (descriptor is null)
            {
                return null;
            }

            if (descriptor.ImplementationInstance is not null)
            {
                return descriptor.ImplementationInstance;
            }

            if (descriptor.ImplementationFactory is not null)
            {
                return descriptor.ImplementationFactory(this);
            }

            if (descriptor.ImplementationType is not null)
            {
                return Activator.CreateInstance(descriptor.ImplementationType);
            }

            throw new NotSupportedException();
        }

        public T Resolve<T>() where T : notnull => (T)(GetService(typeof(T)) ?? throw new InvalidOperationException());
    }

    private sealed class UnusedSpectrumSource : ICalculationSpectrumSource
    {
        public Task<FrozenSpectrum> ReadAsync(Guid artifactId, double? pathLengthMm, WorkflowCalculationOrigin? workflow,
            CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class UnusedArtifactStore : ICalculationArtifactStore
    {
        public Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid calculationId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CalculationResultManifest> CommitAsync(Guid calculationId, byte[] content, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
