using Dapper;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed class PostgresInstrumentRegistrationService(
    InstrumentsPersistenceOptions options) : IInstrumentRegistrationService
{
    private const string Columns = """
        instrument_id AS InstrumentId, display_name AS DisplayName, model AS Model,
        serial_number AS SerialNumber, host AS Host, port AS Port, is_enabled AS IsEnabled,
        device_source AS DeviceSource, tier AS Tier, location AS Location, notes AS Notes,
        verified_at_utc AS VerifiedAtUtc, archived_at_utc AS ArchivedAtUtc, protocol_model AS ProtocolModel
        """;
    private const string SelectionColumns = """
        active_instrument_id AS ActiveInstrumentId, last_instrument_id AS LastInstrumentId,
        default_instrument_id AS DefaultInstrumentId
        """;

    internal async Task<WorkstationInstrumentSelection> InitializeSelectionAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        var sql = $"""
            WITH host AS (
                INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
                VALUES (@DefaultDeviceHostId, @TransportMode) ON CONFLICT DO NOTHING
            )
            INSERT INTO instruments.workstation_selection DEFAULT VALUES ON CONFLICT DO NOTHING;
            SELECT {SelectionColumns} FROM instruments.workstation_selection;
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
            SET active_instrument_id = @ActiveInstrumentId, last_instrument_id = @LastInstrumentId,
                default_instrument_id = @DefaultInstrumentId;
            """, selection, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        var rows = await connection.QueryAsync<RegisteredInstrument>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM instruments.instruments WHERE archived_at_utc IS NULL
            ORDER BY display_name, serial_number, instrument_id;
            """,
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

    public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken ct) =>
        RegisterAsync(input, null, ct);

    internal async Task<InstrumentRegistrationResult> RegisterAsync(
        RegisterInstrument input, InstrumentProbeEvidence? evidence, CancellationToken cancellationToken)
    {
        var hasProductModel = input.Model == InstrumentRegistrationModels.Lambda35Peak;
        if (!ValidText(input.DisplayName) || !ValidText(input.Model) ||
            (hasProductModel && input.Tier is not (null or InstrumentRegistrationModels.Lambda35PeakTier)) ||
            (input.SerialNumber is null
                ? (!hasProductModel && input.Model != InstrumentRegistrationModels.LegacyUnverified) ||
                  input.DeviceSource is null
                : hasProductModel || !ValidText(input.SerialNumber)) ||
            (input.VerificationId is not null && evidence is null) ||
            !ValidHost(input.Host) || input.Port is not (>= 1 and <= 65535) ||
            !ValidMetadata(input.DeviceSource, input.Tier, input.Location, input.Notes))
        {
            return InvalidDetails();
        }

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var instrument = await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(new CommandDefinition(
            $"""
            INSERT INTO instruments.instruments AS instrument
                (instrument_id, device_host_id, display_name, model, protocol_model, serial_number, host, port, device_source, tier, location, notes,
                 verified_at_utc, firmware_version, hardware_version)
            VALUES (@instrumentId, @deviceHostId, @displayName, @model, @protocolModel, @serialNumber, @host, @port,
                @DeviceSource, @Tier, NULLIF(@Location, ''), NULLIF(@Notes, ''), @verifiedAt, @firmware, @hardware)
            ON CONFLICT (protocol_model, serial_number) DO UPDATE SET
                display_name = EXCLUDED.display_name, model = COALESCE(EXCLUDED.model, instrument.model),
                host = EXCLUDED.host, port = EXCLUDED.port,
                device_source = EXCLUDED.device_source, tier = EXCLUDED.tier, location = EXCLUDED.location,
                notes = EXCLUDED.notes, verified_at_utc = EXCLUDED.verified_at_utc,
                firmware_version = EXCLUDED.firmware_version, hardware_version = EXCLUDED.hardware_version,
                archived_at_utc = NULL, is_enabled = true, version = instrument.version + 1, updated_at_utc = now()
            WHERE instrument.archived_at_utc IS NOT NULL
            RETURNING {Columns};
            """,
            new
            {
                instrumentId = Guid.NewGuid().ToString("N"),
                deviceHostId = options.DefaultDeviceHostId,
                displayName = input.DisplayName!.Trim(),
                model = hasProductModel ? input.Model : null,
                protocolModel = evidence?.Identity.Model ?? (hasProductModel ? null : input.Model!.Trim()),
                serialNumber = evidence?.Identity.SerialNumber ?? input.SerialNumber?.Trim(),
                host = input.Host!.Trim(),
                port = input.Port.Value,
                input.DeviceSource, Tier = hasProductModel ? InstrumentRegistrationModels.Lambda35PeakTier : input.Tier,
                Location = input.Location?.Trim(), Notes = input.Notes?.Trim(),
                verifiedAt = evidence?.VerifiedAtUtc, firmware = evidence?.Identity.FirmwareVersion,
                hardware = evidence?.Identity.HardwareVersion,
            },
            transaction, cancellationToken: cancellationToken));
        if (instrument is null)
        {
            return new(null, "InstrumentAlreadyRegistered", "This model and serial number are already registered.");
        }

        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO instruments.instrument_runtime (instrument_id) VALUES (@InstrumentId) ON CONFLICT DO NOTHING;",
            new { instrument.InstrumentId }, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new(instrument, null, null);
    }

    public Task<InstrumentRegistrationResult> UpdateAsync(string instrumentId, UpdateInstrument input, CancellationToken ct) =>
        UpdateAsync(instrumentId, input, null, ct);

    internal async Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId, UpdateInstrument input, InstrumentProbeEvidence? evidence, CancellationToken cancellationToken)
    {
        if ((input.DisplayName is not null && !ValidText(input.DisplayName)) ||
            (input.Host is not null && !ValidHost(input.Host)) ||
            (input.Port is not null && input.Port is not (>= 1 and <= 65535)) ||
            (input.VerificationId is not null && evidence is null) ||
            !ValidMetadata(input.DeviceSource, input.Tier, input.Location, input.Notes))
        {
            return InvalidDetails();
        }

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        RegisteredInstrument? instrument;
        try
        {
            instrument = await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(new CommandDefinition(
            $"""
            UPDATE instruments.instruments SET
                display_name = COALESCE(@displayName, display_name), host = COALESCE(@host, host),
                port = COALESCE(@port, port), is_enabled = COALESCE(@isEnabled, is_enabled),
                device_source = COALESCE(@DeviceSource, device_source), tier = COALESCE(@Tier, tier),
                location = NULLIF(COALESCE(@Location, location), ''), notes = NULLIF(COALESCE(@Notes, notes), ''),
                protocol_model = CASE WHEN serial_number IS NULL THEN COALESCE(@verifiedModel, protocol_model) ELSE protocol_model END,
                serial_number = COALESCE(serial_number, @verifiedSerial),
                firmware_version = COALESCE(@firmware, firmware_version), hardware_version = COALESCE(@hardware, hardware_version),
                verified_at_utc = COALESCE(@verifiedAt, CASE
                    WHEN (@host IS NOT NULL AND @host IS DISTINCT FROM host)
                      OR (@port IS NOT NULL AND @port IS DISTINCT FROM port)
                      OR (@DeviceSource IS NOT NULL AND @DeviceSource IS DISTINCT FROM device_source)
                    THEN NULL ELSE verified_at_utc END),
                version = version + 1, updated_at_utc = now()
            WHERE instrument_id = @instrumentId AND archived_at_utc IS NULL
            RETURNING {Columns};
            """,
            new
            {
                instrumentId, displayName = input.DisplayName?.Trim(), host = input.Host?.Trim(),
                input.Port, input.IsEnabled,
                input.DeviceSource, input.Tier, Location = input.Location?.Trim(), Notes = input.Notes?.Trim(),
                verifiedModel = evidence?.Identity.Model, verifiedSerial = evidence?.Identity.SerialNumber,
                verifiedAt = evidence?.VerifiedAtUtc, firmware = evidence?.Identity.FirmwareVersion,
                hardware = evidence?.Identity.HardwareVersion,
            }, cancellationToken: cancellationToken));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_instruments_model_serial")
        {
            return new(null, "InstrumentAlreadyRegistered", "This model and serial number are already registered.");
        }

        return instrument is null
            ? new(null, "InstrumentNotFound", "The instrument registration does not exist.")
            : new(instrument, null, null);
    }

    internal async Task<WorkstationInstrumentSelection?> ArchiveAsync(string instrumentId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        return await connection.QuerySingleOrDefaultAsync<WorkstationInstrumentSelection>(new CommandDefinition(
            $"""
            WITH archived AS (
                UPDATE instruments.instruments SET archived_at_utc = now(), is_enabled = false,
                    version = version + 1, updated_at_utc = now()
                WHERE instrument_id = @instrumentId AND archived_at_utc IS NULL
                RETURNING instrument_id
            )
            UPDATE instruments.workstation_selection SET
                last_instrument_id = NULLIF(last_instrument_id, @instrumentId),
                default_instrument_id = NULLIF(default_instrument_id, @instrumentId)
            WHERE EXISTS (SELECT 1 FROM archived)
            RETURNING {SelectionColumns};
            """, new { instrumentId }, cancellationToken: ct));
    }

    internal static bool ValidText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsControl);

    internal static bool ValidHost(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 253 &&
        Uri.CheckHostName(value.Trim()) != UriHostNameType.Unknown;

    private static bool ValidMetadata(string? source, string? tier, string? location, string? notes) =>
        source is null or "physical" or "simulator" && tier is null or "high-end" or "mid-range" &&
        ValidOptionalText(location, 128) && ValidOptionalText(notes, 512);

    private static bool ValidOptionalText(string? value, int limit) =>
        value is null || (value.Length <= limit && !value.Any(char.IsControl));

    private static InstrumentRegistrationResult InvalidDetails() =>
        new(null, "InvalidInstrumentDetails", "Enter valid instrument details and a TCP port from 1 to 65535.");
}
