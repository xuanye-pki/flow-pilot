using System.Buffers.Binary;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.InstrumentSimulator.Tests.TestClients;

namespace FlowPilot.InstrumentSimulator.Tests;

public sealed class PassiveScanAndSelfCheckTests
{
    [Fact]
    public async Task PassiveWavelengthScan_SupportsPagedReadIdempotentRetryAndRewindError()
    {
        var source = new InMemorySpectrumSource(
            InMemorySpectrumSource.CreateFlatAbsorbance("flat", 300.0, 400.0, 1.0, 0.5));

        await using var instrument = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions
            {
                IgnoreScanSpeed = true,
                MoreDataCompletionDelay = TimeSpan.Zero,
            },
            source);
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Start 101-point passive scan (400 -> 300 nm, interval 1.0 nm -> > 2 pages of 41 points).
        var startResp = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 300f, 1.0f));
        Assert.Equal(PhoenixResponseType.Success, startResp.ResponseType);

        // Page 1 at index 0 -> should return up to 41 points.
        var page1 = await ReadPassiveUntilNonEmptyAsync(client, 0);
        Assert.Equal(PhoenixResponseType.MoreData, page1.ResponseType);
        var payload1 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(page1.Data);
        Assert.Equal(0u, payload1.StartIndex);
        Assert.True(payload1.Points.Count is > 0 and <= PhoenixPayloadCodec.MaxScanBatchPoints);

        // Idempotent retry at the same StartIndex=0 must succeed with identical points (since not yet advanced).
        var page1Retry = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        var payload1Retry = PhoenixPayloadCodec.DecodePassiveScanReadResponse(page1Retry.Data);
        Assert.Equal(payload1.Points.Count, payload1Retry.Points.Count);
        Assert.Equal(payload1.Points[0], payload1Retry.Points[0]);

        // Advance cursor to next index -> previous points [0..nextIndex) are evicted.
        var nextIndex = (uint)payload1.Points.Count;
        var page2 = await ReadPassiveUntilNonEmptyAsync(client, nextIndex);
        var payload2 = PhoenixPayloadCodec.DecodePassiveScanReadResponse(page2.Data);
        Assert.Equal(nextIndex, payload2.StartIndex);
        Assert.NotEmpty(payload2.Points);

        // Rewinding behind evicted index 0 must return InvalidParameter.
        var rewind = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0));
        Assert.Equal(PhoenixResponseType.InvalidParameter, rewind.ResponseType);

        // Drain the rest of the 101 points until Success.
        var allPoints = new List<WavelengthPoint>();
        allPoints.AddRange(payload1.Points);
        allPoints.AddRange(payload2.Points);
        var cursor = nextIndex + (uint)payload2.Points.Count;
        var lastType = page2.ResponseType;

        while (lastType == PhoenixResponseType.MoreData)
        {
            var resp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(cursor));
            lastType = resp.ResponseType;
            var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
            allPoints.AddRange(decoded.Points);
            cursor += (uint)decoded.Points.Count;
            if (decoded.Points.Count == 0 && lastType == PhoenixResponseType.MoreData)
            {
                await Task.Delay(5);
            }
        }

        Assert.Equal(PhoenixResponseType.Success, lastType);
        Assert.Equal(101, allPoints.Count);
        Assert.Equal(400f, allPoints[0].WavelengthNm, precision: 2);
        Assert.Equal(300f, allPoints[^1].WavelengthNm, precision: 2);
    }

    [Fact]
    public async Task PassiveWavelengthScan_RetainsLastGratingWavelengthAndReadPointSamplesLiveValue()
    {
        var source = new InMemorySpectrumSource(new SourceSpectrum(
            "slope",
            SpectrumAxisKind.WavelengthNm,
            SpectrumQuantityKind.Absorbance,
            [200.0, 400.0],
            [0.2, 0.8]));

        await using var instrument = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions
            {
                IgnoreScanSpeed = true,
                MoreDataCompletionDelay = TimeSpan.Zero,
            },
            source);
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        var startResp = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 300f, 10.0f));
        Assert.Equal(PhoenixResponseType.Success, startResp.ResponseType);

        uint cursor = 0;
        PhoenixResponseType lastType = PhoenixResponseType.MoreData;
        while (lastType == PhoenixResponseType.MoreData)
        {
            var resp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(cursor));
            lastType = resp.ResponseType;
            var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
            cursor += (uint)decoded.Points.Count;
            if (decoded.Points.Count == 0 && lastType == PhoenixResponseType.MoreData)
            {
                await Task.Delay(5);
            }
        }

        Assert.Equal(PhoenixResponseType.Success, lastType);

        var wlResp = await client.SendCommandAsync(
            PhoenixCommandIds.GetGratingWavelength,
            [(byte)PhoenixGratingMotorType.Grating]);
        Assert.Equal(PhoenixResponseType.Success, wlResp.ResponseType);
        Assert.Equal(300f, BinaryPrimitives.ReadSingleLittleEndian(wlResp.Data), precision: 2);

        var pointResp = await client.SendCommandAsync(PhoenixCommandIds.ReadPoint, []);
        Assert.Equal(PhoenixResponseType.Success, pointResp.ResponseType);
        var (sampleAdc, refAdc) = PhoenixPayloadCodec.DecodePointPair(pointResp.Data);
        var liveAbsorbance = -Math.Log10((double)sampleAdc / refAdc);
        Assert.Equal(0.5, liveAbsorbance, precision: 3);
    }

    [Fact]
    public async Task TimeScanPassive_StreamsPointsAndStopsCleanlyWithCancelStopTwoPhaseEcho()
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

        // Start passive time scan with 100 ms interval.
        var startResp = await client.SendCommandAsync(
            PhoenixCommandIds.TimeScanPassive,
            PhoenixPayloadCodec.EncodeUInt32(100));
        Assert.Equal(PhoenixResponseType.Success, startResp.ResponseType);

        // Wait until at least one point is available.
        TimeScanPassiveReadPayload? firstBatch = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var readResp = await client.SendCommandAsync(
                PhoenixCommandIds.TimeScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(0));
            var parsed = PhoenixPayloadCodec.DecodeTimeScanPassiveReadResponse(readResp.Data);
            if (parsed.Points.Count > 0)
            {
                firstBatch = parsed;
                break;
            }

            await Task.Delay(10);
        }

        Assert.NotNull(firstBatch);
        Assert.NotEmpty(firstBatch.Points);

        // CancelStop (0x06/0x02) must return MoreData + Success BOTH echoing [0x02, 0x13].
        var cancelResponses = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.CancelStop,
            [PhoenixCommandIds.TimeScanPassive.Command, PhoenixCommandIds.TimeScanPassive.SubCommand]);
        Assert.Equal(2, cancelResponses.Count);
        Assert.Equal(PhoenixResponseType.MoreData, cancelResponses[0].ResponseType);
        Assert.Equal(new byte[] { 0x02, 0x13 }, cancelResponses[0].Data);
        Assert.Equal(PhoenixResponseType.Success, cancelResponses[1].ResponseType);
        Assert.Equal(new byte[] { 0x02, 0x13 }, cancelResponses[1].Data);

        // Drain remaining buffered points after cancel until Success is returned.
        var cursor = (uint)firstBatch.Points.Count;
        var finalType = PhoenixResponseType.MoreData;
        for (var i = 0; i < 10 && finalType == PhoenixResponseType.MoreData; i++)
        {
            var drainResp = await client.SendCommandAsync(
                PhoenixCommandIds.TimeScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(cursor));
            finalType = drainResp.ResponseType;
            var decoded = PhoenixPayloadCodec.DecodeTimeScanPassiveReadResponse(drainResp.Data);
            cursor += (uint)decoded.Points.Count;
        }

        Assert.Equal(PhoenixResponseType.Success, finalType);
    }

    [Fact]
    public async Task DisconnectClearsPassiveBufferByDefault_AndPreservesWhenConfigured()
    {
        // Case 1: Default ClearPassiveBufferOnDisconnect = true
        await using (var defaultInst = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        }))
        {
            defaultInst.Start();
            await using (var c1 = new PhoenixTestClient())
            {
                await c1.ConnectAsync(defaultInst.Port);
                Assert.Equal(PhoenixResponseType.Success, await c1.LoginAsync());
                Assert.Equal(PhoenixResponseType.Success, (await c1.SendCommandAsync(
                    PhoenixCommandIds.ScanPassive,
                    PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 390f, 1.0f))).ResponseType);
                await Task.Delay(40);
            }

            await Task.Delay(50);

            await using var c2 = new PhoenixTestClient();
            await c2.ConnectAsync(defaultInst.Port);
            Assert.Equal(PhoenixResponseType.Success, await c2.LoginAsync());
            var readAfterReconnect = await c2.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(0));
            Assert.Equal(PhoenixResponseType.InvalidParameter, readAfterReconnect.ResponseType);
        }

        // Case 2: ClearPassiveBufferOnDisconnect = false (for S0 firmware behavior verification)
        await using (var persistInst = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        }))
        {
            persistInst.Start();
            await using (var c1 = new PhoenixTestClient())
            {
                await c1.ConnectAsync(persistInst.Port);
                Assert.Equal(PhoenixResponseType.Success, await c1.LoginAsync());
                Assert.Equal(PhoenixResponseType.Success, (await c1.SendCommandAsync(
                    PhoenixCommandIds.ScanPassive,
                    PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 390f, 1.0f))).ResponseType);
                await Task.Delay(40);
            }

            await Task.Delay(50);

            await using var c2 = new PhoenixTestClient();
            await c2.ConnectAsync(persistInst.Port);
            Assert.Equal(PhoenixResponseType.Success, await c2.LoginAsync());
            var readAfterReconnect = await c2.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(0));
            Assert.Equal(PhoenixResponseType.Success, readAfterReconnect.ResponseType);
            var payload = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readAfterReconnect.Data);
            Assert.Equal(11, payload.Points.Count);
        }
    }

    [Fact]
    public async Task OpticalSelfCheck_ConvergesOnZeroOrderAndD2Peak656nm_AndReadsDarkShutter()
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

        // Stage 1: Reset grating and query motor offset + calibration factor.
        var reset = await client.SendStreamingCommandAsync(PhoenixCommandIds.MotorReset, [(byte)PhoenixMotorType.Grating]);
        Assert.Equal(PhoenixResponseType.Success, reset[^1].ResponseType);

        var motorParam = await client.SendCommandAsync(PhoenixCommandIds.GetMotorParam, [(byte)PhoenixMotorType.Grating]);
        var offsetMicrosteps = BinaryPrimitives.ReadInt16LittleEndian(motorParam.Data.AsSpan(4, 2));

        var calResp = await client.SendCommandAsync(PhoenixCommandIds.ReadCalibrationParameters);
        var calSegments = PhoenixPayloadCodec.DecodeCalibrationParameters(calResp.Data);
        var factor = calSegments.First(s => 65610 >= s.StartWavelengthCentiNm && 65610 <= s.EndWavelengthCentiNm).FactorNmPerStep;

        // Stage 2: Scan around zero-order offset via MoveGratingByStep (0x01/0x0B) and locate energy peak.
        var zeroOrderStep = offsetMicrosteps / AnalyticalEnergyCurves.MicrostepsPerStep;
        var zeroOrderPoints = await RunStepEnergyScanAsync(client, zeroOrderStep - 30, zeroOrderStep + 30, microstepInterval: 2);
        var zeroOrderPeak = zeroOrderPoints.MaxBy(p => p.SampleAdc);
        Assert.True(Math.Abs(zeroOrderPeak.Microstep - offsetMicrosteps) <= 2);
        Assert.True(zeroOrderPeak.SampleAdc > 500_000);

        // Stage 3: Scan around D2 656.1 nm emission peak and verify convergence.
        var expectedD2Microstep = offsetMicrosteps + (656.1 / factor * AnalyticalEnergyCurves.MicrostepsPerStep);
        var expectedD2Step = (int)Math.Round(expectedD2Microstep / AnalyticalEnergyCurves.MicrostepsPerStep);
        var d2Points = await RunStepEnergyScanAsync(client, expectedD2Step - 30, expectedD2Step + 30, microstepInterval: 2);
        var d2Peak = d2Points.MaxBy(p => p.SampleAdc);
        Assert.True(Math.Abs(d2Peak.Microstep - expectedD2Microstep) <= 2.5);
        Assert.True(d2Peak.SampleAdc > 400_000);

        // Stage 4: Move filter to dark shutter (index 8) and verify low dark ADC reading.
        var moveDark = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.MovePositionIndex,
            [(byte)PhoenixMotorType.Filter, AnalyticalEnergyCurves.DarkFilterPositionIndex]);
        Assert.Equal(PhoenixResponseType.Success, moveDark[^1].ResponseType);

        var darkPoint = await client.SendCommandAsync(PhoenixCommandIds.ReadPoint);
        var (darkSample, darkRef) = PhoenixPayloadCodec.DecodePointPair(darkPoint.Data);
        Assert.Equal(1200, darkSample);
        Assert.Equal(1100, darkRef);

        // Stage 5: Active Scan (0x02/0x01) sanity check as used during self-check/diagnostic scans.
        var moveOpen = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.MovePositionIndex,
            [(byte)PhoenixMotorType.Filter, 0]);
        Assert.Equal(PhoenixResponseType.Success, moveOpen[^1].ResponseType);

        var activeResponses = await client.SendStreamingCommandAsync(
            PhoenixCommandIds.ScanActive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(660f, 650f, 1.0f));
        var activePoints = activeResponses.SelectMany(r => PhoenixPayloadCodec.DecodeWavelengthPoints(r.Data)).ToList();
        Assert.Equal(11, activePoints.Count);
        Assert.Equal(PhoenixResponseType.Success, activeResponses[^1].ResponseType);
    }

    [Fact]
    public async Task WineAnalysisCsvFixture_RoundTripsAccuratelyOverTcpPassiveScan()
    {
        var csvPath = Path.Combine(FindRepositoryRoot(), "tests", "fixtures", "wine-analysis", "samples", "pinot-nero.csv");
        Assert.True(File.Exists(csvPath), $"Fixture file not found at {csvPath}");

        var fixtureSpectrum = InMemorySpectrumSource.LoadFromCsv(csvPath);
        Assert.Equal(401, fixtureSpectrum.AxisAscending.Length);

        var source = new InMemorySpectrumSource(fixtureSpectrum);
        await using var instrument = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions
            {
                IgnoreScanSpeed = true,
                JitterMode = SignalJitterMode.None,
                MoreDataCompletionDelay = TimeSpan.Zero,
            },
            source);
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // Scan 780 -> 380 nm at 1 nm interval (401 points, matching wine-analysis fixture domain).
        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(780f, 380f, 1.0f))).ResponseType);

        var received = new List<WavelengthPoint>();
        uint cursor = 0;
        var lastType = PhoenixResponseType.MoreData;
        while (lastType == PhoenixResponseType.MoreData)
        {
            var resp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(cursor));
            lastType = resp.ResponseType;
            var payload = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
            received.AddRange(payload.Points);
            cursor += (uint)payload.Points.Count;
            if (payload.Points.Count == 0 && lastType == PhoenixResponseType.MoreData)
            {
                await Task.Delay(5);
            }
        }

        Assert.Equal(401, received.Count);

        // Verify reconstructed absorbance from ADC (-log10(Sample/Ref)) matches the fixture within 1e-4 AU.
        var expectedByWl = new Dictionary<int, double>();
        for (var i = 0; i < fixtureSpectrum.AxisAscending.Length; i++)
        {
            expectedByWl[(int)Math.Round(fixtureSpectrum.AxisAscending[i])] = fixtureSpectrum.PrimaryValues[i];
        }

        foreach (var point in received)
        {
            var wlKey = (int)Math.Round(point.WavelengthNm);
            Assert.True(expectedByWl.TryGetValue(wlKey, out var expectedAbs));
            var measuredAbs = -Math.Log10(point.SampleAdc / (double)point.ReferenceAdc);
            Assert.True(
                Math.Abs(measuredAbs - expectedAbs) < 1e-4,
                $"Absorbance mismatch at {wlKey} nm: expected {expectedAbs:F6}, got {measuredAbs:F6}");
        }
    }

    [Fact]
    public async Task GenerateWavelengthScan_SmallIntervalLongRange_ProducesExact91001PointsWithoutDrift()
    {
        var spectrum = InMemorySpectrumSource.CreateFlatAbsorbance("flat", 190.0, 1100.0, 1.0, 0.25);
        var synthesizer = new SignalSynthesizer(SignalJitterMode.None, randomSeed: 42);

        // 190..1100 nm @ 0.01 nm must produce exact 91,001 points both ascending and descending (not 90,922 from float drift).
        var ascending = synthesizer.GenerateWavelengthScan(
            spectrum,
            190.0f,
            1100.0f,
            0.01f,
            darkSignalEnabled: false,
            sampleDarkOffset: 0,
            referenceDarkOffset: 0,
            PhoenixAutoZeroMode.Sample);
        Assert.Equal(91_001, ascending.Count);
        Assert.Equal(190.0f, ascending[0].WavelengthNm);
        Assert.Equal(313.45f, ascending[12_345].WavelengthNm, precision: 3);
        Assert.Equal(645.0f, ascending[45_500].WavelengthNm, precision: 3);
        Assert.Equal(1100.0f, ascending[^1].WavelengthNm);

        var descending = synthesizer.GenerateWavelengthScan(
            spectrum,
            1100.0f,
            190.0f,
            0.01f,
            darkSignalEnabled: false,
            sampleDarkOffset: 0,
            referenceDarkOffset: 0,
            PhoenixAutoZeroMode.Sample);
        Assert.Equal(91_001, descending.Count);
        Assert.Equal(1100.0f, descending[0].WavelengthNm);
        Assert.Equal(645.0f, descending[45_500].WavelengthNm, precision: 3);
        Assert.Equal(190.0f, descending[^1].WavelengthNm);

        // Verify over TCP Passive Scan (501 points: 400.00 -> 405.00 nm @ 0.01 nm).
        await using var instrument = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions
            {
                IgnoreScanSpeed = true,
                MoreDataCompletionDelay = TimeSpan.Zero,
            },
            new InMemorySpectrumSource(spectrum));
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        var startResp = await client.SendCommandAsync(
            PhoenixCommandIds.ScanPassive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(400.00f, 405.00f, 0.01f));
        Assert.Equal(PhoenixResponseType.Success, startResp.ResponseType);

        var received = new List<WavelengthPoint>();
        uint cursor = 0;
        var lastType = PhoenixResponseType.MoreData;
        while (lastType == PhoenixResponseType.MoreData)
        {
            var readResp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(cursor));
            lastType = readResp.ResponseType;
            var payload = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readResp.Data);
            received.AddRange(payload.Points);
            cursor += (uint)payload.Points.Count;
            if (payload.Points.Count == 0 && lastType == PhoenixResponseType.MoreData)
            {
                await Task.Delay(5);
            }
        }

        Assert.Equal(501, received.Count);
        Assert.Equal(400.0f, received[0].WavelengthNm);
        Assert.Equal(402.50f, received[250].WavelengthNm, precision: 3);
        Assert.Equal(405.0f, received[^1].WavelengthNm);
    }

    [Fact]
    public async Task ActiveTimeScanAndActiveWavelengthScan_StopCleanlyOnCancelStopWithoutFabricatingCancelledFrame()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            IgnoreScanSpeed = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        await using var client = new PhoenixTestClient();
        await using var observer = new PhoenixTestClient();
        await client.ConnectAsync(instrument.Port);
        await observer.ConnectAsync(instrument.Port);
        Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync());

        // 1) Active Time Scan (0x02/0x02) + CancelStop (0x06/0x02)
        await client.SendRawBytesAsync(PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            client.NextSequence(),
            PhoenixCommandIds.TimeScanActive,
            PhoenixPayloadCodec.EncodeUInt32(80))));

        // Wait for at least one MoreData point from TimeScanActive.
        var gotMoreData = false;
        for (var i = 0; i < 20; i++)
        {
            var frame = await client.TryReadNextFrameAsync(TimeSpan.FromSeconds(2));
            Assert.NotNull(frame);
            if (frame.MessageType == PhoenixMessageType.Data && frame.Command?.Id == PhoenixCommandIds.TimeScanActive)
            {
                var code = (PhoenixResponseType)frame.Command.Arguments.Span[0];
                Assert.Equal(PhoenixResponseType.MoreData, code);
                gotMoreData = true;
                break;
            }
        }

        Assert.True(gotMoreData);
        Assert.Equal((byte)PhoenixSystemState.Busy, (await observer.SendCommandAsync(PhoenixCommandIds.GetSysState)).Data[0]);

        // Cancel TimeScanActive and verify CancelStop finishes cleanly with no fabricated Cancelled(99) frame.
        await CancelActiveCommandAndVerifyNoCancelledFrameAsync(client, PhoenixCommandIds.TimeScanActive);
        Assert.Equal((byte)PhoenixSystemState.Idle, (await observer.SendCommandAsync(PhoenixCommandIds.GetSysState)).Data[0]);

        // 2) Active Wavelength Scan (0x02/0x01) + CancelStop (0x06/0x02)
        var speedResp = await client.SendCommandAsync(PhoenixCommandIds.SetScanSpeed, [(byte)PhoenixScanSpeed.Speed2880]);
        Assert.Equal(PhoenixResponseType.Success, speedResp.ResponseType);

        await client.SendRawBytesAsync(PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            client.NextSequence(),
            PhoenixCommandIds.ScanActive,
            PhoenixPayloadCodec.EncodeScanRangeRequest(190f, 490f, 1.0f))));

        var gotScanBatch = false;
        for (var i = 0; i < 20; i++)
        {
            var frame = await client.TryReadNextFrameAsync(TimeSpan.FromSeconds(3));
            Assert.NotNull(frame);
            if (frame.MessageType == PhoenixMessageType.Data && frame.Command?.Id == PhoenixCommandIds.ScanActive)
            {
                var code = (PhoenixResponseType)frame.Command.Arguments.Span[0];
                Assert.Equal(PhoenixResponseType.MoreData, code);
                gotScanBatch = true;
                break;
            }
        }

        Assert.True(gotScanBatch);
        Assert.Equal((byte)PhoenixSystemState.Busy, (await observer.SendCommandAsync(PhoenixCommandIds.GetSysState)).Data[0]);

        await CancelActiveCommandAndVerifyNoCancelledFrameAsync(client, PhoenixCommandIds.ScanActive);
        Assert.Equal((byte)PhoenixSystemState.Idle, (await observer.SendCommandAsync(PhoenixCommandIds.GetSysState)).Data[0]);
        Assert.Equal(PhoenixResponseType.Success, (await client.SendCommandAsync(PhoenixCommandIds.ReadPoint)).ResponseType);
        Assert.Equal(PhoenixResponseType.Success, await client.LogoutAsync());
    }

    private static async Task CancelActiveCommandAndVerifyNoCancelledFrameAsync(
        PhoenixTestClient client,
        PhoenixCommandId targetCommand)
    {
        await client.SendRawBytesAsync(PhoenixFrameCodec.Encode(PhoenixFrame.CreateData(
            PhoenixDeviceType.PcSom,
            PhoenixDeviceType.Mainboard,
            client.NextSequence(),
            PhoenixCommandIds.CancelStop,
            new byte[] { targetCommand.Command, targetCommand.SubCommand })));

        var sawCancelMoreData = false;
        var sawCancelSuccess = false;
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);

        while (!sawCancelSuccess && DateTimeOffset.UtcNow < deadline)
        {
            var frame = await client.TryReadNextFrameAsync(TimeSpan.FromSeconds(2));
            Assert.NotNull(frame);
            if (frame.MessageType != PhoenixMessageType.Data || frame.Command is null)
            {
                continue;
            }

            var code = (PhoenixResponseType)frame.Command.Arguments.Span[0];
            Assert.NotEqual(PhoenixResponseType.Cancelled, code);

            if (frame.Command.Id == PhoenixCommandIds.CancelStop)
            {
                Assert.Equal(
                    new byte[] { targetCommand.Command, targetCommand.SubCommand },
                    frame.Command.Arguments.Span[1..].ToArray());
                if (code == PhoenixResponseType.MoreData)
                {
                    sawCancelMoreData = true;
                }
                else if (code == PhoenixResponseType.Success)
                {
                    sawCancelSuccess = true;
                }
            }
        }

        Assert.True(sawCancelMoreData, "CancelStop did not emit MoreData.");
        Assert.True(sawCancelSuccess, "CancelStop did not emit Success.");

        // Confirm no stray Cancelled(99) or further active scan frames arrive after CancelStop Success.
        var trailing = await client.TryReadNextFrameAsync(TimeSpan.FromMilliseconds(80));
        Assert.Null(trailing);
    }

    [Fact]
    public async Task PassiveScanInitializationFailure_ReleasesInstrumentBusyStateAndReturnsError()
    {
        // Case 1: ScanPassive fails initialization because default spectrum is TimeMs rather than WavelengthNm.
        var timeOnlySource = new InMemorySpectrumSource(new SourceSpectrum(
            "time-only",
            SpectrumAxisKind.TimeMs,
            SpectrumQuantityKind.Absorbance,
            [0.0, 100.0],
            [0.1, 0.2]));

        await using (var timeMismatchInst = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
            timeOnlySource))
        {
            timeMismatchInst.Start();

            await using var client = new PhoenixTestClient();
            await client.ConnectAsync(timeMismatchInst.Port);
            Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync("user-a", 1));

            var failResp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(400f, 380f, 1.0f));
            Assert.Equal(PhoenixResponseType.FileFormatMismatch, failResp.ResponseType);

            // Busy state must be released immediately; instrument is Idle and Logout succeeds.
            var stateResp = await client.SendCommandAsync(PhoenixCommandIds.GetSysState);
            Assert.Equal((byte)PhoenixSystemState.Idle, stateResp.Data[0]);
            Assert.Equal(PhoenixResponseType.Success, await client.LogoutAsync("user-a", 1));
        }

        // Case 2: TimeScanPassive fails initialization when ISpectrumSource throws an unexpected exception.
        await using (var throwingInst = new PhoenixVirtualInstrument(
            new PhoenixInstrumentOptions { MoreDataCompletionDelay = TimeSpan.Zero },
            new ThrowingSpectrumSource()))
        {
            throwingInst.Start();

            await using var client = new PhoenixTestClient();
            await client.ConnectAsync(throwingInst.Port);
            Assert.Equal(PhoenixResponseType.Success, await client.LoginAsync("user-b", 2));

            var failResp = await client.SendCommandAsync(
                PhoenixCommandIds.TimeScanPassive,
                PhoenixPayloadCodec.EncodeUInt32(100));
            Assert.Equal(PhoenixResponseType.Failure, failResp.ResponseType);

            var stateResp = await client.SendCommandAsync(PhoenixCommandIds.GetSysState);
            Assert.Equal((byte)PhoenixSystemState.Idle, stateResp.Data[0]);
            Assert.Equal(PhoenixResponseType.Success, await client.LogoutAsync("user-b", 2));
        }
    }

    private sealed class ThrowingSpectrumSource : ISpectrumSource
    {
        public bool TryGetSpectrum(string sampleName, out SourceSpectrum spectrum)
        {
            spectrum = default!;
            return false;
        }

        public SourceSpectrum GetDefaultSpectrum()
            => throw new IOException("Simulated spectrum store read failure.");
    }

    private static async Task<PhoenixCommandResponse> ReadPassiveUntilNonEmptyAsync(PhoenixTestClient client, uint startIndex)
    {
        for (var i = 0; i < 40; i++)
        {
            var resp = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(startIndex));
            var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(resp.Data);
            if (decoded.Points.Count > 0 || resp.ResponseType != PhoenixResponseType.MoreData)
            {
                return resp;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"Timed out waiting for passive scan points at startIndex={startIndex}.");
    }

    private static async Task<List<StepPoint>> RunStepEnergyScanAsync(
        PhoenixTestClient client,
        int startSteps,
        int endSteps,
        short microstepInterval)
    {
        var args = new byte[11];
        args[0] = (byte)PhoenixGratingMotorType.Grating;
        BinaryPrimitives.WriteInt32LittleEndian(args.AsSpan(1, 4), startSteps);
        BinaryPrimitives.WriteInt32LittleEndian(args.AsSpan(5, 4), endSteps);
        BinaryPrimitives.WriteInt16LittleEndian(args.AsSpan(9, 2), microstepInterval);

        var responses = await client.SendStreamingCommandAsync(PhoenixCommandIds.MoveGratingByStep, args);
        Assert.Equal(PhoenixResponseType.Success, responses[^1].ResponseType);
        return [.. responses.SelectMany(r => PhoenixPayloadCodec.DecodeStepPoints(r.Data))];
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FlowPilot.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FlowPilot.sln from test base directory.");
    }
}
