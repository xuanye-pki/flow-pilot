using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using FlowPilot.Modules.Measurement.Application;
using FlowPilot.Modules.Measurement.Application.Ports;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Measurement.Domain;
using FlowPilot.Modules.Measurement.Infrastructure.Persistence;

namespace FlowPilot.Modules.Measurement.Tests;

public sealed class MeasurementAcquisitionTransactionTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StartAcquisition_ArmsInSharedTransactionAndSignalsOnlyAfterCommit()
    {
        var harness = new Harness();
        var request = CreateValidRequest("idem-accept-1");

        var result = await harness.Service.StartAcquisitionAsync(request);

        Assert.Equal(StartAcquisitionStatus.Accepted, result.Status);
        Assert.NotNull(result.Acquisition);
        Assert.Equal(AcquisitionState.Armed, result.Acquisition.State);

        Assert.Single(harness.UnitOfWork.Transactions);
        var tx = harness.UnitOfWork.Transactions[0];
        Assert.Equal(1, tx.CommitCount);
        Assert.Equal(0, tx.RollbackCount);
        Assert.True(tx.Disposed);

        Assert.Same(tx.Connection, harness.InstrumentPort.CapturedArmConnection);
        Assert.Same(tx.Transaction, harness.InstrumentPort.CapturedArmTransaction);

        Assert.Equal(
            [
                "tx.begin",
                "lock.request",
                "readiness.check",
                "insert.request",
                "insert.acquisition",
                "instrument.arm",
                "mark.armed",
                "get.by_id",
                "tx.commit",
                "signal.work",
                "event.updated",
            ],
            harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenArmRejected_RollsBackAndDoesNotSignalOrPublish()
    {
        var harness = new Harness
        {
            InstrumentPort =
            {
                ArmResult = new ArmInstrumentOperationOutcome(
                    PortArmStatus.InstrumentBusy,
                    AuthorityEpoch: 3,
                    OperationVersion: 0,
                    DiagnosticMessage: "Instrument busy."),
            },
        };

        var result = await harness.Service.StartAcquisitionAsync(CreateValidRequest("idem-busy-1"));

        Assert.Equal(StartAcquisitionStatus.InstrumentBusy, result.Status);
        Assert.Null(result.Acquisition);
        Assert.Equal("Instrument busy.", result.ErrorMessage);

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.True(tx.Disposed);
        Assert.DoesNotContain("mark.armed", harness.Trace);
        Assert.DoesNotContain("signal.work", harness.Trace);
        Assert.DoesNotContain("event.updated", harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenIdempotentReplayMatches_CommitsWithoutCheckingReadinessOrArming()
    {
        var request = CreateValidRequest("idem-replay-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var existingAcq = CreateAcquisitionRecord(AcquisitionState.Armed, snapshot, request.InstrumentId!);
        var harness = new Harness();
        harness.UnitOfWork.ExistingRequest = new AcquisitionRequestRow(
            existingAcq.RequestId,
            request.IdempotencyKey,
            existingAcq.InstrumentId,
            request.SampleLabel,
            JsonSerializer.Serialize(snapshot, JsonOptions),
            "Armed",
            Version: 2);
        harness.UnitOfWork.StoredAcquisition = existingAcq;

        var result = await harness.Service.StartAcquisitionAsync(request);

        Assert.Equal(StartAcquisitionStatus.IdempotentReplay, result.Status);
        Assert.Equal(existingAcq.AcquisitionId, result.Acquisition?.AcquisitionId);

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(1, tx.CommitCount);
        Assert.Equal(0, tx.RollbackCount);
        Assert.DoesNotContain("readiness.check", harness.Trace);
        Assert.DoesNotContain("instrument.arm", harness.Trace);
        Assert.DoesNotContain("insert.request", harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenIdempotentReplayConflicts_RollsBackAndReturnsConflict()
    {
        var request = CreateValidRequest("idem-conflict-1");
        var differentSnapshot = PassiveScanMethodRules.CreateSnapshot(request with { EndWavelengthNm = 350.0 });
        var harness = new Harness();
        harness.UnitOfWork.ExistingRequest = new AcquisitionRequestRow(
            Guid.NewGuid(),
            request.IdempotencyKey,
            request.InstrumentId!,
            request.SampleLabel,
            JsonSerializer.Serialize(differentSnapshot, JsonOptions),
            "Armed",
            Version: 1);

        var result = await harness.Service.StartAcquisitionAsync(request);

        Assert.Equal(StartAcquisitionStatus.IdempotencyConflict, result.Status);
        Assert.Null(result.Acquisition);

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.DoesNotContain("instrument.arm", harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenPublicationNotReady_RollsBackBeforeInsertOrArm()
    {
        var harness = new Harness
        {
            ScientificDataPort =
            {
                Readiness = new ArtifactPublicationReadiness(false, "Storage root is not writable."),
            },
        };

        var result = await harness.Service.StartAcquisitionAsync(CreateValidRequest("idem-not-ready-1"));

        Assert.Equal(StartAcquisitionStatus.GateClosed, result.Status);
        Assert.Equal("Storage root is not writable.", result.ErrorMessage);

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.DoesNotContain("insert.request", harness.Trace);
        Assert.DoesNotContain("instrument.arm", harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenDuplicateKeyRaceOccurs_RollsBackAndReplaysWinner()
    {
        var request = CreateValidRequest("idem-race-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var winner = CreateAcquisitionRecord(AcquisitionState.Armed, snapshot, request.InstrumentId!);
        var harness = new Harness();
        harness.UnitOfWork.InsertRequestException =
            new DuplicateAcquisitionRequestException(request.IdempotencyKey, new InvalidOperationException("23505"));
        harness.ReadQueries.ByIdempotencyKey = winner;

        var result = await harness.Service.StartAcquisitionAsync(request);

        Assert.Equal(StartAcquisitionStatus.IdempotentReplay, result.Status);
        Assert.Equal(winner.AcquisitionId, result.Acquisition?.AcquisitionId);

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.True(tx.Disposed);
        Assert.DoesNotContain("instrument.arm", harness.Trace);
    }

    [Fact]
    public async Task StartAcquisition_WhenInstrumentArmReturnsIdempotencyConflict_RollsBackWithNoneTokenAndReturnsConflict()
    {
        var harness = new Harness
        {
            InstrumentPort =
            {
                ArmResult = new ArmInstrumentOperationOutcome(PortArmStatus.IdempotencyConflict, 1, 0, "Duplicate op."),
            },
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await harness.Service.StartAcquisitionAsync(CreateValidRequest("idem-arm-conflict-1"), cts.Token);

        Assert.Equal(StartAcquisitionStatus.IdempotencyConflict, result.Status);
        Assert.Null(result.Acquisition);
        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.False(Assert.Single(tx.RollbackTokens).CanBeCanceled);
    }

    [Fact]
    public async Task StartAcquisition_WhenArmThrows_RollsBackAndRethrowsWithoutSignal()
    {
        var harness = new Harness
        {
            InstrumentPort =
            {
                ArmException = new InvalidOperationException("boom"),
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Service.StartAcquisitionAsync(CreateValidRequest("idem-throw-1")));

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.True(tx.Disposed);
        Assert.DoesNotContain("signal.work", harness.Trace);
        Assert.DoesNotContain("event.updated", harness.Trace);
    }

    [Fact]
    public async Task AdvancePending_DoesNotHoldTransactionAcrossDeviceHostOrStorageCalls()
    {
        var request = CreateValidRequest("idem-advance-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var pending = CreateAcquisitionRecord(AcquisitionState.Completing, snapshot, request.InstrumentId!, opId);
        var harness = new Harness();
        harness.ReadQueries.Pending = [pending];
        harness.UnitOfWork.StoredAcquisition = pending;
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            pending.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Unknown,
            Version: 3,
            StatusDetail: "Disconnected mid-scan");
        harness.ScientificDataPort.StagedPoints = [new SpectrumPointDto(500.0, 0.42)];

        var count = await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        Assert.Equal(1, count);
        Assert.Equal(0, harness.UnitOfWork.ActiveTransactionCount);

        var sealIndex = harness.Trace.IndexOf("storage.seal");
        var beginIndex = harness.Trace.IndexOf("tx.begin");
        var commitIndex = harness.Trace.IndexOf("tx.commit");
        var eventIndex = harness.Trace.IndexOf("event.updated");
        var releaseIndex = harness.Trace.IndexOf("instrument.release_slot");

        Assert.True(sealIndex >= 0 && beginIndex > sealIndex, "SealAndPublish must complete before opening settlement tx.");
        Assert.True(commitIndex > beginIndex, "Settlement tx must commit.");
        Assert.True(eventIndex > commitIndex, "Event publication must happen after commit.");
        Assert.True(releaseIndex > commitIndex, "Releasing active operation slot must happen after commit.");
    }

    [Fact]
    public async Task StopAcquisition_WhenTimedOutIsolatedAndNonTerminal_MarksOperationUnknownAndSignals()
    {
        var request = CreateValidRequest("idem-stop-timeout-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var running = CreateAcquisitionRecord(AcquisitionState.Running, snapshot, request.InstrumentId!, opId);
        var harness = new Harness();
        harness.ReadQueries.ById = running;
        harness.InstrumentPort.StopResult = new StopInstrumentScanOutcome(
            PortStopStatus.TimedOutIsolated,
            EvidenceGap: true,
            ObservedPoints: 12,
            Detail: "Stop timed out.");
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            running.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 2,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Running,
            Version: 4,
            StatusDetail: null);

        var result = await harness.Service.StopAcquisitionAsync(running.AcquisitionId, "Abort scan");

        Assert.Equal(StopAcquisitionStatus.StopRequested, result.Status);
        var advance = Assert.Single(harness.InstrumentPort.AdvanceCommands);
        Assert.Equal(PortOperationExecutionState.Unknown, advance.TargetState);
        Assert.Equal(4, advance.ExpectedVersion);
        Assert.Contains("signal.work", harness.Trace);
    }

    [Fact]
    public async Task AdvancePending_WhenArmedAndAlreadyFoundOnHost_ReconcilesWithoutReplayingDispatch()
    {
        var request = CreateValidRequest("idem-ft13-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var armed = CreateAcquisitionRecord(AcquisitionState.Armed, snapshot, request.InstrumentId!, opId);
        var harness = new Harness();
        harness.ReadQueries.Pending = [armed];
        harness.UnitOfWork.StoredAcquisition = armed;
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            armed.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Armed,
            Version: 2,
            StatusDetail: null);
        harness.InstrumentPort.QueryResult = new QueryInstrumentOperationOutcome(
            Reachable: true,
            Found: true,
            PortOperationExecutionState.Running,
            HostGeneration: 3,
            ConnectionGeneration: 5,
            ObservedPoints: 4,
            UnackedChunkCount: 0,
            EvidenceGap: false);

        var count = await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        Assert.Equal(1, count);
        Assert.Equal(0, harness.InstrumentPort.DispatchCount);
        var advance = Assert.Single(harness.InstrumentPort.AdvanceCommands);
        Assert.Equal(PortOperationExecutionState.Running, advance.TargetState);
        Assert.Equal(3, advance.HostGeneration);
        Assert.Contains("storage.ensure_commit", harness.Trace);
        Assert.Contains("transition.state", harness.Trace);
    }

    [Fact]
    public async Task AdvancePending_WhenCompletingWithZeroPointsAndCompletedEvidence_DowngradesToFailedAndClosesCommit()
    {
        var request = CreateValidRequest("idem-empty-complete-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var completing = CreateAcquisitionRecord(AcquisitionState.Completing, snapshot, request.InstrumentId!, opId);
        var harness = new Harness();
        harness.ReadQueries.Pending = [completing];
        harness.UnitOfWork.StoredAcquisition = completing;
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            completing.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Completed,
            Version: 5,
            StatusDetail: null);
        harness.ScientificDataPort.StagedPoints = [];

        var count = await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        Assert.Equal(1, count);
        Assert.Contains("storage.close_failed", harness.Trace);
        Assert.DoesNotContain("storage.seal", harness.Trace);
        Assert.DoesNotContain("instrument.release_slot", harness.Trace);
        Assert.Equal(AcquisitionState.Failed, harness.UnitOfWork.StoredAcquisition?.State);
        Assert.Equal(SpectrumCoverageState.None, harness.UnitOfWork.StoredAcquisition?.CoverageState);
        Assert.Equal("No spectrum points received.", harness.UnitOfWork.StoredAcquisition?.FailureReason);
    }

    [Fact]
    public async Task AdvancePending_WhenDispatchRejectedAndVersionStale_TreatsRefreshedTerminalOperationAsSettled()
    {
        var request = CreateValidRequest("idem-dispatch-reject-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var armed = CreateAcquisitionRecord(AcquisitionState.Armed, snapshot, request.InstrumentId!, opId);
        var harness = new Harness();
        harness.ReadQueries.Pending = [armed];
        harness.UnitOfWork.StoredAcquisition = armed;
        var initialEvidence = new InstrumentOperationEvidence(
            opId,
            armed.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Armed,
            Version: 2,
            StatusDetail: null);
        harness.InstrumentPort.EvidenceSequence.Enqueue(initialEvidence);
        harness.InstrumentPort.EvidenceSequence.Enqueue(initialEvidence with
        {
            State = PortOperationExecutionState.Unknown,
            Version = 3,
        });
        harness.InstrumentPort.QueryResult = new QueryInstrumentOperationOutcome(
            Reachable: true,
            Found: false,
            PortOperationExecutionState.Prepared,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            ObservedPoints: 0,
            UnackedChunkCount: 0,
            EvidenceGap: false);
        harness.InstrumentPort.DispatchResult = new DispatchInstrumentScanOutcome(
            PortDispatchStatus.RejectedNotExecuted,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            Detail: "Rejected before start.");
        harness.InstrumentPort.AdvanceResult = new AdvanceInstrumentOperationOutcome(false, "Version conflict");

        var count = await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        Assert.Equal(1, count);
        Assert.Equal(1, harness.InstrumentPort.DispatchCount);
        Assert.Equal(AcquisitionState.Failed, harness.UnitOfWork.StoredAcquisition?.State);
        Assert.Equal("Rejected before start.", harness.UnitOfWork.StoredAcquisition?.FailureReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PostgresPersistenceTypes_RejectBlankConnectionString(string connectionString)
    {
        Assert.Throws<ArgumentException>(() => new PostgresMeasurementUnitOfWork(connectionString));
        Assert.Throws<ArgumentException>(() => new PostgresMeasurementReadQueries(connectionString));
    }

    [Fact]
    public async Task AdvancePending_WhenSettleCasConflictsAndStillNonTerminal_RollsBackRereadsSignalsAndDoesNotPublishOrRelease()
    {
        var request = CreateValidRequest("idem-settle-cas-open-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var completing = CreateAcquisitionRecord(AcquisitionState.Completing, snapshot, request.InstrumentId!, opId);
        var newerNonTerminal = completing with { Version = completing.Version + 1 };
        var harness = new Harness();
        harness.ReadQueries.Pending = [completing];
        harness.ReadQueries.ById = newerNonTerminal;
        harness.UnitOfWork.StoredAcquisition = completing;
        harness.UnitOfWork.SettleResult = false;
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            completing.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Unknown,
            Version: 3,
            StatusDetail: "Disconnected mid-scan");
        harness.ScientificDataPort.StagedPoints = [new SpectrumPointDto(500.0, 0.42)];

        await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.Contains("settle", harness.Trace);
        Assert.Contains("read.by_id", harness.Trace);
        Assert.Contains("signal.work", harness.Trace);
        Assert.DoesNotContain("event.updated", harness.Trace);
        Assert.DoesNotContain("instrument.release_slot", harness.Trace);
    }

    [Fact]
    public async Task AdvancePending_WhenSettleCasConflictsAndAlreadyTerminal_RollsBackWithoutSignalingOrPublishing()
    {
        var request = CreateValidRequest("idem-settle-cas-terminal-1");
        var snapshot = PassiveScanMethodRules.CreateSnapshot(request);
        var opId = Guid.NewGuid();
        var completing = CreateAcquisitionRecord(AcquisitionState.Completing, snapshot, request.InstrumentId!, opId);
        var alreadySettled = completing with { State = AcquisitionState.Completed, Version = completing.Version + 1 };
        var harness = new Harness();
        harness.ReadQueries.Pending = [completing];
        harness.ReadQueries.ById = alreadySettled;
        harness.UnitOfWork.StoredAcquisition = completing;
        harness.UnitOfWork.SettleResult = false;
        harness.InstrumentPort.Evidence = new InstrumentOperationEvidence(
            opId,
            completing.InstrumentId,
            Guid.NewGuid(),
            AuthorityEpoch: 1,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            PortOperationExecutionState.Unknown,
            Version: 3,
            StatusDetail: "Disconnected mid-scan");
        harness.ScientificDataPort.StagedPoints = [new SpectrumPointDto(500.0, 0.42)];

        await harness.Service.AdvancePendingAcquisitionsOnceAsync();

        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.Contains("read.by_id", harness.Trace);
        Assert.DoesNotContain("signal.work", harness.Trace);
        Assert.DoesNotContain("event.updated", harness.Trace);
        Assert.DoesNotContain("instrument.release_slot", harness.Trace);
    }

    private static StartAcquisitionRequest CreateValidRequest(string idempotencyKey) =>
        new(
            IdempotencyKey: idempotencyKey,
            InstrumentId: "inst-test-1",
            StartWavelengthNm: 600.0,
            EndWavelengthNm: 400.0,
            IntervalNm: 1.0,
            ScanSpeedCode: 7,
            SampleLabel: "Sample-A");

    private static AcquisitionRecord CreateAcquisitionRecord(
        AcquisitionState state,
        PassiveScanMethodSnapshot snapshot,
        string instrumentId,
        Guid? operationId = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new AcquisitionRecord(
            AcquisitionId: Guid.NewGuid(),
            RequestId: Guid.NewGuid(),
            InstrumentId: instrumentId,
            OperationId: operationId ?? Guid.NewGuid(),
            SampleLabel: "Sample-A",
            MethodSnapshot: snapshot,
            CoverageState: SpectrumCoverageState.None,
            ReceivedPointCount: 0,
            ExpectedPointCount: snapshot.ExpectedPointCount,
            ArtifactId: null,
            State: state,
            FailureReason: null,
            Version: 2,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);
    }

    private sealed class Harness
    {
        public List<string> Trace { get; } = [];
        public FakeUnitOfWork UnitOfWork { get; }
        public FakeReadQueries ReadQueries { get; }
        public FakeInstrumentPort InstrumentPort { get; }
        public FakeScientificDataPort ScientificDataPort { get; }
        public FakeSignalDispatcher SignalDispatcher { get; }
        public FakeEventPublisher EventPublisher { get; }
        public MeasurementAcquisitionService Service { get; }

        public Harness()
        {
            UnitOfWork = new FakeUnitOfWork(Trace);
            ReadQueries = new FakeReadQueries(Trace);
            InstrumentPort = new FakeInstrumentPort(Trace, UnitOfWork);
            ScientificDataPort = new FakeScientificDataPort(Trace, UnitOfWork);
            SignalDispatcher = new FakeSignalDispatcher(Trace);
            EventPublisher = new FakeEventPublisher(Trace);
            Service = new MeasurementAcquisitionService(
                new MeasurementPersistenceOptions { ConnectionString = "Host=unused", DefaultInstrumentId = "inst-test-1" },
                new MeasurementAdvancementOptions { EnableBackgroundWorker = false },
                UnitOfWork,
                ReadQueries,
                InstrumentPort,
                ScientificDataPort,
                SignalDispatcher,
                EventPublisher);
        }
    }

    private sealed class FakeUnitOfWork(List<string> trace) : IMeasurementUnitOfWork
    {
        public List<FakeTransaction> Transactions { get; } = [];
        public int ActiveTransactionCount { get; private set; }
        public AcquisitionRequestRow? ExistingRequest { get; set; }
        public AcquisitionRecord? StoredAcquisition { get; set; }
        public Exception? InsertRequestException { get; set; }
        public bool SettleResult { get; set; } = true;

        public Task<IMeasurementTransaction> BeginAsync(
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
            CancellationToken ct = default)
        {
            trace.Add("tx.begin");
            ActiveTransactionCount++;
            var tx = new FakeTransaction(trace, this);
            Transactions.Add(tx);
            return Task.FromResult<IMeasurementTransaction>(tx);
        }

        public void OnDisposed() => ActiveTransactionCount--;
    }

    private sealed class FakeTransaction : IMeasurementTransaction
    {
        private readonly List<string> _trace;
        private readonly FakeUnitOfWork _owner;

        public FakeTransaction(List<string> trace, FakeUnitOfWork owner)
        {
            _trace = trace;
            _owner = owner;
            Connection = new FakeDbConnection();
            Transaction = new FakeDbTransaction(Connection);
            Acquisitions = new FakeAcquisitionRepository(trace, owner);
        }

        public DbConnection Connection { get; }
        public DbTransaction Transaction { get; }
        public IMeasurementAcquisitionRepository Acquisitions { get; }
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public bool Disposed { get; private set; }

        public Task CommitAsync(CancellationToken ct = default)
        {
            CommitCount++;
            _trace.Add("tx.commit");
            return Task.CompletedTask;
        }

        public List<CancellationToken> RollbackTokens { get; } = [];

        public Task RollbackAsync(CancellationToken ct = default)
        {
            RollbackCount++;
            RollbackTokens.Add(ct);
            _trace.Add("tx.rollback");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (!Disposed)
            {
                Disposed = true;
                _owner.OnDisposed();
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeAcquisitionRepository(List<string> trace, FakeUnitOfWork owner)
        : IMeasurementAcquisitionRepository
    {
        public Task<AcquisitionRequestRow?> LockRequestByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
        {
            trace.Add("lock.request");
            return Task.FromResult(owner.ExistingRequest);
        }

        public Task<AcquisitionRecord?> GetByIdAsync(Guid acquisitionId, CancellationToken ct = default)
        {
            trace.Add("get.by_id");
            return Task.FromResult(owner.StoredAcquisition);
        }

        public Task<AcquisitionRecord?> GetByRequestIdAsync(Guid requestId, CancellationToken ct = default)
        {
            trace.Add("get.by_request_id");
            return Task.FromResult(owner.StoredAcquisition);
        }

        public Task InsertRequestAsync(NewAcquisitionRequest request, CancellationToken ct = default)
        {
            trace.Add("insert.request");
            if (owner.InsertRequestException is not null)
            {
                throw owner.InsertRequestException;
            }

            return Task.CompletedTask;
        }

        public Task InsertAcquisitionAsync(NewAcquisition acquisition, CancellationToken ct = default)
        {
            trace.Add("insert.acquisition");
            var snapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(acquisition.MethodSnapshotJson, JsonOptions)!;
            var now = DateTimeOffset.UtcNow;
            owner.StoredAcquisition = new AcquisitionRecord(
                acquisition.AcquisitionId,
                acquisition.RequestId,
                acquisition.InstrumentId,
                OperationId: null,
                acquisition.SampleLabel,
                snapshot,
                SpectrumCoverageState.None,
                0,
                acquisition.ExpectedPointCount,
                ArtifactId: null,
                AcquisitionState.Accepted,
                FailureReason: null,
                Version: 1,
                now,
                now);
            return Task.CompletedTask;
        }

        public Task MarkArmedAsync(Guid requestId, Guid acquisitionId, Guid operationId, CancellationToken ct = default)
        {
            trace.Add("mark.armed");
            if (owner.StoredAcquisition is not null)
            {
                owner.StoredAcquisition = owner.StoredAcquisition with
                {
                    OperationId = operationId,
                    State = AcquisitionState.Armed,
                    Version = owner.StoredAcquisition.Version + 1,
                };
            }

            return Task.CompletedTask;
        }

        public Task<int> UpdateDeviceEvidenceAsync(Guid acquisitionId, long expectedVersion, OpticalVerificationEvidence deviceEvidence, CancellationToken ct = default)
        {
            trace.Add("update.evidence");
            return Task.FromResult(1);
        }

        public Task UpdateProgressAsync(Guid acquisitionId, long expectedVersion, int receivedPointCount, SpectrumCoverageState coverage, CancellationToken ct = default)
        {
            trace.Add("update.progress");
            return Task.CompletedTask;
        }

        public Task TransitionStateAsync(Guid acquisitionId, long expectedVersion, AcquisitionState targetState, CancellationToken ct = default)
        {
            trace.Add("transition.state");
            return Task.CompletedTask;
        }

        public Task<bool> SettleAsync(
            Guid requestId,
            Guid acquisitionId,
            long expectedVersion,
            AcquisitionState finalState,
            SpectrumCoverageState coverage,
            int receivedPointCount,
            Guid? artifactId,
            string? failureReason,
            CancellationToken ct = default)
        {
            trace.Add("settle");
            if (!owner.SettleResult)
            {
                return Task.FromResult(false);
            }

            if (owner.StoredAcquisition is not null)
            {
                if (owner.StoredAcquisition.Version != expectedVersion)
                {
                    return Task.FromResult(false);
                }

                owner.StoredAcquisition = owner.StoredAcquisition with
                {
                    State = finalState,
                    CoverageState = coverage,
                    ReceivedPointCount = receivedPointCount,
                    ArtifactId = artifactId,
                    FailureReason = failureReason,
                    Version = owner.StoredAcquisition.Version + 1,
                };
            }

            return Task.FromResult(true);
        }
    }

    private sealed class FakeReadQueries(List<string> trace) : IMeasurementReadQueries
    {
        public AcquisitionRecord? ById { get; set; }
        public AcquisitionRecord? ByIdempotencyKey { get; set; }
        public IReadOnlyList<AcquisitionRecord> Pending { get; set; } = [];

        public Task<AcquisitionRecord?> GetByIdAsync(Guid acquisitionId, CancellationToken ct = default)
        {
            trace.Add("read.by_id");
            return Task.FromResult(ById);
        }

        public Task<AcquisitionRecord?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
        {
            trace.Add("read.by_idempotency_key");
            return Task.FromResult(ByIdempotencyKey);
        }

        public Task<AcquisitionListResult> ListAsync(int limit, int offset, CancellationToken ct = default) =>
            Task.FromResult(new AcquisitionListResult([], 0));

        public Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, AcquisitionRecord>>(new Dictionary<Guid, AcquisitionRecord>());

        public Task<IReadOnlyList<AcquisitionRecord>> ListPendingAsync(int limit, CancellationToken ct = default) =>
            Task.FromResult(Pending);

        public Task<int> CountNonTerminalAsync(CancellationToken ct = default) =>
            Task.FromResult(Pending.Count);
    }

    private sealed class FakeInstrumentPort(List<string> trace, FakeUnitOfWork unitOfWork) : IAcquisitionInstrumentPort
    {
        public DbConnection? CapturedArmConnection { get; private set; }
        public DbTransaction? CapturedArmTransaction { get; private set; }
        public ArmInstrumentOperationOutcome ArmResult { get; set; } = new(PortArmStatus.Armed, 1, 1);
        public Exception? ArmException { get; set; }
        public InstrumentOperationEvidence? Evidence { get; set; }
        public Queue<InstrumentOperationEvidence> EvidenceSequence { get; } = new();
        public QueryInstrumentOperationOutcome QueryResult { get; set; } = new(false, false, PortOperationExecutionState.Prepared, 0, 0, 0, 0, false);
        public DispatchInstrumentScanOutcome DispatchResult { get; set; } = new(PortDispatchStatus.Accepted, 1, 1);
        public StopInstrumentScanOutcome StopResult { get; set; } = new(PortStopStatus.Stopped, false, 0);
        public AdvanceInstrumentOperationOutcome AdvanceResult { get; set; } = new(true);
        public List<AdvanceInstrumentOperationCommand> AdvanceCommands { get; } = [];
        public int DispatchCount { get; private set; }

        public string? GetReconciliationInstrumentId(string defaultInstrumentId) => null;

        public Task<ArmInstrumentOperationOutcome> TryArmOperationInTransactionAsync(
            DbConnection connection,
            DbTransaction transaction,
            ArmInstrumentOperationCommand command,
            CancellationToken cancellationToken = default)
        {
            trace.Add("instrument.arm");
            CapturedArmConnection = connection;
            CapturedArmTransaction = transaction;
            if (ArmException is not null)
            {
                throw ArmException;
            }

            return Task.FromResult(ArmResult);
        }

        public Task<InstrumentOperationEvidence?> GetOperationEvidenceAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            return Task.FromResult(EvidenceSequence.Count > 0 ? EvidenceSequence.Dequeue() : Evidence);
        }

        public Task<DispatchInstrumentScanOutcome> DispatchScanAsync(DispatchInstrumentScanCommand command, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            DispatchCount++;
            trace.Add("instrument.dispatch");
            return Task.FromResult(DispatchResult);
        }

        public Task<StopInstrumentScanOutcome> DispatchStopAsync(StopInstrumentScanCommand command, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("instrument.stop");
            return Task.FromResult(StopResult);
        }

        public Task<QueryInstrumentOperationOutcome> QueryOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("instrument.query");
            return Task.FromResult(QueryResult);
        }

        public Task<FetchSpoolBatchOutcome> FetchSpoolChunksAsync(Guid operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, string? measurementMode = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AckSpoolRangeOutcome> AckSpoolRangeAsync(Guid operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ReconciliationCompletionOutcome> TryCompleteReconciliationAsync(string instrumentId, bool hasPendingAcquisitions, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ReconciliationCompletionOutcome(false));

        public Task<AdvanceInstrumentOperationOutcome> AdvanceOperationStateAsync(AdvanceInstrumentOperationCommand command, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            AdvanceCommands.Add(command);
            trace.Add("instrument.advance");
            return Task.FromResult(AdvanceResult);
        }

        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("instrument.release_slot");
            return Task.FromResult(true);
        }

        public Task<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>> GetRecoveryConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>>(new Dictionary<Guid, RecoveryConfirmationInfo>());
    }

    private sealed class FakeScientificDataPort(List<string> trace, FakeUnitOfWork unitOfWork) : IAcquisitionScientificDataPort
    {
        public ArtifactPublicationReadiness Readiness { get; set; } = new(true);
        public IReadOnlyList<SpectrumPointDto> StagedPoints { get; set; } = [];

        public Task<ArtifactPublicationReadiness> GetArtifactPublicationReadinessAsync(CancellationToken cancellationToken = default)
        {
            trace.Add("readiness.check");
            return Task.FromResult(Readiness);
        }

        public Task EnsureCommitOperationAsync(Guid commitOperationId, Guid operationId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("storage.ensure_commit");
            return Task.CompletedTask;
        }

        public Task<StageChunkOutcome> StageChunkAsync(StageChunkCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PublishArtifactOutcome> SealAndPublishAsync(PublishArtifactCommand command, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("storage.seal");
            return Task.FromResult(new PublishArtifactOutcome(
                Committed: true,
                ArtifactId: Guid.NewGuid(),
                PointCount: StagedPoints.Count,
                IsPartial: command.IsPartial,
                ContentSha256: "abc"));
        }

        public Task CloseFailedAsync(Guid commitOperationId, string reason, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            trace.Add("storage.close_failed");
            return Task.CompletedTask;
        }

        public Task<ReadSpectrumOutcome?> ReadArtifactSpectrumAsync(Guid artifactId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SpectrumPointDto>> ReadStagedSpectrumPointsAsync(Guid commitOperationId, string streamId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(0, unitOfWork.ActiveTransactionCount);
            return Task.FromResult(StagedPoints);
        }

        public Task<ArtifactDownloadResult?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSignalDispatcher(List<string> trace) : ISignalDispatcher
    {
        public ValueTask SignalWorkAvailableAsync(string reason, CancellationToken cancellationToken = default)
        {
            trace.Add("signal.work");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeEventPublisher(List<string> trace) : IAcquisitionEventPublisher
    {
        public ValueTask PublishAcquisitionUpdatedAsync(AcquisitionRecord acquisition, CancellationToken cancellationToken = default)
        {
            trace.Add("event.updated");
            return ValueTask.CompletedTask;
        }

        public ValueTask PublishSpectrumChunkStagedAsync(Guid acquisitionId, int startIndex, IReadOnlyList<SpectrumPointDto> points, int totalReceivedPoints, string? yUnit = null, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask PublishSystemStatusChangedAsync(string instrumentId, string gateState, string? reason, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class FakeDbConnection : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "0";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }

    private sealed class FakeDbTransaction(DbConnection connection) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;
        public override void Commit() => throw new NotSupportedException();
        public override void Rollback() => throw new NotSupportedException();
    }
}
