using System.Data;
using System.Data.Common;

namespace FlowPilot.Modules.Workflow.Application.Ports;

internal interface IWorkflowUnitOfWork
{
    Task<IWorkflowTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        bool durableCommit = false,
        CancellationToken ct = default);
}

internal interface IWorkflowTransaction : IAsyncDisposable
{
    // Shared short transaction carrier for Workflow <-> Samples (C4a) without leaking Npgsql into Application.
    DbTransaction DbTransaction { get; }
    IWorkflowDefinitionRepository Definitions { get; }
    IWorkflowRunRepository Runs { get; }
    Task AcquireAdvisoryLockSharedAsync(string lockKey, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
