using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodArchiveRules
{
    public static bool IsValidRestoreName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 200 && !name.Contains('\0');

    public static MethodLibraryError? CheckArchiveEligibility(bool exists, bool isArchived, bool isReadOnly)
    {
        if (!exists)
        {
            return MethodLibraryError.MethodNotFound;
        }

        if (isArchived)
        {
            return MethodLibraryError.MethodArchived;
        }

        if (isReadOnly)
        {
            return MethodLibraryError.MethodReadOnly;
        }

        return null;
    }

    public static bool AreWorkflowReferencesUnchanged(
        MethodWorkflowReferences reviewed,
        MethodWorkflowReferences current) =>
        SameReviewedSet(reviewed.PublishedWorkflowRevisionIds, current.PublishedWorkflowRevisionIds) &&
        SameReviewedSet(reviewed.Drafts, current.Drafts);

    private static bool SameReviewedSet<T>(T[] reviewed, T[] current) =>
        reviewed.Length == current.Length && reviewed.ToHashSet().SetEquals(current);
}
