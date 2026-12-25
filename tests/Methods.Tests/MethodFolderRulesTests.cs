using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodFolderRulesTests
{
    [Theory]
    [InlineData("Samples")]
    [InlineData("  Trimmed  ")]
    [InlineData("方法目录")]
    [InlineData("a-b_c.1")]
    public void IsValidFolderName_AcceptsValidNames(string name)
    {
        Assert.True(MethodFolderRules.IsValidFolderName(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("bad\0name")]
    [InlineData("bad\nname")]
    public void IsValidFolderName_RejectsInvalidNames(string? name)
    {
        Assert.False(MethodFolderRules.IsValidFolderName(name));
    }

    [Fact]
    public void IsValidFolderName_EnforcesMaxLengthOf200()
    {
        Assert.True(MethodFolderRules.IsValidFolderName(new string('a', 200)));
        Assert.False(MethodFolderRules.IsValidFolderName(new string('a', 201)));
    }

    [Fact]
    public void DeletePreviewAndImpactRules_MatchExactSetsAndEmptySingleFolderOnly()
    {
        var folderA = Guid.NewGuid();
        var folderB = Guid.NewGuid();
        var method1 = Guid.NewGuid();

        Assert.False(MethodFolderRules.IsValidDeletePreview(folderA, null));
        Assert.False(MethodFolderRules.IsValidDeletePreview(folderA, new(null!, [])));
        Assert.False(MethodFolderRules.IsValidDeletePreview(folderA, new([folderA], null!)));
        Assert.False(MethodFolderRules.IsValidDeletePreview(folderA, new([folderB], [])));
        Assert.True(MethodFolderRules.IsValidDeletePreview(folderA, new([folderB, folderA], [])));

        Assert.True(MethodFolderRules.DoesDeleteImpactMatch(
            new([folderA, folderB], [method1]),
            new([folderB, folderA], [method1])));
        Assert.False(MethodFolderRules.DoesDeleteImpactMatch(
            new([folderA], [method1]),
            new([folderA], [])));
        Assert.False(MethodFolderRules.DoesDeleteImpactMatch(
            new([folderA, folderB], []),
            new([folderA], [])));

        Assert.True(MethodFolderRules.CanDeleteEmptySingleFolder(new([folderA], []), null));
        Assert.False(MethodFolderRules.CanDeleteEmptySingleFolder(new([folderA], []), folderB));
        Assert.False(MethodFolderRules.CanDeleteEmptySingleFolder(new([folderA, folderB], []), null));
        Assert.False(MethodFolderRules.CanDeleteEmptySingleFolder(new([folderA], [method1]), null));
    }
}
