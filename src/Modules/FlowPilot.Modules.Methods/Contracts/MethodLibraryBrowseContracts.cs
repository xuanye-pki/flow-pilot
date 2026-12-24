using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

// This key is derived from the host's verified identity, never from an HTTP parameter.
public sealed record MethodVerifiedPrincipal(string Issuer, string Subject);

public sealed record MethodLibraryQuery(
    string? Search, bool FolderOnly, Guid? FolderId, string? MethodType, string? Status,
    bool FavoritesOnly, string Sort, bool Descending, int Page, int PageSize, bool IncludeDescendants = false, bool SearchMetadata = false,
    string? LifecycleStatus = null, bool ArchivedOnly = false)
{
    public bool IsValid() =>
        Search?.Length is not > 200 &&
        (MethodType is null or "Scan" or "ScanningQuant" or "WavelengthProgram" or "WavelengthQuant" or "TimeDrive" or "ThermalDenaturation") &&
        (Status is null or "draft" or "published" or "modified") &&
        (LifecycleStatus is null or "draft" or "unlocked" or "locked" or "reviewed" or "approved") &&
        (Sort is "name" or "type" or "status" or "version" or "modified") &&
        (FolderOnly || FolderId is null) &&
        (!IncludeDescendants || FolderId is not null) &&
        Page is >= 0 and <= 10000 &&
        PageSize is >= 1 and <= 100;
}

public sealed record MethodLibraryItem(WavelengthScanMethodSummary Method, string? InstrumentModel, bool IsFavorite);
public sealed record MethodLibraryFolderCount(Guid? FolderId, int MethodCount, int FavoriteCount);
public sealed record MethodLibraryPage(
    IReadOnlyList<MethodLibraryItem> Items, int TotalCount, bool CanFavorite, IReadOnlyList<MethodLibraryFolderCount> FolderCounts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanArchive = false);
public sealed record SetMethodFavoriteRequest([property: JsonRequired] bool IsFavorite);
