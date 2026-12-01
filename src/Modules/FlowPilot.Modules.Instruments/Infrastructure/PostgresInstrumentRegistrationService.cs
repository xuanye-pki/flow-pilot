using Dapper;
using FlowPilot.Modules.Instruments.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed class PostgresInstrumentRegistrationService(
    InstrumentsPersistenceOptions options) : IInstrumentRegistrationService
{
    private const string Columns = """
        instrument_id AS InstrumentId, display_name AS DisplayName, model AS Model,
        serial_number AS SerialNumber, host AS Host, port AS Port, is_enabled AS IsEnabled
        """;

    internal async Task<WorkstationInstrumentSelection> InitializeSelectionAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        const string sql = """
            WITH host AS (
                INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
                VALUES (@DefaultDeviceHostId, @TransportMode) ON CONFLICT DO NOTHING
            )
            INSERT INTO instruments.workstation_selection DEFAULT VALUES ON CONFLICT DO NOTHING;
            SELECT active_instrument_id AS ActiveInstrumentId, last_instrument_id AS LastInstrumentId
            FROM instruments.workstation_selection;
            """;
        return await connection.QuerySingleAsync<WorkstationInstrumentSelection>(
            new CommandDefinition(sql, new { options.DefaultDeviceHostId, options.TransportMode }, cancellationToken: ct));
    }

    internal async Task SaveSelectionAsync(WorkstationInstrumentSelection selection, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;",
            transaction: transaction, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE instruments.workstation_selection
            SET active_instrument_id = @ActiveInstrumentId, last_instrument_id = @LastInstrumentId;
            """, selection, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        var rows = await connection.QueryAsync<RegisteredInstrument>(new CommandDefinition(
            $"SELECT {Columns} FROM instruments.instruments ORDER BY display_name, serial_number, instrument_id;",
            cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        return await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(new CommandDefinition(
            $"SELECT {Columns} FROM instruments.instruments WHERE instrument_id = @instrumentId;",
            new { instrumentId }, cancellationToken: cancellationToken));
    }

    public async Task<InstrumentRegistrationResult> RegisterAsync(
        RegisterInstrument input, CancellationToken cancellationToken)
    {
        if (!ValidText(input.DisplayName) || !ValidText(input.Model) || !ValidText(input.SerialNumber) ||
            !ValidHost(input.Host) || input.Port is not (>= 1 and <= 65535))
        {
            return InvalidDetails();
        }

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var instrument = await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(new CommandDefinition(
            $"""
            INSERT INTO instruments.instruments (instrument_id, device_host_id, display_name, model, serial_number, host, port)
            VALUES (@instrumentId, @deviceHostId, @displayName, @model, @serialNumber, @host, @port)
            ON CONFLICT (model, serial_number) DO NOTHING
            RETURNING {Columns};
            """,
            new
            {
                instrumentId = Guid.NewGuid().ToString("N"),
                deviceHostId = options.DefaultDeviceHostId,
                displayName = input.DisplayName!.Trim(),
                model = input.Model!.Trim(),
                serialNumber = input.SerialNumber!.Trim(),
                host = input.Host!.Trim(),
                port = input.Port.Value,
            },
            transaction, cancellationToken: cancellationToken));
        if (instrument is null)
        {
            return new(null, "InstrumentAlreadyRegistered", "This model and serial number are already registered.");
        }

        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO instruments.instrument_runtime (instrument_id) VALUES (@InstrumentId);",
            new { instrument.InstrumentId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new(instrument, null, null);
    }

    public async Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId, UpdateInstrument input, CancellationToken cancellationToken)
    {
        if ((input.DisplayName is not null && !ValidText(input.DisplayName)) ||
            (input.Host is not null && !ValidHost(input.Host)) ||
            (input.Port is not null && input.Port is not (>= 1 and <= 65535)))
        {
            return InvalidDetails();
        }

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        var instrument = await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(new CommandDefinition(
            $"""
            UPDATE instruments.instruments SET
                display_name = COALESCE(@displayName, display_name), host = COALESCE(@host, host),
                port = COALESCE(@port, port), is_enabled = COALESCE(@isEnabled, is_enabled),
                version = version + 1, updated_at_utc = now()
            WHERE instrument_id = @instrumentId
            RETURNING {Columns};
            """,
            new
            {
                instrumentId, displayName = input.DisplayName?.Trim(), host = input.Host?.Trim(),
                input.Port, input.IsEnabled,
            }, cancellationToken: cancellationToken));
        return instrument is null
            ? new(null, "InstrumentNotFound", "The instrument registration does not exist.")
            : new(instrument, null, null);
    }

    private static bool ValidText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsControl);

    private static bool ValidHost(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 253 &&
        Uri.CheckHostName(value.Trim()) != UriHostNameType.Unknown;

    private static InstrumentRegistrationResult InvalidDetails() =>
        new(null, "InvalidInstrumentDetails", "Enter valid instrument details and a TCP port from 1 to 65535.");
}
