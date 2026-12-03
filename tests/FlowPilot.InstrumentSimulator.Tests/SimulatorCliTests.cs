using FlowPilot.InstrumentSimulator;
using FlowPilot.InstrumentSimulator.Cli;
using FlowPilot.InstrumentSimulator.Tests.TestClients;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class SimulatorCliTests
{
    [Fact]
    public void DefaultSpectrumRemainsFlatAndInvalidFileSelectionFailsExplicitly()
    {
        var source = CliArguments.Parse([]).CreateSpectrumSource().GetDefaultSpectrum();
        Assert.All(source.PrimaryValues, value => Assert.Equal(0.25, value));
        Assert.Throws<ArgumentException>(() => CliArguments.Parse(["--spectrum-file"]));
        Assert.Throws<ArgumentException>(() => CliArguments.Parse(["--spectrum-file", "--port", "7000"]));
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-spectrum-{Guid.NewGuid():N}.csv");
        Assert.Throws<FileNotFoundException>(() =>
            CliArguments.Parse(["--spectrum-file", missingPath]).CreateSpectrumSource());
    }

    [Fact]
    public async Task SpectrumFileFeedsNonFlatSignalIntoPassiveScan()
    {
        var csvPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../tests/fixtures/wine-analysis/samples/pinot-nero.csv"));
        var parsed = CliArguments.Parse([
            "--spectrum-file", csvPath, "--port", "0", "--ignore-scan-speed", "--pre-calibrated",
        ]);
        await using var workstation = new SimulatedWorkstation(
            parsed.ToWorkstationOptions(), parsed.CreateSpectrumSource());
        workstation.Start();
        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(workstation.Mainboard.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());
        var start = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive, PhoenixPayloadCodec.EncodeScanRangeRequest(600f, 400f, 100f));
        Assert.Equal(PhoenixResponseType.Success, start.ResponseType);

        var points = new List<WavelengthPoint>();
        for (var attempt = 0; attempt < 100 && points.Count < 3; attempt++)
        {
            var response = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead, PhoenixPayloadCodec.EncodePassiveReadRequest((uint)points.Count));
            points.AddRange(PhoenixPayloadCodec.DecodePassiveScanReadResponse(response.Data).Points);
            if (points.Count < 3) await Task.Delay(10);
        }

        Assert.Equal(3, points.Count);
        Assert.True(points.Select(p => p.SampleAdc).Distinct().Count() > 1,
            "The requested CSV must replace the flat default spectrum in actual passive scan responses.");
    }

    [Fact]
    public void Parse_Default_ClearsPassiveBufferOnDisconnect()
    {
        var parsed = CliArguments.Parse([]);

        Assert.True(parsed.ClearPassiveBufferOnDisconnect);
        var options = parsed.ToWorkstationOptions();
        Assert.True(options.Mainboard.ClearPassiveBufferOnDisconnect);
    }

    [Fact]
    public void Parse_KeepPassiveBufferOnDisconnectFlag_DisablesClearing()
    {
        var parsed = CliArguments.Parse(["--keep-passive-buffer-on-disconnect"]);

        Assert.False(parsed.ClearPassiveBufferOnDisconnect);
        var options = parsed.ToWorkstationOptions();
        Assert.False(options.Mainboard.ClearPassiveBufferOnDisconnect);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("TRUE", true)]
    [InlineData("FALSE", false)]
    public void Parse_ClearPassiveBufferOnDisconnectWithBoolValue_SetsOption(string value, bool expected)
    {
        var parsed = CliArguments.Parse(["--clear-passive-buffer-on-disconnect", value]);

        Assert.Equal(expected, parsed.ClearPassiveBufferOnDisconnect);
        Assert.Equal(expected, parsed.ToWorkstationOptions().Mainboard.ClearPassiveBufferOnDisconnect);
    }

    [Fact]
    public void Parse_ClearPassiveBufferOnDisconnectBareFlag_SetsTrue()
    {
        var parsed = CliArguments.Parse(["--keep-passive-buffer-on-disconnect", "--clear-passive-buffer-on-disconnect"]);

        Assert.True(parsed.ClearPassiveBufferOnDisconnect);
        Assert.True(parsed.ToWorkstationOptions().Mainboard.ClearPassiveBufferOnDisconnect);
    }

    [Fact]
    public async Task WorkstationFromCliKeepFlag_RetainsPassiveBufferAcrossDisconnect()
    {
        var parsed = CliArguments.Parse(["--port", "0", "--ignore-scan-speed", "--keep-passive-buffer-on-disconnect"]);
        var options = parsed.ToWorkstationOptions();

        await using var workstation = new SimulatedWorkstation(options);
        workstation.Start();
        var port = workstation.Mainboard.Port;

        uint nextIndex = 0;
        await using (var client1 = new PhoenixTestClient())
        {
            await client1.ConnectAsync(port);
            await client1.LoginAsync("operator", 1234);
            var (_, start) = await client1.SendAndReadSingleAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(600f, 500f, 1f));
            Assert.Equal(PhoenixResponseType.Success, start!.ResponseType);

            // Wait until the background filler has populated enough points so batch 1 is non-empty and more remain.
            PassiveScanReadPayload? decoded1 = null;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                var (_, batch1) = await client1.SendAndReadSingleAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(0));
                Assert.Equal(PhoenixResponseType.MoreData, batch1!.ResponseType);
                decoded1 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(batch1.Data);
                if (decoded1.Points.Count > 0)
                {
                    nextIndex = decoded1.StartIndex + (uint)decoded1.Points.Count;
                    break;
                }

                await Task.Delay(10);
            }

            Assert.NotNull(decoded1);
            Assert.NotEmpty(decoded1.Points);
        }

        // Brief pause for server disconnect cleanup to complete
        await Task.Delay(50);

        await using var client2 = new PhoenixTestClient();
        await client2.ConnectAsync(port);
        await client2.LoginAsync("operator", 1234);

        var (_, resumed) = await client2.SendAndReadSingleAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex));
        Assert.True(
            resumed!.ResponseType is PhoenixResponseType.MoreData or PhoenixResponseType.Success,
            $"Expected retained buffer response, got {resumed.ResponseType}.");
    }
}
