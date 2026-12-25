using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure.Persistence;

internal sealed class PostgresInstrumentRegistrationRepository(
    DbConnection connection,
    DbTransaction transaction) : IInstrumentRegistrationRepository
{
    public Task<WorkstationInstrumentSelection> InitializeSelectionAsync(
        string defaultDeviceHostId,
        string transportMode,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            WITH host AS (
                INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
                VALUES (@DefaultDeviceHostId, @TransportMode) ON CONFLICT DO NOTHING
            )
            INSERT INTO instruments.workstation_selection DEFAULT VALUES ON CONFLICT DO NOTHING;
            SELECT {InstrumentRowMappings.SelectionColumns} FROM instruments.workstation_selection;
            """;

        return connection.QuerySingleAsync<WorkstationInstrumentSelection>(
            new CommandDefinition(
                sql,
                new { DefaultDeviceHostId = defaultDeviceHostId, TransportMode = transportMode },
                transaction,
                cancellationToken: cancellationToken));
    }

    public Task SaveSelectionAsync(
        WorkstationInstrumentSelection selection,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE instruments.workstation_selection
                SET active_instrument_id = @ActiveInstrumentId, last_instrument_id = @LastInstrumentId,
                    default_instrument_id = @DefaultInstrumentId;
                """,
                selection,
                transaction,
                cancellationToken: cancellationToken));

    public Task<RegisteredInstrument?> UpsertInstrumentAsync(
        NewInstrumentRegistration record,
        CancellationToken cancellationToken = default) =>
        connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(
            new CommandDefinition(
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
                RETURNING {InstrumentRowMappings.InstrumentColumns};
                """,
                new
                {
                    instrumentId = record.InstrumentId,
                    deviceHostId = record.DeviceHostId,
                    displayName = record.DisplayName,
                    model = record.Model,
                    protocolModel = record.ProtocolModel,
                    serialNumber = record.SerialNumber,
                    host = record.Host,
                    port = record.Port,
                    record.DeviceSource,
                    record.Tier,
                    record.Location,
                    record.Notes,
                    verifiedAt = record.VerifiedAtUtc,
                    firmware = record.FirmwareVersion,
                    hardware = record.HardwareVersion,
                },
                transaction,
                cancellationToken: cancellationToken));

    public Task EnsureRuntimeRowAsync(
        string instrumentId,
        CancellationToken cancellationToken = default) =>
        connection.ExecuteAsync(
            new CommandDefinition(
                "INSERT INTO instruments.instrument_runtime (instrument_id) VALUES (@InstrumentId) ON CONFLICT DO NOTHING;",
                new { InstrumentId = instrumentId },
                transaction,
                cancellationToken: cancellationToken));

    public async Task<RegisteredInstrument?> UpdateInstrumentAsync(
        UpdateInstrumentRecord record,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await connection.QuerySingleOrDefaultAsync<RegisteredInstrument>(
                new CommandDefinition(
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
                    RETURNING {InstrumentRowMappings.InstrumentColumns};
                    """,
                    new
                    {
                        instrumentId = record.InstrumentId,
                        displayName = record.DisplayName,
                        host = record.Host,
                        port = record.Port,
                        isEnabled = record.IsEnabled,
                        record.DeviceSource,
                        record.Tier,
                        record.Location,
                        record.Notes,
                        verifiedModel = record.VerifiedModel,
                        verifiedSerial = record.VerifiedSerial,
                        verifiedAt = record.VerifiedAtUtc,
                        firmware = record.FirmwareVersion,
                        hardware = record.HardwareVersion,
                    },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_instruments_model_serial")
        {
            throw new DuplicateInstrumentRegistrationException(record.InstrumentId, ex);
        }
    }

    public Task<WorkstationInstrumentSelection?> ArchiveInstrumentAndClearSelectionAsync(
        string instrumentId,
        CancellationToken cancellationToken = default) =>
        connection.QuerySingleOrDefaultAsync<WorkstationInstrumentSelection>(
            new CommandDefinition(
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
                RETURNING {InstrumentRowMappings.SelectionColumns};
                """,
                new { instrumentId },
                transaction,
                cancellationToken: cancellationToken));
}
