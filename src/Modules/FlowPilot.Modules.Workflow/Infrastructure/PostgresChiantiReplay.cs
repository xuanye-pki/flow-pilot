using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed class PostgresChiantiReplay(
    string connectionString, IChiantiReplayActivities activities, TimeProvider timeProvider) : IChiantiReplay
{
    private const int AdvancementBatchSize = 20;
    private const int Revision = 1;
    private const string AwaitingPreparation = "AwaitingPreparation";
    private const string Scanning = "Scanning";
    private const string Calculating = "Calculating";
    private const string Completed = "Completed";
    private const string Failed = "Failed";
    private const string VisibleScanStep = "visible-scan";
    private const string StoredSpectrumPort = "stored-absorbance-spectrum";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static ChiantiPlan CreateDraft() => new(
        "Chianti single-sample analysis",
        [
            new("preparation", "Confirm sample preparation"),
            new(VisibleScanStep, "Visible-light scan"),
            new("colour-intensity", "Calculate colour intensity"),
            new("register-result", "Register result"),
        ],
        new(780, 380, 1, 7),
        new(VisibleScanStep, StoredSpectrumPort, 2, [420, 520, 620], "wine-colour-intensity/v1"),
        "chianti-1:absorbance_reconstructed");

    public async Task<ChiantiDefinition> GetDefinitionAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var document = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT document::text FROM workflow.chianti_published WHERE revision = @Revision",
            new { Revision }, cancellationToken: ct));
        return new(CreateDraft(), document is null ? null : Deserialize<ChiantiVersion>(document));
    }

    public async Task<ChiantiVersion> PublishAsync(CancellationToken ct)
    {
        var plan = CreateDraft();
        ValidateDraft(plan);
        var version = new ChiantiVersion(Guid.NewGuid(), Revision, timeProvider.GetUtcNow(), plan);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO workflow.chianti_published (revision, document)
            VALUES (@Revision, CAST(@Document AS jsonb))
            ON CONFLICT (revision) DO NOTHING
            """,
            new { Revision, Document = JsonSerializer.Serialize(version, JsonOptions) }, cancellationToken: ct));
        var document = await connection.QuerySingleAsync<string>(new CommandDefinition(
            "SELECT document::text FROM workflow.chianti_published WHERE revision = @Revision",
            new { Revision }, cancellationToken: ct));
        return Deserialize<ChiantiVersion>(document);
    }

    private static void ValidateDraft(ChiantiPlan plan)
    {
        var scan = plan.Scan;
        if (!plan.Steps.Select(step => step.Id).SequenceEqual(
                new[] { "preparation", VisibleScanStep, "colour-intensity", "register-result" }) ||
            plan.Binding.SpectrumStepId != plan.Steps[1].Id ||
            plan.Binding.SpectrumOutput != StoredSpectrumPort ||
            plan.Binding.AlgorithmVersion != "wine-colour-intensity/v1" ||
            !double.IsFinite(plan.Binding.PathLengthMm) || plan.Binding.PathLengthMm <= 0 ||
            scan.IntervalNm <= 0 || scan.StartWavelengthNm <= scan.EndWavelengthNm ||
            plan.Binding.WavelengthsNm.Length != 3 ||
            plan.Binding.WavelengthsNm.Distinct().Count() != plan.Binding.WavelengthsNm.Length ||
            plan.Binding.WavelengthsNm.Any(wavelength => wavelength < scan.EndWavelengthNm ||
                wavelength > scan.StartWavelengthNm || (scan.StartWavelengthNm - wavelength) % scan.IntervalNm != 0))
        {
            throw new InvalidOperationException("The Chianti replay draft has an invalid step sequence or input binding.");
        }
    }

    public async Task<ChiantiRun> StartAsync(ChiantiSampleSnapshot sample, ChiantiVersion version, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var pathLengthMm = version.Plan.Binding.PathLengthMm;
        var run = new ChiantiRun(Guid.NewGuid(), sample, version,
            new(Guid.NewGuid(), FormattableString.Invariant(
                $"Prepare the Chianti sample in a {pathLengthMm} mm cuvette and confirm before scanning."), now),
            Guid.NewGuid(), AwaitingPreparation);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO workflow.chianti_runs (run_id, state, started_at_utc, document)
            VALUES (@RunId, @State, @StartedAtUtc, CAST(@Document AS jsonb))
            """,
            new { run.RunId, run.State, StartedAtUtc = now, Document = JsonSerializer.Serialize(run, JsonOptions) },
            cancellationToken: ct));
        return run;
    }

    public async Task<ChiantiRun?> ConfirmPreparationAsync(Guid runId, string operatorName, CancellationToken ct)
    {
        var run = await GetRunAsync(runId, ct);
        if (run is not { State: AwaitingPreparation })
        {
            return run;
        }

        var confirmed = run with
        {
            State = Scanning,
            Preparation = run.Preparation with { ConfirmedAtUtc = timeProvider.GetUtcNow(), OperatorName = operatorName },
        };
        return await UpdateAsync(confirmed, AwaitingPreparation, ct) ? confirmed : await GetRunAsync(runId, ct);
    }

    public Task<ChiantiRun?> GetRunAsync(Guid id, CancellationToken ct) =>
        FindAsync("SELECT document::text FROM workflow.chianti_runs WHERE run_id = @Id", new { Id = id }, ct);

    public Task<ChiantiRun?> GetResultAsync(Guid id, CancellationToken ct) =>
        FindAsync(
            """
            SELECT document::text FROM workflow.chianti_runs
            WHERE state = 'Completed' AND document #>> '{registration,resultId}' = @Id
            """, new { Id = id.ToString("D") }, ct);

    public async Task<IReadOnlyList<ChiantiHistoryItem>> ListResultsAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var documents = await connection.QueryAsync<string>(new CommandDefinition(
            """
            SELECT document::text FROM workflow.chianti_runs WHERE state = 'Completed'
            ORDER BY (document #>> '{registration,registeredAtUtc}') DESC, run_id
            """, cancellationToken: ct));
        return documents.Select(Deserialize<ChiantiRun>)
            .Select(run =>
            {
                var registration = run.Registration ?? throw new InvalidDataException("Completed replay is missing its registered result.");
                return new ChiantiHistoryItem(
                    registration.ResultId, run.RunId, run.Sample, run.Workflow.Revision, registration.RegisteredAtUtc);
            }).ToArray();
    }

    public async Task AdvanceAsync(CancellationToken ct)
    {
        IEnumerable<string> documents;
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            documents = await connection.QueryAsync<string>(new CommandDefinition(
                """
                WITH batch AS (
                    SELECT run_id FROM workflow.chianti_runs
                    WHERE state IN ('Scanning', 'Calculating')
                    ORDER BY last_checked_at_utc, started_at_utc, run_id
                    LIMIT @AdvancementBatchSize
                )
                UPDATE workflow.chianti_runs AS run
                SET last_checked_at_utc = clock_timestamp()
                FROM batch WHERE run.run_id = batch.run_id
                RETURNING run.document::text
                """, new { AdvancementBatchSize }, cancellationToken: ct));
        }

        List<Exception> failures = [];
        foreach (var document in documents)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await AdvanceRunAsync(Deserialize<ChiantiRun>(document), ct);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                failures.Add(exception);
            }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Some Chianti runs could not advance.", failures);
        }
    }

    private async Task AdvanceRunAsync(ChiantiRun run, CancellationToken ct)
    {
        if (run.AcquisitionId is not Guid acquisitionId)
        {
            // S1 owns dispatch and resolves retries of this handoff with the original key.
            var start = await activities.StartScanAsync(run.RunId, run.Workflow.Plan.Scan, run.Sample.Number, ct);
            if (start.AcquisitionId is Guid id)
            {
                await UpdateAsync(run with { AcquisitionId = id }, Scanning, ct);
            }
            else if (start.Failure is not null)
            {
                await UpdateAsync(run with { State = Failed, FailureReason = start.Failure }, Scanning, ct);
            }
            return;
        }

        if (run.ScanOutput is null)
        {
            var scan = await activities.ObserveScanAsync(acquisitionId, ct);
            if (scan.Failure is not null)
            {
                await UpdateAsync(run with { State = Failed, FailureReason = scan.Failure }, run.State, ct);
            }
            else if (scan.Spectrum is { } spectrum)
            {
                await UpdateAsync(run with { State = Calculating, ScanOutput = CaptureScanOutput(run, spectrum) }, run.State, ct);
            }
            return;
        }

        try
        {
            var plan = run.Workflow.Plan;
            if (run.ScanOutput.StepId != plan.Binding.SpectrumStepId || run.ScanOutput.Port != plan.Binding.SpectrumOutput)
            {
                throw new InvalidDataException("The publish-time colour intensity binding does not match the saved scan output.");
            }

            await activities.CalculateAsync(run.CalculationId, run.ScanOutput.Spectrum, plan, ct);
            var registration = new ChiantiRegistration(Guid.NewGuid(), timeProvider.GetUtcNow());
            // Register the result and settle the workflow in the same durable write.
            await UpdateAsync(run with { State = Completed, Registration = registration }, Calculating, ct);
        }
        catch (InvalidDataException exception)
        {
            await UpdateAsync(run with { State = Failed, FailureReason = exception.Message }, Calculating, ct);
        }
    }

    private async Task<ChiantiRun?> FindAsync(string sql, object parameters, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var document = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(sql, parameters, cancellationToken: ct));
        if (document is null)
        {
            return null;
        }

        var run = Deserialize<ChiantiRun>(document);
        if (run.Registration is not { } registration)
        {
            return run;
        }

        var calculation = await activities.ReadCalculationAsync(run.CalculationId, ct);
        if (calculation is null || calculation.AcquisitionId != run.AcquisitionId)
        {
            throw new InvalidDataException("The registered result has no matching calculation.");
        }

        var acquisitionId = calculation.AcquisitionId;
        var spectrum = new ChiantiSavedSpectrum(acquisitionId, calculation.ArtifactId, calculation.OperationId, calculation.PointCount);
        // Replay records created before scan outputs were stored can use their immutable calculation input.
        var scanOutput = run.ScanOutput ?? CaptureScanOutput(run, spectrum);
        if (scanOutput.Spectrum != spectrum)
        {
            throw new InvalidDataException("The registered calculation references a different spectrum from the saved scan output.");
        }
        return run with
        {
            ScanOutput = scanOutput,
            Result = new ChiantiResult(registration.ResultId, run.CalculationId, acquisitionId,
                calculation.ArtifactId, calculation.OperationId, calculation.ContentSha256,
                scanOutput.SimulatorSource,
                calculation.PointCount, calculation.PathLengthMm, calculation.AlgorithmVersion,
                calculation.ColourIntensity, registration.RegisteredAtUtc),
        };
    }

    private static ChiantiScanOutput CaptureScanOutput(ChiantiRun run, ChiantiSavedSpectrum spectrum) =>
        new(VisibleScanStep, StoredSpectrumPort, run.Workflow.Plan.SimulatorSource, spectrum);

    private async Task<bool> UpdateAsync(ChiantiRun run, string previousState, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var updated = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE workflow.chianti_runs
            SET state = @State, document = CAST(@Document AS jsonb)
            WHERE run_id = @RunId AND state = @PreviousState
            """,
            new { run.RunId, run.State, PreviousState = previousState, Document = JsonSerializer.Serialize(run, JsonOptions) },
            cancellationToken: ct));
        return updated == 1;
    }

    private static T Deserialize<T>(string document) =>
        JsonSerializer.Deserialize<T>(document, JsonOptions) ?? throw new InvalidDataException("Empty Chianti replay document.");
}
