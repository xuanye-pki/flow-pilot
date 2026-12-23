using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodFolderSummary(Guid FolderId, Guid? ParentFolderId, string Name, long LibraryVersion);

public sealed record CreateMethodFolderRequest(string? Name, Guid? ParentFolderId = null);

public sealed record RenameMethodFolderRequest(string? Name, [property: JsonRequired] long ExpectedLibraryVersion);

public sealed record MoveMethodFolderRequest([property: JsonRequired] Guid? ParentFolderId, [property: JsonRequired] long ExpectedLibraryVersion);

public sealed record MethodFolderPermissions(bool CanDelete);

public sealed record MethodFolderDeleteImpact(
    [property: JsonRequired] Guid[] FolderIds,
    [property: JsonRequired] Guid[] MethodIds);

public sealed record DeleteMethodFolderRequest(
    [property: JsonRequired] Guid? ReassignFolderId,
    [property: JsonRequired] MethodFolderDeleteImpact ExpectedImpact);

public sealed record MoveMethodRequest([property: JsonRequired] Guid? FolderId, [property: JsonRequired] long ExpectedLibraryVersion);

public enum MethodLibraryError
{
    InvalidFolderName,
    FolderNotFound,
    DestinationFolderNotFound,
    FolderNameConflict,
    InvalidFolderMove,
    MethodNotFound,
    MethodArchived,
    MethodArchiveVersionChanged,
    FolderUnchanged,
    InvalidLibraryVersion,
    InvalidFolderDeletePreview,
    FolderDeleteImpactChanged,
    MethodReadOnly,
}

public sealed record MethodLibraryResult<T>(T? Value = null, MethodLibraryError? Error = null, T? Current = null) where T : class;
