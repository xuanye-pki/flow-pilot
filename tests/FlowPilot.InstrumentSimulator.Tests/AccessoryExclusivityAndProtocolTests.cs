using System.Buffers.Binary;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.InstrumentSimulator.Tests.TestClients;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class AccessoryExclusivityAndProtocolTests
{
    [Fact]
    public void WorkstationOptions_RejectSimultaneousLinearCellChangerAndLegacyAutoSampler()
    {
        var conflicting = new SimulatedWorkstationOptions
        {
            AttachedAccessory = AttachedAccessoryMode.LinearCellChanger,
            AutoSampler = new AutoSamplerOptions(),
        };

        Assert.Throws<InvalidOperationException>(() => conflicting.Validate());

        var noneWithAutoSampler = new SimulatedWorkstationOptions
        {
            AttachedAccessory = AttachedAccessoryMode.None,
            AutoSampler = new AutoSamplerOptions(),
        };

        Assert.Throws<InvalidOperationException>(() => noneWithAutoSampler.Validate());
    }

    [Fact]
    public async Task LinearCellChanger_SwitchesSamplesVia0x80Commands_AndSilentlyDropsWhenNotAttached()
    {
        var spectra = new InMemorySpectrumSource(
            InMemorySpectrumSource.CreateFlatAbsorbance("default", 300, 700, 10, 0.1));
        spectra.Register("cell-1", InMemorySpectrumSource.CreateFlatAbsorbance("cell-1", 300, 700, 10, 0.2));
        spectra.Register("cell-3", InMemorySpectrumSource.CreateFlatAbsorbance("cell-3", 300, 700, 10, 1.0));

        // 1) Workstation with LinearCellChanger attached
        await using (var ws = new SimulatedWorkstation(
            new SimulatedWorkstationOptions
            {
                AttachedAccessory = AttachedAccessoryMode.LinearCellChanger,
                Mainboard = new PhoenixInstrumentOptions
                {
                    MoreDataCompletionDelay = TimeSpan.Zero,
                    LinearCellChanger = new LinearCellChangerOptions
                    {
                        CellSamples = new Dictionary<byte, string>
                        {
                            [1] = "cell-1",
                            [3] = "cell-3",
                        },
                    },
                },
            },
            spectra))
        {
            Assert.Null(ws.AutoSampler);
            ws.Start();

            await using var client = new PhoenixTestClient();
            await client.ConnectAsync(ws.Mainboard.Port);
            Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

            // GetAccessoryType reports CellChanger8Plus1 (16716)
            var typeResp = await client.SendCommandAsync(PhoenixCommandIds.GetAccessoryType);
            Assert.Equal((short)PhoenixAccessoryType.CellChanger8Plus1, BinaryPrimitives.ReadInt16LittleEndian(typeResp.Data));

            // Query linear accessory sys info (0x81/0x01) & state (0x81/0x02) & positions (0x83/0x02)
            var ccInfo = await client.SendCommandAsync(PhoenixCommandIds.LinearAccessoryGetSysInfo);
            Assert.Equal(PhoenixResponseType.Success, ccInfo.ResponseType);
            var parsedInfo = PhoenixPayloadCodec.DecodeSystemInfo(ccInfo.Data);
            Assert.Equal("CellChanger8+1", parsedInfo.Model);

            var ccState = await client.SendCommandAsync(PhoenixCommandIds.LinearAccessoryGetState);
            Assert.Equal(PhoenixResponseType.Success, ccState.ResponseType);

            var ccPositions = await client.SendCommandAsync(PhoenixCommandIds.LinearAccessoryGetPositions);
            Assert.True(PhoenixPayloadCodec.DecodeInt32List(ccPositions.Data).Count >= 8);

            // Switch to cell 1 -> absorbance 0.2
            var move1 = await client.SendStreamingCommandAsync(PhoenixCommandIds.LinearAccessoryPositionMove, [1]);
            Assert.Equal(PhoenixResponseType.Success, move1[^1].ResponseType);
            var read1 = PhoenixPayloadCodec.DecodePointPair((await client.SendCommandAsync(PhoenixCommandIds.ReadPoint)).Data);
            var abs1 = -Math.Log10(read1.SampleAdc / (double)read1.ReferenceAdc);
            Assert.Equal(0.2, abs1, precision: 3);

            // Switch to cell 3 -> absorbance 1.0
            var move3 = await client.SendStreamingCommandAsync(PhoenixCommandIds.LinearAccessoryPositionMove, [3]);
            Assert.Equal(PhoenixResponseType.Success, move3[^1].ResponseType);
            var read3 = PhoenixPayloadCodec.DecodePointPair((await client.SendCommandAsync(PhoenixCommandIds.ReadPoint)).Data);
            var abs3 = -Math.Log10(read3.SampleAdc / (double)read3.ReferenceAdc);
            Assert.Equal(1.0, abs3, precision: 3);
        }

        // 2) Workstation with AttachedAccessory = None -> 0x80..0x83 silently drops without Data response unless ForceForward is enabled
        await using (var noAccWs = new SimulatedWorkstation(new SimulatedWorkstationOptions
        {
            AttachedAccessory = AttachedAccessoryMode.None,
            Mainboard = new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
        }))
        {
            noAccWs.Start();
            await using var client = new PhoenixTestClient();
            await client.ConnectAsync(noAccWs.Mainboard.Port);
            Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

            var (ack, resp) = await client.SendAndReadSingleAsync(
                PhoenixCommandIds.LinearAccessoryGetSysInfo,
                timeout: TimeSpan.FromMilliseconds(150));
            Assert.NotNull(ack);
            Assert.Equal(PhoenixMessageType.Ack, ack.MessageType);
            Assert.Null(resp);
        }
    }

    [Fact]
    public async Task LegacyAutoSampler_SupportsAll16AsciiCommands_AndUpdatesPairedMainboardSample()
    {
        var spectra = new InMemorySpectrumSource(
            InMemorySpectrumSource.CreateFlatAbsorbance("blank", 300, 700, 10, 0.0));
        spectra.Register("vial-2-5", InMemorySpectrumSource.CreateFlatAbsorbance("vial-2-5", 300, 700, 10, 0.75));

        await using var ws = new SimulatedWorkstation(
            new SimulatedWorkstationOptions
            {
                AttachedAccessory = AttachedAccessoryMode.LegacyAutoSampler,
                Mainboard = new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
                AutoSampler = new AutoSamplerOptions
                {
                    TimedOperationDuration = TimeSpan.FromMilliseconds(5),
                    PositionSamples = new Dictionary<(int X, int Y), string>
                    {
                        [(2, 5)] = "vial-2-5",
                    },
                },
            },
            spectra);
        ws.Start();

        Assert.NotNull(ws.AutoSampler);

        await using var asClient = new AutoSamplerTestClient();
        await asClient.ConnectAsync(ws.AutoSampler.Port);

        // System info & status commands
        Assert.Equal("S23Simulator", await asClient.SendCommandAsync("SYSTEM:ID?"));
        Assert.Equal("1.0.0", await asClient.SendCommandAsync("SYSTEM:VERSION?"));
        Assert.Equal("0", await asClient.SendCommandAsync("SYST:STAT?"));
        Assert.Equal("0", await asClient.SendCommandAsync("SYSTEM:STATUS?"));
        var getInfo = await asClient.SendCommandAsync("GET");
        Assert.NotNull(getInfo);
        Assert.Contains("ID.PARTNO=", getInfo, StringComparison.Ordinal);

        // Motor init & position commands
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:XMOTOR:INIT"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:YMOTOR:INIT"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:ZMOTOR:INIT"));
        Assert.Equal("0,0,0", await asClient.SendCommandAsync("CONTROL:XYZMOTOR:POSITION?"));

        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:XYMOTOR:POSITION 2,5"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:ZMOTOR:POSITION 120"));
        Assert.Equal("2,5,120", await asClient.SendCommandAsync("CONTROL:XYZMOTOR:POSITION?"));

        // Pump commands: starting before enabling must fail
        var prematureStart = await asClient.SendCommandAsync("CONTROL:PUMP:START");
        Assert.NotNull(prematureStart);
        Assert.StartsWith("ERROR:", prematureStart, StringComparison.Ordinal);

        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:PUMP:MODE 1"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:PUMP:DIRECTION DOWN"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:PUMP:ENABLE"));
        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:PUMP:START"));

        // Verify paired Phoenix Mainboard now measures vial-2-5 (absorbance 0.75) and reports AccessoryType=None on Phoenix bus.
        await using var mbClient = new PhoenixTestClient();
        await mbClient.ConnectAsync(ws.Mainboard.Port);
        Assert.Equal(PhoenixResponseType.Success, await mbClient.LoginAsync());

        var typeResp = await mbClient.SendCommandAsync(PhoenixCommandIds.GetAccessoryType);
        Assert.Equal((short)PhoenixAccessoryType.None, BinaryPrimitives.ReadInt16LittleEndian(typeResp.Data));

        var pt = PhoenixPayloadCodec.DecodePointPair((await mbClient.SendCommandAsync(PhoenixCommandIds.ReadPoint)).Data);
        var abs = -Math.Log10(pt.SampleAdc / (double)pt.ReferenceAdc);
        Assert.Equal(0.75, abs, precision: 3);

        Assert.Equal("OK", await asClient.SendCommandAsync("CONTROL:PUMP:STOP"));
    }
}
