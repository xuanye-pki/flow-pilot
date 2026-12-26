using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using FlowPilot.Modules.Instruments.Application;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Infrastructure.Persistence;

namespace FlowPilot.Modules.Instruments.Tests;

public sealed class InstrumentUnitOfWorkAndRuntimeTests
{
    private static readonly InstrumentsPersistenceOptions DefaultOptions = new()
    {
        ConnectionString = "Host=127.0.0.1;Port=55432;Database=unused;Username=unused",
        DefaultDeviceHostId = "host-1",
        DefaultInstrumentId = "inst-1",
        DefaultInstrumentModel = "GA",
        DefaultInstrumentSerialNumber = "SN-001",
    };

    [Fact]
    public async Task PostgresUnitOfWork_Enlist_ValidatesArgsAndNeverCommitsRollsBackOrDisposesCallerTransaction()
    {
        var uow = new PostgresInstrumentUnitOfWork(DefaultOptions.ConnectionString);
        var conn = new FakeDbConnection();
        var tx = new FakeDbTransaction(conn);

        Assert.Throws<ArgumentNullException>(() => uow.Enlist(null!, tx));
        Assert.Throws<ArgumentNullException>(() => uow.Enlist(conn, null!));

        var enlisted = uow.Enlist(conn, tx);

        await Assert.ThrowsAsync<InvalidOperationException>(() => enlisted.CommitAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => enlisted.RollbackAsync());
        await enlisted.DisposeAsync();

        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(0, tx.RollbackCount);
        Assert.Equal(0, tx.DisposeCount);
        Assert.Equal(0, conn.DisposeCount);
    }

    [Fact]
    public async Task TryArmOperationAsync_WhenArmed_CommitsAndFollowsAdr0005LockOrder()
    {
        var harness = new RuntimeHarness();
        var request = CreateArmRequest();

        var result = await harness.Service.TryArmOperationAsync(request);

        Assert.Equal(ArmOperationStatus.Armed, result.Status);
        Assert.NotNull(result.Operation);
        Assert.Equal(request.OperationId, result.Runtime?.ActiveOperationId);

        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(1, tx.CommitCount);
        Assert.Equal(0, tx.RollbackCount);
        Assert.True(tx.Disposed);

        Assert.Equal(
            [
                "uow.begin",
                "runtime.load(forUpdate:True)",
                "op.insert",
                "runtime.set_active",
                "runtime.load(forUpdate:False)",
                "tx.commit",
            ],
            harness.Trace);
    }

    [Theory]
    [InlineData(InstrumentGateStates.BlockedCommunication, false, false, null, ArmOperationStatus.GateClosed)]
    [InlineData(InstrumentGateStates.Open, true, false, null, ArmOperationStatus.GateClosed)]
    [InlineData(InstrumentGateStates.Open, false, true, null, ArmOperationStatus.UnknownOperationBlocking)]
    [InlineData(InstrumentGateStates.BlockedUnknownOperation, false, false, null, ArmOperationStatus.UnknownOperationBlocking)]
    [InlineData(InstrumentGateStates.Open, false, false, "active", ArmOperationStatus.InstrumentBusy)]
    public async Task TryArmOperationAsync_WhenRejected_RollsBackWithoutInsertingOperation(
        string gateState,
        bool requiresConfirmation,
        bool hasUnknown,
        string? activeTag,
        ArmOperationStatus expectedStatus)
    {
        var harness = new RuntimeHarness();
        harness.Store.Runtime = CreateRuntime(
            gateState: gateState,
            requiresConfirmation: requiresConfirmation,
            hasUnknown: hasUnknown,
            activeOperationId: activeTag is null ? null : Guid.NewGuid());

        var result = await harness.Service.TryArmOperationAsync(CreateArmRequest());

        Assert.Equal(expectedStatus, result.Status);
        Assert.Null(result.Operation);
        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.DoesNotContain("op.insert", harness.Trace);
        Assert.DoesNotContain("runtime.set_active", harness.Trace);
    }

    [Fact]
    public async Task TryArmOperationAsync_WhenDuplicateOperation_RollsBackAndReturnsIdempotencyConflict()
    {
        var harness = new RuntimeHarness();
        harness.Store.ThrowDuplicateOnInsert = true;

        var result = await harness.Service.TryArmOperationAsync(CreateArmRequest());

        Assert.Equal(ArmOperationStatus.IdempotencyConflict, result.Status);
        Assert.Null(result.Operation);
        Assert.Null(result.Runtime);

        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.True(tx.Disposed);
    }

    [Fact]
    public async Task TryArmOperationInTransactionAsync_EnlistsBorrowedTransactionWithoutCommitRollbackOrDispose()
    {
        var harness = new RuntimeHarness();
        var conn = new FakeDbConnection();
        var borrowedTx = new FakeDbTransaction(conn);
        var request = CreateArmRequest();

        var result = await harness.Service.TryArmOperationInTransactionAsync(conn, borrowedTx, request);

        Assert.Equal(ArmOperationStatus.Armed, result.Status);
        Assert.Empty(harness.UnitOfWork.OwnedTransactions);
        var enlisted = Assert.Single(harness.UnitOfWork.EnlistedTransactions);
        Assert.Same(conn, enlisted.Connection);
        Assert.Same(borrowedTx, enlisted.Transaction);
        Assert.Equal(0, enlisted.CommitCount);
        Assert.Equal(0, enlisted.RollbackCount);
        Assert.Equal(0, borrowedTx.CommitCount);
        Assert.Equal(0, borrowedTx.RollbackCount);
        Assert.Equal(0, borrowedTx.DisposeCount);
        Assert.Equal(0, conn.DisposeCount);

        Assert.Equal(
            [
                "uow.enlist",
                "runtime.load(forUpdate:True)",
                "op.insert",
                "runtime.set_active",
                "runtime.load(forUpdate:False)",
            ],
            harness.Trace);
    }

    [Fact]
    public async Task TryArmOperationInTransactionAsync_WhenDuplicateOperation_ReturnsIdempotencyConflictWithoutTouchingBorrowedTx()
    {
        var harness = new RuntimeHarness();
        harness.Store.ThrowDuplicateOnInsert = true;
        var conn = new FakeDbConnection();
        var borrowedTx = new FakeDbTransaction(conn);

        var result = await harness.Service.TryArmOperationInTransactionAsync(conn, borrowedTx, CreateArmRequest());

        Assert.Equal(ArmOperationStatus.IdempotencyConflict, result.Status);
        Assert.Null(result.Operation);
        Assert.Equal(0, borrowedTx.CommitCount);
        Assert.Equal(0, borrowedTx.RollbackCount);
        Assert.Equal(0, borrowedTx.DisposeCount);
    }

    [Fact]
    public async Task TryArmOperationAsync_WhenDuplicateOperationAndCallerTokenCanceled_RollsBackWithCancellationTokenNone()
    {
        var harness = new RuntimeHarness();
        harness.Store.ThrowDuplicateOnInsert = true;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await harness.Service.TryArmOperationAsync(CreateArmRequest(), cts.Token);

        Assert.Equal(ArmOperationStatus.IdempotencyConflict, result.Status);
        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        var rollbackToken = Assert.Single(tx.RollbackTokens);
        Assert.False(rollbackToken.CanBeCanceled);
    }

    [Fact]
    public async Task TryAdvanceOperationAsync_LocksRuntimeBeforeOperationAndHandlesUnknownState()
    {
        var harness = new RuntimeHarness();
        var opId = Guid.NewGuid();
        harness.Store.Runtime = CreateRuntime(gateState: InstrumentGateStates.Open, activeOperationId: opId, authorityEpoch: 2);
        harness.Store.Operations[opId] = CreateOperation(opId, InstrumentOperationState.Running, authorityEpoch: 2, version: 3);

        var result = await harness.Service.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Unknown,
            ExpectedVersion: 3,
            ExpectedAuthorityEpoch: 2,
            StatusDetail: "Disconnected mid-scan"));

        Assert.Equal(AdvanceOperationStatus.Updated, result.Status);
        Assert.Equal(InstrumentOperationState.Unknown, result.Operation?.State);
        Assert.Equal(InstrumentGateStates.BlockedUnknownOperation, harness.Store.Runtime.GateState);
        Assert.True(harness.Store.Runtime.RequiresOperatorConfirmation);
        Assert.Equal(3, harness.Store.Runtime.AuthorityEpoch);

        Assert.Equal(
            [
                "uow.begin",
                "op.find_instrument",
                "runtime.load(forUpdate:True)",
                "op.lock",
                "op.update",
                "runtime.mark_unknown",
                "tx.commit",
            ],
            harness.Trace);
    }

    [Fact]
    public async Task TryAdvanceOperationAsync_WhenStaleEpoch_RollsBack()
    {
        var harness = new RuntimeHarness();
        var opId = Guid.NewGuid();
        harness.Store.Runtime = CreateRuntime(gateState: InstrumentGateStates.Open, activeOperationId: opId, authorityEpoch: 5);
        harness.Store.Operations[opId] = CreateOperation(opId, InstrumentOperationState.Running, authorityEpoch: 5, version: 2);

        var result = await harness.Service.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Completed,
            ExpectedVersion: 2,
            ExpectedAuthorityEpoch: 4));

        Assert.Equal(AdvanceOperationStatus.RejectedStaleEpoch, result.Status);
        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
        Assert.DoesNotContain("op.update", harness.Trace);
    }

    [Fact]
    public async Task TryApplyTechnicalConfirmationAsync_LocksRuntimeBeforePendingOpsAndCommits()
    {
        var harness = new RuntimeHarness();
        var pendingOpId = Guid.NewGuid();
        harness.Store.Runtime = CreateRuntime(
            gateState: InstrumentGateStates.BlockedUnknownOperation,
            requiresConfirmation: true,
            hasUnknown: true,
            version: 7,
            authorityEpoch: 3);
        harness.Store.Operations[pendingOpId] = CreateOperation(
            pendingOpId,
            InstrumentOperationState.Unknown,
            authorityEpoch: 3,
            version: 4,
            requiresRecoveryConfirmation: true);

        var result = await harness.Service.TryApplyTechnicalConfirmationAsync(new TechnicalConfirmationRequest(
            "inst-1",
            "operator-a",
            "Verified instrument idle.",
            ExpectedRuntimeVersion: 7,
            ConfirmedOperationIds: [pendingOpId]));

        Assert.Equal(TechnicalConfirmationStatus.Confirmed, result.Status);
        Assert.NotNull(result.ConfirmationId);
        Assert.Equal(InstrumentGateStates.BlockedReconciling, result.Runtime?.GateState);
        Assert.False(result.Runtime?.RequiresOperatorConfirmation);
        Assert.Equal(8, result.Runtime?.Version);
        Assert.Equal([pendingOpId], result.ConfirmedOperationIds);

        Assert.Equal(
            [
                "uow.begin",
                "runtime.load(forUpdate:True)",
                "op.lock_pending",
                "runtime.apply_confirmation",
                "confirmation.insert",
                "confirmation.link_op",
                "runtime.load(forUpdate:False)",
                "tx.commit",
            ],
            harness.Trace);
    }

    [Fact]
    public async Task EnsureDefaultInstrumentSeededAsync_ResetsOpenGateOnRestart()
    {
        var harness = new RuntimeHarness();
        harness.Store.Runtime = CreateRuntime(gateState: InstrumentGateStates.Open, authorityEpoch: 1, version: 1);

        var snapshot = await harness.Service.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);

        Assert.Equal(InstrumentGateStates.BlockedReconciling, snapshot.GateState);
        Assert.Equal(2, snapshot.AuthorityEpoch);
        Assert.Equal(2, snapshot.Version);
        var tx = Assert.Single(harness.UnitOfWork.OwnedTransactions);
        Assert.Equal(1, tx.CommitCount);
    }

    [Fact]
    public async Task ReadQueries_ExecuteWithoutOpeningUnitOfWork()
    {
        var harness = new RuntimeHarness();
        var opId = Guid.NewGuid();
        harness.Store.Runtime = CreateRuntime(gateState: InstrumentGateStates.Open);
        harness.Store.Operations[opId] = CreateOperation(opId, InstrumentOperationState.Running);

        Assert.NotNull(await harness.Service.GetRuntimeAsync("inst-1"));
        Assert.NotNull(await harness.Service.GetOperationAsync(opId));
        Assert.Null(await harness.Service.GetOperationAsync(Guid.Empty));
        _ = await harness.Service.GetPendingConfirmationOperationsAsync("inst-1");
        _ = await harness.Service.GetLatestConfirmationAsync("inst-1");
        _ = await harness.Service.GetConfirmedOperationIntersectionAsync([opId]);
        _ = await harness.Service.GetConfirmationsByOperationIdsAsync([opId]);
        Assert.Empty((await harness.Service.GetConfirmedOperationIntersectionAsync([Guid.Empty])).ConfirmedOperationIds);
        Assert.Empty(await harness.Service.GetConfirmationsByOperationIdsAsync([]));

        Assert.Empty(harness.UnitOfWork.OwnedTransactions);
        Assert.Empty(harness.UnitOfWork.EnlistedTransactions);
        Assert.Equal(6, harness.ReadQueries.CallCount);
    }

    private static ArmOperationRequest CreateArmRequest(Guid? operationId = null) =>
        new(
            operationId ?? Guid.NewGuid(),
            "inst-1",
            Guid.NewGuid(),
            "PassiveWavelengthScan",
            1,
            "digest-123");

    private static InstrumentRuntimeSnapshot CreateRuntime(
        string gateState,
        bool requiresConfirmation = false,
        bool hasUnknown = false,
        Guid? activeOperationId = null,
        long authorityEpoch = 1,
        long version = 1) =>
        new(
            "inst-1",
            "host-1",
            authorityEpoch,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            ActiveOperationId: activeOperationId,
            GateState: gateState,
            GateReason: null,
            RequiresOperatorConfirmation: requiresConfirmation,
            HasUnknownOperation: hasUnknown,
            Version: version,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

    private static InstrumentOperationRecord CreateOperation(
        Guid operationId,
        InstrumentOperationState state,
        long authorityEpoch = 1,
        long version = 1,
        bool requiresRecoveryConfirmation = false) =>
        new(
            operationId,
            "inst-1",
            Guid.NewGuid(),
            "PassiveWavelengthScan",
            1,
            "digest-123",
            authorityEpoch,
            HostGeneration: 1,
            ConnectionGeneration: 1,
            state,
            StatusDetail: null,
            version,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            RequiresRecoveryConfirmation: requiresRecoveryConfirmation);

    private sealed class RuntimeHarness
    {
        public List<string> Trace { get; } = [];
        public InMemoryInstrumentStore Store { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; }
        public FakeReadQueries ReadQueries { get; }
        public InstrumentRuntimeService Service { get; }

        public RuntimeHarness()
        {
            Store.Runtime = CreateRuntime(InstrumentGateStates.Open);
            UnitOfWork = new FakeUnitOfWork(Store, Trace);
            ReadQueries = new FakeReadQueries(Store);
            Service = new InstrumentRuntimeService(DefaultOptions, UnitOfWork, ReadQueries);
        }
    }

    internal sealed class InMemoryInstrumentStore
    {
        public InstrumentRuntimeSnapshot? Runtime { get; set; }
        public Dictionary<Guid, InstrumentOperationRecord> Operations { get; } = [];
        public HashSet<Guid> ConfirmedOperationIds { get; } = [];
        public bool ThrowDuplicateOnInsert { get; set; }
    }

    private sealed class FakeUnitOfWork(InMemoryInstrumentStore store, List<string> trace) : IInstrumentUnitOfWork
    {
        public List<FakeTransaction> OwnedTransactions { get; } = [];
        public List<FakeTransaction> EnlistedTransactions { get; } = [];

        public Task<IInstrumentTransaction> BeginAsync(
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
            CancellationToken cancellationToken = default)
        {
            trace.Add("uow.begin");
            var tx = new FakeTransaction(store, trace, isOwner: true, null, null);
            OwnedTransactions.Add(tx);
            return Task.FromResult<IInstrumentTransaction>(tx);
        }

        public IInstrumentTransaction Enlist(DbConnection connection, DbTransaction transaction)
        {
            trace.Add("uow.enlist");
            var tx = new FakeTransaction(store, trace, isOwner: false, connection, transaction);
            EnlistedTransactions.Add(tx);
            return tx;
        }
    }

    private sealed class FakeTransaction(
        InMemoryInstrumentStore store,
        List<string> trace,
        bool isOwner,
        DbConnection? connection,
        DbTransaction? transaction) : IInstrumentTransaction
    {
        public DbConnection? Connection { get; } = connection;
        public DbTransaction? Transaction { get; } = transaction;
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public bool Disposed { get; private set; }

        public IInstrumentRuntimeRepository Runtime { get; } = new FakeRuntimeRepository(store, trace);
        public IInstrumentRegistrationRepository Registrations => throw new NotSupportedException();

        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            if (!isOwner)
            {
                throw new InvalidOperationException("Enlisted transaction cannot commit.");
            }

            CommitCount++;
            trace.Add("tx.commit");
            return Task.CompletedTask;
        }

        public List<CancellationToken> RollbackTokens { get; } = [];

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (!isOwner)
            {
                throw new InvalidOperationException("Enlisted transaction cannot roll back.");
            }

            RollbackCount++;
            RollbackTokens.Add(cancellationToken);
            trace.Add("tx.rollback");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRuntimeRepository(InMemoryInstrumentStore store, List<string> trace) : IInstrumentRuntimeRepository
    {
        public Task EnsureHostAndInstrumentSeededAsync(
            string deviceHostId, string transportMode, string instrumentId, string model, string serialNumber,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<InstrumentRuntimeSnapshot?> LoadRuntimeSnapshotAsync(
            string instrumentId, bool forUpdate, CancellationToken cancellationToken = default)
        {
            trace.Add($"runtime.load(forUpdate:{forUpdate})");
            return Task.FromResult(store.Runtime is not null && store.Runtime.InstrumentId == instrumentId ? store.Runtime : null);
        }

        public Task InsertInitialRuntimeAsync(
            string instrumentId, string gateState, string? gateReason, CancellationToken cancellationToken = default)
        {
            store.Runtime = CreateRuntime(gateState);
            return Task.CompletedTask;
        }

        public Task ResetRuntimeToReconcilingOnRestartAsync(
            string instrumentId, string gateState, string gateReason, CancellationToken cancellationToken = default)
        {
            var current = store.Runtime!;
            store.Runtime = current with
            {
                GateState = gateState,
                GateReason = gateReason,
                AuthorityEpoch = current.AuthorityEpoch + 1,
                Version = current.Version + 1,
            };
            return Task.CompletedTask;
        }

        public Task UpdateRuntimeGateAsync(
            string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation,
            bool incrementEpoch, long? hostGeneration, long? connectionGeneration, CancellationToken cancellationToken = default)
        {
            var current = store.Runtime!;
            store.Runtime = current with
            {
                GateState = gateState,
                GateReason = gateReason,
                RequiresOperatorConfirmation = requiresOperatorConfirmation,
                AuthorityEpoch = incrementEpoch ? current.AuthorityEpoch + 1 : current.AuthorityEpoch,
                HostGeneration = hostGeneration ?? current.HostGeneration,
                ConnectionGeneration = connectionGeneration ?? current.ConnectionGeneration,
                Version = current.Version + 1,
            };
            return Task.CompletedTask;
        }

        public Task MarkOperationRequiresRecoveryConfirmationAsync(
            Guid operationId, string? detail, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<InstrumentOperationRecord> InsertArmedOperationAsync(
            ArmOperationRequest request, InstrumentRuntimeSnapshot runtime, CancellationToken cancellationToken = default)
        {
            trace.Add("op.insert");
            if (store.ThrowDuplicateOnInsert)
            {
                throw new DuplicateInstrumentOperationException(request.OperationId, new InvalidOperationException("23505"));
            }

            var op = new InstrumentOperationRecord(
                request.OperationId, request.InstrumentId, request.DeviceCommandId,
                request.ActionType, request.ActionVersion, request.SemanticDigest,
                runtime.AuthorityEpoch, runtime.HostGeneration, runtime.ConnectionGeneration,
                InstrumentOperationState.Armed, "Armed for dispatch", 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                request.ConnectionSessionId, request.AccessSessionId);
            store.Operations[op.OperationId] = op;
            return Task.FromResult(op);
        }

        public Task SetActiveOperationAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
        {
            trace.Add("runtime.set_active");
            var current = store.Runtime!;
            store.Runtime = current with { ActiveOperationId = operationId, Version = current.Version + 1 };
            return Task.CompletedTask;
        }

        public Task<string?> FindOperationInstrumentIdAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            trace.Add("op.find_instrument");
            return Task.FromResult(store.Operations.TryGetValue(operationId, out var op) ? op.InstrumentId : null);
        }

        public Task<InstrumentOperationRecord?> LockOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            trace.Add("op.lock");
            return Task.FromResult(store.Operations.GetValueOrDefault(operationId));
        }

        public Task<InstrumentOperationRecord> UpdateOperationStateAsync(
            AdvanceOperationStateRequest request, string targetState, bool markRecoveryConfirm,
            CancellationToken cancellationToken = default)
        {
            trace.Add("op.update");
            var op = store.Operations[request.OperationId];
            var updated = op with
            {
                State = Enum.Parse<InstrumentOperationState>(targetState),
                HostGeneration = request.HostGeneration ?? op.HostGeneration,
                ConnectionGeneration = request.ConnectionGeneration ?? op.ConnectionGeneration,
                StatusDetail = request.StatusDetail ?? op.StatusDetail,
                RequiresRecoveryConfirmation = markRecoveryConfirm || op.RequiresRecoveryConfirmation,
                Version = op.Version + 1,
            };
            store.Operations[request.OperationId] = updated;
            return Task.FromResult(updated);
        }

        public Task UpdateRuntimeOnUnknownOperationAsync(
            string instrumentId, string gateState, string reason, CancellationToken cancellationToken = default)
        {
            trace.Add("runtime.mark_unknown");
            var current = store.Runtime!;
            store.Runtime = current with
            {
                GateState = gateState,
                GateReason = reason,
                RequiresOperatorConfirmation = true,
                AuthorityEpoch = current.AuthorityEpoch + 1,
                Version = current.Version + 1,
            };
            return Task.CompletedTask;
        }

        public Task UpdateRuntimeOnTerminalOperationAsync(
            string instrumentId, Guid operationId, bool shouldCloseGate, string blockedConfirmState,
            string? statusDetail, bool requiresRecoveryConfirmation, CancellationToken cancellationToken = default)
        {
            var current = store.Runtime!;
            store.Runtime = current with
            {
                ActiveOperationId = current.ActiveOperationId == operationId ? null : current.ActiveOperationId,
                GateState = shouldCloseGate ? blockedConfirmState : current.GateState,
                RequiresOperatorConfirmation = requiresRecoveryConfirmation || current.RequiresOperatorConfirmation,
                Version = current.Version + 1,
            };
            return Task.CompletedTask;
        }

        public Task<Guid[]> LockPendingConfirmationOperationIdsAsync(
            string instrumentId, CancellationToken cancellationToken = default)
        {
            trace.Add("op.lock_pending");
            var ids = store.Operations.Values
                .Where(op => op.InstrumentId == instrumentId &&
                             (op.State == InstrumentOperationState.Unknown || op.RequiresRecoveryConfirmation) &&
                             !store.ConfirmedOperationIds.Contains(op.OperationId))
                .Select(op => op.OperationId)
                .ToArray();
            return Task.FromResult(ids);
        }

        public Task ApplyTechnicalConfirmationRuntimeUpdateAsync(
            string instrumentId, string reconcilingState, long expectedVersion, long resultingVersion,
            CancellationToken cancellationToken = default)
        {
            trace.Add("runtime.apply_confirmation");
            var current = store.Runtime!;
            store.Runtime = current with
            {
                GateState = reconcilingState,
                RequiresOperatorConfirmation = false,
                AuthorityEpoch = current.AuthorityEpoch + 1,
                Version = resultingVersion,
            };
            return Task.CompletedTask;
        }

        public Task<DateTimeOffset> InsertTechnicalConfirmationAsync(
            Guid confirmationId, string instrumentId, string operatorName, string reason,
            long expectedRuntimeVersion, long resultingRuntimeVersion, CancellationToken cancellationToken = default)
        {
            trace.Add("confirmation.insert");
            return Task.FromResult(DateTimeOffset.UtcNow);
        }

        public Task InsertTechnicalConfirmationOperationAsync(
            Guid confirmationId, Guid operationId, CancellationToken cancellationToken = default)
        {
            trace.Add("confirmation.link_op");
            store.ConfirmedOperationIds.Add(operationId);
            return Task.CompletedTask;
        }

        public Task<int> ReleaseActiveOperationSlotAsync(
            string instrumentId, Guid operationId, CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private sealed class FakeReadQueries(InMemoryInstrumentStore store) : IInstrumentReadQueries
    {
        public int CallCount { get; private set; }

        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(store.Runtime);
        }

        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(store.Operations.GetValueOrDefault(operationId));
        }

        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
            string instrumentId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult<IReadOnlyList<InstrumentOperationRecord>>([]);
        }

        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
            string instrumentId, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult<TechnicalConfirmationSummary?>(null);
        }

        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
            IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new ConfirmedOperationsBackfillResult([]));
        }

        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(
            IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>>(new Dictionary<Guid, TechnicalConfirmationSummary>());
        }

        public Task<IReadOnlyList<RegisteredInstrument>> ListInstrumentsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RegisteredInstrument?> FindInstrumentAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDbConnection : DbConnection
    {
        public int DisposeCount { get; private set; }

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() => throw new NotSupportedException();
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();

        public override ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeDbTransaction(DbConnection connection) : DbTransaction
    {
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public int DisposeCount { get; private set; }

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;

        public override void Commit() => CommitCount++;
        public override void Rollback() => RollbackCount++;

        public override Task CommitAsync(CancellationToken cancellationToken = default)
        {
            CommitCount++;
            return Task.CompletedTask;
        }

        public override Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }
}
