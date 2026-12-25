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
    MethodArchiveReferencesChanged,
    InvalidMethodArchivePreview,
    FolderUnchanged,
    InvalidLibraryVersion,
    InvalidFolderDeletePreview,
    FolderDeleteImpactChanged,
    MethodReadOnly,
}

public sealed record MethodLibraryResult<T>(T? Value = null, MethodLibraryError? Error = null, T? Current = null) where T : class;

public sealed record MethodVersionTarget(Guid MethodId, long ExpectedLibraryVersion);
public sealed record MoveMethodsRequest(IReadOnlyList<MethodVersionTarget> Targets, Guid? FolderId);
public sealed record RestoreMethodRequest(long ExpectedLibraryVersion, string Name, [property: JsonRequired] Guid? FolderId);
public sealed record EditRevisionRequest(long ExpectedLibraryVersion, Guid RevisionId, long? ReplaceDraftVersion = null);
public sealed record DiscardDraftRequest(long ExpectedLibraryVersion, long ExpectedDraftVersion);

public sealed record MethodCapability(string InstrumentModel, string InstrumentTier, string MethodType,
    IReadOnlyList<string> PreProcess, IReadOnlyList<string> PostProcess, int MaxSteps);
