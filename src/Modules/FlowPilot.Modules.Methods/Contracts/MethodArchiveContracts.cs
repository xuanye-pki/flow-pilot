using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodArchiveVersion(
    [property: JsonRequired] long DraftVersion,
    [property: JsonRequired] long LibraryVersion,
    [property: JsonRequired] Guid? FolderId,
    [property: JsonRequired] Guid? LatestPublishedRevisionId);

public sealed record MethodArchiveSource(Guid MethodId, string Name, MethodArchiveVersion Version, Guid[] PublishedMethodRevisionIds);

public sealed record MethodArchiveReceipt(Guid MethodId, DateTimeOffset ArchivedAtUtc, string ArchivedBy);
