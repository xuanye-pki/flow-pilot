using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Server.Endpoints;

public static class InstrumentEndpoints
{
    public static IEndpointRouteBuilder MapInstrumentApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/instruments");
        group.MapGet("", async (IInstrumentRegistrationService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)));
        group.MapPost("", async (RegisterInstrument request, IInstrumentRegistrationService service, CancellationToken ct) =>
            ToResponse(await service.RegisterAsync(request, ct), created: true));
        group.MapPut("/{instrumentId}", async (string instrumentId, UpdateInstrument request,
            IInstrumentRegistrationService service, IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.UpdateRegistrationAsync(instrumentId, request, ct)
                : await service.UpdateAsync(instrumentId, request, ct)));
        group.MapGet("/{instrumentId}", async (string instrumentId, IInstrumentRegistrationService service, CancellationToken ct) =>
            await service.FindAsync(instrumentId, ct) is { } instrument ? Results.Ok(instrument) : Results.NotFound());
        group.MapPut("/selection", (SelectInstrumentHttpRequest request, IServiceProvider sp, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(request.InstrumentId)
                ? Task.FromResult<IResult>(Results.BadRequest(new { code = "InstrumentRequired", message = "Select an instrument." }))
                : SelectAsync(request.InstrumentId, sp, ct));
        group.MapDelete("/selection", (IServiceProvider sp, CancellationToken ct) => SelectAsync(null, sp, ct));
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

        var error = new { result.Code, result.Message };
        return result.Code switch
        {
            "InstrumentNotFound" => Results.NotFound(error),
            "InstrumentAlreadyRegistered" or "DisconnectInstrumentFirst" => Results.Conflict(error),
            _ => Results.BadRequest(error),
        };
    }

    private sealed record SelectInstrumentHttpRequest(string? InstrumentId);
}
