using System.Data;
using System.Data.Common;
using FlowPilot.Modules.Instruments.Application;
using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;
using FlowPilot.Modules.Instruments.Infrastructure;

namespace FlowPilot.Modules.Instruments.Tests;

public sealed class InstrumentRegistrationAndWorkstationTests
{
    private static readonly InstrumentsPersistenceOptions DefaultOptions = new()
    {
        ConnectionString = "Host=127.0.0.1;Port=55432;Database=unused;Username=unused",
        DefaultDeviceHostId = "host-1",
        DefaultInstrumentId = "inst-1",
        TransportMode = "uds",
    };

    [Fact]
    public async Task RegistrationReads_DoNotOpenUnitOfWork()
    {
        var harness = new RegistrationHarness();
        harness.Instruments["inst-1"] = CreateInstrument("inst-1");

        var list = await harness.Service.ListAsync(CancellationToken.None);
        var found = await harness.Service.FindAsync("inst-1", CancellationToken.None);

        Assert.Single(list);
        Assert.NotNull(found);
        Assert.Empty(harness.UnitOfWork.Transactions);
    }

    [Fact]
    public async Task RegisterAsync_WithInvalidInput_ReturnsInvalidDetailsWithoutOpeningUnitOfWork()
    {
        var harness = new RegistrationHarness();

        var result = await harness.Service.RegisterAsync(
            new RegisterInstrument(DisplayName: " ", Model: "GA", SerialNumber: "SN-1", Host: "127.0.0.1", Port: 70000),
            CancellationToken.None);

        Assert.Equal("InvalidInstrumentDetails", result.Code);
        Assert.Empty(harness.UnitOfWork.Transactions);
    }

    [Fact]
    public async Task RegisterAsync_WhenActiveConflict_RollsBackAndReturnsAlreadyRegistered()
    {
        var harness = new RegistrationHarness { UpsertReturnsNull = true };

        var result = await harness.Service.RegisterAsync(
            new RegisterInstrument(DisplayName: "Lab UV", Model: "GA", SerialNumber: "SN-1", Host: "127.0.0.1", Port: 5000),
            CancellationToken.None);

        Assert.Equal("InstrumentAlreadyRegistered", result.Code);
        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
    }

    [Fact]
    public async Task RegisterAsync_WhenValid_CommitsAndSeedsRuntimeRow()
    {
        var harness = new RegistrationHarness();

        var result = await harness.Service.RegisterAsync(
            new RegisterInstrument(DisplayName: "Lab UV", Model: "GA", SerialNumber: "SN-1", Host: "127.0.0.1", Port: 5000),
            CancellationToken.None);

        Assert.Null(result.Code);
        Assert.NotNull(result.Instrument);
        Assert.Contains(result.Instrument.InstrumentId, harness.RuntimeRowsSeeded);
        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(1, tx.CommitCount);
        Assert.Equal(0, tx.RollbackCount);
    }

    [Fact]
    public async Task UpdateAsync_WhenUniqueViolation_RollsBackAndReturnsAlreadyRegistered()
    {
        var harness = new RegistrationHarness { ThrowDuplicateOnUpdate = true };

        var result = await harness.Service.UpdateAsync(
            "inst-1",
            new UpdateInstrument(DisplayName: "Renamed"),
            CancellationToken.None);

        Assert.Equal("InstrumentAlreadyRegistered", result.Code);
        var tx = Assert.Single(harness.UnitOfWork.Transactions);
        Assert.Equal(0, tx.CommitCount);
        Assert.Equal(1, tx.RollbackCount);
    }

    [Fact]
    public async Task Workstation_BlocksArchiveWhenActiveOperationExists()
    {
        var harness = new RegistrationHarness();
        harness.Instruments["inst-1"] = CreateInstrument("inst-1");
        var runtime = new StubRuntimeService
        {
            Runtime = new InstrumentRuntimeSnapshot(
                "inst-1", "host-1", 2, 1, 1, Guid.NewGuid(),
                InstrumentGateStates.Open, null, false, false, 3, DateTimeOffset.UtcNow),
        };
        var host = new StubDeviceHostGateway(ConnectedSession());
        var target = new StubInstrumentTarget();
        var workstation = new WorkstationInstrumentService(harness.Service, runtime, host, target);
        await workstation.InitializeAsync(CancellationToken.None);

        var result = await workstation.ArchiveRegistrationAsync("inst-1", CancellationToken.None);

        Assert.Equal("InstrumentReleaseBlocked", result.Code);
        Assert.Equal(runtime.Runtime.ActiveOperationId, result.OperationId);
        Assert.Equal(0, target.ChangeTargetCount);
    }

    [Fact]
    public void InstrumentRegistrationPolicy_EnforcesDisconnectAndIdentityRules()
    {
        var inst = CreateInstrument("inst-1", protocolModel: "GA", serialNumber: "SN-1", host: "127.0.0.1", port: 5000);
        var selection = new WorkstationInstrumentSelection(ActiveInstrumentId: "inst-1", LastInstrumentId: "inst-1");
        var session = ConnectedSession() with { SelectedInstrumentId = "inst-1" };

        Assert.True(InstrumentRegistrationPolicy.RequiresDisconnectBeforeUpdate(
            selection, inst, new UpdateInstrument(Host: "127.0.0.2"), session));
        Assert.True(InstrumentRegistrationPolicy.RequiresDisconnectBeforeUpdate(
            selection, inst, new UpdateInstrument(IsEnabled: false), session));
        Assert.False(InstrumentRegistrationPolicy.RequiresDisconnectBeforeUpdate(
            selection, inst, new UpdateInstrument(DisplayName: "New Name"), session));

        Assert.True(InstrumentRegistrationPolicy.MatchesRegisteredIdentity(
            inst, new DeviceHardwareIdentity("SN-1", "GA", "1.0", "1.0")));
        Assert.False(InstrumentRegistrationPolicy.MatchesRegisteredIdentity(
            inst, new DeviceHardwareIdentity("SN-2", "GA", "1.0", "1.0")));
    }

    private static RegisteredInstrument CreateInstrument(
        string id,
        string protocolModel = "GA",
        string serialNumber = "SN-1",
        string host = "127.0.0.1",
        int port = 5000) =>
        new(id, "Lab UV", "Lambda 35 Peak", serialNumber, host, port, IsEnabled: true,
            DeviceSource: "simulator", Tier: "mid-range", ProtocolModel: protocolModel);

    private static DeviceHostSessionSnapshot ConnectedSession() =>
        new("host-1", "hs-1", 1, "cs-1", 1, 1, 1,
            ControlStreamConnected: true, SpectrumStreamConnected: true,
            "c1", "s1", CanAcceptNewOrdinaryWork: true, RequiresReconciliation: false,
            RequiresOperatorConfirmation: false, HardwareIdentity: null, LastGateReason: null,
            InstrumentLinkState: InstrumentLinkState.Connected, InstrumentState: "Idle");

    private sealed class RegistrationHarness
    {
        public Dictionary<string, RegisteredInstrument> Instruments { get; } = [];
        public HashSet<string> RuntimeRowsSeeded { get; } = [];
        public WorkstationInstrumentSelection Selection { get; set; } = new(null, null);
        public bool UpsertReturnsNull { get; set; }
        public bool ThrowDuplicateOnUpdate { get; set; }
        public FakeUnitOfWork UnitOfWork { get; }
        public InstrumentRegistrationService Service { get; }

        public RegistrationHarness()
        {
            UnitOfWork = new FakeUnitOfWork(this);
            Service = new InstrumentRegistrationService(DefaultOptions, UnitOfWork, new FakeReadQueries(this));
        }
    }

    private sealed class FakeUnitOfWork(RegistrationHarness harness) : IInstrumentUnitOfWork
    {
        public List<FakeTx> Transactions { get; } = [];

        public Task<IInstrumentTransaction> BeginAsync(
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
            CancellationToken cancellationToken = default)
        {
            var tx = new FakeTx(harness);
            Transactions.Add(tx);
            return Task.FromResult<IInstrumentTransaction>(tx);
        }

        public IInstrumentTransaction Enlist(DbConnection connection, DbTransaction transaction) =>
            throw new NotSupportedException();
    }

    private sealed class FakeTx(RegistrationHarness harness) : IInstrumentTransaction
    {
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public IInstrumentRuntimeRepository Runtime => throw new NotSupportedException();
        public IInstrumentRegistrationRepository Registrations { get; } = new FakeRegRepo(harness);
        public Task CommitAsync(CancellationToken cancellationToken = default) { CommitCount++; return Task.CompletedTask; }
        public Task RollbackAsync(CancellationToken cancellationToken = default) { RollbackCount++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRegRepo(RegistrationHarness harness) : IInstrumentRegistrationRepository
    {
        public Task<WorkstationInstrumentSelection> InitializeSelectionAsync(
            string defaultDeviceHostId, string transportMode, CancellationToken cancellationToken = default) =>
            Task.FromResult(harness.Selection);

        public Task SaveSelectionAsync(WorkstationInstrumentSelection selection, CancellationToken cancellationToken = default)
        {
            harness.Selection = selection;
            return Task.CompletedTask;
        }

        public Task<RegisteredInstrument?> UpsertInstrumentAsync(
            NewInstrumentRegistration record, CancellationToken cancellationToken = default)
        {
            if (harness.UpsertReturnsNull)
            {
                return Task.FromResult<RegisteredInstrument?>(null);
            }

            var created = new RegisteredInstrument(
                record.InstrumentId, record.DisplayName, record.Model, record.SerialNumber,
                record.Host, record.Port, IsEnabled: true, record.DeviceSource, record.Tier,
                record.Location, record.Notes, record.VerifiedAtUtc, ProtocolModel: record.ProtocolModel);
            harness.Instruments[created.InstrumentId] = created;
            return Task.FromResult<RegisteredInstrument?>(created);
        }

        public Task EnsureRuntimeRowAsync(string instrumentId, CancellationToken cancellationToken = default)
        {
            harness.RuntimeRowsSeeded.Add(instrumentId);
            return Task.CompletedTask;
        }

        public Task<RegisteredInstrument?> UpdateInstrumentAsync(
            UpdateInstrumentRecord record, CancellationToken cancellationToken = default)
        {
            if (harness.ThrowDuplicateOnUpdate)
            {
                throw new DuplicateInstrumentRegistrationException(record.InstrumentId, new InvalidOperationException("23505"));
            }

            if (!harness.Instruments.TryGetValue(record.InstrumentId, out var existing))
            {
                return Task.FromResult<RegisteredInstrument?>(null);
            }

            var updated = existing with
            {
                DisplayName = record.DisplayName ?? existing.DisplayName,
                Host = record.Host ?? existing.Host,
                Port = record.Port ?? existing.Port,
                IsEnabled = record.IsEnabled ?? existing.IsEnabled,
            };
            harness.Instruments[record.InstrumentId] = updated;
            return Task.FromResult<RegisteredInstrument?>(updated);
        }

        public Task<WorkstationInstrumentSelection?> ArchiveInstrumentAndClearSelectionAsync(
            string instrumentId, CancellationToken cancellationToken = default)
        {
            if (!harness.Instruments.TryGetValue(instrumentId, out var existing) || existing.ArchivedAtUtc is not null)
            {
                return Task.FromResult<WorkstationInstrumentSelection?>(null);
            }

            harness.Instruments[instrumentId] = existing with { ArchivedAtUtc = DateTime.UtcNow, IsEnabled = false };
            return Task.FromResult<WorkstationInstrumentSelection?>(harness.Selection);
        }
    }

    private sealed class FakeReadQueries(RegistrationHarness harness) : IInstrumentReadQueries
    {
        public Task<IReadOnlyList<RegisteredInstrument>> ListInstrumentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RegisteredInstrument>>(harness.Instruments.Values.Where(i => i.ArchivedAtUtc is null).ToArray());

        public Task<RegisteredInstrument?> FindInstrumentAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(harness.Instruments.GetValueOrDefault(instrumentId));

        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubRuntimeService : IInstrumentRuntimeService
    {
        public InstrumentRuntimeSnapshot? Runtime { get; init; }
        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default) => Task.FromResult(Runtime);
        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<InstrumentOperationRecord>>([]);
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation, long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubDeviceHostGateway(DeviceHostSessionSnapshot snapshot) : IDeviceHostGateway
    {
        public DeviceHostSessionSnapshot GetSessionSnapshot() => snapshot;
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1024 * 1024, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) { }
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubInstrumentTarget : IDeviceHostInstrumentTarget
    {
        public int ChangeTargetCount { get; private set; }
        public Task<(DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(string host, int port, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> ChangeTargetAsync(RegisteredInstrument? target, long authorityEpoch, bool recoverTarget, CancellationToken cancellationToken)
        {
            ChangeTargetCount++;
            return Task.FromResult(new RebuildInstrumentSessionResult(true, true, "cs-1", 1, InstrumentLinkState.Connected, null));
        }
    }
}
