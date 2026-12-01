using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Endpoints;

internal static class ChiantiReplayEndpoints
{
    internal const string SimulatorSerialNumber = "SIM-CHIANTI-0001";

    internal static void AddChiantiReplay(this IServiceCollection services, string connectionString, string instrumentId)
    {
        services.AddChiantiSamples(connectionString);
        services.AddColourIntensityCalculations(connectionString);
        services.AddSingleton<IChiantiReplayActivities>(sp => new ChiantiReplayActivities(
            sp.GetRequiredService<IMeasurementAcquisitionService>(), sp.GetRequiredService<ISpSpectrumCodec>(),
            sp.GetRequiredService<IDeviceHostGateway>(), sp.GetRequiredService<IColourIntensityCalculations>(), instrumentId));
        services.AddChiantiWorkflow(connectionString);
        services.AddHostedService<ChiantiReplayWorker>();
    }

    internal static void MapChiantiReplay(this WebApplication app)
    {
        var replay = app.MapGroup("/api/chianti-replay");

        replay.MapGet("/definition", (IChiantiReplay workflow, CancellationToken ct) => workflow.GetDefinitionAsync(ct));
        replay.MapPost("/publish", (IChiantiReplay workflow, CancellationToken ct) => workflow.PublishAsync(ct));
        replay.MapGet("/samples", (IChiantiSamples samples, CancellationToken ct) => samples.ListAsync(ct));
        replay.MapPost("/samples", async (NewSample body, IChiantiSamples samples, CancellationToken ct) =>
        {
            var number = body.Number?.Trim();
            var name = body.Name?.Trim();
            if (number is not { Length: > 0 and <= 80 } || name is not { Length: > 0 and <= 160 })
            {
                return Results.Problem(statusCode: 400, detail: "Provide a sample number and name.");
            }

            return Results.Ok(await samples.CreateAsync(number, name, ct));
        });
        replay.MapPost("/runs", async (NewRun body, IChiantiSamples samples, IChiantiReplay workflow, CancellationToken ct) =>
        {
            var definition = await workflow.GetDefinitionAsync(ct);
            if (definition.Published is not { } version || version.VersionId != body.VersionId)
            {
                return Results.Problem(statusCode: 409, detail: "Select the published workflow version.");
            }

            var sample = await samples.FindAsync(body.SampleId, ct);
            if (sample is null)
            {
                return Results.Problem(statusCode: 404, detail: "The selected sample does not exist.");
            }

            var run = await workflow.StartAsync(new(sample.SampleId, sample.Number, sample.Name), version, ct);
            return Results.Accepted($"/api/chianti-replay/runs/{run.RunId:D}", run);
        });
        replay.MapGet("/runs/{id:guid}", async (Guid id, IChiantiReplay workflow, CancellationToken ct) =>
            RunResponse(await workflow.GetRunAsync(id, ct)));
        replay.MapPost("/runs/{id:guid}/confirm-preparation", async (
            Guid id, PreparationConfirmation body, IChiantiReplay workflow, CancellationToken ct) =>
        {
            var operatorName = body.OperatorName?.Trim();
            if (operatorName is not { Length: > 0 and <= 100 })
            {
                return Results.Problem(statusCode: 400, detail: "Provide the operator name.");
            }

            return RunResponse(await workflow.ConfirmPreparationAsync(id, operatorName, ct));
        });
        replay.MapGet("/results", (IChiantiReplay workflow, CancellationToken ct) => workflow.ListResultsAsync(ct));
        replay.MapGet("/results/{id:guid}", async (Guid id, IChiantiReplay workflow, CancellationToken ct) =>
            RunResponse(await workflow.GetResultAsync(id, ct)));
    }

    private static IResult RunResponse(ChiantiRun? run) => run is null
        ? Results.Problem(statusCode: 404, detail: "The requested replay record does not exist.")
        : Results.Ok(run);

    private sealed record NewSample(string? Number, string? Name);
    private sealed record NewRun(Guid SampleId, Guid VersionId);
    private sealed record PreparationConfirmation(string? OperatorName);

    private sealed class ChiantiReplayWorker(IChiantiReplay workflow, ILogger<ChiantiReplayWorker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await workflow.AdvanceAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Chianti replay advancement failed.");
                }
            }
        }
    }

    private sealed class ChiantiReplayActivities(
        IMeasurementAcquisitionService acquisitionService, ISpSpectrumCodec codec,
        IDeviceHostGateway gateway, IColourIntensityCalculations calculations, string instrumentId) : IChiantiReplayActivities
    {
        public async Task<ChiantiScanStart> StartScanAsync(Guid runId, ChiantiScanPlan plan, string sampleNumber, CancellationToken ct)
        {
            var hardware = gateway.GetSessionSnapshot().HardwareIdentity;
            if (hardware is null)
            {
                return new(null, null);
            }
            if (hardware.SerialNumber != SimulatorSerialNumber)
            {
                return new(null, "The dedicated Chianti replay simulator is not connected.");
            }

            var response = await acquisitionService.StartAcquisitionAsync(
                new($"chianti-replay/{runId:D}", instrumentId, plan.StartWavelengthNm, plan.EndWavelengthNm,
                    plan.IntervalNm, plan.ScanSpeedCode, sampleNumber), ct);
            return response.Acquisition is { } acquisition
                ? new(acquisition.AcquisitionId, null)
                : new(null, response.ErrorMessage ?? response.Status.ToString());
        }

        public async Task<ChiantiScanStatus> ObserveScanAsync(Guid acquisitionId, CancellationToken ct)
        {
            var acquisition = await acquisitionService.GetAcquisitionAsync(acquisitionId, ct);
            return acquisition?.State switch
            {
                AcquisitionState.Completed when acquisition is { ArtifactId: Guid artifactId, OperationId: Guid operationId,
                    CoverageState: SpectrumCoverageState.Full }
                    => new(new(acquisitionId, artifactId, operationId, acquisition.ReceivedPointCount), null),
                AcquisitionState.Completed => new(null, "The acquisition did not save a complete spectrum."),
                AcquisitionState.Interrupted or AcquisitionState.Failed or AcquisitionState.Unknown or AcquisitionState.Rejected
                    => new(null, acquisition.FailureReason ?? $"Acquisition {acquisition.State}."),
                null => new(null, "The linked acquisition could not be found."),
                _ => new(null, null),
            };
        }

        public async Task CalculateAsync(Guid calculationId, ChiantiSavedSpectrum input, ChiantiPlan plan, CancellationToken ct)
        {
            var artifact = await acquisitionService.GetArtifactDownloadAsync(input.AcquisitionId, ct);
            if (artifact is null || artifact.ArtifactId != input.ArtifactId ||
                !string.Equals(codec.ComputeSha256Hex(artifact.Content), artifact.ContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The linked acquisition has no verified saved spectrum.");
            }

            var document = codec.Decode(artifact.Content);
            var scan = plan.Scan;
            var expectedCount = 1 + (scan.StartWavelengthNm - scan.EndWavelengthNm) / scan.IntervalNm;
            if (!document.DSets.TryGetValue(SpDSetNames.Spectrum, out var spectrum) ||
                spectrum.PointCount != expectedCount || spectrum.PointCount != input.PointCount ||
                spectrum.X.UnitType != SpUnitType.Nanometer || spectrum.Y.UnitType != SpUnitType.Absorbance)
            {
                throw new InvalidDataException("The saved spectrum does not match the published scan.");
            }

            var absorbance = new Dictionary<double, double>(spectrum.PointCount);
            for (var i = 0; i < spectrum.PointCount; i++)
            {
                var wavelength = spectrum.X.Values[i];
                if (wavelength != scan.StartWavelengthNm - i * scan.IntervalNm)
                {
                    throw new InvalidDataException("The saved spectrum does not match the published wavelength grid.");
                }
                absorbance.Add(wavelength, spectrum.Y.Values[i]);
            }

            var binding = plan.Binding;
            await calculations.ExecuteAsync(new ColourIntensityInput(calculationId, input.AcquisitionId, input.ArtifactId,
                input.OperationId, artifact.ContentSha256, spectrum.PointCount, binding.PathLengthMm,
                binding.WavelengthsNm, binding.AlgorithmVersion), absorbance, ct);
        }

        public async Task<ChiantiCalculation?> ReadCalculationAsync(Guid calculationId, CancellationToken ct)
        {
            var calculation = await calculations.FindAsync(calculationId, ct);
            if (calculation is null)
            {
                return null;
            }

            var input = calculation.Input;
            return new(input.AcquisitionId, input.ArtifactId, input.OperationId, input.ContentSha256, input.PointCount,
                input.PathLengthMm, input.AlgorithmVersion, calculation.Value);
        }
    }
}
