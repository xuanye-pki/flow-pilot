using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

namespace FlowPilot.Server.Endpoints;

public static class MethodEndpoints
{
    // This role must be mapped by trusted host authentication, never from request data.
    private const string MethodFolderAdministratorRole = "MethodLibraryAdministrator";
    private const string QuantPreparationHeader = "X-FlowPilot-Quant-Preparation";
    private const string QuantDilutionHeader = "X-FlowPilot-Quant-Dilution";
    private const string PreparedSampleSaveAsHeader = "X-FlowPilot-Prepared-Sample-Save-As";
    private const string ManualDormantCopyHeader = "X-FlowPilot-Manual-Dormant-Copy";

    public static IEndpointRouteBuilder MapMethodApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/methods");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation &&
                ex.ConstraintName == "uq_active_method_name")
            {
                return Results.Conflict(new ApiErrorResponse("MethodNameConflict", "目录中已有同名方法。"));
            }
        });
        MapLibrary(group);
        MapDraftOperations(group);
        MapLibraryBrowse(group);
        MapCommandReceipts(group);
        group.MapProcessingPreview();
        group.MapEquationPreview();
        MapArchive(group);
        MapLifecycle(group);

        group.MapGet("/capabilities", () => InstrumentModelCatalog.Products
            .SelectMany(product => MethodsModule.Capabilities(product.Model, product.Tier)).ToArray())
            .WithName("GetMethodCapabilities").Produces<MethodCapability[]>();

        group.MapGet("/capabilities/lambda35-peak", (HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromServices] IWavelengthScanMethods methods) =>
        {
            context.Response.Headers.Append("Vary", MethodPeakThresholdPair.HeaderName);
            var capabilities = methods.GetLambda35PeakCapabilities();
            if (AcknowledgePeakThresholds(peakThresholdVersion, context))
                capabilities = capabilities with { ScanPeakThresholdPairVersion = MethodPeakThresholdPair.Version };
            return Results.Ok(capabilities);
        })
            .WithName("GetLambda35PeakMethodCapabilities")
            .Produces<Lambda35PeakCapabilities>();

        group.MapGet("/capabilities/reference-scan", (string instrumentModel, [FromServices] IWavelengthScanMethods methods) =>
            methods.GetReferenceScanProfile(instrumentModel) is { } profile ? Results.Ok(profile) : Results.NotFound())
            .WithName("GetReferenceScanProfile")
            .Produces<ReferenceScanProfile>()
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("", async (string? query, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Results.Ok(await methods.ListAsync(query, ct)))
            .WithName("ListMethods")
            .Produces<IReadOnlyList<WavelengthScanMethodSummary>>();

        group.MapPost("", async (
            CreateMethodDraftRequest request,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion,
            [FromHeader(Name = PreparedSampleSaveAsHeader)] string? preparedSampleSaveAsVersion,
            [FromHeader(Name = ManualDormantCopyHeader)] string? manualDormantCopyVersion,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var principal = VerifiedPrincipal(context);
            if (principal is null && HasAuthenticatedIdentity(context)) return CommandIdentityRequired();
            if (request.Configuration is { } config && InstrumentModelCatalog.Products.Any(p =>
                p.Model == config.InstrumentModel && p.Tier != request.InstrumentTier))
                return Results.BadRequest(new MethodValidationError("InvalidMethodDraft",
                    [new("instrumentTier", "InvalidInstrumentTier", "仪器档次与型号不匹配。")]));
            var attribution = principal is null ? null : AuthenticatedActor(context) ?? principal.Subject;
            var result = await methods.CreateAsync(request, ct, attribution, principal,
                ReadPreparationSupport(preparationVersion, dilutionVersion), IsPeakThresholdVersion(peakThresholdVersion),
                preparedSampleSaveAsVersion switch { "1" => 1, "2" => 2, "3" => 3, "4" => 4, "5" => 5, "6" => 6, _ => 0 },
                manualDormantCopyVersion == "1");
            if (result.RequestConflict)
                return Results.Conflict(new ApiErrorResponse("MethodCreateRequestConflict", "此保存请求已用于不同的内容。"));
            if (result.Conflict is { } conflict)
                return Results.Conflict(new ApiErrorResponse(conflict.Code, conflict.Message));

            if (result.Method is not { } method)
                return Results.BadRequest(new MethodValidationError("InvalidMethodDraft", result.Issues ?? []));
            if (MethodDetailClientProblem(method, preparationVersion, dilutionVersion, peakThresholdVersion, context) is { } incompatible)
                return incompatible;
            AcknowledgePeakThresholds(peakThresholdVersion, context);
            return Results.Created($"/api/methods/{method.MethodId}", method);
        })
            .WithName("CreateMethod")
            .Produces<WavelengthScanMethodDetail>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPost("/validate", (ValidateMethodDraftRequest request, HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion, [FromServices] IWavelengthScanMethods methods) =>
        {
            var allowPeakThresholdPair = AcknowledgePeakThresholds(peakThresholdVersion, context);
            return Results.Ok(methods.ValidateDraft(request, ReadPreparationSupport(preparationVersion, dilutionVersion), allowPeakThresholdPair));
        })
            .WithName("ValidateCandidateMethodDraft")
            .Produces<MethodValidationResult>();

        group.MapGet("/{methodId:guid}", async (Guid methodId, HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            if (await methods.GetMethodAsync(methodId, ct) is not { } method) return MethodNotFound();
            if (MethodDetailClientProblem(method, preparationVersion, dilutionVersion, peakThresholdVersion, context) is { } incompatible)
                return incompatible;
            AcknowledgePeakThresholds(peakThresholdVersion, context);
            return Results.Ok(method);
        })
            .WithName("GetMethod")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPut("/{methodId:guid}/draft", async (
            Guid methodId,
            SaveMethodDraftRequest request,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var principal = VerifiedPrincipal(context);
            if (principal is null && HasAuthenticatedIdentity(context)) return CommandIdentityRequired();
            var result = await methods.SaveDraftAsync(methodId, request, ct, AuthenticatedActor(context),
                ReadPreparationSupport(preparationVersion, dilutionVersion), IsPeakThresholdVersion(peakThresholdVersion));
            if (result.NotFound)
            {
                return MethodNotFound();
            }

            if (result.Archived)
                return Results.Conflict(new ApiErrorResponse("MethodArchived", "已归档的方法不能保存草稿。"));
            if (result.Method is { } method)
            {
                AcknowledgePeakThresholds(peakThresholdVersion, context);
                return Results.Ok(method);
            }

            return result.CurrentMethod is { } current
                ? MethodDetailClientProblem(current, preparationVersion, dilutionVersion, peakThresholdVersion, context)
                    ?? Results.Conflict(new MethodDraftConflict("MethodDraftVersionConflict", current.DraftVersion, current))
                : Results.BadRequest(new MethodValidationError("InvalidMethodDraft", result.Issues ?? []));
        })
            .WithName("SaveMethodDraft")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodDraftConflict>(StatusCodes.Status409Conflict);

        group.MapPost("/{methodId:guid}/validate", async (
            Guid methodId,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ValidateMethodDraftRequest? request, HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var result = await methods.ValidateMethodDraftAsync(methodId, request, ct,
                ReadPreparationSupport(preparationVersion, dilutionVersion), IsPeakThresholdVersion(peakThresholdVersion));
            if (result is not null) AcknowledgePeakThresholds(peakThresholdVersion, context);
            return result is null ? MethodNotFound() : Results.Ok(result);
        })
            .WithName("ValidateMethodDraft")
            .Produces<MethodValidationResult>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPost("/{methodId:guid}/revisions", async (
            Guid methodId,
            PublishWavelengthScanMethodRequest request,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var principal = VerifiedPrincipal(context);
            if (principal is null && HasAuthenticatedIdentity(context)) return CommandIdentityRequired();
            var result = await methods.PublishAsync(methodId, request, ct, principal?.Subject, principal,
                FlowPilot.Modules.ScientificProcessing.Contracts.MethodEquationPreview.IsValidSyntax);
            if (result.RequestConflict)
                return Results.Conflict(new MethodPublishConflict("MethodPublishRequestConflict", Message: "此发布请求已用于不同的草稿版本或方法。"));
            if (result.NotFound)
            {
                return MethodNotFound();
            }

            if (result.Archived)
                return Results.Conflict(new ApiErrorResponse("MethodArchived", "已归档的方法不能发布新修订。"));
            if (result.Revision is { } revision)
            {
                return Results.Created($"/api/methods/revisions/{revision.RevisionId}", revision);
            }

            return result.CurrentMethod is { } current
                ? MethodDetailClientProblem(current, preparationVersion, dilutionVersion, peakThresholdVersion, context)
                    ?? Results.Conflict(new MethodPublishConflict("MethodDraftVersionConflict", current.DraftVersion, current))
                : Results.BadRequest(new MethodValidationError("InvalidMethodDefinition", result.Issues ?? []));
        })
            .WithName("PublishMethodRevision")
            .Produces<WavelengthScanMethodRevision>(StatusCodes.Status201Created)
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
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

        group.MapGet("/{methodId:guid}/processing-revisions/{revision}", async (
            Guid methodId, string revision, HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            if (await methods.GetProcessingRevisionAsync(methodId, revision, ct) is not { } snapshot)
                return Results.NotFound(new ApiErrorResponse("MethodProcessingRevisionNotFound", "未找到指定的处理配置修订。"));
            if (PeakThresholdClientProblem(snapshot.Configuration, peakThresholdVersion, context) is { } incompatible)
                return incompatible;
            return Results.Ok(snapshot);
        })
            .WithName("GetMethodProcessingRevision")
            .Produces<MethodProcessingRevision>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        return app;
    }

    private static void MapCommandReceipts(RouteGroupBuilder group)
    {
        group.MapGet("/commands/create/{requestId:guid}", async (
            Guid requestId, HttpContext context,
            [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
            [FromHeader(Name = QuantPreparationHeader)] string? preparationVersion,
            [FromHeader(Name = QuantDilutionHeader)] string? dilutionVersion,
            [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (VerifiedPrincipal(context) is not { } principal) return ReceiptIdentityRequired();
            if (await methods.ReadCreateReceiptAsync(requestId, principal, ct) is not { } method) return ReceiptNotFound();
            if (MethodDetailClientProblem(method, preparationVersion, dilutionVersion, peakThresholdVersion, context) is { } incompatible)
                return incompatible;
            AcknowledgePeakThresholds(peakThresholdVersion, context);
            return Results.Ok(method);
        })
            .WithName("GetCreateMethodReceipt")
            .Produces<WavelengthScanMethodDetail>()
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapGet("/commands/publish/{requestId:guid}", async (
            Guid requestId, HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (VerifiedPrincipal(context) is not { } principal) return ReceiptIdentityRequired();
            return await methods.ReadPublishReceiptAsync(requestId, principal, ct) is { } revision
                ? Results.Ok(revision) : ReceiptNotFound();
        })
            .WithName("GetPublishMethodReceipt")
            .Produces<WavelengthScanMethodRevision>()
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
    }

    private static bool IsPeakThresholdVersion(string? version) => version == MethodPeakThresholdPair.VersionToken;

    private static bool AcknowledgePeakThresholds(string? version, HttpContext context)
    {
        if (!IsPeakThresholdVersion(version)) return false;
        context.Response.Headers[MethodPeakThresholdPair.HeaderName] = MethodPeakThresholdPair.VersionToken;
        return true;
    }

    private static IResult? PeakThresholdClientProblem(
        MethodProcessingConfiguration? processing, string? version, HttpContext context)
    {
        if (!MethodPeakThresholdPair.HasAny(processing)) return null;
        context.Response.Headers.CacheControl = "private, no-store";
        return AcknowledgePeakThresholds(version, context) ? null :
            Results.Conflict(new ApiErrorResponse(MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage));
    }

    private static IResult? MethodDetailClientProblem(WavelengthScanMethodDetail method, string? preparationVersion,
        string? dilutionVersion, string? peakThresholdVersion, HttpContext context) =>
        PeakThresholdClientProblem(method.Configuration.Processing, peakThresholdVersion, context) ??
        (CanReadPreparation(method, ReadPreparationSupport(preparationVersion, dilutionVersion), context)
            ? null : PreparationClientRequired(method));

    private static MethodPreparationSupport ReadPreparationSupport(string? preparationVersion, string? dilutionVersion) =>
        preparationVersion != "1" ? MethodPreparationSupport.None
            : dilutionVersion == "1" ? MethodPreparationSupport.DissolvedAndDilution
            : MethodPreparationSupport.DissolvedSolid;

    private static bool CanReadPreparation(WavelengthScanMethodDetail detail, MethodPreparationSupport support, HttpContext context)
    {
        var required = detail.Configuration.SampleTemplate?.RequiredPreparationSupport ?? MethodPreparationSupport.None;
        if (required == MethodPreparationSupport.None) return true;
        context.Response.Headers.CacheControl = "private, no-store";
        return required <= support;
    }

    private static IResult PreparationClientRequired(WavelengthScanMethodDetail detail) =>
        Results.Conflict(new ApiErrorResponse("MethodPreparationClientUnsupported",
            detail.Configuration.SampleTemplate?.RequiredPreparationSupport == MethodPreparationSupport.DissolvedAndDilution
                ? "此方法包含溶解固体加稀释数据。请使用支持此制备方式的 Flow Pilot 版本。"
                : "此方法使用样品制备数据。请使用支持溶解固体制备的 Flow Pilot 版本。"));

    private static bool HasAuthenticatedIdentity(HttpContext context) =>
        context.User.Identities.Any(identity => identity.IsAuthenticated);

    private static IResult CommandIdentityRequired() =>
        Results.Json(new ApiErrorResponse("MethodCommandRequiresVerifiedIdentity", "当前登录没有可验证的账号标识，请重新登录后再操作。"),
            statusCode: StatusCodes.Status401Unauthorized);

    private static IResult ReceiptIdentityRequired() =>
        Results.Json(new ApiErrorResponse("MethodReceiptRequiresVerifiedIdentity", "请使用提交此操作的账号查询结果。"),
            statusCode: StatusCodes.Status401Unauthorized);

    private static IResult ReceiptNotFound() =>
        Results.NotFound(new ApiErrorResponse("MethodCommandReceiptNotFound", "未找到此操作的回执。"));

    private static void MapLibraryBrowse(RouteGroupBuilder group)
    {
        group.MapGet("/library", async (
            [AsParameters] LibrarySearchParameters parameters, HttpContext context,
            [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            var query = new MethodLibraryQuery(parameters.Query, parameters.FolderOnly ?? false, parameters.FolderId,
                parameters.MethodType, parameters.Status, parameters.FavoritesOnly ?? false, parameters.Sort ?? "name",
                parameters.Descending ?? false, parameters.Page ?? 0, parameters.PageSize ?? 25, parameters.IncludeDescendants ?? false,
                parameters.SearchMetadata ?? false, parameters.LifecycleStatus, parameters.ArchivedOnly ?? false);
            if (!query.IsValid())
                return Results.BadRequest(new ApiErrorResponse("InvalidMethodLibraryQuery", "方法筛选、排序或分页参数无效。"));
            var page = await methods.BrowseLibraryAsync(query, VerifiedPrincipal(context), ct);
            return Results.Ok(page with { CanArchive = MethodArchiveActor(context.User) is not null });
        })
            .WithName("BrowseMethodLibrary")
            .Produces<MethodLibraryPage>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest);

        group.MapPut("/{methodId:guid}/favorite", async (
            Guid methodId, SetMethodFavoriteRequest request, HttpContext context,
            [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            if (VerifiedPrincipal(context) is not { } owner)
                return Results.Json(new ApiErrorResponse("MethodFavoritesRequireVerifiedIdentity", "登录后才能使用个人收藏。"),
                    statusCode: StatusCodes.Status401Unauthorized);
            return await methods.SetFavoriteAsync(methodId, owner, request.IsFavorite, ct) ? Results.NoContent() : MethodNotFound();
        })
            .WithName("SetMethodFavorite")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
    }

    private static MethodVerifiedPrincipal? VerifiedPrincipal(HttpContext context)
    {
        var identity = context.User.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated);
        var subject = identity?.FindFirst(ClaimTypes.NameIdentifier);
        if (subject is null || string.IsNullOrWhiteSpace(subject.Value) || Encoding.UTF8.GetByteCount(subject.Value) > 512 ||
            string.IsNullOrWhiteSpace(subject.Issuer) || Encoding.UTF8.GetByteCount(subject.Issuer) > 512)
            return null;
        return new(subject.Issuer, subject.Value);
    }

    private sealed record LibrarySearchParameters(
        string? Query, bool? FolderOnly, bool? IncludeDescendants, bool? SearchMetadata, Guid? FolderId, string? MethodType, string? Status,
        bool? FavoritesOnly, string? Sort, bool? Descending, int? Page, int? PageSize, string? LifecycleStatus, bool? ArchivedOnly);

    private static void MapDraftOperations(RouteGroupBuilder group)
    {
        static IResult Outcome(bool ok) => ok ? Results.NoContent() :
            Results.Conflict(new ApiErrorResponse("MethodStateConflict", "方法状态或版本不匹配，请重新加载。"));

        group.MapPost("/{methodId:guid}/restore", async (Guid methodId, RestoreMethodRequest request,
            HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            MethodArchiveActor(context.User) is { } actor
                ? Outcome(await methods.RestoreAsync(methodId, request, actor, ct))
                : ArchivePermissionDenied(context.User)).WithName("RestoreMethod");
        group.MapDelete("/{methodId:guid}/unpublished", async (Guid methodId, long expectedLibraryVersion,
            HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            MethodArchiveActor(context.User) is not null
                ? Outcome(await methods.DeleteUnpublishedAsync(methodId, expectedLibraryVersion, ct))
                : ArchivePermissionDenied(context.User)).WithName("DeleteUnpublishedMethod");
        group.MapPost("/move", async (MoveMethodsRequest request, HttpContext context,
            [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Outcome(await methods.MoveManyAsync(request, AuthenticatedActor(context), ct))).WithName("MoveMethods");
        group.MapPost("/{methodId:guid}/draft/from-revision", async (Guid methodId, EditRevisionRequest request,
            HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Outcome(await methods.EditRevisionAsync(methodId, request, AuthenticatedActor(context), ct))).WithName("EditMethodRevision");
        group.MapPost("/{methodId:guid}/draft/discard", async (Guid methodId, DiscardDraftRequest request,
            HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            Outcome(await methods.DiscardDraftAsync(methodId, request, AuthenticatedActor(context), ct))).WithName("DiscardMethodDraft");
    }

    private static void MapArchive(RouteGroupBuilder group)
    {
        group.MapGet("/{methodId:guid}/archive-preview", async (
            Guid methodId, HttpContext context, [FromServices] IWavelengthScanMethods methods,
            [FromServices] IWorkflowRevisions workflows, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (MethodArchiveActor(context.User) is null)
                return ArchivePermissionDenied(context.User);
            var source = await methods.GetArchiveSourceAsync(methodId, ct);
            if (source.Value is not { } current)
                return LibraryError(source.Error!.Value);
            var references = await workflows.FindMethodReferencesAsync(methodId, current.PublishedMethodRevisionIds, ct);
            return Results.Ok(new MethodArchivePreview(current.MethodId, current.Name, current.Version, references));
        })
            .WithName("GetMethodArchivePreview")
            .Produces<MethodArchivePreview>()
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapDelete("/{methodId:guid}", async (
            Guid methodId, [FromBody] ArchiveMethodRequest request, HttpContext context,
            [FromServices] IWavelengthScanMethods methods, [FromServices] IWorkflowRevisions workflows, CancellationToken ct) =>
        {
            if (MethodArchiveActor(context.User) is not { } actor)
                return ArchivePermissionDenied(context.User);
            if (request.ExpectedMethodId != methodId || request.ExpectedVersion is not { DraftVersion: > 0 } expected ||
                request.ExpectedReferences is not { PublishedWorkflowRevisionIds: not null, Drafts: not null } reviewed)
                return Results.BadRequest(new ApiErrorResponse("InvalidMethodArchivePreview", "缺少此方法的有效归档预览。"));

            var source = await methods.GetArchiveSourceAsync(methodId, ct);
            if (source.Value is not { } current)
                return LibraryError(source.Error!.Value);
            if (current.Version != expected)
                return LibraryError(MethodLibraryError.MethodArchiveVersionChanged);

            // Reads are owned by Workflow. References known at submission must match the
            // reviewed set. There is no new-binding fence; existing and concurrent pins
            // remain valid because archiving never changes a published method revision.
            var references = await workflows.FindMethodReferencesAsync(methodId, current.PublishedMethodRevisionIds, ct);
            if (!SameReviewedSet(reviewed.PublishedWorkflowRevisionIds, references.PublishedWorkflowRevisionIds) ||
                !SameReviewedSet(reviewed.Drafts, references.Drafts))
                return Results.Conflict(new ApiErrorResponse("MethodArchiveReferencesChanged", "工作流引用已变更，请重新核对归档预览。"));

            return LibraryResult(await methods.ArchiveMethodAsync(methodId, expected, actor, ct));
        })
            .WithName("ArchiveMethod")
            .Produces<MethodArchiveReceipt>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
    }

    private static bool SameReviewedSet<T>(T[] reviewed, T[] current) =>
        reviewed.Length == current.Length && reviewed.ToHashSet().SetEquals(current);

    private static string? MethodArchiveActor(ClaimsPrincipal principal)
    {
        var administrator = MethodFolderAdministrator(principal);
        var actor = administrator?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(actor)) actor = administrator?.Name;
        return string.IsNullOrWhiteSpace(actor) ? null : actor;
    }

    private static IResult ArchivePermissionDenied(ClaimsPrincipal principal) =>
        principal.Identities.Any(identity => identity.IsAuthenticated)
            ? Results.Json(new ApiErrorResponse("MethodArchiveAdministratorRequired", "只有已识别的方法库管理员可以归档方法。"), statusCode: StatusCodes.Status403Forbidden)
            : Results.Json(new ApiErrorResponse("MethodArchiveAuthenticationRequired", "请先登录具有方法库管理权限的账号。"), statusCode: StatusCodes.Status401Unauthorized);

    public sealed record MethodArchivePreview(Guid MethodId, string Name, MethodArchiveVersion Version, WorkflowMethodReferences References);
    public sealed record ArchiveMethodRequest(
        [property: JsonRequired] Guid ExpectedMethodId,
        [property: JsonRequired] MethodArchiveVersion ExpectedVersion,
        [property: JsonRequired] WorkflowMethodReferences ExpectedReferences);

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
            VersionedLibraryResult(await methods.RenameFolderAsync(folderId, request, ct)))
            .WithName("RenameMethodFolder")
            .Produces<MethodFolderSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodLibraryVersionConflict>(StatusCodes.Status409Conflict);

        group.MapPut("/folders/{folderId:guid}/parent", async (Guid folderId, MoveMethodFolderRequest request, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            VersionedLibraryResult(await methods.MoveFolderAsync(folderId, request, ct)))
            .WithName("MoveMethodFolder")
            .Produces<MethodFolderSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodLibraryVersionConflict>(StatusCodes.Status409Conflict);

        group.MapGet("/folders/permissions", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new MethodFolderPermissions(MethodFolderAdministrator(context.User) is not null));
        })
            .WithName("GetMethodFolderPermissions")
            .Produces<MethodFolderPermissions>();

        group.MapGet("/folders/{folderId:guid}/deletion-preview", async (Guid folderId, HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return MethodFolderAdministrator(context.User) is not null
                ? LibraryResult(await methods.GetFolderDeleteImpactAsync(folderId, ct))
                : FolderPermissionDenied(context.User);
        })
            .WithName("GetMethodFolderDeleteImpact")
            .Produces<MethodFolderDeleteImpact>()
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapDelete("/folders/{folderId:guid}", async (Guid folderId, [FromBody] DeleteMethodFolderRequest request, HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
        {
            var actor = MethodFolderAdministrator(context.User);
            return actor is not null
                ? LibraryResult(await methods.DeleteFolderAsync(folderId, request, ct, actor.Name ?? actor.FindFirst(ClaimTypes.NameIdentifier)?.Value))
                : FolderPermissionDenied(context.User);
        })
            .WithName("DeleteMethodFolder")
            .Produces<MethodFolderDeleteImpact>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);

        group.MapPut("/{methodId:guid}/folder", async (Guid methodId, MoveMethodRequest request, HttpContext context, [FromServices] IWavelengthScanMethods methods, CancellationToken ct) =>
            VersionedLibraryResult(await methods.MoveMethodAsync(methodId, request, ct, AuthenticatedActor(context))))
            .WithName("MoveMethodToFolder")
            .Produces<WavelengthScanMethodSummary>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodLibraryVersionConflict>(StatusCodes.Status409Conflict);
    }

    private static void MapLifecycle(RouteGroupBuilder group)
    {
        group.MapPost("/{methodId:guid}/lifecycle", async (
            Guid methodId,
            MethodLifecycleTransitionRequest request,
            HttpContext context,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
        {
            var principal = VerifiedPrincipal(context);
            if (principal is null && HasAuthenticatedIdentity(context))
                return CommandIdentityRequired();

            var result = await methods.TransitionLifecycleAsync(
                methodId,
                request,
                ct,
                AuthenticatedActor(context),
                principal);

            if (result.NotFound)
                return MethodNotFound();
            if (result.Archived)
                return Results.Conflict(new ApiErrorResponse("MethodArchived", "已归档的方法不能执行生命周期操作。"));
            if (result.RequestConflict)
                return Results.Conflict(new MethodLifecycleConflict("MethodLifecycleRequestConflict", "此请求标识已用于不同的生命周期操作。"));
            if (result.VersionConflict && result.CurrentMethod is { } stale)
                return Results.Conflict(new MethodLifecycleConflict(
                    "MethodLifecycleVersionConflict",
                    "方法版本或草稿版本已变更，请刷新后重试。",
                    stale.MethodVersion,
                    stale.DraftVersion,
                    stale.LifecycleStatus,
                    stale));
            if (result.InvalidTransition && result.CurrentMethod is { } current)
                return Results.Conflict(new MethodLifecycleConflict(
                    "MethodLifecycleInvalidTransition",
                    "当前方法状态不支持此生命周期操作。",
                    current.MethodVersion,
                    current.DraftVersion,
                    current.LifecycleStatus,
                    current));
            if (result.Method is { } method && result.Event is { } auditEvent)
                return Results.Ok(new MethodLifecycleTransitionResponse(method, auditEvent));

            return Results.BadRequest(new MethodValidationError("InvalidMethodLifecycleTransition", result.Issues ?? []));
        })
            .WithName("TransitionMethodLifecycle")
            .Produces<MethodLifecycleTransitionResponse>()
            .Produces<MethodValidationError>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<MethodLifecycleConflict>(StatusCodes.Status409Conflict);

        group.MapGet("/{methodId:guid}/lifecycle-events", async (
            Guid methodId,
            [FromServices] IWavelengthScanMethods methods,
            CancellationToken ct) =>
            await methods.ListLifecycleEventsAsync(methodId, ct) is { } events
                ? Results.Ok(events)
                : MethodNotFound())
            .WithName("ListMethodLifecycleEvents")
            .Produces<IReadOnlyList<MethodLifecycleEvent>>()
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
    }

    private static ClaimsIdentity? MethodFolderAdministrator(ClaimsPrincipal principal) =>
        principal.Identities.FirstOrDefault(identity =>
            identity.IsAuthenticated && identity.HasClaim(identity.RoleClaimType, MethodFolderAdministratorRole));

    private static IResult FolderPermissionDenied(ClaimsPrincipal principal) =>
        principal.Identities.Any(identity => identity.IsAuthenticated)
            ? Results.Json(new ApiErrorResponse("MethodFolderAdministrationRequired", "只有方法库管理员可以删除文件夹。"), statusCode: StatusCodes.Status403Forbidden)
            : Results.Json(new ApiErrorResponse("MethodFolderAuthenticationRequired", "请先登录具有方法库管理权限的账号。"), statusCode: StatusCodes.Status401Unauthorized);

    private static IResult LibraryResult<T>(MethodLibraryResult<T> result) where T : class =>
        result.Value is { } value ? Results.Ok(value) : LibraryError(result.Error!.Value);

    private static IResult VersionedLibraryResult<T>(MethodLibraryResult<T> result) where T : class =>
        result.Current switch
        {
            MethodFolderSummary folder => Results.Conflict(new MethodLibraryVersionConflict(
                "MethodLibraryVersionConflict", LibraryChangedMessage, folder.LibraryVersion, CurrentFolder: folder)),
            WavelengthScanMethodSummary method => Results.Conflict(new MethodLibraryVersionConflict(
                "MethodLibraryVersionConflict", LibraryChangedMessage, method.LibraryVersion, CurrentMethod: method)),
            _ => result.Error is { } error ? LibraryError(error, versioned: true) : LibraryResult(result),
        };

    private const string LibraryChangedMessage = "库属性已更新，请核对当前版本后再确认。";

    private static IResult LibraryError(MethodLibraryError error, bool versioned = false)
    {
        var (status, message) = error switch
        {
            MethodLibraryError.InvalidLibraryVersion => (StatusCodes.Status400BadRequest, "方法库版本无效。"),
            MethodLibraryError.InvalidFolderName => (StatusCodes.Status400BadRequest, "文件夹名称无效。"),
            MethodLibraryError.FolderNotFound => (StatusCodes.Status404NotFound, "未找到指定文件夹。"),
            MethodLibraryError.DestinationFolderNotFound => (StatusCodes.Status404NotFound, "目标文件夹不存在。"),
            MethodLibraryError.FolderNameConflict => (StatusCodes.Status409Conflict, "目标位置已有同名文件夹。"),
            MethodLibraryError.InvalidFolderMove => (StatusCodes.Status409Conflict, "文件夹不能移动到自身或子目录。"),
            MethodLibraryError.MethodNotFound => (StatusCodes.Status404NotFound, "未找到指定方法。"),
            MethodLibraryError.MethodArchived => (StatusCodes.Status409Conflict, "此方法已归档。"),
            MethodLibraryError.MethodReadOnly => (StatusCodes.Status409Conflict, "受控方法不能归档。"),
            MethodLibraryError.MethodArchiveVersionChanged => (StatusCodes.Status409Conflict, "方法版本或目录已变更，请重新核对归档预览。"),
            MethodLibraryError.InvalidFolderDeletePreview => (StatusCodes.Status400BadRequest, "缺少有效的删除预览。"),
            MethodLibraryError.FolderDeleteImpactChanged => (StatusCodes.Status409Conflict, "文件夹内容已变更，请重新核对删除预览。"),
            MethodLibraryError.FolderUnchanged => (StatusCodes.Status409Conflict, "已在此文件夹。"),
            _ => throw new ArgumentOutOfRangeException(nameof(error)),
        };
        return versioned && status == StatusCodes.Status409Conflict
            ? Results.Conflict(new MethodLibraryVersionConflict(error.ToString(), message))
            : Results.Json(new ApiErrorResponse(error.ToString(), message), statusCode: status);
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

    public sealed record MethodLibraryVersionConflict(
        string Code,
        string Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        long? CurrentLibraryVersion = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        MethodFolderSummary? CurrentFolder = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        WavelengthScanMethodSummary? CurrentMethod = null);

    public sealed record MethodDraftConflict(
        string Code,
        long CurrentDraftVersion,
        WavelengthScanMethodDetail CurrentDraft);

    public sealed record MethodLifecycleConflict(
        string Code,
        string Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        int? CurrentMethodVersion = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        long? CurrentDraftVersion = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? CurrentLifecycleStatus = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        WavelengthScanMethodDetail? CurrentMethod = null);
}
