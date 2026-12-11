using System.Security.Claims;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

public static class WorkflowEndpoints
{
    public static IEndpointRouteBuilder MapWorkflowApi(this IEndpointRouteBuilder app)
    {
        var group = WithCompatibilityErrors(app.MapGroup("/api/workflows/chianti"), StatusCodes.Status422UnprocessableEntity);
        group.MapGet("/draft", async ([FromServices] IWorkflowDefinitions definitions, CancellationToken ct) =>
            Results.Ok(await definitions.GetDraftAsync(ct)))
            .WithName("GetChiantiWorkflowDraft")
            .Produces<WorkflowDraft>()
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        group.MapPut("/draft", async (SaveWorkflowDraft request, [FromServices] IWorkflowDefinitions definitions, CancellationToken ct) =>
        {
            var result = await definitions.SaveDraftAsync(request, ct);
            return result.Draft is { } draft ? Results.Ok(draft) : Rejected(result.CurrentVersion, result.Issues);
        })
            .WithName("SaveChiantiWorkflowDraft")
            .Produces<WorkflowDraft>()
            .Produces<WorkflowDefinitionError>(StatusCodes.Status400BadRequest)
            .Produces<WorkflowDraftConflict>(StatusCodes.Status409Conflict)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        group.MapPost("/validate", Validate)
            .WithName("ValidateChiantiWorkflowDefinition")
            .Produces<WorkflowValidationResult>()
            .Produces<WorkflowDefinitionError>(StatusCodes.Status400BadRequest);
        group.MapPost("/revisions", async (PublishWorkflowRequest request, HttpContext context,
            [FromServices] IWorkflowDefinitions definitions, CancellationToken ct) =>
        {
            var identity = context.User.Identities.FirstOrDefault(identity => identity.IsAuthenticated);
            var publisher = identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? identity?.Name;
            var result = await definitions.PublishAsync(request.ExpectedVersion, ct,
                string.IsNullOrWhiteSpace(publisher) ? null : publisher);
            return result.Revision is { } revision
                ? Results.Created($"/api/workflows/chianti/revisions/{revision.RevisionId}", revision)
                : Rejected(result.CurrentVersion, result.Issues);
        })
            .WithName("PublishChiantiWorkflowRevision")
            .Produces<WorkflowRevision>(StatusCodes.Status201Created)
            .Produces<WorkflowDefinitionError>(StatusCodes.Status400BadRequest)
            .Produces<WorkflowDraftConflict>(StatusCodes.Status409Conflict)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        group.MapGet("/revisions", async ([FromServices] IWorkflowRevisions revisions, CancellationToken ct) =>
            Results.Ok(await revisions.ListRevisionsAsync(ct)))
            .WithName("ListChiantiWorkflowRevisions")
            .Produces<IReadOnlyList<WorkflowRevisionSummary>>()
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        group.MapGet("/revisions/latest", async ([FromServices] IWorkflowRevisions revisions, CancellationToken ct) =>
            await revisions.GetLatestRevisionAsync(ct) is { } revision ? Results.Ok(revision) : RevisionNotFound())
            .WithName("GetLatestChiantiWorkflowRevision")
            .Produces<WorkflowRevision>()
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        group.MapGet("/revisions/{revisionId:guid}", async (Guid revisionId, [FromServices] IWorkflowRevisions revisions, CancellationToken ct) =>
            await revisions.GetRevisionAsync(revisionId, ct) is { } revision ? Results.Ok(revision) : RevisionNotFound())
            .WithName("GetChiantiWorkflowRevision")
            .Produces<WorkflowRevision>()
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);
        WorkflowFormulaTraceEndpoints.MapRevisionFormulaTrace(group);
        return app;
    }

    internal static RouteGroupBuilder WithCompatibilityErrors(RouteGroupBuilder group,
        int status = StatusCodes.Status409Conflict) =>
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (WorkflowCompatibilityException ex)
            {
                return Results.Json(new AcquisitionEndpoints.ApiErrorResponse(ex.Code, ex.Message), statusCode: status);
            }
        });

    private static async Task<IResult> Validate(WorkflowDefinition definition, [FromServices] IWorkflowDefinitions definitions, CancellationToken ct)
    {
        var issues = await definitions.ValidateAsync(definition, ct);
        return issues.Count == 0 ? Results.Ok(new WorkflowValidationResult(issues)) : Rejected(null, issues);
    }

    private static IResult RevisionNotFound() =>
        Results.NotFound(new AcquisitionEndpoints.ApiErrorResponse("WorkflowRevisionNotFound", "未找到已发布修订。"));

    private static IResult Rejected(long? currentVersion, IReadOnlyList<WorkflowIssue>? issues) =>
        currentVersion is { } version
            ? Results.Conflict(new WorkflowDraftConflict("WorkflowDraftVersionConflict", version))
            : Results.BadRequest(new WorkflowDefinitionError("InvalidWorkflowDefinition", issues ?? []));

    private sealed record PublishWorkflowRequest(long ExpectedVersion);
    private sealed record WorkflowValidationResult(IReadOnlyList<WorkflowIssue> Issues);
    private sealed record WorkflowDefinitionError(string Code, IReadOnlyList<WorkflowIssue> Issues);
    private sealed record WorkflowDraftConflict(string Code, long CurrentVersion);
}
