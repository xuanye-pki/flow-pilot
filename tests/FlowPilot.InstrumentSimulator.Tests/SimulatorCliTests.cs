using FlowPilot.InstrumentSimulator;
using FlowPilot.InstrumentSimulator.Cli;
using FlowPilot.InstrumentSimulator.Tests.TestClients;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class SimulatorCliTests
{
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
