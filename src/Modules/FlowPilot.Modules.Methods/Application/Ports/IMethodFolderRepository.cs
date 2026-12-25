using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal interface IMethodFolderRepository
{
    Task LockHierarchyExclusiveAsync(CancellationToken ct = default);
    Task LockAssignmentsSharedAsync(CancellationToken ct = default);
    Task<MethodFolderSummary?> GetByIdAsync(Guid folderId, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid? folderId, CancellationToken ct = default);
    Task<bool> ExistsForKeyShareAsync(Guid folderId, CancellationToken ct = default);
    Task<bool> IsDescendantAsync(Guid folderId, Guid candidateParentId, CancellationToken ct = default);
    Task<MethodFolderDeleteImpact> ReadDeleteImpactAsync(Guid folderId, CancellationToken ct = default);
    Task<MethodFolderWriteOutcome> InsertAsync(Guid folderId, Guid? parentFolderId, string name, CancellationToken ct = default);
    Task<MethodFolderWriteOutcome> RenameAsync(Guid folderId, string name, CancellationToken ct = default);
    Task<MethodFolderWriteOutcome> MoveAsync(Guid folderId, Guid? parentFolderId, CancellationToken ct = default);
    Task DeleteByIdsAsync(Guid[] folderIds, CancellationToken ct = default);
}
