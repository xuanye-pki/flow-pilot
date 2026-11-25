using System.Reflection;
using System.Xml.Linq;

namespace FlowPilot.Tests.Architecture;

public sealed class ModuleBoundaryTests
{
    public static TheoryData<string> ModuleNames => new()
    {
        "Workflow",
        "Samples",
        "Methods",
        "Measurement",
        "Instruments",
        "ScientificProcessing",
        "ScientificData",
        "Reporting",
    };

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void ModulesDoNotReferenceOtherModulesOrHosts(string moduleName)
    {
        var projectPath = Path.Combine(AppContext.BaseDirectory, "ModuleProjects",
            $"FlowPilot.Modules.{moduleName}", $"FlowPilot.Modules.{moduleName}.csproj");
        var project = XDocument.Load(projectPath);

        Assert.Empty(project.Descendants("ProjectReference"));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void OnlyRegistrationAndExplicitContractsArePublic(string moduleName)
    {
        var assembly = Assembly.Load($"FlowPilot.Modules.{moduleName}");
        var moduleNamespace = $"FlowPilot.Modules.{moduleName}";

        Assert.All(assembly.GetExportedTypes(), type =>
            Assert.True(
                type.FullName == $"{moduleNamespace}.{moduleName}Module" ||
                type.Namespace == $"{moduleNamespace}.Contracts" ||
                (type.Namespace?.StartsWith($"{moduleNamespace}.Contracts.", StringComparison.Ordinal) ?? false),
                $"{type.FullName} exposes an implementation outside Contracts."));
    }
}
