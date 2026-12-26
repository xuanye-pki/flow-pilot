using System.Text;
using System.Text.Json;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FlowPilot.Server.Endpoints;

public static class InstrumentEndpoints
{
    private static readonly JsonSerializerOptions DefaultAutoZeroJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapInstrumentApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/instruments");
        group.MapGet("", async ([FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)))
            .WithName("ListInstruments")
            .Produces<IReadOnlyList<RegisteredInstrument>>(StatusCodes.Status200OK);
        group.MapPost("", async (RegisterInstrument request, [FromServices] IInstrumentRegistrationService service,
            IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.RegisterAsync(request, ct)
                : await service.RegisterAsync(request, ct), created: true))
            .WithName("RegisterInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPut("/{instrumentId}", async (string instrumentId, UpdateInstrument request,
            [FromServices] IInstrumentRegistrationService service, IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.UpdateRegistrationAsync(instrumentId, request, ct)
                : await service.UpdateAsync(instrumentId, request, ct)))
            .WithName("UpdateInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{instrumentId}", async (string instrumentId, [FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            await service.FindAsync(instrumentId, ct) is { ArchivedAtUtc: null } instrument
                ? Results.Ok(instrument) : Results.NotFound())
            .WithName("GetInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        group.MapPut("/selection", (SelectInstrumentHttpRequest request, IServiceProvider sp, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(request.InstrumentId)
                ? Task.FromResult<IResult>(Results.BadRequest(new ApiErrorResponse("InstrumentRequired", "Select an instrument.")))
                : SelectAsync(request.InstrumentId, sp, ct))
            .WithName("SelectInstrument")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        group.MapDelete("/selection", (IServiceProvider sp, CancellationToken ct) => SelectAsync(null, sp, ct))
            .WithName("ClearInstrumentSelection")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        group.MapPost("/test-connection", TestConnectionAsync)
            .WithName("TestInstrumentConnection")
            .Produces<InstrumentConnectionVerification>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPost("/autozero", AutoZeroAsync)
            .WithName("AutoZeroInstrument")
            .Accepts<AutoZeroInstrumentHttpRequest>(isOptional: true, "application/json")
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status200OK)
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status202Accepted)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status409Conflict);
        group.MapPut("/{instrumentId}/default", async (string instrumentId, IServiceProvider sp, CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
            {
                return Results.NotFound();
            }
            var result = await workstation.SetDefaultAsync(instrumentId, ct);
            return result.Code is null ? Results.Ok(workstation.Selection) : ToError(result.Code, result.Message);
        })
            .WithName("SetDefaultInstrument")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapDelete("/{instrumentId}", async (string instrumentId, IServiceProvider sp, CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
            {
                return Results.NotFound();
            }
            var result = await workstation.ArchiveRegistrationAsync(instrumentId, ct);
            return result.Code is null ? Results.NoContent() : ToError(result.Code, result.Message);
        })
            .WithName("ArchiveInstrument")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict);
        return app;
    }

    private static async Task<IResult> TestConnectionAsync(
        InstrumentConnectionTest request, IServiceProvider sp, CancellationToken ct)
    {
        if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
        {
            return Results.NotFound();
        }
        var result = await workstation.TestConnectionAsync(request, ct);
        return result.Verification is { } verification
            ? Results.Ok(verification) : ToError(result.Code, result.Message);
    }

    private static async Task<IResult> SelectAsync(string? instrumentId, IServiceProvider sp, CancellationToken ct)
    {
        var workstation = sp.GetService<IWorkstationInstrumentService>();
        if (workstation is null)
        {
            return Results.NotFound();
        }

        var result = await workstation.SelectAsync(instrumentId, ct);
        return result.Code is null ? Results.Ok(workstation.Selection) : Results.Conflict(result);
    }

    private static IResult ToResponse(InstrumentRegistrationResult result, bool created = false)
    {
        if (result.Instrument is { } instrument)
        {
            return created
                ? Results.Created($"/api/instruments/{instrument.InstrumentId}", instrument)
                : Results.Ok(instrument);
        }

        return ToError(result.Code, result.Message);
    }

    private static IResult ToError(string? code, string? message)
    {
        var error = new ApiErrorResponse(code ?? "InstrumentError",
            message ?? "Instrument operation failed.");
        return code switch
        {
            "InstrumentNotFound" => Results.NotFound(error),
            "InstrumentAlreadyRegistered" or "DisconnectInstrumentFirst" or "InstrumentRecoveryPending" or
                "InstrumentConnectionFailed" or "InstrumentIdentityMismatch" or "InstrumentVerificationExpired" or
                "InstrumentReleaseBlocked" => Results.Conflict(error),
            _ => Results.BadRequest(error),
        };
    }

    private static async Task<IResult> AutoZeroAsync(
        HttpContext httpContext,
        [FromServices] IInstrumentAutoZeroService autoZeroService,
        IServiceProvider sp,
        CancellationToken ct)
    {
        AutoZeroInstrumentHttpRequest? body = null;
        var canHaveBody = httpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? (httpContext.Request.ContentLength is > 0 || httpContext.Request.Headers.TransferEncoding.Count > 0);
        if (canHaveBody)
        {
            try
            {
                using var reader = new StreamReader(
                    httpContext.Request.Body,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true,
                    leaveOpen: true);
                var rawBody = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(rawBody))
                {
                    var jsonOptions = httpContext.RequestServices.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
                        ?? DefaultAutoZeroJsonOptions;
                    body = JsonSerializer.Deserialize<AutoZeroInstrumentHttpRequest>(rawBody, jsonOptions);
                }
            }
            catch (JsonException)
            {
                return Results.BadRequest(new ApiErrorResponse("InvalidRequest", "Invalid JSON payload."));
            }
        }

        if (!AutoZeroModeParser.TryParse(body?.Mode, out var mode))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "InvalidAutoZeroMode",
                "AutoZero mode must be 'Sample', 'Percent100', or 'Percent0'."));
        }

        var workstation = sp.GetService<IWorkstationInstrumentService>();
        return workstation is not null
            ? await workstation.WithSelectionAsync(
                selection => ExecuteAutoZeroAsync(body, mode, autoZeroService, sp, useManagedSelection: true, selection.ActiveInstrumentId, ct),
                ct)
            : await ExecuteAutoZeroAsync(body, mode, autoZeroService, sp, useManagedSelection: false, activeSelectionInstrumentId: null, ct);
    }

    private static async Task<IResult> ExecuteAutoZeroAsync(
        AutoZeroInstrumentHttpRequest? body,
        DeviceAutoZeroMode mode,
        IInstrumentAutoZeroService autoZeroService,
        IServiceProvider sp,
        bool useManagedSelection,
        string? activeSelectionInstrumentId,
        CancellationToken ct)
    {
        var idempotencyKey = !string.IsNullOrWhiteSpace(body?.IdempotencyKey)
            ? body.IdempotencyKey
            : body?.RequestId;
        var processGate = sp.GetService<RuntimeGateState>()?.GetSnapshot();
        var result = await autoZeroService.ExecuteAsync(
            new AutoZeroExecutionRequest(
                InstrumentId: body?.InstrumentId,
                Mode: mode,
                IdempotencyKey: idempotencyKey,
                UseManagedSelection: useManagedSelection,
                ActiveSelectionInstrumentId: activeSelectionInstrumentId,
                ProcessGateOpen: processGate?.CanAcceptNewWork ?? true,
                ProcessGateReason: processGate?.CommunicationGateReason,
                ComputeDigest: static (instrumentId, modeName) =>
                    SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", instrumentId, modeName)),
            ct).ConfigureAwait(false);

        var response = new AutoZeroInstrumentHttpResponse(
            result.OperationId,
            result.DeviceCommandId,
            result.Mode,
            result.Status,
            result.ExecutionState,
            result.Detail);
        return result.Outcome switch
        {
            AutoZeroExecutionOutcome.Completed => Results.Ok(response),
            AutoZeroExecutionOutcome.Accepted => Results.Accepted(value: response),
            _ => Results.Conflict(response),
        };
    }
}
