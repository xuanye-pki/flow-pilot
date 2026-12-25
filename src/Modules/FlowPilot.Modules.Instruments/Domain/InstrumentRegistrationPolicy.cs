using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Domain;

/// <summary>
/// Pure domain validation, identity matching, and selection-exclusivity rules for registered instruments.
/// </summary>
internal static class InstrumentRegistrationPolicy
{
    public static bool ValidText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsControl);

    public static bool ValidHost(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 253 &&
        Uri.CheckHostName(value.Trim()) != UriHostNameType.Unknown;

    public static bool ValidMetadata(string? source, string? tier, string? location, string? notes) =>
        source is null or "physical" or "simulator" &&
        tier is null or "high-end" or "mid-range" &&
        ValidOptionalText(location, 128) &&
        ValidOptionalText(notes, 512);

    public static bool ValidOptionalText(string? value, int limit) =>
        value is null || (value.Length <= limit && !value.Any(char.IsControl));

    public static (bool IsValid, bool HasProductModel) ValidateRegister(
        RegisterInstrument input,
        bool hasVerifiedEvidence)
    {
        var hasProductModel = input.Model == InstrumentRegistrationModels.Lambda35Peak;
        var isValid = ValidText(input.DisplayName) &&
            ValidText(input.Model) &&
            (!hasProductModel || input.Tier is null or InstrumentRegistrationModels.Lambda35PeakTier) &&
            (input.SerialNumber is null
                ? (hasProductModel || input.Model == InstrumentRegistrationModels.LegacyUnverified) &&
                  input.DeviceSource is not null
                : !hasProductModel && ValidText(input.SerialNumber)) &&
            (input.VerificationId is null || hasVerifiedEvidence) &&
            ValidHost(input.Host) &&
            input.Port is >= 1 and <= 65535 &&
            ValidMetadata(input.DeviceSource, input.Tier, input.Location, input.Notes);

        return (isValid, hasProductModel);
    }

    public static bool ValidateUpdate(UpdateInstrument input, bool hasVerifiedEvidence) =>
        (input.DisplayName is null || ValidText(input.DisplayName)) &&
        (input.Host is null || ValidHost(input.Host)) &&
        (input.Port is null || input.Port is >= 1 and <= 65535) &&
        (input.VerificationId is null || hasVerifiedEvidence) &&
        ValidMetadata(input.DeviceSource, input.Tier, input.Location, input.Notes);

    public static bool ValidateConnectionTest(InstrumentConnectionTest input) =>
        ValidHost(input.Host) &&
        input.Model is null or InstrumentRegistrationModels.Lambda35Peak &&
        input.Port is >= 1 and <= 65535 &&
        input.DeviceSource is "physical" or "simulator";

    public static bool MatchesRegisteredIdentity(RegisteredInstrument? registered, DeviceHardwareIdentity identity) =>
        registered is null ||
        registered is { SerialNumber: null, ProtocolModel: null or InstrumentRegistrationModels.LegacyUnverified } ||
        (registered.ProtocolModel == identity.Model &&
         (registered.SerialNumber is null || registered.SerialNumber == identity.SerialNumber));

    public static bool RequiresDisconnectBeforeUpdate(
        WorkstationInstrumentSelection selection,
        RegisteredInstrument instrument,
        UpdateInstrument input,
        DeviceHostSessionSnapshot hostSession) =>
        selection.ActiveInstrumentId == instrument.InstrumentId &&
        ((input.Host is not null && input.Host.Trim() != instrument.Host &&
          (instrument.Host is not null || hostSession.SelectedInstrumentId is not null)) ||
         (input.Port is not null && input.Port != instrument.Port &&
          (instrument.Port is not null || hostSession.SelectedInstrumentId is not null)) ||
         (input.IsEnabled == false && instrument.IsEnabled) ||
         (input.DeviceSource is not null && input.DeviceSource != instrument.DeviceSource) ||
         input.VerificationId is not null);

    public static InstrumentSelectionResult? EvaluateReleaseBlock(
        InstrumentRuntimeSnapshot? runtime,
        Guid? firstPendingConfirmationOperationId)
    {
        if (runtime?.ActiveOperationId is { } active)
        {
            return new("InstrumentReleaseBlocked", $"Operation '{active}' must settle before releasing the instrument.", active);
        }

        if (runtime is null || runtime.HasUnknownOperation || runtime.RequiresOperatorConfirmation)
        {
            return new("InstrumentReleaseBlocked", "Finish recovery for the current instrument before releasing it.", firstPendingConfirmationOperationId);
        }

        return null;
    }

    public static bool HostHasRecoveryResponsibility(DeviceHostSessionSnapshot session) =>
        session.ActiveOperationId is not null ||
        session.PendingSpoolChunks > 0 ||
        session.BlockingReasons?.Any(r => r.Code is HostBlockingReasonCode.UnconfirmedUnknownOperation or
            HostBlockingReasonCode.RecoveryConfirmationRequired) == true;

    public static InstrumentRegistrationResult InvalidDetails() =>
        new(null, "InvalidInstrumentDetails", "Enter valid instrument details and a TCP port from 1 to 65535.");

    public static InstrumentRegistrationResult AlreadyRegistered() =>
        new(null, "InstrumentAlreadyRegistered", "This model and serial number are already registered.");

    public static InstrumentRegistrationResult NotFound() =>
        new(null, "InstrumentNotFound", "The instrument registration does not exist.");

    public static InstrumentRegistrationResult VerificationRequired() =>
        new(null, "InstrumentVerificationExpired", "Connection details have changed or verification has expired. Test the connection again.");
}
