using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Endpoints;

public static class WorkflowEndpoints
{
    public static IEndpointRouteBuilder MapWorkflowApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/workflows/chianti");
        group.MapGet("/draft", async (IWorkflowDefinitions definitions, CancellationToken ct) =>
            Results.Ok(await definitions.GetDraftAsync(ct)));
        group.MapPut("/draft", async (SaveWorkflowDraft request, IWorkflowDefinitions definitions, CancellationToken ct) =>
        {
            var result = await definitions.SaveDraftAsync(request, ct);
            return result.Draft is { } draft ? Results.Ok(draft) : Rejected(result.CurrentVersion, result.Issues);
        });
        group.MapPost("/validate", WorkflowEndpoints.Validate);
        group.MapPost("/revisions", async (PublishWorkflowRequest request, IWorkflowDefinitions definitions, CancellationToken ct) =>
        {
            var result = await definitions.PublishAsync(request.ExpectedVersion, ct);
            return result.Revision is { } revision
                ? Results.Created($"/api/workflows/chianti/revisions/{revision.RevisionId}", revision)
                : Rejected(result.CurrentVersion, result.Issues);
        });
        group.MapGet("/revisions", async (IWorkflowRevisions revisions, CancellationToken ct) =>
            Results.Ok(await revisions.ListRevisionsAsync(ct)));
        group.MapGet("/revisions/latest", async (IWorkflowRevisions revisions, CancellationToken ct) =>
            await revisions.GetLatestRevisionAsync(ct) is { } revision ? Results.Ok(revision) : RevisionNotFound());
        group.MapGet("/revisions/{revisionId:guid}", async (Guid revisionId, IWorkflowRevisions revisions, CancellationToken ct) =>
            await revisions.GetRevisionAsync(revisionId, ct) is { } revision ? Results.Ok(revision) : RevisionNotFound());
        return app;
    }

    private static IResult Validate(WorkflowDefinition definition, IWorkflowDefinitions definitions)
    {
        var issues = definitions.Validate(definition);
        return issues.Count == 0 ? Results.Ok(new { issues }) : Rejected(null, issues);
    }

    private static IResult RevisionNotFound() =>
        Results.NotFound(new { code = "WorkflowRevisionNotFound", message = "未找到已发布修订。" });

    private static IResult Rejected(long? currentVersion, IReadOnlyList<WorkflowIssue>? issues) =>
        currentVersion is { } version
            ? Results.Conflict(new { code = "WorkflowDraftVersionConflict", currentVersion = version })
            : Results.BadRequest(new { code = "InvalidWorkflowDefinition", issues });

    private sealed record PublishWorkflowRequest(long ExpectedVersion);
}
