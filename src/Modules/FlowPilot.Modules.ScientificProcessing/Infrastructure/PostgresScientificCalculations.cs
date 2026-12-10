using System.Text.Json;
using Dapper;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class PostgresScientificCalculations(string connectionString, ICalculationSpectrumSource spectra,
    ICalculationArtifactStore artifacts, SequentialPipeline pipeline) : IScientificCalculations
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int RetryBudget = 5;
    private readonly string claimConnectionString = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;

    public IReadOnlyList<PublishedProcessingConfigSummary> ListPublishedConfigs() =>
        PublishedProcessingConfigs.ListSummaries();

    public PublishedProcessingConfigSummary? FindPublishedConfig(string configId) =>
        string.IsNullOrWhiteSpace(configId) ? null : PublishedProcessingConfigs.FindSummary(configId);

    public async Task<CalculationExecution> AcceptAsync(IndependentCalculationRequest request, WorkflowCalculationOrigin? workflow,
        CancellationToken ct = default)
    {
        if (request.ArtifactId == Guid.Empty || (request.RequestId == Guid.Empty && workflow is null) ||
            (workflow is null && string.IsNullOrWhiteSpace(request.ConfigId)) || !double.IsFinite(request.PathLengthMm))
        {
            throw new CalculationRequestException("InvalidCalculationRequest", "需提供请求身份、原谱、处理配置与有限光程。");
        }

        var key = workflow is null ? $"independent:{request.RequestId:D}" : $"workflow:{workflow.RunId:D}:{workflow.CalculationNodeId}";
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        var existing = await FindByKeyAsync(connection, key, ct);
        if (existing is not null)
        {
            return await ReadPublishedResultAsync(CheckReplay(existing, request, workflow), ct);
        }

        var config = (string.IsNullOrWhiteSpace(request.ConfigId) ? null : PublishedProcessingConfigs.Find(request.ConfigId))
            ?? throw new CalculationRequestException("ProcessingConfigNotFound", "未找到指定的正式处理配置。");
        FrozenSpectrum spectrum;
        try
        {
            spectrum = await spectra.ReadAsync(request.ArtifactId, request.PathLengthMm, workflow, ct);
        }
        catch (InvalidDataException ex)
        {
            throw new CalculationRequestException("InvalidScientificInput", ex.Message);
        }
        catch (CalculationInputIntegrityException ex)
        {
            throw new CalculationRequestException("SpectrumCorrupt", ex.Message);
        }
        var basis = new CalculationExecution(Guid.NewGuid(), workflow is null ? request.RequestId : null, workflow,
            spectrum.Input, config, "Accepted");
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction,
            cancellationToken: ct));
        var inserted = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO calculation_executions (calculation_id, request_key, basis)
            VALUES (@CalculationId, @Key, CAST(@Basis AS jsonb)) ON CONFLICT (request_key) DO NOTHING;
            """, new { basis.CalculationId, Key = key, Basis = JsonSerializer.Serialize(basis, Json) },
            transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return inserted == 1 ? basis : await ReadPublishedResultAsync(CheckReplay(
            await FindByKeyAsync(connection, key, ct) ?? throw new InvalidDataException("已受理的计算记录无法读取。"),
            request, workflow), ct);
    }

    public async Task<CalculationExecution> ResumeAsync(Guid calculationId, CancellationToken ct = default)
    {
        // A dedicated session releases the claim on close, without holding a transaction during IO or execution.
        await using var connection = new NpgsqlConnection(claimConnectionString);
        await connection.OpenAsync(ct);
        var claimed = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT pg_try_advisory_lock(hashtextextended(@Key, 0));",
            new { Key = $"flowpilot:scientific-calculation:{calculationId:D}" }, cancellationToken: ct));
        var row = await connection.QuerySingleOrDefaultAsync<RecoveryRow>(new CommandDefinition("""
            SELECT (COALESCE(settlement, basis) || jsonb_build_object('recovery', recovery))::text AS Execution,
                retries AS Retries, (recovery IS NULL OR next_attempt_at <= now()) IS TRUE AS Ready
            FROM calculation_executions WHERE calculation_id = @CalculationId;
            """, new { CalculationId = calculationId }, cancellationToken: ct));
        var current = Decode(row?.Execution)
            ?? throw new CalculationRequestException("CalculationNotFound", "未找到科学计算。");

        if (current.Status != "Accepted")
        {
            return await ReadPublishedResultAsync(current, ct);
        }

        if (!claimed || !row!.Ready)
        {
            return current;
        }

        var outcome = await ResolveAttemptAsync(current, row.Retries, ct);
        try
        {
            return await SaveAsync(connection, outcome, ct);
        }
        catch (NpgsqlException ex) when (ex.IsTransient && !ct.IsCancellationRequested &&
            connection.State == System.Data.ConnectionState.Open)
        {
            // SaveAsync has disposed the failed transaction. Keep the claim while writing the retry in a new transaction.
            return await SaveAsync(connection, Retry(current, row.Retries), ct);
        }
    }

    private async Task<AttemptOutcome> ResolveAttemptAsync(CalculationExecution current, int retries, CancellationToken ct)
    {
        var calculationId = current.CalculationId;
        try
        {
            // Committed evidence takes precedence over the implementations loaded after restart.
            if (await artifacts.ReadAsync(calculationId, ct) is { } existing)
            {
                return Complete(DecodeResult(current, existing.Content), existing.Manifest);
            }

            var execute = pipeline.Prepare(calculationId, current.Config);
            CalculationResult result;
            try
            {
                var spectrum = await spectra.ReadAsync(current.Input.ArtifactId, current.Input.PathLengthMm, current.Workflow, ct);
                if (spectrum.Input != current.Input)
                {
                    return Defer(current, "Attention", "FrozenInputMismatch", "正式原谱与冻结输入不一致。", retries, null);
                }
                result = execute(spectrum);
            }
            catch (CalculationRequestException ex) when (ex.Code == "SpectrumNotFound")
            {
                return Defer(current, "Attention", ex.Code, ex.Message, retries, null);
            }
            catch (CalculationInputIntegrityException ex)
            {
                return Defer(current, "Attention", "SpectrumCorrupt", ex.Message, retries, null);
            }
            catch (Exception ex) when (ex is InvalidDataException or ExpressionEvaluationException)
            {
                var code = ex is ExpressionEvaluationException ? "ExpressionEvaluationFailed" : "InvalidScientificInput";
                return new(current with { Status = "Failed", Diagnostic = new(code, ex.Message), Recovery = null }, retries, null);
            }

            var manifest = await artifacts.CommitAsync(calculationId, JsonSerializer.SerializeToUtf8Bytes(result, Json), ct);
            return Complete(result, manifest);
        }
        catch (CalculationRequestException ex) when (ex.Code == "FrozenVersionUnavailable")
        {
            return Defer(current, "Blocked", ex.Code, ex.Message, retries, 5);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return Defer(current, "Attention", "CalculationArtifactCorrupt", "已提交证据无法验证。", retries, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is IOException or TimeoutException or NpgsqlException { IsTransient: true })
        {
            return Retry(current, retries);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is NpgsqlException or UnauthorizedAccessException)
        {
            return Defer(current, "Attention", "CalculationStorageRequiresAttention", "科学计算存储需要人工核对。", retries, null);
        }

        AttemptOutcome Complete(CalculationResult result, CalculationResultManifest manifest) =>
            new(current with { Status = "Completed", Result = result, ResultManifest = manifest, Recovery = null,
                ArtifactState = CalculationArtifactState.Available, Provenance = result.Provenance }, retries, null);
    }

    private static AttemptOutcome Defer(CalculationExecution current, string state, string code, string message, int retries, int? delay) =>
        new(current with { Recovery = new(state, new(code, message)) }, retries, delay);

    private static AttemptOutcome Retry(CalculationExecution current, int retries)
    {
        var attempts = retries + 1;
        var exhausted = attempts >= RetryBudget;
        return Defer(current, exhausted ? "Attention" : "RetryScheduled",
            exhausted ? "CalculationRetryBudgetExhausted" : "CalculationStorageUnavailable",
            "科学计算暂未结算；需要核对原责任及提交证据。", attempts, exhausted ? null : 1 << attempts);
    }

    private async Task<CalculationExecution> SaveAsync(NpgsqlConnection connection, AttemptOutcome outcome, CancellationToken ct)
    {
        var execution = outcome.Execution;
        var settlement = execution.Recovery is null ? JsonSerializer.Serialize(execution with { Result = null }, Json) : null;
        var recovery = execution.Recovery is { } diagnostic ? JsonSerializer.Serialize(diagnostic, Json) : null;
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction,
            cancellationToken: ct));
        var changed = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE calculation_executions SET settlement = CAST(@Settlement AS jsonb), recovery = CAST(@Recovery AS jsonb),
                retries = @Retries, next_attempt_at = now() + make_interval(secs => CAST(@Delay AS double precision))
            WHERE calculation_id = @CalculationId AND settlement IS NULL;
            """, new { execution.CalculationId, Settlement = settlement, Recovery = recovery, outcome.Retries, outcome.Delay },
            transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        // A commit with a lost acknowledgement may already have settled the original calculation.
        return changed != 0 ? execution : await GetAsync(execution.CalculationId, ct)
            ?? throw new CalculationRequestException("CalculationNotFound", "未找到科学计算。");
    }

    public async Task<CalculationExecution?> GetAsync(Guid calculationId, CancellationToken ct = default)
    {
        var execution = await FindByIdAsync(calculationId, ct);
        return execution is null ? null : await ReadPublishedResultAsync(execution, ct);
    }

    public async Task<CalculationArtifactDownload> DownloadAsync(Guid calculationId, CancellationToken ct = default) =>
        await ReadArtifactAsync(await FindByIdAsync(calculationId, ct), ct);

    public async Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT calculation_id FROM calculation_executions
            WHERE settlement IS NULL AND (recovery IS NULL OR next_attempt_at IS NOT NULL)
                AND (next_attempt_at IS NULL OR next_attempt_at <= now())
            ORDER BY COALESCE(next_attempt_at, accepted_at), calculation_id LIMIT 100;
            """, cancellationToken: ct))).AsList();
    }

    private static async Task<CalculationExecution?> FindByKeyAsync(NpgsqlConnection connection, string key, CancellationToken ct) =>
        Decode(await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT (COALESCE(settlement, basis) || jsonb_build_object('recovery', recovery))::text
            FROM calculation_executions WHERE request_key = @Key;
            """, new { Key = key }, cancellationToken: ct)));

    private static CalculationExecution CheckReplay(CalculationExecution original, IndependentCalculationRequest request,
        WorkflowCalculationOrigin? workflow) =>
        original.Input.ArtifactId == request.ArtifactId && original.Input.PathLengthMm == request.PathLengthMm &&
        original.Workflow == workflow && (workflow is not null || original.Config.ConfigId == request.ConfigId)
            ? original
            : throw new CalculationRequestConflictException();

    private static CalculationResult DecodeResult(CalculationExecution execution, byte[] content)
    {
        var result = JsonSerializer.Deserialize<CalculationResult>(content, Json);
        if (result is not { Readings: not null, ScalarValues: not null, Unit: not null } ||
            (execution.Provenance is { } recorded && result.Provenance?.AttemptId != recorded.AttemptId) ||
            (result.Provenance is { } provenance && !MatchesBasis(execution, provenance)))
        {
            throw new InvalidDataException("已提交的科学计算产物无法读取。");
        }
        return result;
    }

    private static bool MatchesBasis(CalculationExecution execution, CalculationProvenance provenance) =>
        provenance.CalculationId == execution.CalculationId && provenance.AttemptId != Guid.Empty &&
        provenance.NumericPolicy == execution.Config.NumericPolicy && provenance.Steps is { } steps &&
        steps.Count == execution.Config.Steps.Count &&
        steps.Zip(execution.Config.Steps).All(pair => pair.First is { } actual &&
            actual.ProcessorId == pair.Second.ProcessorId && actual.ProcessorVersion == pair.Second.ProcessorVersion &&
            actual.ParserVersion == pair.Second.ParserVersion && actual.ExpressionSemanticsVersion == pair.Second.ExpressionSemanticsVersion &&
            actual.Functions is { } used && used.SequenceEqual(pair.Second.Functions));

    private async Task<CalculationExecution> ReadPublishedResultAsync(CalculationExecution execution, CancellationToken ct)
    {
        if (execution.ResultManifest is null)
        {
            return execution;
        }

        var published = await ReadArtifactAsync(execution, ct);
        try
        {
            return execution with { ArtifactState = published.State,
                Result = published.Content is { } content ? DecodeResult(execution, content) : null };
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return execution with { ArtifactState = CalculationArtifactState.Corrupt };
        }
    }

    private async Task<CalculationArtifactDownload> ReadArtifactAsync(CalculationExecution? execution, CancellationToken ct)
    {
        if (execution?.ResultManifest is not { } manifest)
        {
            return new(CalculationArtifactState.NotPublished);
        }
        try
        {
            return await artifacts.ReadAsync(execution.CalculationId, ct) switch
            {
                null => new(CalculationArtifactState.Missing),
                { } published when published.Manifest == manifest => new(CalculationArtifactState.Available, manifest, published.Content),
                _ => new(CalculationArtifactState.Corrupt),
            };
        }
        catch (InvalidDataException)
        {
            return new(CalculationArtifactState.Corrupt);
        }
    }

    private async Task<CalculationExecution?> FindByIdAsync(Guid calculationId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return Decode(await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT (COALESCE(settlement, basis) || jsonb_build_object('recovery', recovery))::text
            FROM calculation_executions WHERE calculation_id = @CalculationId;
            """, new { CalculationId = calculationId }, cancellationToken: ct)));
    }

    private static CalculationExecution? Decode(string? value) =>
        value is null ? null : JsonSerializer.Deserialize<CalculationExecution>(value, Json);

    private sealed record RecoveryRow(string Execution, int Retries, bool Ready);
    private sealed record AttemptOutcome(CalculationExecution Execution, int Retries, int? Delay);
}
