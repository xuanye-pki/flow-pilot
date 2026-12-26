using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.InstrumentSimulator.Tests.TestClients;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class FaultInjectionTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public async Task CommandFaultAppliesOnlyAfterSkippedMatchesAndUntilExhausted(int skipMatches, int remainingCount)
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions());
        instrument.Start();
        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);

        var rule = new CommandFaultRule(OverrideResponse: PhoenixResponseType.CommandNotExecuted, RemainingCount: remainingCount);
        instrument.Faults.InjectCommandFault(PhoenixCommandIds.Ping, skipMatches == 0 ? rule : rule with { SkipMatches = skipMatches });

        for (var index = 0; index <= skipMatches + remainingCount; index++)
        {
            var (_, response) = await client.SendAndReadSingleAsync(PhoenixCommandIds.Ping, timeout: TimeSpan.FromSeconds(2));
            Assert.NotNull(response);
            var expected = index >= skipMatches && index < skipMatches + remainingCount
                ? PhoenixResponseType.CommandNotExecuted
                : PhoenixResponseType.Success;
            Assert.Equal(expected, response.ResponseType);
        }
    }

    [Fact]
    public async Task Primitive1_FrameAndAckInterference_SupportsNackDropAckAndCorruptCrc()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);

        // 1a. ReturnNack
        instrument.Faults.InjectFrameInterference(PhoenixCommandIds.Ping, new FrameInterferenceRule(ReturnNack: true));
        var (nackFrame, nackResp) = await client.SendAndReadSingleAsync(PhoenixCommandIds.Ping, timeout: TimeSpan.FromMilliseconds(300));
        Assert.NotNull(nackFrame);
        Assert.Equal(PhoenixMessageType.Nack, nackFrame.MessageType);
        Assert.Null(nackResp);

        // 1b. DropAck (response Data still arrives, no Ack frame preceded it)
        instrument.Faults.InjectFrameInterference(PhoenixCommandIds.Ping, new FrameInterferenceRule(DropAck: true));
        var (droppedAck, dataResp) = await client.SendAndReadSingleAsync(PhoenixCommandIds.Ping, timeout: TimeSpan.FromSeconds(2));
        Assert.Null(droppedAck);
        Assert.NotNull(dataResp);
        Assert.Equal(PhoenixResponseType.Success, dataResp.ResponseType);

        // 1c. CorruptResponseCrc (decoded frame has MessageType.Unknown due to CRC mismatch)
        instrument.Faults.InjectFrameInterference(PhoenixCommandIds.Ping, new FrameInterferenceRule(CorruptResponseCrc: true));
        var (ack, corruptedResp) = await client.SendAndReadSingleAsync(PhoenixCommandIds.Ping, timeout: TimeSpan.FromSeconds(2));
        Assert.NotNull(ack);
        Assert.Equal(PhoenixMessageType.Ack, ack.MessageType);
        Assert.NotNull(corruptedResp);
        Assert.Equal(PhoenixMessageType.Unknown, corruptedResp.RawFrame.MessageType);
    }

    [Fact]
    public async Task Primitive2_PassiveScanBarrier_DeterministicallyTestsFt09CancelVsCompletion()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Arm deterministic barrier before point index 10 of a 50-point passive scan.
        var barrier = instrument.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 10);

        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(450f, 401f, 1.0f))).ResponseType);

        // Wait deterministically for the background filler to produce exactly points [0..9] and block at index 10.
        await barrier.WaitUntilReachedAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));

        var partialRead = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        Assert.Equal(PhoenixResponseType.MoreData, partialRead.ResponseType);
        var partialPayload = PhoenixPayloadCodec.DecodePassiveScanReadResponse(partialRead.Data);
        Assert.Equal(10, partialPayload.Points.Count);

        // Issue CancelStop while blocked at the barrier -> must cancel filler cleanly without deadlock.
        var cancelResps = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.CancelStop,
            [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand]);
        Assert.Equal(PhoenixResponseType.Success, cancelResps[^1].ResponseType);

        // Final read at cursor=10 returns Success with 0 additional points (partial data preserved, scan finalized).
        var finalRead = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(10));
        Assert.Equal(PhoenixResponseType.Success, finalRead.ResponseType);
        Assert.Empty(PhoenixPayloadCodec.DecodePassiveScanReadResponse(finalRead.Data).Points);
    }

    [Fact]
    public async Task Primitive3_MidOperationDisconnect_SupportsDisconnectAfterAckAndBeforePassiveRead()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        // 3a. DisconnectAfterAck on a command
        await using (var client1 = new PhoenixTestClient())
        {
            await client1.ConnectAsync(instrument.Port);
            Assert.Equal(PhoenixResponseType.Success, await client1.LoginAsync());

            instrument.Faults.InjectCommandFault(PhoenixCommandIds.ReadPoint, new CommandFaultRule(DisconnectAfterAck: true));
            var (ack, resp) = await client1.SendAndReadSingleAsync(PhoenixCommandIds.ReadPoint, timeout: TimeSpan.FromSeconds(2));
            Assert.NotNull(ack);
            Assert.Equal(PhoenixMessageType.Ack, ack.MessageType);
            Assert.Null(resp);
            Assert.True(await client1.WaitForDisconnectAsync(TimeSpan.FromSeconds(2)));
        }

        await Task.Delay(50);

        // 3b. Disconnect right before the 2nd ScanPassiveRead (simulates FT-13/14/17 mid-scan drop)
        await using (var client2 = new PhoenixTestClient())
        {
            await client2.ConnectAsync(instrument.Port);
            Assert.Equal(PhoenixResponseType.Success, await client2.LoginAsync());

            instrument.Faults.InjectDisconnectBeforePassiveRead(readOrdinal: 2);
            Assert.Equal(PhoenixResponseType.Success, (await client2.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(500f, 400f, 1.0f))).ResponseType);

            await Task.Delay(30);

            // 1st read succeeds
            var firstRead = await client2.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(0));
            Assert.NotEqual(PhoenixResponseType.InvalidParameter, firstRead.ResponseType);
            var firstPayload = PhoenixPayloadCodec.DecodePassiveScanReadResponse(firstRead.Data);

            // 2nd read drops the TCP connection without Data response
            var (_, secondResp) = await client2.SendAndReadSingleAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest((uint)firstPayload.Points.Count),
                timeout: TimeSpan.FromSeconds(2));
            Assert.Null(secondResp);
            Assert.True(await client2.WaitForDisconnectAsync(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public async Task Primitive4_ForcedProtocolErrorAndSilentTimeout_OverrideCommandOutcome()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Forced SystemBusy
        instrument.Faults.InjectCommandFault(PhoenixCommandIds.ScanPassive, new CommandFaultRule(OverrideResponse: PhoenixResponseType.SystemBusy));
        var busyResp = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 380f, 1.0f));
        Assert.Equal(PhoenixResponseType.SystemBusy, busyResp.ResponseType);

        // Forced MotorRunTimeout
        instrument.Faults.InjectCommandFault(PhoenixCommandIds.SetGratingWavelength, new CommandFaultRule(OverrideResponse: PhoenixResponseType.MotorRunTimeout));
        var timeoutResp = await client.SendCommandAsync(PhoenixCommandIds.SetGratingWavelength, new byte[5]);
        Assert.Equal(PhoenixResponseType.MotorRunTimeout, timeoutResp.ResponseType);

        // Silent drop (ACK sent, no Data response)
        instrument.Faults.InjectCommandFault(PhoenixCommandIds.ReadPoint, new CommandFaultRule(DropSilently: true));
        var (ack, silentResp) = await client.SendAndReadSingleAsync(PhoenixCommandIds.ReadPoint, timeout: TimeSpan.FromMilliseconds(150));
        Assert.NotNull(ack);
        Assert.Null(silentResp);
    }

    [Fact]
    public async Task Primitive5_AccessoryFaults_DropLinearAccessoryAndFailAutoSamplerCommands()
    {
        // 5a. Linear Cell Changer silent drop toggle
        await using (var linearWs = new SimulatedWorkstation(new SimulatedWorkstationOptions
        {
            AttachedAccessory = AttachedAccessoryMode.LinearCellChanger,
            Mainboard = new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
        }))
        {
            linearWs.Start();
            await using var client = new PhoenixTestClient();
            await client.ConnectAsync(linearWs.Mainboard.Port);
            Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

            linearWs.Faults.SetLinearAccessorySilentDrop(true);
            var (ack, droppedResp) = await client.SendAndReadSingleAsync(
                PhoenixCommandIds.LinearAccessoryGetSysInfo,
                timeout: TimeSpan.FromMilliseconds(150));
            Assert.NotNull(ack);
            Assert.Null(droppedResp);

            linearWs.Faults.SetLinearAccessorySilentDrop(false);
            var recovered = await client.SendCommandAsync(PhoenixCommandIds.LinearAccessoryGetSysInfo);
            Assert.Equal(PhoenixResponseType.Success, recovered.ResponseType);
        }

        // 5b. Legacy AutoSampler forced ERROR and silent drop
        await using (var asWs = new SimulatedWorkstation(new SimulatedWorkstationOptions
        {
            AttachedAccessory = AttachedAccessoryMode.LegacyAutoSampler,
            Mainboard = new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
            AutoSampler = new AutoSamplerOptions { TimedOperationDuration = TimeSpan.Zero },
        }))
        {
            asWs.Start();
            await using var asClient = new AutoSamplerTestClient();
            await asClient.ConnectAsync(asWs.AutoSampler!.Port);

            asWs.Faults.InjectAutoSamplerFault("CONTROL:XYMOTOR:POSITION", new AutoSamplerFaultRule(ErrorResponse: "ERROR: Mechanical jam"));
            Assert.Equal("ERROR: Mechanical jam", await asClient.SendCommandAsync("CONTROL:XYMOTOR:POSITION 1,2"));

            asWs.Faults.InjectAutoSamplerFault("SYSTEM:ID?", new AutoSamplerFaultRule(DropSilently: true));
            Assert.Null(await asClient.SendCommandAsync("SYSTEM:ID?", timeout: TimeSpan.FromMilliseconds(150)));

            // Subsequent request succeeds once RemainingCount=1 was consumed
            Assert.Equal("S23Simulator", await asClient.SendCommandAsync("SYSTEM:ID?"));
        }
    }

    [Fact]
    public async Task Primitive6_PassiveReadValueMutation_MutatesSpecifiedRepeatReadWithoutCorruptingBuffer()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Arm barrier at point 10 so points [0..9] are deterministically buffered before any read.
        var barrier = instrument.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 10);
        instrument.Faults.InjectPassiveReadValueMutation(new PassiveReadValueMutationRule(
            TargetStartIndex: 0,
            ReadOrdinal: 2,
            PointOffsetInBatch: 1,
            WavelengthDeltaNm: 0.25f,
            SampleAdcDelta: 123,
            ReferenceAdcDelta: -45,
            RemainingCount: 1));

        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(500f, 480f, 1.0f))).ResponseType);

        await barrier.WaitUntilReachedAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));

        // 1st read at StartIndex=0: unmutated
        var read1 = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        Assert.Equal(PhoenixResponseType.MoreData, read1.ResponseType);
        var batch1 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(read1.Data);
        Assert.Equal(10, batch1.Points.Count);

        // 2nd read at StartIndex=0: point offset 1 mutated by exact deltas; point offset 0 untouched
        var read2 = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        Assert.Equal(PhoenixResponseType.MoreData, read2.ResponseType);
        var batch2 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(read2.Data);
        Assert.Equal(10, batch2.Points.Count);

        Assert.Equal(batch1.Points[0], batch2.Points[0]);
        Assert.Equal(batch1.Points[1].WavelengthNm + 0.25f, batch2.Points[1].WavelengthNm);
        Assert.Equal(batch1.Points[1].SampleAdc + 123, batch2.Points[1].SampleAdc);
        Assert.Equal(batch1.Points[1].ReferenceAdc - 45, batch2.Points[1].ReferenceAdc);

        // 3rd read at StartIndex=0: rule consumed, original buffered values intact
        var read3 = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        Assert.Equal(PhoenixResponseType.MoreData, read3.ResponseType);
        var batch3 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(read3.Data);
        Assert.Equal(batch1.Points[1], batch3.Points[1]);

        // Reset clears pending rules and releases barrier
        instrument.Faults.Reset();
    }
}
