using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Tests;

public sealed class MethodClientCompatibilityTests
{
    [Theory]
    [InlineData(null, null, MethodPreparationSupport.None)]
    [InlineData("0", "1", MethodPreparationSupport.None)]
    [InlineData("1", null, MethodPreparationSupport.DissolvedSolid)]
    [InlineData("1", "0", MethodPreparationSupport.DissolvedSolid)]
    [InlineData("1", "1", MethodPreparationSupport.DissolvedAndDilution)]
    public void ParsePreparationSupport_MapsHeaderVersions(
        string? preparationVersion,
        string? dilutionVersion,
        MethodPreparationSupport expected)
    {
        Assert.Equal(expected, MethodClientCompatibility.ParsePreparationSupport(preparationVersion, dilutionVersion));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("6", 6)]
    [InlineData("7", 0)]
    [InlineData(null, 0)]
    [InlineData("invalid", 0)]
    public void ParsePreparedSampleSaveAsVersion_SupportsKnownVersionsOnly(string? raw, int expected)
    {
        Assert.Equal(expected, MethodClientCompatibility.ParsePreparedSampleSaveAsVersion(raw));
    }

    [Theory]
    [InlineData(MethodPreparationSupport.None, MethodPreparationSupport.None, true)]
    [InlineData(MethodPreparationSupport.DissolvedSolid, MethodPreparationSupport.None, false)]
    [InlineData(MethodPreparationSupport.DissolvedSolid, MethodPreparationSupport.DissolvedSolid, true)]
    [InlineData(MethodPreparationSupport.DissolvedAndDilution, MethodPreparationSupport.DissolvedSolid, false)]
    [InlineData(MethodPreparationSupport.DissolvedAndDilution, MethodPreparationSupport.DissolvedAndDilution, true)]
    public void IsPreparationSupported_EnforcesMonotonicSupport(
        MethodPreparationSupport required,
        MethodPreparationSupport clientSupport,
        bool expected)
    {
        Assert.Equal(expected, MethodClientCompatibility.IsPreparationSupported(required, clientSupport));
    }
}
