using System.Security.Claims;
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
        MapLibrary(group);

        group.MapGet("/capabilities/lambda35-peak", ([FromServices] IWavelengthScanMethods methods) =>
            Results.Ok(methods.GetLambda35PeakCapabilities()))
            .WithName("GetLambda35PeakMethodCapabilities")
            .Produces<Lambda35PeakCapabilities>();

        group.MapGet("", async (string? query, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Results.Ok(await methods.ListAsync(query, ct)))
            .WithName("ListMethods")
            .Produces<IReadOnlyList<WavelengthScanMethodSummary>>();

        group.MapPost("", async (
            CreateMethodDraftRequest request,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.CreateAsync(request, ct, AuthenticatedActor(context));
            if (result.RequestConflict)
                return Results.Conflict(new ApiErrorResponse("MethodCreateRequestConflict", "此保存请求已用于不同的内容。"));

            return result.Method is { } method
                ? Results.Created($"/api/methods/{method.MethodId}", method)
                : Results.BadRequest(new MethodValidationError("InvalidMethodDraft", result.Issues ?? []));
        })
            .WithName("CreateMethod")
            .Produces<WavelengthScanMethodDetail>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPost("/validate", (ValidateMethodDraftRequest request, [FromServices] IWavelengthScanMethods methods) =>
            Results.Ok(methods.ValidateDraft(request)))
            .WithName("ValidateCandidateMethodDraft")
            .Produces<MethodValidationResult>();

        group.MapGet("/{methodId:guid}", async (Guid methodId, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            await methods.GetMethodAsync(methodId, ct) is { } method
                ? Results.Ok(method)
                : MethodNotFound())
            .WithName("GetMethod")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPut("/{methodId:guid}/draft", async (
            Guid methodId,
            SaveMethodDraftRequest request,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.SaveDraftAsync(methodId, request, ct, AuthenticatedActor(context));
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
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ValidateMethodDraftRequest? request,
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
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var identity = context.User.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated);
            var publisher = identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrWhiteSpace(publisher))
                publisher = identity?.Name;
            if (string.IsNullOrWhiteSpace(publisher))
                publisher = null;
            var result = await methods.PublishAsync(methodId, request, ct, publisher);
            if (result.RequestConflict)
                return Results.Conflict(new MethodPublishConflict("MethodPublishRequestConflict", Message: "此发布请求已用于不同的草稿版本或方法。"));
            if (result.NotFound)
            {
                return MethodNotFound();
            }

            if (result.Revision is { } revision)
            {
                return Results.Created($"/api/methods/revisions/{revision.RevisionId}", revision);
            }

            return result.CurrentMethod is { } current
                ? Results.Conflict(new MethodPublishConflict("MethodDraftVersionConflict", current.DraftVersion, current))
                : Results.BadRequest(new MethodValidationError("InvalidMethodDefinition", result.Issues ?? []));
        })
            .WithName("PublishMethodRevision")
            .Produces<WavelengthScanMethodRevision>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodPublishConflict>(StatusCodes.Status409Conflict);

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

    private static void MapLibrary(RouteGroupBuilder group)
    {
        group.MapGet("/folders", async ([FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Results.Ok(await methods.ListFoldersAsync(ct)))
            .WithName("ListMethodFolders")
            .Produces<IReadOnlyList<MethodFolderSummary>>();

        group.MapPost("/folders", async (CreateMethodFolderRequest request, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            var result = await methods.CreateFolderAsync(request, ct);
            return result.Value is { } folder
                ? Results.Created($"/api/methods/folders/{folder.FolderId}", folder)
                : LibraryError(result.Error!.Value);
        })
            .WithName("CreateMethodFolder")
            .Produces<MethodFolderSummary>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPut("/folders/{folderId:guid}", async (Guid folderId, RenameMethodFolderRequest request, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            LibraryResult(await methods.RenameFolderAsync(folderId, request, ct)))
            .WithName("RenameMethodFolder")
            .Produces<MethodFolderSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPut("/folders/{folderId:guid}/parent", async (Guid folderId, MoveMethodFolderRequest request, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            LibraryResult(await methods.MoveFolderAsync(folderId, request, ct)))
            .WithName("MoveMethodFolder")
            .Produces<MethodFolderSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPut("/{methodId:guid}/folder", async (Guid methodId, MoveMethodRequest request, HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            LibraryResult(await methods.MoveMethodAsync(methodId, request, ct, AuthenticatedActor(context))))
            .WithName("MoveMethodToFolder")
            .Produces<WavelengthScanMethodSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
    }

    private static IResult LibraryResult<T>(MethodLibraryResult<T> result) where T : class =>
        result.Value is { } value ? Results.Ok(value) : LibraryError(result.Error!.Value);

    private static IResult LibraryError(MethodLibraryError error)
    {
        var (status, message) = error switch
        {
            MethodLibraryError.InvalidFolderName => (StatusCodes.Status400BadRequest, "文件夹名称无效。"),
            MethodLibraryError.FolderNotFound => (StatusCodes.Status404NotFound, "未找到指定文件夹。"),
            MethodLibraryError.DestinationFolderNotFound => (StatusCodes.Status404NotFound, "目标文件夹不存在。"),
            MethodLibraryError.FolderNameConflict => (StatusCodes.Status409Conflict, "目标位置已有同名文件夹。"),
            MethodLibraryError.InvalidFolderMove => (StatusCodes.Status409Conflict, "文件夹不能移动到自身或子目录。"),
            MethodLibraryError.MethodNotFound => (StatusCodes.Status404NotFound, "未找到指定方法。"),
            MethodLibraryError.FolderUnchanged => (StatusCodes.Status409Conflict, "已在此文件夹。"),
            _ => throw new ArgumentOutOfRangeException(nameof(error)),
        };
        return Results.Json(new ApiErrorResponse(error.ToString(), message), statusCode: status);
    }

    private static string? AuthenticatedActor(HttpContext context) =>
        context.User.Identity is { IsAuthenticated: true, Name: { } name } && !string.IsNullOrWhiteSpace(name)
            ? name
            : null;

    private static IResult MethodNotFound() =>
        Results.NotFound(new ApiErrorResponse("MethodNotFound", "未找到指定方法。"));

    private static IResult RevisionNotFound() =>
        Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));

    public sealed record MethodValidationError(string Code, IReadOnlyList<MethodValidationIssue> Issues);

    public sealed record MethodPublishConflict(
        string Code,
        long? CurrentDraftVersion = null,
        WavelengthScanMethodDetail? CurrentDraft = null,
        string? Message = null);

    public sealed record MethodDraftConflict(
        string Code,
        long CurrentDraftVersion,
        WavelengthScanMethodDetail CurrentDraft);
}
