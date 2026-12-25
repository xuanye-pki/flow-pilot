using System.Text;
using FlowPilot.InstrumentSimulator.Cli;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.InstrumentSimulator.Tests.TestClients;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class SampleSpectrumLibraryTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fp-sample-spectra-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void LoadDirectory_ReadsCsvAndSpByFileNameAndIgnoresOtherFiles()
    {
        WriteCsv("csv-sample", (400, 0.4), (410, 0.5), (420, 0.6));
        WriteSp("sp-sample", SpUnitType.PercentTransmittance, (500, 80.0), (510, 70.0));
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "not a spectrum");

        var spectra = SampleSpectrumLibrary.LoadDirectory(_directory);

        Assert.Equal(2, spectra.Count);
        var csv = spectra["CSV-SAMPLE"];
        Assert.Equal(new[] { 400.0, 410.0, 420.0 }, csv.AxisAscending);
        Assert.Equal(new[] { 0.4, 0.5, 0.6 }, csv.PrimaryValues);
        Assert.Equal(SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise, csv.OutOfRangeMode);
        var sp = spectra["sp-sample"];
        Assert.Equal(SpectrumQuantityKind.PercentTransmittance, sp.QuantityKind);
        Assert.Equal(new[] { 500.0, 510.0 }, sp.AxisAscending);
        Assert.Equal(new[] { 80.0, 70.0 }, sp.PrimaryValues);
    }

    [Fact]
    public void LoadDirectory_RejectsDuplicateNamesAcrossExtensionsAndMissingDirectory()
    {
        WriteCsv("Wine", (400, 0.4), (410, 0.5));
        WriteSp("wine", SpUnitType.Absorbance, (400, 0.4), (410, 0.5));

        var duplicate = Assert.Throws<InvalidDataException>(() => SampleSpectrumLibrary.LoadDirectory(_directory));
        Assert.Contains("Wine", duplicate.Message, StringComparison.OrdinalIgnoreCase);

        var missing = Path.Combine(_directory, "missing");
        Assert.Throws<DirectoryNotFoundException>(() =>
            CliArguments.Parse(["--sample-spectra-dir", missing]).CreateSpectrumSource());
        Assert.Throws<ArgumentException>(() => CliArguments.Parse(["--sample-spectra-dir"]));
    }

    [Fact]
    public void GenerateWavelengthScan_ExtrapolatesEdgeTrendWithNoiseOnlyForSampleSpectra()
    {
        // Linear absorbance 0.1 A at 400 nm rising 0.001 A/nm to 0.2 A at 500 nm.
        var axis = Enumerable.Range(0, 101).Select(i => 400.0 + i).ToArray();
        var values = axis.Select(x => 0.1 + (0.001 * (x - 400.0))).ToArray();
        var sample = new SourceSpectrum("s", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.Absorbance, axis, values,
            outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
        var clamped = new SourceSpectrum("c", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.Absorbance, axis, values);
        var synthesizer = new SignalSynthesizer(SignalJitterMode.None, randomSeed: 7);

        var extrapolated = ToAbsorbance(Scan(synthesizer, sample, 300m, 600m));
        var edge = ToAbsorbance(Scan(synthesizer, clamped, 300m, 600m));

        foreach (var (wl, abs) in extrapolated.Where(p => p.Wl is >= 400 and <= 500))
        {
            Assert.Equal(0.1 + (0.001 * (wl - 400)), abs, 1e-6);
        }

        var below = extrapolated.Where(p => p.Wl < 400).ToList();
        var above = extrapolated.Where(p => p.Wl > 500).ToList();
        Assert.All(below, p => Assert.Equal(0.1 + (0.001 * (p.Wl - 400)), p.Abs, 1e-3));
        Assert.All(above, p => Assert.Equal(0.1 + (0.001 * (p.Wl - 400)), p.Abs, 1e-3));
        Assert.True(above.Select(p => Math.Round(p.Abs - (0.1 + (0.001 * (p.Wl - 400))), 7)).Distinct().Count() > 1,
            "Out-of-range sample points must include random variation around the trend.");
        Assert.All(edge.Where(p => p.Wl > 500), p => Assert.Equal(0.2, p.Abs, 1e-6));
        Assert.Equal(extrapolated, ToAbsorbance(Scan(synthesizer, sample, 300m, 600m)));
    }

    [Fact]
    public void GenerateWavelengthScan_ExtrapolationDoesNotConsumeJitterRandomSequence()
    {
        var axis = new[] { 400.0, 410.0, 420.0 };
        double[] values = [0.1, 0.2, 0.3];
        var sample = new SourceSpectrum("s", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.Absorbance, axis,
            values, outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
        var clamped = new SourceSpectrum("c", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.Absorbance, axis, values);
        var afterExtrapolation = new SignalSynthesizer(SignalJitterMode.Relative, randomSeed: 11);
        var afterClamp = new SignalSynthesizer(SignalJitterMode.Relative, randomSeed: 11);

        // Same point count on both sides, so only extrapolation noise could make the jitter sequences diverge.
        Scan(afterExtrapolation, sample, 300m, 399m);
        Scan(afterClamp, clamped, 300m, 399m);

        Assert.Equal(Scan(afterClamp, sample, 400m, 420m), Scan(afterExtrapolation, sample, 400m, 420m));
    }

    [Fact]
    public void GenerateWavelengthScan_CapsExtrapolatedTransmittanceAtHundredPercentOrFileMaximum()
    {
        // %T rises 3.9 %/nm, so the unbounded trend would exceed 100 % shortly past 410 nm.
        var axis = Enumerable.Range(0, 11).Select(i => 400.0 + i).ToArray();
        var rising = new SourceSpectrum("t", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.PercentTransmittance, axis,
            axis.Select(x => 60.0 + (3.9 * (x - 400.0))).ToArray(), outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
        var aboveHundred = new SourceSpectrum("t2", SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.PercentTransmittance, axis,
            axis.Select(x => 90.0 + (1.2 * (x - 400.0))).ToArray(), outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
        var synthesizer = new SignalSynthesizer(SignalJitterMode.None, randomSeed: 3);

        var capped = Scan(synthesizer, rising, 411m, 500m);
        Assert.All(capped, p => Assert.True(p.SampleAdc <= p.ReferenceAdc, $"%T exceeded 100 at {p.WavelengthNm} nm."));
        Assert.Equal(SignalSynthesizer.ReferenceAdcValue, capped[^1].SampleAdc);

        var fileMax = 90.0 + (1.2 * 10.0);
        Assert.All(Scan(synthesizer, aboveHundred, 411m, 500m),
            p => Assert.True(p.SampleAdc <= Math.Round(SignalSynthesizer.ReferenceAdcValue * fileMax / 100.0)));
    }

    [Fact]
    public async Task SimulatorScanSampleCommand_SelectsSampleSpectrumForPassiveScan()
    {
        WriteCsv("chianti-demo", (400, 0.4), (450, 0.9), (500, 1.4));
        WriteCsv("autosampler-demo", (400, 0.5), (450, 0.6), (500, 0.7));
        var parsed = CliArguments.Parse([
            "--sample-spectra-dir", _directory, "--port", "0", "--ignore-scan-speed", "--pre-calibrated",
        ]);
        await using var workstation = new SimulatedWorkstation(parsed.ToWorkstationOptions(), parsed.CreateSpectrumSource());
        workstation.Start();
        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(workstation.Mainboard.Port);

        var beforeLogin = await client.SendCommandAsync(SimulatorCommandIds.SetScanSampleName, Encoding.UTF8.GetBytes("chianti-demo"));
        Assert.Equal(PhoenixResponseType.NotLogin, beforeLogin.ResponseType);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        var selected = await client.SendCommandAsync(SimulatorCommandIds.SetScanSampleName, Encoding.UTF8.GetBytes("Chianti-Demo"));
        Assert.Equal(PhoenixResponseType.Success, selected.ResponseType);
        Assert.Equal(new byte[] { 1 }, selected.Data);
        var samplePoints = await PassiveScanAsync(client, 500f, 400f, 50f);
        Assert.Equal(new[] { 1.4, 0.9, 0.4 }, samplePoints.Select(p => Math.Round(AbsorbanceOf(p), 4)).ToArray());

        // The selection is single-use: the next scan returns to the default spectrum.
        var nextPoints = await PassiveScanAsync(client, 500f, 400f, 50f);
        Assert.All(nextPoints, p => Assert.Equal(0.25, AbsorbanceOf(p), 4));

        // A mismatched name must not hide the autosampler sample.
        workstation.Mainboard.State.SetActiveSampleFromAutoSampler("autosampler-demo");
        Assert.Equal(new byte[] { 1 }, (await client.SendCommandAsync(
            SimulatorCommandIds.SetScanSampleName, Encoding.UTF8.GetBytes("chianti-demo"))).Data);
        var unknown = await client.SendCommandAsync(SimulatorCommandIds.SetScanSampleName, Encoding.UTF8.GetBytes("unknown"));
        Assert.Equal(new byte[] { 0 }, unknown.Data);
        var fallbackPoints = await PassiveScanAsync(client, 500f, 400f, 50f);
        Assert.Equal(new[] { 0.7, 0.6, 0.5 }, fallbackPoints.Select(p => Math.Round(AbsorbanceOf(p), 4)).ToArray());

        var invalid = await client.SendCommandAsync(SimulatorCommandIds.SetScanSampleName, [0xC3, 0x28]);
        Assert.Equal(PhoenixResponseType.InvalidParameter, invalid.ResponseType);
    }

    [Fact]
    public async Task SimulatorScanSampleCommand_DoesNotAffectOtherConnections()
    {
        WriteCsv("chianti-demo", (400, 0.4), (450, 0.9), (500, 1.4));
        var parsed = CliArguments.Parse([
            "--sample-spectra-dir", _directory, "--port", "0", "--ignore-scan-speed", "--pre-calibrated",
        ]);
        await using var workstation = new SimulatedWorkstation(parsed.ToWorkstationOptions(), parsed.CreateSpectrumSource());
        workstation.Start();
        await using var selecting = new PhoenixTestClient();
        await selecting.ConnectAsync(workstation.Mainboard.Port);
        Assert.Equal(PhoenixResponseType.Success, await selecting.LoginAsync());
        Assert.Equal(new byte[] { 1 }, (await selecting.SendCommandAsync(
            SimulatorCommandIds.SetScanSampleName, Encoding.UTF8.GetBytes("chianti-demo"))).Data);
        await selecting.DisposeAsync();

        // The simulator allows a single controller, so the next client logs in once the first connection is released.
        await using var other = new PhoenixTestClient();
        await other.ConnectAsync(workstation.Mainboard.Port);
        var login = PhoenixResponseType.LoginFailed;
        for (var attempt = 0; attempt < 50 && login != PhoenixResponseType.Success; attempt++)
        {
            login = await other.LoginAsync();
            if (login != PhoenixResponseType.Success)
            {
                await Task.Delay(20);
            }
        }

        Assert.Equal(PhoenixResponseType.Success, login);
        var points = await PassiveScanAsync(other, 500f, 400f, 50f);
        Assert.All(points, p => Assert.Equal(0.25, AbsorbanceOf(p), 4));
    }

    private static List<WavelengthPoint> Scan(SignalSynthesizer synthesizer, SourceSpectrum spectrum, decimal start, decimal end) =>
        synthesizer.GenerateWavelengthScan(spectrum, start, end, 1m, false, 0, 0, PhoenixAutoZeroMode.Sample);

    private static List<(double Wl, double Abs)> ToAbsorbance(List<WavelengthPoint> points) =>
        points.Select(p => ((double)p.WavelengthNm, AbsorbanceOf(p))).ToList();

    private static double AbsorbanceOf(WavelengthPoint point) => -Math.Log10(point.SampleAdc / (double)point.ReferenceAdc);

    private static async Task<List<WavelengthPoint>> PassiveScanAsync(PhoenixTestClient client, float start, float end, float interval)
    {
        var started = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive, PhoenixPayloadCodec.EncodeScanRangeRequest(start, end, interval));
        Assert.Equal(PhoenixResponseType.Success, started.ResponseType);

        var points = new List<WavelengthPoint>();
        var lastType = PhoenixResponseType.MoreData;
        for (var attempt = 0; attempt < 200 && lastType == PhoenixResponseType.MoreData; attempt++)
        {
            var response = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead, PhoenixPayloadCodec.EncodePassiveReadRequest((uint)points.Count));
            lastType = response.ResponseType;
            points.AddRange(PhoenixPayloadCodec.DecodePassiveScanReadResponse(response.Data).Points);
            if (lastType == PhoenixResponseType.MoreData)
            {
                await Task.Delay(5);
            }
        }

        Assert.Equal(PhoenixResponseType.Success, lastType);
        return points;
    }

    private void WriteCsv(string name, params (double X, double Y)[] points)
    {
        var lines = new List<string> { "wavelength_nm,absorbance" };
        lines.AddRange(points.Select(p => FormattableString.Invariant($"{p.X},{p.Y}")));
        File.WriteAllLines(Path.Combine(_directory, name + ".csv"), lines);
    }

    private void WriteSp(string name, SpUnitType yUnit, params (double X, double Y)[] points)
    {
        var document = new SpSpectrumDocument
        {
            Id = name,
            Alias = name,
            DSets = new Dictionary<string, SpDSet2D>(StringComparer.Ordinal)
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("Wavelength", SpUnitType.Nanometer, points.Select(p => p.X).ToArray().AsSpan()),
                    new SpDimensionData("Signal", yUnit, points.Select(p => p.Y).ToArray().AsSpan())),
            },
        };
        File.WriteAllBytes(Path.Combine(_directory, name + ".sp"), ScientificDataModule.CreateSpSpectrumCodec().Encode(document));
    }
}
