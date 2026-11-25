using System.Buffers.Binary;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Tests.TestClients;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class PhoenixVirtualInstrumentTests
{
    [Fact]
    public async Task ConcurrentClients_WithInterleavedFragmentedFrames_DoNotCorruptEachOther()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            SerialNumber = "SIM-CONC-01",
            Model = "GA",
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var clientA = new PhoenixTestClient();
        await using var clientB = new PhoenixTestClient();
        await clientA.ConnectAsync(instrument.Port);
        await clientB.ConnectAsync(instrument.Port);

        var frameA = PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            clientA.NextSequence(),
            PhoenixCommandIds.GetSysInfo));
        var frameB = PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            clientB.NextSequence(),
            PhoenixCommandIds.Ping));

        // Interleave byte-by-byte fragmented frames across two independent connections.
        var sendA = clientA.SendFragmentedAsync(frameA, chunkSize: 1, TimeSpan.FromMilliseconds(1));
        var sendB = clientB.SendFragmentedAsync(frameB, chunkSize: 2, TimeSpan.FromMilliseconds(1));
        await Task.WhenAll(sendA, sendB);

        var respA = await ReadUntilDataAsync(clientA);
        var respB = await ReadUntilDataAsync(clientB);

        Assert.Equal(PhoenixCommandIds.GetSysInfo, respA.Command!.Id);
        Assert.Equal(PhoenixResponseType.Success, (PhoenixResponseType)respA.Command.Arguments.Span[0]);
        var sysInfo = PhoenixPayloadCodec.DecodeSystemInfo(respA.Command.Arguments.Span[1..]);
        Assert.Equal("SIM-CONC-01", sysInfo.SerialNumber);

        Assert.Equal(PhoenixCommandIds.Ping, respB.Command!.Id);
        Assert.Equal(PhoenixResponseType.Success, (PhoenixResponseType)respB.Command.Arguments.Span[0]);
    }

    [Fact]
    public async Task ExclusiveControllerLogin_IsInstrumentWide_AndReleasesOnDisconnectOrLogout()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var clientA = new PhoenixTestClient();
        await using var clientB = new PhoenixTestClient();
        await clientA.ConnectAsync(instrument.Port);
        await clientB.ConnectAsync(instrument.Port);

        // Before login, protected commands return NotLogin while ReadPointGuest succeeds.
        var unauthRead = await clientA.SendCommandAsync(PhoenixCommandIds.ReadPoint);
        Assert.Equal(PhoenixResponseType.NotLogin, unauthRead.ResponseType);

        var guestRead = await clientA.SendCommandAsync(PhoenixCommandIds.ReadPointGuest);
        Assert.Equal(PhoenixResponseType.Success, guestRead.ResponseType);
        Assert.Equal(8, guestRead.Data.Length);

        // Client A acquires instrument-wide exclusive controller ownership.
        Assert.Equal(PhoenixResponseType.Success, await clientA.LoginAsync("alice", 101));

        // Client B cannot log in while Client A holds ownership.
        Assert.Equal(PhoenixResponseType.LoginFailed, await clientB.LoginAsync("bob", 202));

        // GetUserInfo reports PcNet + "alice".
        var userInfo = await clientB.SendCommandAsync(PhoenixCommandIds.GetUserInfo);
        Assert.Equal(PhoenixResponseType.Success, userInfo.ResponseType);
        Assert.Equal((byte)PhoenixLoginSource.PcNet, userInfo.Data[0]);
        Assert.Equal("alice", System.Text.Encoding.UTF8.GetString(userInfo.Data, 1, userInfo.Data.Length - 1));

        // Client B cannot invoke protected commands either.
        var bRead = await clientB.SendCommandAsync(PhoenixCommandIds.ReadPoint);
        Assert.Equal(PhoenixResponseType.NotLogin, bRead.ResponseType);

        // Client A logs out -> Client B can acquire ownership.
        Assert.Equal(PhoenixResponseType.Success, await clientA.LogoutAsync("alice", 101));
        Assert.Equal(PhoenixResponseType.Success, await clientB.LoginAsync("bob", 202));

        // Disconnecting Client B releases ownership automatically for a new client C.
        await clientB.DisposeAsync();
        await Task.Delay(50);

        await using var clientC = new PhoenixTestClient();
        await clientC.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await clientC.LoginAsync("charlie", 303));
    }

    [Fact]
    public async Task CalibrationUnitMath_AndFastDarkParamOffsets_AreConsistentAndBugFixed()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Write two distinct calibration segments (bounds in 0.01 nm):
        //   [190.00..350.00 nm] -> 0.04 nm/step
        //   [350.00..1100.00 nm] -> 0.05 nm/step
        List<CalibrationSegment> segments =
        [
            new(19000, 35000, 0.04f),
            new(35000, 110000, 0.05f),
        ];
        var writeCal = await client.SendCommandAsync(
            PhoenixCommandIds.WriteCalibrationParameters,
            PhoenixPayloadCodec.EncodeCalibrationParameters(segments));
        Assert.Equal(PhoenixResponseType.Success, writeCal.ResponseType);

        var readCal = await client.SendCommandAsync(PhoenixCommandIds.ReadCalibrationParameters);
        var decodedSegments = PhoenixPayloadCodec.DecodeCalibrationParameters(readCal.Data);
        Assert.Equal(2, decodedSegments.Count);
        Assert.Equal(0.05f, decodedSegments[1].FactorNmPerStep);

        // Set grating motor param: maxPos = 30000, offsetMicrosteps = 1000 (home = 500 steps).
        var motorParamArgs = new byte[7];
        motorParamArgs[0] = (byte)PhoenixMotorType.Grating;
        BinaryPrimitives.WriteInt32LittleEndian(motorParamArgs.AsSpan(1, 4), 30000);
        BinaryPrimitives.WriteInt16LittleEndian(motorParamArgs.AsSpan(5, 2), 1000);
        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(PhoenixCommandIds.SetMotorParam, motorParamArgs)).ResponseType);

        // Reset grating -> must land at home = offsetMicrosteps / 2 = 500 steps (0 nm).
        var resetResponses = await client.SendStreamingCommandAsync(PhoenixCommandIds.MotorReset, [(byte)PhoenixMotorType.Grating]);
        Assert.Equal(PhoenixResponseType.Success, resetResponses[^1].ResponseType);

        var homeStepsResp = await client.SendCommandAsync(PhoenixCommandIds.GetMotorCurrentSteps, [(byte)PhoenixMotorType.Grating]);
        Assert.Equal(500, BinaryPrimitives.ReadInt32LittleEndian(homeStepsResp.Data));

        // Move grating to 600.00 nm -> must match segment 2 (0.05 nm/step), NOT legacy Pomelo's unit-mismatch fallback to segment 1.
        // Expected step = 500 + (600 / 0.05) = 12500.
        var setWlArgs = new byte[5];
        setWlArgs[0] = (byte)PhoenixGratingMotorType.Grating;
        BinaryPrimitives.WriteInt32LittleEndian(setWlArgs.AsSpan(1, 4), 60000);
        var wlResponses = await client.SendStreamingCommandAsync(PhoenixCommandIds.SetGratingWavelength, setWlArgs);
        Assert.Equal(PhoenixResponseType.Success, wlResponses[^1].ResponseType);

        var actualStepsResp = await client.SendCommandAsync(PhoenixCommandIds.GetMotorCurrentSteps, [(byte)PhoenixMotorType.Grating]);
        Assert.Equal(12500, BinaryPrimitives.ReadInt32LittleEndian(actualStepsResp.Data));

        var actualWlResp = await client.SendCommandAsync(PhoenixCommandIds.GetGratingWavelength, [(byte)PhoenixGratingMotorType.Grating]);
        Assert.Equal(600.0f, BinaryPrimitives.ReadSingleLittleEndian(actualWlResp.Data), precision: 2);

        // Verify SetFastDarkParam / GetFastDarkParam preserves BOTH sample and reference values (fixing Pomelo's offset-0 overwrite bug).
        var setDarkArgs = PhoenixPayloadCodec.EncodePointPair(12345, 67890);
        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(PhoenixCommandIds.SetFastDarkParam, setDarkArgs)).ResponseType);

        var getDarkResp = await client.SendCommandAsync(PhoenixCommandIds.GetFastDarkParam);
        var (sampleDark, refDark) = PhoenixPayloadCodec.DecodePointPair(getDarkResp.Data);
        Assert.Equal(12345, sampleDark);
        Assert.Equal(67890, refDark);
    }

    [Fact]
    public async Task VirtualReboot_ResetsInMemoryStateAndDisconnects_WithoutKillingProcess()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync("reboot-user", 7));

        // Mutate lamp change point before reboot.
        var setLampCp = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.SetLampChangePoint,
            PhoenixPayloadCodec.EncodeInt32(410));
        Assert.Equal(PhoenixResponseType.Success, setLampCp[^1].ResponseType);

        // Trigger virtual reboot.
        var rebootResp = await client.SendCommandAsync(PhoenixCommandIds.Reboot);
        Assert.Equal(PhoenixResponseType.Success, rebootResp.ResponseType);

        // Session must be disconnected cleanly by the virtual instrument.
        Assert.True(await client.WaitForDisconnectAsync(TimeSpan.FromSeconds(3)));

        // Reconnect and verify state was reset (default lamp change point 340 and no active login).
        await using var clientAfter = new PhoenixTestClient();
        await clientAfter.ConnectAsync(instrument.Port);

        var lampCpAfter = await clientAfter.SendCommandAsync(PhoenixCommandIds.GetLampChangePoint);
        Assert.Equal(340, BinaryPrimitives.ReadInt32LittleEndian(lampCpAfter.Data));

        var userInfoAfter = await clientAfter.SendCommandAsync(PhoenixCommandIds.GetUserInfo);
        Assert.Equal((byte)PhoenixLoginSource.Idle, userInfoAfter.Data[0]);
    }

    [Fact]
    public async Task LogoutDuringActiveScan_ReturnsSystemBusyAndPreservesExclusiveControl()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var clientA = new PhoenixTestClient();
        await using var clientB = new PhoenixTestClient();
        await clientA.ConnectAsync(instrument.Port);
        await clientB.ConnectAsync(instrument.Port);

        Assert.Equal(PhoenixResponseType.Success, await clientA.LoginAsync("alice", 101));

        // Client A starts a passive time scan -> whole instrument becomes Busy.
        var startResp = await clientA.SendCommandAsync(
            PhoenixCommandIds.TimeScanPassive,
            PhoenixPayloadCodec.EncodeUInt32(100));
        Assert.Equal(PhoenixResponseType.Success, startResp.ResponseType);

        var stateFromA = await clientA.SendCommandAsync(PhoenixCommandIds.GetSysState);
        Assert.Equal((byte)PhoenixSystemState.Busy, stateFromA.Data[0]);
        var stateFromB = await clientB.SendCommandAsync(PhoenixCommandIds.GetSysState);
        Assert.Equal((byte)PhoenixSystemState.Busy, stateFromB.Data[0]);

        // Logout while an operation is active must be rejected with SystemBusy without releasing ownership.
        Assert.Equal(PhoenixResponseType.SystemBusy, await clientA.LogoutAsync("alice", 101));

        // Client B still cannot steal ownership or cancel Client A's operation.
        Assert.Equal(PhoenixResponseType.LoginFailed, await clientB.LoginAsync("bob", 202));
        var cancelByB = await clientB.SendCommandAsync(
            PhoenixCommandIds.CancelStop,
            [PhoenixCommandIds.TimeScanPassive.Command, PhoenixCommandIds.TimeScanPassive.SubCommand]);
        Assert.Equal(PhoenixResponseType.NotLogin, cancelByB.ResponseType);

        // Instrument remains Busy for Client A.
        var stillBusy = await clientA.SendCommandAsync(PhoenixCommandIds.GetSysState);
        Assert.Equal((byte)PhoenixSystemState.Busy, stillBusy.Data[0]);

        // Client A cancels the scan cleanly -> instrument returns to Idle.
        var cancelByA = await clientA.SendStreamingCommandAsync(
            PhoenixCommandIds.CancelStop,
            [PhoenixCommandIds.TimeScanPassive.Command, PhoenixCommandIds.TimeScanPassive.SubCommand]);
        Assert.Equal(PhoenixResponseType.Success, cancelByA[^1].ResponseType);

        var idleState = await clientB.SendCommandAsync(PhoenixCommandIds.GetSysState);
        Assert.Equal((byte)PhoenixSystemState.Idle, idleState.Data[0]);

        // Now Client A can log out and Client B can take control and start its own scan.
        Assert.Equal(PhoenixResponseType.Success, await clientA.LogoutAsync("alice", 101));
        Assert.Equal(PhoenixResponseType.Success, await clientB.LoginAsync("bob", 202));

        var scanByB = await clientB.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 395f, 1.0f));
        Assert.Equal(PhoenixResponseType.Success, scanByB.ResponseType);
    }

    [Fact]
    public async Task AbruptDisconnectDuringActiveScan_CancelsBackgroundTaskBeforeReleasingControl()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);

        await using var observer = new PhoenixTestClient();
        await observer.ConnectAsync(instrument.Port);

        await using (var clientA = new PhoenixTestClient())
        {
            await clientA.ConnectAsync(instrument.Port);
            Assert.Equal(PhoenixResponseType.Success, await clientA.LoginAsync("alice", 101));
            Assert.Equal(PhoenixResponseType.Success, (await clientA.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(450f, 400f, 1.0f))).ResponseType);

            await barrier.WaitUntilReachedAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
            var busyState = await observer.SendCommandAsync(PhoenixCommandIds.GetSysState);
            Assert.Equal((byte)PhoenixSystemState.Busy, busyState.Data[0]);
        }

        // Wait until disconnect cleanup releases controller ownership, then verify instrument is already Idle.
        var released = false;
        for (var i = 0; i < 40; i++)
        {
            var userInfo = await observer.SendCommandAsync(PhoenixCommandIds.GetUserInfo);
            if (userInfo.Data[0] == (byte)PhoenixLoginSource.Idle)
            {
                var sysState = await observer.SendCommandAsync(PhoenixCommandIds.GetSysState);
                Assert.Equal((byte)PhoenixSystemState.Idle, sysState.Data[0]);
                released = true;
                break;
            }

            await Task.Delay(20);
        }

        Assert.True(released, "Controller ownership was not released after abrupt disconnect.");

        Assert.Equal(PhoenixResponseType.Success, await observer.LoginAsync("bob", 202));
        var secondScan = await observer.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(420f, 415f, 1.0f));
        Assert.Equal(PhoenixResponseType.Success, secondScan.ResponseType);
    }

    private static async Task<PhoenixFrame> ReadUntilDataAsync(PhoenixTestClient client)
    {
        for (var i = 0; i < 4; i++)
        {
            var frame = await client.TryReadNextFrameAsync(TimeSpan.FromSeconds(3));
            Assert.NotNull(frame);
            if (frame.MessageType == PhoenixMessageType.Data)
            {
                return frame;
            }
        }

        throw new InvalidOperationException("Did not receive a Data frame.");
    }
}
