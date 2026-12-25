using System.Text.Json.Serialization;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Endpoints;

internal sealed record LibrarySearchParameters(
    string? Query,
    bool? FolderOnly,
    bool? IncludeDescendants,
    bool? SearchMetadata,
    Guid? FolderId,
    string? MethodType,
    string? Status,
    bool? FavoritesOnly,
    string? Sort,
    bool? Descending,
    int? Page,
    int? PageSize,
    string? LifecycleStatus,
    bool? ArchivedOnly);

public sealed record MethodArchivePreview(
    Guid MethodId,
    string Name,
    MethodArchiveVersion Version,
    WorkflowMethodReferences References);

public sealed record ArchiveMethodRequest(
    [property: JsonRequired] Guid ExpectedMethodId,
    [property: JsonRequired] MethodArchiveVersion ExpectedVersion,
    [property: JsonRequired] WorkflowMethodReferences ExpectedReferences);

public sealed record MethodValidationError(
    string Code,
    IReadOnlyList<MethodValidationIssue> Issues);

public sealed record MethodPublishConflict(
    string Code,
    long? CurrentDraftVersion = null,
    WavelengthScanMethodDetail? CurrentDraft = null,
    string? Message = null);

public sealed record MethodLibraryVersionConflict(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? CurrentLibraryVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    MethodFolderSummary? CurrentFolder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    WavelengthScanMethodSummary? CurrentMethod = null);

public sealed record MethodDraftConflict(
    string Code,
    long CurrentDraftVersion,
    WavelengthScanMethodDetail CurrentDraft);

public sealed record MethodLifecycleConflict(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CurrentMethodVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? CurrentDraftVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CurrentLifecycleStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    WavelengthScanMethodDetail? CurrentMethod = null);
