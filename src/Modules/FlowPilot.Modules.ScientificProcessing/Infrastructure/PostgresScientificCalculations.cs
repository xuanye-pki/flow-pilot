using System.Text.Json;
using Dapper;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class PostgresScientificCalculations(string connectionString, ICalculationSpectrumSource spectra,
    ICalculationArtifactStore artifacts, SequentialPipeline pipeline) : IScientificCalculations
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CalculationExecution> AcceptAsync(IndependentCalculationRequest request, WorkflowCalculationOrigin? workflow,
        CancellationToken ct = default)
    {
        if (request.ArtifactId == Guid.Empty || (request.RequestId == Guid.Empty && workflow is null) ||
            string.IsNullOrWhiteSpace(request.ConfigId) || !double.IsFinite(request.PathLengthMm))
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

        var config = PublishedProcessingConfigs.Find(request.ConfigId)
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
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var current = Decode(await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT COALESCE(settlement, basis)::text FROM calculation_executions WHERE calculation_id = @CalculationId FOR UPDATE;
            """, new { CalculationId = calculationId }, transaction, cancellationToken: ct)))
            ?? throw new CalculationRequestException("CalculationNotFound", "未找到科学计算。");

        if (current.Status != "Accepted")
        {
            return await ReadPublishedResultAsync(current, ct);
        }

        CalculationExecution settlement;
        // A publication may be durable even if its acknowledgement or the settlement was lost.
        var published = await artifacts.ReadAsync(calculationId, ct);
        if (published is { } existing)
        {
            settlement = current with { Status = "Completed", Result = DecodeResult(existing.Content), ResultManifest = existing.Manifest };
        }
        else
        {
            CalculationResult result;
            try
            {
                var spectrum = await spectra.ReadAsync(current.Input.ArtifactId, current.Input.PathLengthMm, current.Workflow, ct);
                if (spectrum.Input != current.Input)
                {
                    throw new InvalidDataException("正式原谱与冻结输入不一致。");
                }

                result = pipeline.Execute(current.Config, spectrum);
            }
            catch (Exception ex) when (ex is InvalidDataException or ExpressionEvaluationException or CalculationRequestException)
            {
                var code = ex switch
                {
                    CalculationRequestException request => request.Code,
                    ExpressionEvaluationException => "ExpressionEvaluationFailed",
                    _ => "InvalidScientificInput",
                };
                settlement = current with { Status = "Failed", Diagnostic = new(code, ex.Message) };
                return await SaveAsync(settlement);
            }

            var manifest = await artifacts.CommitAsync(calculationId, JsonSerializer.SerializeToUtf8Bytes(result, Json), ct);
            settlement = current with { Status = "Completed", Result = result, ResultManifest = manifest };
        }

        return await SaveAsync(settlement);

        async Task<CalculationExecution> SaveAsync(CalculationExecution outcome)
        {
            await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction,
                cancellationToken: ct));
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE calculation_executions SET settlement = CAST(@Settlement AS jsonb)
                WHERE calculation_id = @CalculationId AND settlement IS NULL;
                """, new { CalculationId = calculationId, Settlement = JsonSerializer.Serialize(outcome with { Result = null }, Json) },
                transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
            return outcome;
        }
    }

    public async Task<CalculationExecution?> GetAsync(Guid calculationId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var execution = Decode(await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT COALESCE(settlement, basis)::text FROM calculation_executions WHERE calculation_id = @CalculationId;
            """, new { CalculationId = calculationId }, cancellationToken: ct)));
        return execution is null ? null : await ReadPublishedResultAsync(execution, ct);
    }

    public async Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return (await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT calculation_id FROM calculation_executions WHERE settlement IS NULL ORDER BY accepted_at, calculation_id LIMIT 100;
            """, cancellationToken: ct))).AsList();
    }

    private static async Task<CalculationExecution?> FindByKeyAsync(NpgsqlConnection connection, string key, CancellationToken ct) =>
        Decode(await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT COALESCE(settlement, basis)::text FROM calculation_executions WHERE request_key = @Key;
            """, new { Key = key }, cancellationToken: ct)));

    private static CalculationExecution CheckReplay(CalculationExecution original, IndependentCalculationRequest request,
        WorkflowCalculationOrigin? workflow) =>
        original.Input.ArtifactId == request.ArtifactId && original.Input.PathLengthMm == request.PathLengthMm &&
        original.Config.ConfigId == request.ConfigId && original.Workflow == workflow
            ? original
            : throw new CalculationRequestConflictException();

    private static CalculationResult DecodeResult(byte[] content) => JsonSerializer.Deserialize<CalculationResult>(content, Json)
        ?? throw new InvalidDataException("已提交的科学计算产物无法读取。");

    private async Task<CalculationExecution> ReadPublishedResultAsync(CalculationExecution execution, CancellationToken ct)
    {
        if (execution.ResultManifest is not { } manifest)
        {
            return execution;
        }

        if (await artifacts.ReadAsync(execution.CalculationId, ct) is not { } published || published.Manifest != manifest)
        {
            throw new InvalidDataException("正式产物与结果清单不一致。");
        }

        return execution with { Result = DecodeResult(published.Content) };
    }

    private static CalculationExecution? Decode(string? value) =>
        value is null ? null : JsonSerializer.Deserialize<CalculationExecution>(value, Json);
}
