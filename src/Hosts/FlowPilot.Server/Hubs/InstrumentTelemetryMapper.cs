using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Server.Integration;

namespace FlowPilot.Server.Hubs;

internal static class InstrumentTelemetryMapper
{
    public static InstrumentTelemetryDto? Map(DeviceHostSessionSnapshot snapshot)
    {
        if (!snapshot.ControlStreamConnected ||
            snapshot.InstrumentLinkState != InstrumentLinkState.Connected ||
            snapshot.Telemetry is not { } telemetry)
        {
            return null;
        }

        var mode = string.IsNullOrWhiteSpace(telemetry.MeasurementMode)
            ? PhoenixSpectrumQuantityConverter.AbsorbanceMode
            : telemetry.MeasurementMode;
        var ordinateUnit = mode == PhoenixSpectrumQuantityConverter.PercentTransmittanceMode ? "%T" : "A";

        double? measurementValue = null;
        if (telemetry.SampleAdc is { } sampleAdc && telemetry.ReferenceAdc is { } referenceAdc)
        {
            var computed = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, mode);
            if (double.IsFinite(computed))
            {
                measurementValue = Math.Round(computed, 6);
            }
        }

        InstrumentTelemetryAccessoriesDto? accessories = null;
        if (telemetry.CellChangerPosition is not null || !string.IsNullOrWhiteSpace(telemetry.CellChangerModel))
        {
            accessories = new InstrumentTelemetryAccessoriesDto(
                CellChanger: new InstrumentCellChangerTelemetryDto(
                    Position: telemetry.CellChangerPosition,
                    Model: telemetry.CellChangerModel));
        }

        return new InstrumentTelemetryDto(
            WavelengthNm: telemetry.WavelengthNm,
            MeasurementValue: measurementValue,
            OrdinateUnit: ordinateUnit,
            SampleAdc: telemetry.SampleAdc,
            ReferenceAdc: telemetry.ReferenceAdc,
            SlitWidthNm: telemetry.SlitWidthNm,
            SlitUnit: "nm",
            UvLampOn: telemetry.UvLampOn,
            VisibleLampOn: telemetry.VisibleLampOn,
            Accessories: accessories,
            ObservedAtUtc: telemetry.ObservedAtUtc);
    }
}
