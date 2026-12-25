using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Infrastructure.Persistence;

internal static class InstrumentRowMappings
{
    public const string InstrumentColumns = """
        instrument_id AS InstrumentId, display_name AS DisplayName, model AS Model,
        serial_number AS SerialNumber, host AS Host, port AS Port, is_enabled AS IsEnabled,
        device_source AS DeviceSource, tier AS Tier, location AS Location, notes AS Notes,
        verified_at_utc AS VerifiedAtUtc, archived_at_utc AS ArchivedAtUtc, protocol_model AS ProtocolModel
        """;

    public const string SelectionColumns = """
        active_instrument_id AS ActiveInstrumentId, last_instrument_id AS LastInstrumentId,
        default_instrument_id AS DefaultInstrumentId
        """;

    public const string OperationColumns = """
        operation_id AS OperationId,
        instrument_id AS InstrumentId,
        device_command_id AS DeviceCommandId,
        action_type AS ActionType,
        action_version AS ActionVersion,
        semantic_digest AS SemanticDigest,
        authority_epoch AS AuthorityEpoch,
        host_generation AS HostGeneration,
        connection_generation AS ConnectionGeneration,
        connection_session_id AS ConnectionSessionId,
        access_session_id AS AccessSessionId,
        state AS State,
        status_detail AS StatusDetail,
        version AS Version,
        created_at_utc AS CreatedAtUtc,
        updated_at_utc AS UpdatedAtUtc,
        requires_recovery_confirmation AS RequiresRecoveryConfirmation
        """;

    public static InstrumentOperationRecord MapOperation(OperationRow row) =>
        new(
            row.OperationId,
            row.InstrumentId,
            row.DeviceCommandId,
            row.ActionType,
            row.ActionVersion,
            row.SemanticDigest,
            row.AuthorityEpoch,
            row.HostGeneration,
            row.ConnectionGeneration,
            Enum.Parse<InstrumentOperationState>(row.State, ignoreCase: false),
            row.StatusDetail,
            row.Version,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.ConnectionSessionId,
            row.AccessSessionId,
            row.RequiresRecoveryConfirmation);

    internal sealed record TechnicalConfirmationRow(
        Guid ConfirmationId,
        string InstrumentId,
        string OperatorName,
        string Reason,
        long ExpectedRuntimeVersion,
        long ResultingRuntimeVersion,
        DateTime ConfirmedAtUtc);

    internal sealed class RuntimeRow
    {
        public string InstrumentId { get; init; } = string.Empty;
        public string DeviceHostId { get; init; } = string.Empty;
        public long AuthorityEpoch { get; init; }
        public long HostGeneration { get; init; }
        public long ConnectionGeneration { get; init; }
        public Guid? ActiveOperationId { get; init; }
        public string GateState { get; init; } = string.Empty;
        public string? GateReason { get; init; }
        public bool RequiresOperatorConfirmation { get; init; }
        public long Version { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
    }

    internal sealed class OperationRow
    {
        public Guid OperationId { get; init; }
        public string InstrumentId { get; init; } = string.Empty;
        public Guid DeviceCommandId { get; init; }
        public string ActionType { get; init; } = string.Empty;
        public int ActionVersion { get; init; }
        public string SemanticDigest { get; init; } = string.Empty;
        public long AuthorityEpoch { get; init; }
        public long HostGeneration { get; init; }
        public long ConnectionGeneration { get; init; }
        public string? ConnectionSessionId { get; init; }
        public string? AccessSessionId { get; init; }
        public string State { get; init; } = string.Empty;
        public string? StatusDetail { get; init; }
        public long Version { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
        public bool RequiresRecoveryConfirmation { get; init; }
    }
}
