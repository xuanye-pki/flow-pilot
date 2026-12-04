using System.Text.Json;
using Dapper;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Npgsql;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class PostgresColourIntensityCalculations(string connectionString) : IColourIntensityCalculations
{
    private const string AlgorithmVersion = "wine-colour-intensity/v1";
    private const double ReferencePathLengthMm = 10;
    private static readonly int[] RequiredWavelengthsNm = [420, 520, 620];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ColourIntensityCalculation?> GetAsync(Guid calculationId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var data = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT calculation::text FROM workflow_colour_calculations WHERE calculation_id = @CalculationId;
            """, new { CalculationId = calculationId }, cancellationToken: ct));
        return Decode(data);
    }

    public async Task<ColourIntensityCalculation?> FindAsync(Guid runId, string calculationNodeId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await FindAsync(connection, runId, calculationNodeId, null, ct);
    }

    public async Task<ColourIntensityCalculation> CalculateAsync(ColourIntensityInput input, IReadOnlyList<double> wavelengthsNm,
        IReadOnlyList<double> absorbance, CancellationToken ct = default)
    {
        var readings = CalculateReadings(input, wavelengthsNm, absorbance);
        var value = readings.Sum(reading => reading.NormalizedAbsorbance);
        if (!double.IsFinite(value))
        {
            throw new InvalidDataException("色强超过可表示的数值范围。");
        }

        var calculation = new ColourIntensityCalculation(Guid.NewGuid(), input, AlgorithmVersion, ReferencePathLengthMm, readings, value);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction,
            cancellationToken: ct));
        var inserted = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO workflow_colour_calculations (calculation_id, run_id, calculation_node_id, calculation)
            VALUES (@CalculationId, @RunId, @CalculationNodeId, CAST(@Calculation AS jsonb))
            ON CONFLICT (run_id, calculation_node_id) DO NOTHING;
            """, new
        {
            calculation.CalculationId,
            input.RunId,
            input.CalculationNodeId,
            Calculation = JsonSerializer.Serialize(calculation, JsonOptions),
        }, transaction, cancellationToken: ct));
        if (inserted == 0)
        {
            calculation = await FindAsync(connection, input.RunId, input.CalculationNodeId, transaction, ct)
                ?? throw new InvalidDataException("已计算的色强记录无法读取。");
            if (calculation.Input != input)
            {
                throw new InvalidDataException("已计算的色强记录与当前节点的冻结输入不一致。");
            }
        }

        await transaction.CommitAsync(ct);
        return calculation;
    }

    private static ColourIntensityReading[] CalculateReadings(ColourIntensityInput input, IReadOnlyList<double> wavelengthsNm,
        IReadOnlyList<double> absorbance)
    {
        if (!double.IsFinite(input.PathLengthMm) || input.PathLengthMm <= 0)
        {
            throw new InvalidDataException("色强计算需要有效的实际光程。");
        }

        if (wavelengthsNm.Count != input.PointCount || wavelengthsNm.Count != absorbance.Count)
        {
            throw new InvalidDataException("原谱实际点数与登记的点数不一致。");
        }

        var readings = new List<ColourIntensityReading>(RequiredWavelengthsNm.Length);
        foreach (var wavelength in RequiredWavelengthsNm)
        {
            ColourIntensityReading? reading = null;
            for (var index = 0; index < wavelengthsNm.Count; index++)
            {
                if (wavelengthsNm[index] != wavelength)
                {
                    continue;
                }

                var raw = absorbance[index];
                var normalized = raw * (ReferencePathLengthMm / input.PathLengthMm);
                if (reading is not null || !double.IsFinite(raw) || !double.IsFinite(normalized))
                {
                    throw new InvalidDataException($"正式原谱在 {wavelength} nm 处没有唯一的有效吸光度。");
                }
                reading = new(wavelength, raw, normalized);
            }

            readings.Add(reading ?? throw new InvalidDataException($"正式原谱缺少 {wavelength} nm 处的有效吸光度。"));
        }

        return readings.ToArray();
    }

    private static async Task<ColourIntensityCalculation?> FindAsync(NpgsqlConnection connection, Guid runId, string calculationNodeId,
        NpgsqlTransaction? transaction, CancellationToken ct)
    {
        var data = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT calculation::text FROM workflow_colour_calculations
            WHERE run_id = @RunId AND calculation_node_id = @CalculationNodeId;
            """, new { RunId = runId, CalculationNodeId = calculationNodeId }, transaction, cancellationToken: ct));
        return Decode(data);
    }

    private static ColourIntensityCalculation? Decode(string? data) =>
        data is null ? null : JsonSerializer.Deserialize<ColourIntensityCalculation>(data, JsonOptions);
}
