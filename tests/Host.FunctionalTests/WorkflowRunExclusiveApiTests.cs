using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;
[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Exclusive")]
public sealed class WorkflowRunExclusiveApiTests : WorkflowRunApiTestBase
{
    [PostgresRequiredTheory]
    [InlineData(AcquisitionState.Unknown, "Unknown", "Instrument link interrupted during passive scan.")]
    [InlineData(AcquisitionState.Interrupted, "Interrupted", "Instrument link interrupted during passive scan.")]
    [InlineData(AcquisitionState.Completed, "IncompleteSpectrum", "原谱覆盖不完整。")]
    public async Task LostAdmissionResponseRecoversOriginalScanAndPublishesOnlyReadablePartialSpectrum(
        AcquisitionState acquisitionState, string failureCode, string failureReason)
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var options = new PhoenixInstrumentOptions { Port = 0, SerialNumber = "SIM-CHIANTI", InitialPowerOnCalibrated = true }
            .ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        await using var simulator = new PhoenixVirtualInstrument(options);
        simulator.Start();
        var deviceDirectory = Directory.CreateTempSubdirectory("fp-chianti-recovery-");
        var journalPath = Path.Combine(deviceDirectory.FullName, "journal.db");
        using var deviceLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(journalPath),
            LockDirectory = deviceDirectory.FullName,
        });
        await using var device = await PhoenixResidentSession.StartStrictAsync(deviceLock, journalPath, new PhoenixConnectionOptions
        {
            Port = simulator.Port, ExpectedSerialNumber = options.SerialNumber, ExpectedModel = options.Model,
        });
        var disconnectAfterSampling = acquisitionState != AcquisitionState.Completed;
        Task? physicalDispatch = null;
        var boundary = new SimulatedScanBoundary
        {
            LoseAdmissionResponse = true,
            HideAcquisitionLookup = true,
            Dispatch = (request, acquisition, ct) => physicalDispatch =
                DispatchScanAsync(device, simulator, request, acquisition, disconnectAfterSampling, ct),
        };
        string runUrl;
        string scanKey;
        await using (var app = await storage.StartServerAsync(boundary))
        {
            using var client = app.GetTestClient();
            var sampleId = await CreateSampleAsync(client);
            var revisionId = await PublishStandardAsync(client);
            var run = await StartRunAsync(client, sampleId, revisionId);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

            var uncertain = (await WaitForPhaseAsync(client, runUrl, "NeedsAttention"))["scan"]!;
            Assert.Equal("SubmissionUncertain", uncertain["failureCode"]!.GetValue<string>());
            scanKey = uncertain["idempotencyKey"]!.GetValue<string>();
            Assert.Equal(Assert.Single(boundary.Requests).IdempotencyKey, scanKey);
            Assert.Null(uncertain["evidence"]);
        }

        await Assert.IsAssignableFrom<Task>(physicalDispatch);
        var admitted = Assert.IsType<AcquisitionRecord>(boundary.Acquisition);
        var journal = Assert.IsType<CommandJournalRecord>(
            await device.Journal.GetOperationAsync(admitted.OperationId!.Value.ToString("D")));
        Assert.Equal(disconnectAfterSampling ? JournalExecutionState.Interrupted : JournalExecutionState.Completed, journal.State);
        var received = disconnectAfterSampling ? journal.ObservedPoints : 83u;
        Assert.InRange(received, 1u, 400u);
        var original = admitted with
        {
            State = acquisitionState,
            CoverageState = SpectrumCoverageState.Partial,
            ReceivedPointCount = (int)received,
            ArtifactId = Guid.NewGuid(),
            FailureReason = failureReason,
        };
        boundary.Acquisition = original;
        boundary.HideAcquisitionLookup = false;
        await using var restarted = await storage.StartServerAsync(boundary);
        using var reopened = restarted.GetTestClient();
        var observed = await WaitForRunAsync(reopened, runUrl, run => run["scan"]?["evidence"] is not null);
        Assert.Equal("ScanNeedsAttention", observed["status"]!.GetValue<string>());
        Assert.Equal("scan", observed["currentStep"]!["id"]!.GetValue<string>());
        var scan = observed["scan"]!;
        Assert.Equal(scanKey, scan["idempotencyKey"]!.GetValue<string>());
        Assert.Equal("chianti-simulator", scan["target"]!["instrumentId"]!.GetValue<string>());
        Assert.Equal(failureCode, scan["failureCode"]!.GetValue<string>());
        Assert.Contains(failureReason, scan["reason"]!.GetValue<string>());
        Assert.Null(scan["output"]);
        Assert.Equal(original.AcquisitionId, scan["evidence"]!["acquisitionId"]!.GetValue<Guid>());
        Assert.Equal(original.RequestId, scan["evidence"]!["requestId"]!.GetValue<Guid>());
        Assert.Equal(original.OperationId, scan["evidence"]!["operationId"]!.GetValue<Guid>());
        Assert.Equal(acquisitionState.ToString(), scan["evidence"]!["acquisitionState"]!.GetValue<string>());
        Assert.Equal("Partial", scan["evidence"]!["coverageState"]!.GetValue<string>());
        Assert.Equal((int)received, scan["evidence"]!["receivedPointCount"]!.GetValue<int>());
        Assert.Equal(401, scan["evidence"]!["expectedPointCount"]!.GetValue<int>());
        Assert.Null(scan["evidence"]!["artifactId"]);

        var artifactUrl = $"/api/acquisitions/{original.AcquisitionId}/sp";
        using var unavailable = await reopened.GetAsync(artifactUrl);
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        boundary.ArtifactReadable = true;
        var readable = await WaitForRunAsync(reopened, runUrl, run => run["scan"]?["evidence"]?["artifactId"] is not null);
        Assert.Equal(original.ArtifactId, readable["scan"]!["evidence"]!["artifactId"]!.GetValue<Guid>());
        Assert.Equal("ScanNeedsAttention", readable["status"]!.GetValue<string>());
        Assert.Equal(failureCode, readable["scan"]!["failureCode"]!.GetValue<string>());
        Assert.Equal(original.OperationId, readable["scan"]!["evidence"]!["operationId"]!.GetValue<Guid>());
        Assert.Null(readable["scan"]!["output"]);
        Assert.Equal(new byte[] { 1 }, await reopened.GetByteArrayAsync(artifactUrl));

        using var replay = await reopened.PostAsJsonAsync($"{runUrl}/scan", new { instrumentId = "chianti-simulator" });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(readable, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Single(boundary.Requests);
        Assert.Equal(1, simulator.Faults.ObservedPassiveScanCommands);
    }

    private static async Task DispatchScanAsync(PhoenixResidentSession device, PhoenixVirtualInstrument simulator,
        StartAcquisitionRequest request, AcquisitionRecord acquisition, bool disconnectAfterSampling, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var barrier = disconnectAfterSampling ? simulator.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 83) : null;
        var operationId = acquisition.OperationId!.Value.ToString("D");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1",
            request.StartWavelengthNm, request.EndWavelengthNm, request.IntervalNm, request.ScanSpeedCode);
        var dispatch = await device.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            operationId, request.IdempotencyKey, "PassiveScan", "v1", digest, device.Store.HostGeneration,
            request.StartWavelengthNm, request.EndWavelengthNm, request.IntervalNm, (PhoenixScanSpeed)request.ScanSpeedCode),
            timeout.Token);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        if (barrier is not null)
        {
            try
            {
                await barrier.WaitUntilReachedAsync(timeout.Token);
                while ((await device.Journal.GetOperationAsync(operationId, timeout.Token))?.ObservedPoints is not > 0)
                {
                    await Task.Delay(20, timeout.Token);
                }
                simulator.Faults.InjectDisconnectBeforePassiveRead(readOrdinal: 1);
            }
            finally
            {
                barrier.Release();
            }
        }
        await dispatch.CompletionTask!.WaitAsync(timeout.Token);
        if (disconnectAfterSampling)
        {
            Assert.True(device.Journal.RequiresRecoveryConfirmationFlag);
        }
    }

}
