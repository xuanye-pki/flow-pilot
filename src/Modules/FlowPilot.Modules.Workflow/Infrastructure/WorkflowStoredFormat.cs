using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal static class WorkflowStoredFormat
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public static async Task VerifyAtStartupAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var oldDraft = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM definition_drafts WHERE format_version IS DISTINCT FROM @Version);
            """, new { Version = WorkflowFormulas.FormatVersion }, cancellationToken: ct));
        if (oldDraft) throw Unsupported("草稿");

        // Runs keep a foreign key to their original plan. Checking all revisions also covers pending runs.
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT execution_plan::text FROM definition_revisions;", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            _ = ReadPlan(reader.GetString(0));
    }

    public static void CheckDraftVersion(int? version)
    {
        if (version != WorkflowFormulas.FormatVersion) throw Unsupported("草稿");
    }

    public static WorkflowExecutionPlan ReadPlan(string value)
    {
        WorkflowExecutionPlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<WorkflowExecutionPlan>(value, JsonOptions);
        }
        catch (JsonException)
        {
            throw Unsupported("执行计划");
        }
        if (plan is null || plan.FormatVersion != WorkflowFormulas.FormatVersion || plan.SampleFields is null ||
            plan.Steps is null || plan.Bindings is null)
            throw Unsupported("执行计划");

        foreach (var step in plan.Steps)
        {
            if (step is null) throw Unsupported("执行计划");
            if (step.TypeId != WorkflowNodeTypes.ProcessingScientific) continue;

            var processing = step.Processing ?? throw Unsupported("处理配置");
            if (processing.ProcessingConfigSnapshot is { } snapshot)
            {
                if (snapshot.FormatVersion != WorkflowFormulas.FormatVersion || snapshot.Spectrum is null ||
                    snapshot.Steps is null || snapshot.SampleFields is null || snapshot.Functions is null)
                    throw Unsupported("处理配置");
            }
            else if (processing.PathlengthMm is null)
                throw Unsupported("处理配置");
        }

        return plan;
    }

    public static void RequireExecutable(WorkflowExecutionPlan plan)
    {
        if (plan.Steps.Any(step => step.Processing?.ProcessingConfigSnapshot is not null))
            throw new WorkflowCompatibilityException("WorkflowFormulaExecutionUnavailable",
                "当前版本尚不能执行已冻结的工作流公式，未启动采集。");
    }

    private static WorkflowCompatibilityException Unsupported(string record) =>
        new("UnsupportedWorkflowFormat",
            $"不支持已保存的工作流{record}格式。保留原数据和未结责任，部署此版本需要独立的新数据库。");
}
