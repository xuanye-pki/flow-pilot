using System.ComponentModel.DataAnnotations;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.Hubs;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

public static class AcquisitionEndpoints
{
    private const string RecoveryConfirmationRequiredMessage = "存在待人工核对确认的操作，请先前往「状态与恢复」完成确认。";
    private const string ServerGateClosedMessage = "服务端采集准入闸门未打开。";

    internal static IResult PersistenceNotConfiguredResult() =>
        Results.Problem(
            title: "Persistence not configured",
            detail: "PostgreSQL persistence is not configured for FlowPilot.Server.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    internal static ApiErrorResponse TargetChanged() =>
        new("CurrentInstrumentChanged", "The current instrument has changed or is disconnected. Verify the displayed instrument and submit a new scan.");

    private static ValueTask<object?> RequireServiceFilter<TService>(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
        where TService : class
    {
        if (context.HttpContext.RequestServices.GetService<TService>() is null)
        {
            return ValueTask.FromResult<object?>(PersistenceNotConfiguredResult());
        }

        return next(context);
    }

    public static void MapAcquisitionApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        var acquisitions = api.MapGroup("/acquisitions")
            .AddEndpointFilter(RequireServiceFilter<IMeasurementAcquisitionService>);

        acquisitions.MapPost(string.Empty, async (
            [FromBody] StartAcquisitionHttpRequest body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is { } workstation)
            {
                return await workstation.WithSelectionAsync<IResult>(selection =>
                    selection.ActiveInstrumentId is null || selection.ActiveInstrumentId != body.InstrumentId
                        ? Task.FromResult<IResult>(Results.Conflict(TargetChanged()))
                        : StartAcquisitionAsync(body, sp, ct), ct);
            }

            return await StartAcquisitionAsync(body, sp, ct);
        })
        .WithName("StartAcquisition")
        .Produces<AcquisitionRecord>(StatusCodes.Status202Accepted)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapPost("/{id:guid}/stop", async (
            Guid id,
            [FromBody] StopAcquisitionHttpRequest? body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var result = await service.StopAcquisitionAsync(id, body?.Reason, ct).ConfigureAwait(false);
            return result.Status switch
            {
                StopAcquisitionStatus.StopRequested => Results.Ok(new StopAcquisitionHttpResponse(
                    Status: result.Status.ToString(),
                    Detail: result.Detail,
                    Acquisition: result.Acquisition)),
                StopAcquisitionStatus.NotFound => Results.NotFound(new ApiErrorResponse("NotFound", result.Detail ?? "Acquisition not found.")),
                _ => Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.Detail ?? "Unable to stop acquisition.")),
            };
        })
        .WithName("StopAcquisition")
        .Produces<StopAcquisitionHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/method-check", CheckMethodRevisionAsync)
        .WithName("CheckMethodRevisionForAcquisition")
        .WithTags("FlowPilot.Server")
        .Produces<AcquisitionMethodCheckHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet(string.Empty, async (
            int? limit,
            int? offset,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var list = await service.ListAcquisitionsAsync(limit ?? 50, offset ?? 0, ct).ConfigureAwait(false);
            return Results.Ok(list);
        })
        .WithName("ListAcquisitions")
        .Produces<AcquisitionListResult>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/by-idempotency-key", async (
            string? idempotencyKey,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "InvalidIdempotencyKey",
                    "IdempotencyKey query parameter is required."));
            }

            var normalizedKey = idempotencyKey.Trim();
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var acq = await service.GetAcquisitionByIdempotencyKeyAsync(normalizedKey, ct).ConfigureAwait(false);
            return acq is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"No acquisition found for idempotency key '{normalizedKey}'."))
                : Results.Ok(acq);
        })
        .WithName("GetAcquisitionByIdempotencyKey")
        .Produces<AcquisitionRecord>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var acq = await service.GetAcquisitionAsync(id, ct).ConfigureAwait(false);
            return acq is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."))
                : Results.Ok(acq);
        })
        .WithName("GetAcquisition")
        .Produces<AcquisitionRecord>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}/spectrum", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var spectrum = await service.GetSpectrumAsync(id, ct).ConfigureAwait(false);
            if (spectrum is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."));
            }

            var jsonPoints = new SpectrumPointJsonDto[spectrum.Points.Count];
            for (var i = 0; i < spectrum.Points.Count; i++)
            {
                var pt = spectrum.Points[i];
                jsonPoints[i] = new SpectrumPointJsonDto(
                    pt.WavelengthNm,
                    double.IsFinite(pt.SignalValue) ? pt.SignalValue : null);
            }

            return Results.Ok(new AcquisitionSpectrumHttpResponse(
                spectrum.AcquisitionId,
                spectrum.ArtifactId,
                spectrum.IsPartial,
                spectrum.PointCount,
                spectrum.XUnit,
                spectrum.YUnit,
                jsonPoints));
        })
        .WithName("GetAcquisitionSpectrum")
        .Produces<AcquisitionSpectrumHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}/sp", DownloadArtifactAsync)
            .WithName("DownloadAcquisitionArtifact")
            .WithTags("AcquisitionEndpoints")
            .Produces<byte[]>(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}/artifact-info", GetArtifactInfoAsync)
            .WithName("GetAcquisitionArtifactInfo")
            .WithTags("FlowPilot.Server")
            .Produces<ArtifactInfoHttpResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapSystemApi();
    }

    private static async Task<IResult> StartAcquisitionAsync(
        StartAcquisitionHttpRequest body, IServiceProvider sp, CancellationToken ct)
    {
        var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
        var normalizedIdempotencyKey = string.IsNullOrWhiteSpace(body.IdempotencyKey)
            ? null
            : body.IdempotencyKey.Trim();

        var existingByKey = normalizedIdempotencyKey is not null
            ? await service.GetAcquisitionByIdempotencyKeyAsync(normalizedIdempotencyKey, ct).ConfigureAwait(false)
            : null;

        if (existingByKey is null &&
            body.MethodRevisionId is { } methodRevisionId &&
            methodRevisionId != Guid.Empty)
        {
            var methods = sp.GetService<IMethodQueries>();
            var capabilities = sp.GetService<IMethodCapabilities>();
            var validator = sp.GetService<IMethodValidation>();
            var compatibility = sp.GetService<IMethodAcquisitionCompatibility>();
            if (methods is not null && capabilities is not null && validator is not null && compatibility is not null)
            {
                var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
                if (revision is not null)
                {
                    var check = await EvaluateMethodRevisionCheckAsync(
                        revision,
                        body.InstrumentId,
                        methods,
                        capabilities,
                        validator,
                        compatibility,
                        sp,
                        ct).ConfigureAwait(false);
                    if (!check.IsCompatible)
                    {
                        var multiSampleIssue = check.CompatibilityIssues.FirstOrDefault(
                            i => i.Code == MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode);
                        var onlyMultiSample = multiSampleIssue is not null &&
                            check.CompatibilityIssues.All(i => i.Code == MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode);
                        var errorCode = onlyMultiSample
                            ? MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode
                            : "MethodIncompatible";
                        var reason = (onlyMultiSample
                            ? multiSampleIssue!.Message
                            : check.CompatibilityIssues.FirstOrDefault()?.Message)
                            ?? "所选方法修订与当前仪器或配置不兼容。";
                        return Results.BadRequest(new ApiErrorResponse(errorCode, reason));
                    }

                    // The process gate can close before the DeviceHost and persisted instrument checks reflect it.
                    if (sp.GetService<RuntimeGateState>()?.GetSnapshot() is { CanAcceptNewWork: false } processGate)
                    {
                        var reason = processGate.CommunicationGateReason ?? (processGate.RequiresOperatorConfirmation
                            ? RecoveryConfirmationRequiredMessage
                            : ServerGateClosedMessage);
                        return Results.Conflict(new ApiErrorResponse(nameof(StartAcquisitionStatus.GateClosed), reason));
                    }
                }
            }
        }

        var result = await service.StartAcquisitionAsync(
            new StartAcquisitionRequest(
                IdempotencyKey: normalizedIdempotencyKey ?? Guid.NewGuid().ToString("N"),
                InstrumentId: body.InstrumentId,
                StartWavelengthNm: body.StartWavelengthNm,
                EndWavelengthNm: body.EndWavelengthNm,
                IntervalNm: body.IntervalNm,
                ScanSpeedCode: body.ScanSpeedCode ?? 7u,
                SampleLabel: body.SampleLabel,
                MethodRevisionId: body.MethodRevisionId),
            ct).ConfigureAwait(false);

        return result.Status switch
        {
            StartAcquisitionStatus.Accepted or StartAcquisitionStatus.IdempotentReplay =>
                Results.Accepted($"/api/acquisitions/{result.Acquisition!.AcquisitionId:D}", result.Acquisition),
            StartAcquisitionStatus.InvalidParameters or StartAcquisitionStatus.MethodRevisionNotPublished =>
                Results.BadRequest(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Invalid scan parameters.")),
            StartAcquisitionStatus.MethodRevisionNotFound =>
                Results.NotFound(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Method revision not found.")),
            _ =>
                Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Acquisition rejected.")),
        };
    }

    private static async Task<IResult> CheckMethodRevisionAsync(
        [Required] Guid methodRevisionId,
        string? instrumentId,
        IServiceProvider sp,
        CancellationToken ct)
    {
        var methods = sp.GetService<IMethodQueries>();
        var capabilities = sp.GetService<IMethodCapabilities>();
        var validator = sp.GetService<IMethodValidation>();
        var compatibility = sp.GetService<IMethodAcquisitionCompatibility>();
        if (methods is null || capabilities is null || validator is null || compatibility is null)
        {
            return PersistenceNotConfiguredResult();
        }

        if (methodRevisionId == Guid.Empty)
        {
            return Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));
        }

        var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
        if (revision is null)
        {
            var draft = await methods.GetMethodAsync(methodRevisionId, ct).ConfigureAwait(false);
            return draft is not null
                ? Results.BadRequest(new ApiErrorResponse("MethodRevisionNotPublished", "指定标识对应尚未发布的方法草稿，仅已发布修订可用于独立测量核对。"))
                : Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));
        }

        var response = await EvaluateMethodRevisionCheckAsync(
            revision, instrumentId, methods, capabilities, validator, compatibility, sp, ct).ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> DownloadArtifactAsync(Guid id, HttpContext httpContext, IServiceProvider sp, CancellationToken ct)
    {
        var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
        var download = await service.GetArtifactDownloadAsync(id, ct).ConfigureAwait(false);
        if (download is null)
        {
            return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact for acquisition '{id:D}' is not available."));
        }

        httpContext.Response.Headers["X-Content-Sha256"] = download.ContentSha256;
        return Results.File(download.Content, "application/octet-stream", download.FileName);
    }

    private static async Task<IResult> GetArtifactInfoAsync(Guid id, IServiceProvider sp, CancellationToken ct)
    {
        var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
        var storage = sp.GetService<IManagedSpectrumStorage>();
        if (storage is null)
        {
            return PersistenceNotConfiguredResult();
        }

        var acq = await service.GetAcquisitionAsync(id, ct).ConfigureAwait(false);
        if (acq?.ArtifactId is null)
        {
            return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact for acquisition '{id:D}' is not available."));
        }

        var artifact = await storage.GetArtifactAsync(acq.ArtifactId.Value, ct).ConfigureAwait(false);
        if (artifact is null)
        {
            return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact '{acq.ArtifactId.Value:D}' not found."));
        }

        return Results.Ok(new ArtifactInfoHttpResponse(
            ArtifactId: artifact.ArtifactId,
            FormatId: artifact.FormatId,
            ContentSha256: artifact.ContentSha256,
            ByteLength: artifact.ByteLength,
            IsPartial: artifact.IsPartial,
            PointCount: artifact.PointCount,
            FileName: $"{artifact.ArtifactId:D}.sp",
            DownloadUrl: $"/api/acquisitions/{id:D}/sp",
            CreatedAtUtc: artifact.CreatedAtUtc));
    }

    private static async Task<AcquisitionMethodCheckHttpResponse> EvaluateMethodRevisionCheckAsync(
        WavelengthScanMethodRevision revision,
        string? requestedInstrumentId,
        IMethodQueries methods,
        IMethodCapabilities methodCapabilities,
        IMethodValidation validator,
        IMethodAcquisitionCompatibility compatibility,
        IServiceProvider sp,
        CancellationToken ct)
    {
        var workstation = sp.GetService<IWorkstationInstrumentService>();
        var options = sp.GetService<InstrumentsPersistenceOptions>();
        var registrationService = sp.GetService<IInstrumentRegistrationService>();
        var runtimeService = sp.GetService<IInstrumentRuntimeService>();
        var deviceHostGateway = sp.GetService<IDeviceHostGateway>();
        var processGate = sp.GetService<RuntimeGateState>();
        var scientificDataPort = sp.GetService<IAcquisitionScientificDataPort>();

        var targetInstrumentId = !string.IsNullOrWhiteSpace(requestedInstrumentId)
            ? requestedInstrumentId.Trim()
            : workstation is not null
                ? workstation.Selection.ActiveInstrumentId ?? string.Empty
                : options?.DefaultInstrumentId ?? "inst-phoenix-1";

        RegisteredInstrument? registered = null;
        if (registrationService is not null && targetInstrumentId.Length > 0)
        {
            registered = await registrationService.FindAsync(targetInstrumentId, ct).ConfigureAwait(false);
        }

        InstrumentRuntimeSnapshot? runtime = null;
        if (runtimeService is not null && targetInstrumentId.Length > 0)
        {
            runtime = await runtimeService.GetRuntimeAsync(targetInstrumentId, ct).ConfigureAwait(false);
        }

        var hostSession = deviceHostGateway?.GetSessionSnapshot();
        var procGate = processGate?.GetSnapshot();
        var publicationReadiness = scientificDataPort is null
            ? new ArtifactPublicationReadiness(IsReady: true)
            : await scientificDataPort.GetArtifactPublicationReadinessAsync(ct).ConfigureAwait(false);

        var capabilities = methodCapabilities.GetLambda35PeakCapabilities();
        var compatibilityIssues = new List<MethodCompatibilityIssueHttpDto>();
        var blockingReasons = new List<MethodCompatibilityIssueHttpDto>();

        // Standalone admission uses current library eligibility. Immutable revisions still resolve for pinned workflows.
        if (await methods.IsMethodArchivedAsync(revision.MethodId, ct).ConfigureAwait(false))
        {
            compatibilityIssues.Add(new("MethodArchived", "该方法已归档。可查看固定修订；开始新扫描前请选择其他方法。"));
        }

        if (string.IsNullOrEmpty(targetInstrumentId) || registered is null || registered.ArchivedAtUtc is not null)
        {
            compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                "InstrumentNotSelected",
                "尚未选定或登记可用的目标仪器，请先在仪器管理中选定仪器。"));
        }
        else
        {
            if (!registered.IsEnabled)
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentDisabled",
                    $"目标仪器「{registered.DisplayName ?? registered.InstrumentId}」当前已停用。"));
            }

            if (string.IsNullOrWhiteSpace(registered.SerialNumber) || string.IsNullOrWhiteSpace(registered.ProtocolModel))
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentIdentityUnverified",
                    "目标仪器尚未完成型号与序列号连接核验，请先在仪器管理中测试连接。"));
            }
            else if (!InstrumentModelCatalog.IsLambda35Compatible(registered, hostSession, targetInstrumentId, capabilities.TargetModel, out var incompatibleModel))
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentModelIncompatible",
                    $"目标仪器型号（{incompatibleModel}）与方法目标机型（{capabilities.TargetModel}）不兼容。"));
            }
        }

        foreach (var issue in compatibility.EvaluateConfigurationCompatibility(revision, capabilities, validator))
        {
            compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(issue.Code, issue.Message, issue.Field));
        }

        if (workstation is not null &&
            (string.IsNullOrEmpty(targetInstrumentId) || workstation.Selection.ActiveInstrumentId != targetInstrumentId))
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "InstrumentNotSelected",
                "请先在仪器管理中选中并连接目标仪器。"));
        }

        if (!publicationReadiness.IsReady)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "StoragePublicationBlocked",
                publicationReadiness.Reason ?? "正式数据存储发布条件未就绪。"));
        }

        if (hostSession is null || !hostSession.ControlStreamConnected || !hostSession.SpectrumStreamConnected)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "DeviceHostDisconnected",
                "DeviceHost 通信未连接，当前无法开始扫描。"));
        }
        else
        {
            if ((workstation is not null || !string.IsNullOrEmpty(hostSession.SelectedInstrumentId)) &&
                targetInstrumentId.Length > 0 &&
                hostSession.SelectedInstrumentId != targetInstrumentId)
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentTargetMismatch",
                    "DeviceHost 当前连接的仪器与目标仪器不一致。"));
            }

            if (hostSession.InstrumentLinkState != InstrumentLinkState.Connected)
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentNotConnected",
                    $"仪器链路状态为 {HostStatusCodeFormatter.ToWireCode(hostSession.InstrumentLinkState)}，尚未就绪。"));
            }

            if (!string.Equals(hostSession.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentNotIdle",
                    $"仪器当前状态为 {hostSession.InstrumentState}，需处于 Idle 状态才可开始扫描。"));
            }

            if (!hostSession.CanExecuteNewScan && hostSession.BlockingReasons is { Count: > 0 })
            {
                foreach (var reason in hostSession.BlockingReasons)
                {
                    var code = HostStatusCodeFormatter.ToWireCode(reason.Code);
                    if (!blockingReasons.Any(b => string.Equals(b.Code, code, StringComparison.Ordinal)))
                    {
                        blockingReasons.Add(new MethodCompatibilityIssueHttpDto(code, reason.Summary));
                    }
                }
            }
        }

        if (runtime?.RequiresOperatorConfirmation == true ||
            procGate?.RequiresOperatorConfirmation == true ||
            runtime?.HasUnknownOperation == true)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "RecoveryConfirmationRequired",
                RecoveryConfirmationRequiredMessage));
        }

        if (runtime is null || !runtime.CanAcceptNewWork || procGate is { CanAcceptNewWork: false })
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "ServerGateClosed",
                runtime?.GateReason ?? procGate?.CommunicationGateReason ?? ServerGateClosedMessage));
        }

        var targetVerified = workstation is null ||
            (targetInstrumentId.Length > 0 && hostSession?.SelectedInstrumentId == targetInstrumentId);
        var serverPermitOpen = targetVerified && publicationReadiness.IsReady &&
            (procGate?.CanAcceptNewWork ?? true) &&
            (hostSession?.CanAcceptNewOrdinaryWork ?? false) &&
            (runtime?.CanAcceptNewWork ?? false);
        var hostCanExecute = targetVerified &&
            hostSession is { ControlStreamConnected: true, SpectrumStreamConnected: true, CanExecuteNewScan: true };
        var isCompatible = compatibilityIssues.Count == 0;
        var canStart = isCompatible && blockingReasons.Count == 0 && serverPermitOpen && hostCanExecute;

        var targetDto = new MethodCheckTargetInstrumentHttpDto(
            InstrumentId: targetInstrumentId.Length > 0 ? targetInstrumentId : null,
            DisplayName: registered?.DisplayName,
            Model: registered?.Model ?? capabilities.TargetModel,
            ProtocolModel: registered?.ProtocolModel,
            SerialNumber: registered?.SerialNumber,
            IsEnabled: registered?.IsEnabled ?? false,
            IsVerified: registered?.VerifiedAtUtc is not null,
            InstrumentLinkState: hostSession is not null
                ? HostStatusCodeFormatter.ToWireCode(hostSession.InstrumentLinkState)
                : "NOT_SELECTED",
            InstrumentState: hostSession?.InstrumentState ?? "Unknown",
            CanAcceptNewWork: serverPermitOpen && hostCanExecute);

        return new AcquisitionMethodCheckHttpResponse(
            IsCompatible: isCompatible,
            CanStartAcquisition: canStart,
            TargetInstrument: targetDto,
            Revision: revision,
            CompatibilityIssues: compatibilityIssues,
            ReadinessBlockingReasons: blockingReasons);
    }
}
