using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace FlowPilot.Tests.Architecture
{
public sealed class ModuleBoundaryTests
{
    private const string ModulePrefix = "FlowPilot.Modules.";
    private const int ExpectedModuleCount = 8;

    public static TheoryData<string> ModuleNames => BuildModuleTheoryData();

    [Fact]
    public void R3_ModulesDirectoryMatchesExpectedConvention()
    {
        var modulesRoot = Path.Combine(IntegrationBoundaryTests.FindRepositoryRoot(), "src", "Modules");
        var (discovered, violations) = DiscoverAndValidateModules(modulesRoot, ExpectedModuleCount);

        Assert.Empty(violations);
        Assert.Equal(ExpectedModuleCount, discovered.Length);

        foreach (var moduleName in discovered)
        {
            var assembly = Assembly.Load($"{ModulePrefix}{moduleName}");
            Assert.Equal($"{ModulePrefix}{moduleName}", assembly.GetName().Name);
        }
    }

    [Fact]
    public void R3_Negative_DetectsWrongCountMultipleOrMissingProjectsAndAssemblyNameMismatch()
    {
        var tempRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"fp-r3-{Guid.NewGuid():N}"));
        try
        {
            // Valid 8-module layout passes.
            var validRoot = Path.Combine(tempRoot.FullName, "valid");
            for (var i = 1; i <= 8; i++)
            {
                var name = $"FlowPilot.Modules.Mod{i}";
                var dir = Directory.CreateDirectory(Path.Combine(validRoot, name));
                File.WriteAllText(Path.Combine(dir.FullName, $"{name}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            }

            var (validNames, validViolations) = DiscoverAndValidateModules(validRoot, 8);
            Assert.Empty(validViolations);
            Assert.Equal(8, validNames.Length);

            // Invalid layout triggers count, missing csproj, multiple csproj, prefix, and AssemblyName violations.
            var badRoot = Path.Combine(tempRoot.FullName, "bad");
            Directory.CreateDirectory(Path.Combine(badRoot, "FlowPilot.Modules.Empty"));
            var multiDir = Directory.CreateDirectory(Path.Combine(badRoot, "FlowPilot.Modules.Multi"));
            File.WriteAllText(Path.Combine(multiDir.FullName, "FlowPilot.Modules.Multi.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(multiDir.FullName, "Extra.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            var mismatchDir = Directory.CreateDirectory(Path.Combine(badRoot, "FlowPilot.Modules.Mismatch"));
            File.WriteAllText(Path.Combine(mismatchDir.FullName, "FlowPilot.Modules.Mismatch.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>Other.Name</AssemblyName></PropertyGroup></Project>");
            var badPrefixDir = Directory.CreateDirectory(Path.Combine(badRoot, "StrayFolder"));
            File.WriteAllText(Path.Combine(badPrefixDir.FullName, "StrayFolder.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            var (_, badViolations) = DiscoverAndValidateModules(badRoot, 8);
            Assert.Contains(badViolations, v => v.Contains("Expected 8 module directories", StringComparison.Ordinal));
            Assert.Contains(badViolations, v => v.Contains("FlowPilot.Modules.Empty", StringComparison.Ordinal) && v.Contains("expected 1 .csproj", StringComparison.Ordinal));
            Assert.Contains(badViolations, v => v.Contains("FlowPilot.Modules.Multi", StringComparison.Ordinal) && v.Contains("found 2", StringComparison.Ordinal));
            Assert.Contains(badViolations, v => v.Contains("FlowPilot.Modules.Mismatch", StringComparison.Ordinal) && v.Contains("Other.Name", StringComparison.Ordinal));
            Assert.Contains(badViolations, v => v.Contains("StrayFolder", StringComparison.Ordinal) && v.Contains(ModulePrefix, StringComparison.Ordinal));
        }
        finally
        {
            tempRoot.Delete(recursive: true);
        }
    }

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

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void R4_ModulesGrantInternalsVisibleToOnlyOwnUnitTests(string moduleName)
    {
        var assembly = Assembly.Load($"{ModulePrefix}{moduleName}");
        var granted = assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attr => attr.AssemblyName);

        Assert.Empty(FindInternalsVisibleToViolations(moduleName, granted));
    }

    [Fact]
    public void R4_Negative_DetectsForeignInternalsVisibleToAndAllowsOwnTestProject()
    {
        Assert.Empty(FindInternalsVisibleToViolations("Measurement", []));
        Assert.Empty(FindInternalsVisibleToViolations("Measurement", ["Measurement.Tests"]));

        var violations = FindInternalsVisibleToViolations(
            "ScientificProcessing",
            ["ScientificProcessing.Tests", "Host.FunctionalTests", "FlowPilot.Server.Integration", "Methods.Tests"]);

        Assert.Equal(3, violations.Count);
        Assert.Contains(violations, v => v.Contains("Host.FunctionalTests", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("FlowPilot.Server.Integration", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("Methods.Tests", StringComparison.Ordinal));
    }

    [Fact]
    public void ServerDoesNotReferenceInstrumentProtocolSimulatorOrS0Probe()
    {
        var serverProjectPath = Path.Combine(
            AppContext.BaseDirectory,
            "HostProjects",
            "FlowPilot.Server",
            "FlowPilot.Server.csproj");
        var project = XDocument.Load(serverProjectPath);
        var references = project.Descendants("ProjectReference")
            .Select(node => (string?)node.Attribute("Include") ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(references, path =>
            path.Contains("FlowPilot.Integrations.PhoenixProtocol", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("FlowPilot.InstrumentSimulator", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("FlowPilot.S0Probe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DeviceHostDoesNotReferenceSimulatorOrS0Probe()
    {
        var deviceHostProjectPath = Path.Combine(
            AppContext.BaseDirectory,
            "HostProjects",
            "FlowPilot.DeviceHost",
            "FlowPilot.DeviceHost.csproj");
        var project = XDocument.Load(deviceHostProjectPath);
        var references = project.Descendants("ProjectReference")
            .Select(node => (string?)node.Attribute("Include") ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(references, path =>
            path.Contains("FlowPilot.InstrumentSimulator", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("FlowPilot.S0Probe", StringComparison.OrdinalIgnoreCase));
    }

    public static TheoryData<string, bool> LayeredModules => new()
    {
        { "Instruments", true },
        { "Measurement", true },
        { "Methods", true },
        { "ScientificData", false },
        { "ScientificProcessing", true },
        { "Workflow", true },
    };

    [Theory]
    [MemberData(nameof(LayeredModules))]
    public void LayeredModulesEnforceInwardStructuralDependencies(string moduleName, bool requireApplicationLayer)
    {
        var moduleNamespace = $"FlowPilot.Modules.{moduleName}";
        var assembly = Assembly.Load(moduleNamespace);

        AssertLayerDependencies(
            assembly,
            $"{moduleNamespace}.Contracts",
            [
                $"{moduleNamespace}.Domain",
                $"{moduleNamespace}.Application",
                $"{moduleNamespace}.Infrastructure",
                "Dapper",
                "Npgsql",
                "Microsoft.AspNetCore",
            ],
            requireTypes: true);

        AssertLayerDependencies(
            assembly,
            $"{moduleNamespace}.Domain",
            [
                $"{moduleNamespace}.Application",
                $"{moduleNamespace}.Infrastructure",
                "Dapper",
                "Npgsql",
                "Microsoft.AspNetCore",
            ],
            requireTypes: true);

        AssertLayerDependencies(
            assembly,
            $"{moduleNamespace}.Application",
            [
                $"{moduleNamespace}.Infrastructure",
                "Dapper",
                "Npgsql",
                "Microsoft.AspNetCore",
            ],
            requireTypes: requireApplicationLayer);
    }

    [Fact]
    public void R7_Negative_DetectsImplicitIlMethodBodyViolationsAcrossTypeKinds()
    {
        const string root = "FlowPilot.Tests.Architecture.Fixtures.BadLayered";
        var violations = EndpointIsolationTests.FindForbiddenTypeReferences(
            typeof(ModuleBoundaryTests).Assembly,
            $"{root}.Contracts",
            type => MatchesAnyNamespace(
                type.Namespace,
                [$"{root}.Domain", $"{root}.Application", $"{root}.Infrastructure", "Dapper", "Npgsql", "Microsoft.AspNetCore"]),
            requireTargetTypes: true);

        Assert.Contains(violations, v => v.Contains("StaticFacadeCall", StringComparison.Ordinal) && v.Contains("Domain.HiddenDomainLogic", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("RecordImplicitDapper", StringComparison.Ordinal) && v.Contains("Dapper.DynamicParameters", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("IBadDefaultMethod", StringComparison.Ordinal) && v.Contains("Npgsql.NpgsqlConnectionStringBuilder", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("AsyncAspNetCall", StringComparison.Ordinal) && v.Contains("Microsoft.AspNetCore.Http.DefaultHttpContext", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("LambdaInfrastructureCall", StringComparison.Ordinal) && v.Contains("Infrastructure.HiddenInfra", StringComparison.Ordinal));
    }

    [Fact]
    public void R7_Negative_AllowsCleanSpFormatStyleContractsFixture()
    {
        const string root = "FlowPilot.Tests.Architecture.Fixtures.CleanLayered";
        var violations = EndpointIsolationTests.FindForbiddenTypeReferences(
            typeof(ModuleBoundaryTests).Assembly,
            $"{root}.Contracts",
            type => MatchesAnyNamespace(
                type.Namespace,
                [$"{root}.Domain", $"{root}.Application", $"{root}.Infrastructure", "Dapper", "Npgsql", "Microsoft.AspNetCore"]),
            requireTargetTypes: true);

        Assert.Empty(violations);
    }

    private static TheoryData<string> BuildModuleTheoryData()
    {
        var modulesRoot = Path.Combine(IntegrationBoundaryTests.FindRepositoryRoot(), "src", "Modules");
        var (discovered, violations) = DiscoverAndValidateModules(modulesRoot, ExpectedModuleCount);
        if (discovered.Length == 0)
        {
            throw new InvalidOperationException(
                $"No module directories discovered under '{modulesRoot}'. Violations: {string.Join("; ", violations)}");
        }

        var data = new TheoryData<string>();
        foreach (var moduleName in discovered)
        {
            data.Add(moduleName);
        }

        return data;
    }

    internal static (string[] ModuleShortNames, List<string> Violations) DiscoverAndValidateModules(
        string modulesRoot,
        int expectedCount)
    {
        var violations = new List<string>();
        if (!Directory.Exists(modulesRoot))
        {
            violations.Add($"Modules directory '{modulesRoot}' does not exist.");
            return ([], violations);
        }

        var directories = Directory.GetDirectories(modulesRoot)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();

        if (directories.Length != expectedCount)
        {
            violations.Add($"Expected {expectedCount} module directories under '{modulesRoot}', found {directories.Length}.");
        }

        var discovered = new List<string>(directories.Length);
        foreach (var dir in directories)
        {
            var dirName = Path.GetFileName(dir);
            if (!dirName.StartsWith(ModulePrefix, StringComparison.Ordinal) || dirName.Length <= ModulePrefix.Length)
            {
                violations.Add($"Module directory '{dirName}' must start with '{ModulePrefix}'.");
                continue;
            }

            var shortName = dirName[ModulePrefix.Length..];
            discovered.Add(shortName);

            var projects = Directory.GetFiles(dir, "*.csproj", SearchOption.AllDirectories)
                .Where(path => !IntegrationBoundaryTests.IsBuildArtifactPath(path))
                .ToArray();

            if (projects.Length != 1)
            {
                violations.Add($"Module directory '{dirName}' expected 1 .csproj file, found {projects.Length}.");
                continue;
            }

            var projectPath = projects[0];
            var projectStem = Path.GetFileNameWithoutExtension(projectPath);
            var doc = XDocument.Load(projectPath);
            var explicitAssemblyName = doc.Descendants("AssemblyName")
                .Select(el => el.Value.Trim())
                .FirstOrDefault(val => !string.IsNullOrEmpty(val));
            var effectiveAssemblyName = explicitAssemblyName ?? projectStem;

            if (!string.Equals(projectStem, dirName, StringComparison.Ordinal))
            {
                violations.Add($"Module directory '{dirName}' contains project file '{Path.GetFileName(projectPath)}' whose name does not match directory name.");
            }

            if (!string.Equals(effectiveAssemblyName, dirName, StringComparison.Ordinal))
            {
                violations.Add($"Module directory '{dirName}' has AssemblyName '{effectiveAssemblyName}', expected '{dirName}'.");
            }
        }

        return (discovered.ToArray(), violations);
    }

    internal static List<string> FindInternalsVisibleToViolations(string moduleName, IEnumerable<string> grantedAssemblies)
    {
        var expected = $"{moduleName}.Tests";
        return grantedAssemblies
            .Where(name => !string.Equals(name, expected, StringComparison.Ordinal))
            .Select(name => $"{ModulePrefix}{moduleName} grants InternalsVisibleTo to '{name}', only '{expected}' is allowed.")
            .ToList();
    }

    private static void AssertLayerDependencies(
        Assembly assembly,
        string layerNamespace,
        string[] forbiddenNamespaces,
        bool requireTypes)
    {
        var violations = EndpointIsolationTests.FindForbiddenTypeReferences(
            assembly,
            layerNamespace,
            type => MatchesAnyNamespace(type.Namespace, forbiddenNamespaces),
            requireTargetTypes: requireTypes);

        Assert.Empty(violations);
    }

    private static string? MatchesAnyNamespace(string? actualNamespace, string[] forbiddenNamespaces)
    {
        if (actualNamespace is null)
        {
            return null;
        }

        var forbidden = forbiddenNamespaces.FirstOrDefault(ns => IsInNamespace(actualNamespace, ns));
        return forbidden is null ? null : $"forbidden namespace '{forbidden}'";
    }

    private static bool IsInNamespace(string? actualNamespace, string targetNamespace) =>
        actualNamespace is not null &&
        (string.Equals(actualNamespace, targetNamespace, StringComparison.Ordinal) ||
         actualNamespace.StartsWith(targetNamespace + ".", StringComparison.Ordinal));
}
}

namespace FlowPilot.Tests.Architecture.Fixtures.BadLayered.Domain
{
    internal static class HiddenDomainLogic
    {
        public static int Compute(int value) => value * 2;
    }
}

namespace FlowPilot.Tests.Architecture.Fixtures.BadLayered.Infrastructure
{
    internal static class HiddenInfra
    {
        public static string ReadConnection() => "unused";
    }
}

namespace FlowPilot.Tests.Architecture.Fixtures.BadLayered.Contracts
{
    internal static class StaticFacadeCall
    {
        public static int CallDomain(int value) =>
            FlowPilot.Tests.Architecture.Fixtures.BadLayered.Domain.HiddenDomainLogic.Compute(value);
    }

    internal sealed record RecordImplicitDapper(string Name)
    {
        public int CountParams()
        {
            var parameters = new Dapper.DynamicParameters();
            parameters.Add("name", Name);
            return parameters.ParameterNames.Count();
        }
    }

    internal interface IBadDefaultMethod
    {
        string BuildDefault()
        {
            var builder = new Npgsql.NpgsqlConnectionStringBuilder();
            return builder.ConnectionString;
        }
    }

    internal sealed class AsyncAspNetCall
    {
        public async Task<int> RunAsync()
        {
            await Task.Yield();
            return new Microsoft.AspNetCore.Http.DefaultHttpContext().Response.StatusCode;
        }
    }

    internal sealed class LambdaInfrastructureCall
    {
        public Func<string> Create() => () =>
            FlowPilot.Tests.Architecture.Fixtures.BadLayered.Infrastructure.HiddenInfra.ReadConnection();
    }
}

namespace FlowPilot.Tests.Architecture.Fixtures.CleanLayered.Contracts
{
    public sealed class SampleSpFormatException(string message) : FormatException(message);

    public sealed class SampleSpDocument(string id, IReadOnlyList<double> values)
    {
        public string Id { get; } = id;
        public IReadOnlyList<double> Values { get; } = values;
    }
}
