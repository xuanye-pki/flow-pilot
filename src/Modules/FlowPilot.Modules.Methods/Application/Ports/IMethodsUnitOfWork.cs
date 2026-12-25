using System.Data;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal interface IMethodsUnitOfWork
{
    Task<IMethodsTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default);
}

internal interface IMethodsTransaction : IAsyncDisposable
{
    IMethodRepository Methods { get; }
    IMethodFolderRepository Folders { get; }
    IMethodReceiptRepository Receipts { get; }
    Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
