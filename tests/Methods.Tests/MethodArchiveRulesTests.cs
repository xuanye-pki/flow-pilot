using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodArchiveRulesTests
{
    [Theory]
    [InlineData("Restored Method", true)]
    [InlineData("  Valid  ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("bad\0name", false)]
    public void IsValidRestoreName_ValidatesNameConstraints(string? name, bool expected)
    {
        Assert.Equal(expected, MethodArchiveRules.IsValidRestoreName(name));
    }

    [Fact]
    public void IsValidRestoreName_ChecksTrimmedMaxLengthOf200()
    {
        Assert.True(MethodArchiveRules.IsValidRestoreName("  " + new string('a', 200) + "  "));
        Assert.False(MethodArchiveRules.IsValidRestoreName(new string('a', 201)));
    }

    [Fact]
    public void CheckArchiveEligibility_ReturnsExpectedErrorOrNull()
    {
        Assert.Equal(MethodLibraryError.MethodNotFound, MethodArchiveRules.CheckArchiveEligibility(false, false, false));
        Assert.Equal(MethodLibraryError.MethodArchived, MethodArchiveRules.CheckArchiveEligibility(true, true, false));
        Assert.Equal(MethodLibraryError.MethodReadOnly, MethodArchiveRules.CheckArchiveEligibility(true, false, true));
        Assert.Null(MethodArchiveRules.CheckArchiveEligibility(true, false, false));
    }

    [Fact]
    public void AreWorkflowReferencesUnchanged_ComparesSetsIgnoringOrder()
    {
        var rev1 = Guid.NewGuid();
        var rev2 = Guid.NewGuid();
        var draft1 = new MethodWorkflowDraftReference("wf-1", 3);
        var draft2 = new MethodWorkflowDraftReference("wf-2", 5);

        Assert.True(MethodArchiveRules.AreWorkflowReferencesUnchanged(
            new([rev1, rev2], [draft1, draft2]),
            new([rev2, rev1], [draft2, draft1])));

        Assert.False(MethodArchiveRules.AreWorkflowReferencesUnchanged(
            new([rev1], [draft1]),
            new([rev1, rev2], [draft1])));

        Assert.False(MethodArchiveRules.AreWorkflowReferencesUnchanged(
            new([rev1], [draft1]),
            new([rev1], [draft1 with { Version = 4 }])));

        // Duplicate entries with matching set but different lengths are rejected.
        Assert.False(MethodArchiveRules.AreWorkflowReferencesUnchanged(
            new([rev1, rev1], []),
            new([rev1], [])));
    }
}
