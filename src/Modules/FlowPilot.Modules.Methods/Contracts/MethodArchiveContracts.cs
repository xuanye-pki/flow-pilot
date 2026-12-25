using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodArchiveVersion(
    [property: JsonRequired] long DraftVersion,
    [property: JsonRequired] long LibraryVersion,
    [property: JsonRequired] Guid? FolderId,
    [property: JsonRequired] Guid? LatestPublishedRevisionId);

public sealed record MethodArchivePreviewResult(
    Guid MethodId,
    string Name,
    MethodArchiveVersion Version,
    MethodWorkflowReferences References);

public sealed record MethodArchiveReceipt(Guid MethodId, DateTimeOffset ArchivedAtUtc, string ArchivedBy);
