using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodFolderRules
{
    public static bool IsValidFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200 &&
        name is not ("." or "..") && !name.Contains('/') && !name.Contains((char)92) && !name.Any(char.IsControl);

    public static bool IsValidDeletePreview(Guid folderId, MethodFolderDeleteImpact? expected) =>
        expected is { FolderIds: not null, MethodIds: not null } &&
        expected.FolderIds.Contains(folderId);

    public static bool DoesDeleteImpactMatch(MethodFolderDeleteImpact expected, MethodFolderDeleteImpact actual) =>
        expected.FolderIds.Length == actual.FolderIds.Length &&
        expected.MethodIds.Length == actual.MethodIds.Length &&
        expected.FolderIds.ToHashSet().SetEquals(actual.FolderIds) &&
        expected.MethodIds.ToHashSet().SetEquals(actual.MethodIds);

    public static bool CanDeleteEmptySingleFolder(MethodFolderDeleteImpact impact, Guid? reassignFolderId) =>
        impact.MethodIds.Length == 0 && impact.FolderIds.Length == 1 && reassignFolderId is null;
}
