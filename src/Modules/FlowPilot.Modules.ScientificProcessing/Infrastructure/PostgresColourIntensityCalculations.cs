using System.Text.Json;
using Dapper;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class PostgresColourIntensityCalculations(string connectionString) : IColourIntensityCalculations
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ColourIntensityCalculation?> FindAsync(Guid calculationId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var document = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """
            SELECT document::text FROM scientific_processing.colour_intensity_calculations
            WHERE calculation_id = @CalculationId
            """, new { CalculationId = calculationId }, cancellationToken: ct));
        return document is null ? null : JsonSerializer.Deserialize<ColourIntensityCalculation>(document, JsonOptions);
    }

    public async Task ExecuteAsync(
        ColourIntensityInput input, IReadOnlyDictionary<double, double> absorbanceByWavelength, CancellationToken ct)
    {
        var value = input.AlgorithmVersion switch
        {
            WineColourIntensity.AlgorithmVersion => WineColourIntensity.CalculateV1(
                absorbanceByWavelength, input.PathLengthMm, input.WavelengthsNm),
            _ => throw new InvalidDataException("The published colour intensity algorithm version is unavailable."),
        };
        var calculation = new ColourIntensityCalculation(input, value);
        await using var connection = new NpgsqlConnection(connectionString);
        var inserted = await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO scientific_processing.colour_intensity_calculations (calculation_id, document)
            VALUES (@CalculationId, CAST(@Document AS jsonb))
            ON CONFLICT (calculation_id) DO NOTHING
            """,
            new { input.CalculationId, Document = JsonSerializer.Serialize(calculation, JsonOptions) },
            cancellationToken: ct));
        if (inserted == 0)
        {
            var existing = await FindAsync(input.CalculationId, ct);
            if (existing is null || !input.WavelengthsNm.SequenceEqual(existing.Input.WavelengthsNm) ||
                existing.Input != input with { WavelengthsNm = existing.Input.WavelengthsNm } || existing.Value != value)
            {
                throw new InvalidDataException("The calculation ID is already bound to a different input or result.");
            }
        }
    }
}
