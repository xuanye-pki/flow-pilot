using FlowPilot.Modules.Methods.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

public static class MethodEndpoints
{
    public static IEndpointRouteBuilder MapMethodApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/methods");

        group.MapGet("/capabilities/lambda35-peak", ([FromServices] IWavelengthScanMethods methods) =>
            Results.Ok(methods.GetLambda35PeakCapabilities()))
            .WithName("GetLambda35PeakMethodCapabilities")
            .Produces<Lambda35PeakCapabilities>();

        group.MapGet("", async (string? query, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Results.Ok(await methods.ListAsync(query, ct)))
            .WithName("ListMethods")
            .Produces<IReadOnlyList<WavelengthScanMethodSummary>>();

        group.MapPost("", async (
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateWavelengthScanMethodRequest? request,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.CreateAsync(request ?? new CreateWavelengthScanMethodRequest(), ct);
            return result.Method is { } method
                ? Results.Created($"/api/methods/{method.MethodId}", method)
                : Results.BadRequest(new MethodValidationError("InvalidMethodDraft", result.Issues ?? []));
        })
            .WithName("CreateMethod")
            .Produces<WavelengthScanMethodDetail>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest);

        group.MapGet("/{methodId:guid}", async (Guid methodId, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            await methods.GetMethodAsync(methodId, ct) is { } method
                ? Results.Ok(method)
                : MethodNotFound())
            .WithName("GetMethod")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPut("/{methodId:guid}/draft", async (
            Guid methodId,
            SaveWavelengthScanMethodDraftRequest request,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.SaveDraftAsync(methodId, request, ct);
            if (result.NotFound)
            {
                return MethodNotFound();
            }

            if (result.Method is { } method)
            {
                return Results.Ok(method);
            }

            return result.CurrentMethod is { } current
                ? Results.Conflict(new MethodDraftConflict("MethodDraftVersionConflict", current.DraftVersion, current))
                : Results.BadRequest(new MethodValidationError("InvalidMethodDraft", result.Issues ?? []));
        })
            .WithName("SaveMethodDraft")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodDraftConflict>(StatusCodes.Status409Conflict);

        group.MapPost("/{methodId:guid}/validate", async (
            Guid methodId,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ValidateWavelengthScanMethodRequest? request,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.ValidateMethodDraftAsync(methodId, request, ct);
            return result is null ? MethodNotFound() : Results.Ok(result);
        })
            .WithName("ValidateMethodDraft")
            .Produces<MethodValidationResult>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPost("/{methodId:guid}/revisions", async (
            Guid methodId,
            PublishWavelengthScanMethodRequest request,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.PublishAsync(methodId, request, ct);
            if (result.NotFound)
            {
                return MethodNotFound();
            }

            if (result.Revision is { } revision)
            {
                return Results.Created($"/api/methods/revisions/{revision.RevisionId}", revision);
            }

            return result.CurrentMethod is { } current
                ? Results.Conflict(new MethodDraftConflict("MethodDraftVersionConflict", current.DraftVersion, current))
                : Results.BadRequest(new MethodValidationError("InvalidMethodDefinition", result.Issues ?? []));
        })
            .WithName("PublishMethodRevision")
            .Produces<WavelengthScanMethodRevision>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodDraftConflict>(StatusCodes.Status409Conflict);

        group.MapGet("/revisions", async ([FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Results.Ok(await methods.ListPublishedRevisionsAsync(ct)))
            .WithName("ListMethodRevisions")
            .Produces<IReadOnlyList<WavelengthScanMethodRevisionSummary>>();

        group.MapGet("/revisions/{revisionId:guid}", async (Guid revisionId, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            await methods.GetRevisionAsync(revisionId, ct) is { } revision
                ? Results.Ok(revision)
                : RevisionNotFound())
            .WithName("GetMethodRevision")
            .Produces<WavelengthScanMethodRevision>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        return app;
    }

    private static IResult MethodNotFound() =>
        Results.NotFound(new ApiErrorResponse("MethodNotFound", "未找到指定方法。"));

    private static IResult RevisionNotFound() =>
        Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));

    public sealed record MethodValidationError(string Code, IReadOnlyList<MethodValidationIssue> Issues);

    public sealed record MethodDraftConflict(
        string Code,
        long CurrentDraftVersion,
        WavelengthScanMethodDetail CurrentDraft);
}
