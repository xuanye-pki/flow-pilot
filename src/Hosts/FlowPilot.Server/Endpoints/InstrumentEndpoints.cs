using FlowPilot.Modules.Instruments.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

public static class InstrumentEndpoints
{
    public static IEndpointRouteBuilder MapInstrumentApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/instruments");
        group.MapGet("", async ([FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)))
            .WithName("ListInstruments")
            .Produces<IReadOnlyList<RegisteredInstrument>>(StatusCodes.Status200OK);
        group.MapPost("", async (RegisterInstrument request, [FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            ToResponse(await service.RegisterAsync(request, ct), created: true))
            .WithName("RegisterInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status201Created)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPut("/{instrumentId}", async (string instrumentId, UpdateInstrument request,
            [FromServices] IInstrumentRegistrationService service, IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.UpdateRegistrationAsync(instrumentId, request, ct)
                : await service.UpdateAsync(instrumentId, request, ct)))
            .WithName("UpdateInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{instrumentId}", async (string instrumentId, [FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            await service.FindAsync(instrumentId, ct) is { } instrument ? Results.Ok(instrument) : Results.NotFound())
            .WithName("GetInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        group.MapPut("/selection", (SelectInstrumentHttpRequest request, IServiceProvider sp, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(request.InstrumentId)
                ? Task.FromResult<IResult>(Results.BadRequest(new AcquisitionEndpoints.ApiErrorResponse("InstrumentRequired", "Select an instrument.")))
                : SelectAsync(request.InstrumentId, sp, ct))
            .WithName("SelectInstrument")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        group.MapDelete("/selection", (IServiceProvider sp, CancellationToken ct) => SelectAsync(null, sp, ct))
            .WithName("ClearInstrumentSelection")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        return app;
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

        var error = new AcquisitionEndpoints.ApiErrorResponse(
            result.Code ?? "InstrumentError",
            result.Message ?? "Instrument operation failed.");
        return result.Code switch
        {
            "InstrumentNotFound" => Results.NotFound(error),
            "InstrumentAlreadyRegistered" or "DisconnectInstrumentFirst" => Results.Conflict(error),
            _ => Results.BadRequest(error),
        };
    }

    private sealed record SelectInstrumentHttpRequest(string? InstrumentId = null);
}
