using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodFolderSummary(Guid FolderId, Guid? ParentFolderId, string Name);

public sealed record CreateMethodFolderRequest(string? Name, Guid? ParentFolderId = null);

public sealed record RenameMethodFolderRequest(string? Name);

public sealed record MoveMethodFolderRequest([property: JsonRequired] Guid? ParentFolderId);

public sealed record MoveMethodRequest([property: JsonRequired] Guid? FolderId);

public enum MethodLibraryError
{
    InvalidFolderName,
    FolderNotFound,
    DestinationFolderNotFound,
    FolderNameConflict,
    InvalidFolderMove,
    MethodNotFound,
    FolderUnchanged,
}

public sealed record MethodLibraryResult<T>(T? Value = null, MethodLibraryError? Error = null) where T : class;
