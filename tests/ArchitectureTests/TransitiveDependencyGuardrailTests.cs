using System.Text.Json;
using System.Xml.Linq;

namespace FlowPilot.Tests.Architecture;

public sealed class TransitiveDependencyGuardrailTests
{
    private const string PhoenixProtocolProject = "FlowPilot.Integrations.PhoenixProtocol";
    private const string DeviceHostProject = "FlowPilot.DeviceHost";
    private const string ServerProject = "FlowPilot.Server";
    private const string ArchitectureTestsPath = "tests/ArchitectureTests/ArchitectureTests.csproj";
    private const string DeviceHostPath = "src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj";
    private const string ServerPath = "src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj";

    private static readonly HashSet<string> AllowedToolPhoenixConsumers = new(StringComparer.OrdinalIgnoreCase)
    {
        "FlowPilot.InstrumentSimulator",
        "FlowPilot.InstrumentSimulator.Cli",
        "FlowPilot.S0Probe",
        "FlowPilot.S0Probe.Cli",
    };

    private static readonly HashSet<string> AllowedTestPhoenixConsumers = new(StringComparer.OrdinalIgnoreCase)
    {
        "DeviceHost.Tests",
        "FlowPilot.InstrumentSimulator.Tests",
        "FlowPilot.S0Probe.Tests",
        "Host.FunctionalTests",
    };

    private static readonly string[] ServerForbiddenTransitiveProjects =
    [
        "FlowPilot.Integrations.PhoenixProtocol",
        "FlowPilot.InstrumentSimulator",
        "FlowPilot.InstrumentSimulator.Cli",
        "FlowPilot.S0Probe",
        "FlowPilot.S0Probe.Cli",
    ];

    private static readonly (string OutputFolder, string RepoPrefix)[] ProjectRoots =
    [
        ("ModuleProjects", "src/Modules"),
        ("HostProjects", "src/Hosts"),
        ("IntegrationProjects", "src/Integrations"),
        ("ToolProjects", "tools"),
        ("TestProjects", "tests"),
    ];

    [Fact]
    public void R1_TransitiveProjectGraphEnforcesPhoenixProtocolAndServerIsolation()
    {
        var graph = LoadRepositoryProjectGraph(AppContext.BaseDirectory);
        var violations = EvaluatePhoenixProtocolAndServerRules(graph);

        Assert.Empty(violations);
    }

    [Fact]
    public void R2_DeviceHostHasZeroTransitiveModuleOrServerProjectDependencies()
    {
        var graph = LoadRepositoryProjectGraph(AppContext.BaseDirectory);
        var violations = EvaluateDeviceHostProjectRules(graph);

        Assert.Empty(violations);
    }

    [Fact]
    public void R2_DeviceHostDepsJsonHasZeroTransitiveNpgsqlOrDapperPackages()
    {
        var depsJsonPath = Path.Combine(AppContext.BaseDirectory, "FlowPilot.DeviceHost.deps.json");
        Assert.True(
            File.Exists(depsJsonPath),
            $"Required manifest '{depsJsonPath}' is missing. ArchitectureTests must build FlowPilot.DeviceHost and copy its .deps.json.");

        var violations = EvaluateDepsJsonForForbiddenPackages(depsJsonPath);

        Assert.Empty(violations);
    }

    [Fact]
    public void R2_DirectoryBuildPropsDoesNotGloballyInjectNpgsqlOrDapper()
    {
        var propsPath = Path.Combine(AppContext.BaseDirectory, "RepoConfig", "Directory.Build.props");
        Assert.True(File.Exists(propsPath), $"Required file '{propsPath}' is missing.");

        var violations = EvaluateDirectoryBuildPropsForForbiddenPackages(propsPath);

        Assert.Empty(violations);
    }

    [Fact]
    public void R1_Negative_DetectsTransitivePhoenixProtocolLeakIntoHostRuntimeAndServer()
    {
        var graph = BuildSyntheticGraph(
            ("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", []),
            ("src/Hosts/FlowPilot.HostRuntime/FlowPilot.HostRuntime.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj",
                [new("src/Hosts/FlowPilot.HostRuntime/FlowPilot.HostRuntime.csproj", true)]),
            ("src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj",
                [new("src/Hosts/FlowPilot.HostRuntime/FlowPilot.HostRuntime.csproj", true)]));

        var violations = EvaluatePhoenixProtocolAndServerRules(graph);

        Assert.Contains(violations, v => v.Contains("FlowPilot.HostRuntime", StringComparison.Ordinal) && v.Contains(PhoenixProtocolProject, StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains(ServerProject, StringComparison.Ordinal) && v.Contains(PhoenixProtocolProject, StringComparison.Ordinal));
    }

    [Fact]
    public void R1_Negative_DetectsUnauthorizedToolAndTestConsumersAndSimulatorInServer()
    {
        var graph = BuildSyntheticGraph(
            ("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", []),
            ("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("tools/UnauthorizedTool/UnauthorizedTool.csproj",
                [new("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj", true)]),
            ("tests/Methods.Tests/Methods.Tests.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj",
                [new("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj", true)]));

        var violations = EvaluatePhoenixProtocolAndServerRules(graph);

        Assert.Contains(violations, v => v.Contains("UnauthorizedTool", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("Methods.Tests", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains(ServerProject, StringComparison.Ordinal) && v.Contains("FlowPilot.InstrumentSimulator", StringComparison.Ordinal));
    }

    [Fact]
    public void R1_Negative_AllowsValidWhitelistsAndRejectsUnrelatedBuildOrderReference()
    {
        var validGraph = BuildSyntheticGraph(
            ("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", []),
            ("src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("tools/FlowPilot.InstrumentSimulator.Cli/FlowPilot.InstrumentSimulator.Cli.csproj",
                [new("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj", true)]),
            ("tools/FlowPilot.S0Probe/FlowPilot.S0Probe.csproj",
                [new("src/Integrations/InstrumentSdk/FlowPilot.Integrations.PhoenixProtocol/FlowPilot.Integrations.PhoenixProtocol.csproj", true)]),
            ("tools/FlowPilot.S0Probe.Cli/FlowPilot.S0Probe.Cli.csproj",
                [new("tools/FlowPilot.S0Probe/FlowPilot.S0Probe.csproj", true)]),
            ("tests/DeviceHost.Tests/DeviceHost.Tests.csproj",
                [new("src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj", true)]),
            ("tests/FlowPilot.InstrumentSimulator.Tests/FlowPilot.InstrumentSimulator.Tests.csproj",
                [new("tools/FlowPilot.InstrumentSimulator/FlowPilot.InstrumentSimulator.csproj", true)]),
            ("tests/FlowPilot.S0Probe.Tests/FlowPilot.S0Probe.Tests.csproj",
                [new("tools/FlowPilot.S0Probe/FlowPilot.S0Probe.csproj", true)]),
            ("tests/Host.FunctionalTests/Host.FunctionalTests.csproj",
                [new("src/Hosts/FlowPilot.DeviceHost/FlowPilot.DeviceHost.csproj", true)]),
            (ArchitectureTestsPath,
                [new(DeviceHostPath, false)]),
            (ServerPath, []));

        Assert.Empty(EvaluatePhoenixProtocolAndServerRules(validGraph));

        var invalidGraph = new Dictionary<string, ProjectNode>(validGraph, StringComparer.OrdinalIgnoreCase)
        {
            ["src/Hosts/FlowPilot.Server/FlowPilot.Server.csproj"] = new(
                ServerPath,
                ServerProject,
                [new(DeviceHostPath, false)]),
        };

        var violations = EvaluatePhoenixProtocolAndServerRules(invalidGraph);
        Assert.Contains(violations, v => v.Contains(ServerProject, StringComparison.Ordinal) && v.Contains(PhoenixProtocolProject, StringComparison.Ordinal));
    }

    [Fact]
    public void R2_Negative_DetectsTransitiveModuleAndServerReferencesInDeviceHost()
    {
        var graph = BuildSyntheticGraph(
            ("src/Modules/FlowPilot.Modules.Methods/FlowPilot.Modules.Methods.csproj", []),
            ("src/Hosts/FlowPilot.Server.Integration/FlowPilot.Server.Integration.csproj",
                [new("src/Modules/FlowPilot.Modules.Methods/FlowPilot.Modules.Methods.csproj", true)]),
            (DeviceHostPath,
                [new("src/Hosts/FlowPilot.Server.Integration/FlowPilot.Server.Integration.csproj", true)]));

        var violations = EvaluateDeviceHostProjectRules(graph);

        Assert.Contains(violations, v => v.Contains("FlowPilot.Server.Integration", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("FlowPilot.Modules.Methods", StringComparison.Ordinal));
    }

    [Fact]
    public void R2_Negative_DetectsForbiddenPackagesAndMissingDepsJson()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.deps.json");
        Assert.Throws<FileNotFoundException>(() => EvaluateDepsJsonForForbiddenPackages(missingPath));

        var tempDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"fp-r2-{Guid.NewGuid():N}"));
        try
        {
            var badDepsPath = Path.Combine(tempDir.FullName, "FlowPilot.DeviceHost.deps.json");
            File.WriteAllText(badDepsPath, """
                {
                  "targets": {
                    ".NETCoreApp,Version=v10.0": {
                      "FlowPilot.DeviceHost/1.0.0": {
                        "dependencies": { "Npgsql": "10.0.1", "Dapper": "2.1.79" }
                      },
                      "Npgsql/10.0.1": {},
                      "Dapper/2.1.79": {}
                    }
                  },
                  "libraries": {
                    "FlowPilot.DeviceHost/1.0.0": { "type": "project" },
                    "Npgsql/10.0.1": { "type": "package" },
                    "Dapper/2.1.79": { "type": "package" }
                  }
                }
                """);

            var depsViolations = EvaluateDepsJsonForForbiddenPackages(badDepsPath);
            Assert.Contains(depsViolations, v => v.Contains("Npgsql", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(depsViolations, v => v.Contains("Dapper", StringComparison.OrdinalIgnoreCase));

            var cleanDepsPath = Path.Combine(tempDir.FullName, "clean.deps.json");
            File.WriteAllText(cleanDepsPath, """
                {
                  "targets": {
                    ".NETCoreApp,Version=v10.0": {
                      "FlowPilot.DeviceHost/1.0.0": {
                        "dependencies": { "Microsoft.Data.Sqlite": "10.0.0" }
                      },
                      "Microsoft.Data.Sqlite/10.0.0": {}
                    }
                  },
                  "libraries": {
                    "FlowPilot.DeviceHost/1.0.0": { "type": "project" },
                    "Microsoft.Data.Sqlite/10.0.0": { "type": "package" }
                  }
                }
                """);

            Assert.Empty(EvaluateDepsJsonForForbiddenPackages(cleanDepsPath));

            var badPropsPath = Path.Combine(tempDir.FullName, "Directory.Build.props");
            File.WriteAllText(badPropsPath, """
                <Project>
                  <ItemGroup>
                    <PackageReference Include="Npgsql.DependencyInjection" Version="10.0.0" />
                    <PackageReference Update="Dapper" Version="2.1.79" />
                  </ItemGroup>
                </Project>
                """);

            var propsViolations = EvaluateDirectoryBuildPropsForForbiddenPackages(badPropsPath);
            Assert.Contains(propsViolations, v => v.Contains("Npgsql.DependencyInjection", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(propsViolations, v => v.Contains("Dapper", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    internal static Dictionary<string, ProjectNode> LoadRepositoryProjectGraph(string baseDirectory)
    {
        var graph = new Dictionary<string, ProjectNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var (outputFolder, repoPrefix) in ProjectRoots)
        {
            var rootPath = Path.Combine(baseDirectory, outputFolder);
            if (!Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException(
                    $"Expected copied project directory '{rootPath}' for '{repoPrefix}' is missing.");
            }

            var csprojFiles = Directory.GetFiles(rootPath, "*.csproj", SearchOption.AllDirectories);
            if (csprojFiles.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Copied project directory '{rootPath}' contains no .csproj files.");
            }

            foreach (var csprojFile in csprojFiles)
            {
                var relativeUnderRoot = Path.GetRelativePath(rootPath, csprojFile).Replace('\\', '/');
                var repoRelativePath = NormalizeRepoRelativePath($"{repoPrefix}/{relativeUnderRoot}");
                var doc = XDocument.Load(csprojFile);
                var edges = new List<ProjectEdge>();

                foreach (var refNode in doc.Descendants("ProjectReference"))
                {
                    var include = (string?)refNode.Attribute("Include");
                    if (string.IsNullOrWhiteSpace(include))
                    {
                        continue;
                    }

                    var targetDir = Path.GetDirectoryName(repoRelativePath)?.Replace('\\', '/') ?? string.Empty;
                    var normalizedTarget = NormalizeRepoRelativePath($"{targetDir}/{include}");
                    var refOutputAttr = (string?)refNode.Attribute("ReferenceOutputAssembly")
                        ?? refNode.Element("ReferenceOutputAssembly")?.Value;
                    var referenceOutputAssembly = !string.Equals(refOutputAttr?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

                    edges.Add(new ProjectEdge(normalizedTarget, referenceOutputAssembly));
                }

                var projectName = Path.GetFileNameWithoutExtension(repoRelativePath);
                graph[repoRelativePath] = new ProjectNode(repoRelativePath, projectName, edges);
            }
        }

        return graph;
    }

    internal static List<string> EvaluatePhoenixProtocolAndServerRules(IReadOnlyDictionary<string, ProjectNode> graph)
    {
        var violations = new List<string>();

        foreach (var node in graph.Values.OrderBy(n => n.RepoRelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var (dependencies, unresolved) = GetTransitiveDependencies(graph, node.RepoRelativePath);
            foreach (var missing in unresolved)
            {
                violations.Add($"{node.RepoRelativePath} has unresolved ProjectReference '{missing}'.");
            }

            if (dependencies.Any(dep => string.Equals(GetProjectName(dep), PhoenixProtocolProject, StringComparison.OrdinalIgnoreCase)) &&
                !string.Equals(node.Name, PhoenixProtocolProject, StringComparison.OrdinalIgnoreCase))
            {
                var isAllowed = false;
                if (node.RepoRelativePath.StartsWith("src/", StringComparison.OrdinalIgnoreCase))
                {
                    isAllowed = string.Equals(node.Name, DeviceHostProject, StringComparison.OrdinalIgnoreCase);
                }
                else if (node.RepoRelativePath.StartsWith("tools/", StringComparison.OrdinalIgnoreCase))
                {
                    isAllowed = AllowedToolPhoenixConsumers.Contains(node.Name);
                }
                else if (node.RepoRelativePath.StartsWith("tests/", StringComparison.OrdinalIgnoreCase))
                {
                    isAllowed = AllowedTestPhoenixConsumers.Contains(node.Name);
                }

                if (!isAllowed)
                {
                    violations.Add($"{node.RepoRelativePath} transitively references forbidden project '{PhoenixProtocolProject}'.");
                }
            }
        }

        if (!graph.ContainsKey(ServerPath))
        {
            violations.Add($"Required project '{ServerPath}' was not found in the project graph.");
        }
        else
        {
            var (serverDeps, _) = GetTransitiveDependencies(graph, ServerPath);
            foreach (var dep in serverDeps)
            {
                var depName = GetProjectName(dep);
                if (ServerForbiddenTransitiveProjects.Any(f => string.Equals(depName, f, StringComparison.OrdinalIgnoreCase)))
                {
                    violations.Add($"{ServerProject} must not transitively reference '{depName}' (found via '{dep}').");
                }
            }
        }

        return violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    internal static List<string> EvaluateDeviceHostProjectRules(IReadOnlyDictionary<string, ProjectNode> graph)
    {
        var violations = new List<string>();
        if (!graph.ContainsKey(DeviceHostPath))
        {
            violations.Add($"Required project '{DeviceHostPath}' was not found in the project graph.");
            return violations;
        }

        var (deviceHostDeps, unresolved) = GetTransitiveDependencies(graph, DeviceHostPath);
        foreach (var missing in unresolved)
        {
            violations.Add($"{DeviceHostPath} has unresolved ProjectReference '{missing}'.");
        }

        foreach (var dep in deviceHostDeps)
        {
            var depName = GetProjectName(dep);
            if (depName.StartsWith("FlowPilot.Modules.", StringComparison.OrdinalIgnoreCase) ||
                depName.StartsWith("FlowPilot.Server", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"{DeviceHostProject} must not transitively reference '{depName}' (found via '{dep}').");
            }
        }

        return violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    internal static List<string> EvaluateDepsJsonForForbiddenPackages(string depsJsonPath)
    {
        if (!File.Exists(depsJsonPath))
        {
            throw new FileNotFoundException(
                $"DeviceHost dependency manifest '{depsJsonPath}' was not found.",
                depsJsonPath);
        }

        var violations = new List<string>();
        using var stream = File.OpenRead(depsJsonPath);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (!root.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object || !targets.EnumerateObject().Any())
        {
            violations.Add($"Manifest '{depsJsonPath}' is missing a non-empty 'targets' section.");
            return violations;
        }

        if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object || !libraries.EnumerateObject().Any())
        {
            violations.Add($"Manifest '{depsJsonPath}' is missing a non-empty 'libraries' section.");
            return violations;
        }

        foreach (var target in targets.EnumerateObject())
        {
            foreach (var entry in target.Value.EnumerateObject())
            {
                var pkgName = ExtractPackageName(entry.Name);
                if (IsForbiddenDataPackage(pkgName))
                {
                    violations.Add($"targets[{target.Name}] contains forbidden package '{entry.Name}'.");
                }

                if (entry.Value.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (var dep in deps.EnumerateObject())
                    {
                        if (IsForbiddenDataPackage(dep.Name))
                        {
                            violations.Add($"targets[{target.Name}].{entry.Name} depends on forbidden package '{dep.Name}'.");
                        }
                    }
                }

                foreach (var assetGroupName in new[] { "runtime", "compile" })
                {
                    if (entry.Value.TryGetProperty(assetGroupName, out var assets) && assets.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var asset in assets.EnumerateObject())
                        {
                            var fileName = Path.GetFileNameWithoutExtension(asset.Name.Replace('\\', '/'));
                            if (IsForbiddenDataPackage(fileName))
                            {
                                violations.Add($"targets[{target.Name}].{entry.Name}.{assetGroupName} contains forbidden assembly '{asset.Name}'.");
                            }
                        }
                    }
                }
            }
        }

        foreach (var library in libraries.EnumerateObject())
        {
            var pkgName = ExtractPackageName(library.Name);
            if (IsForbiddenDataPackage(pkgName))
            {
                violations.Add($"libraries contains forbidden package '{library.Name}'.");
            }
        }

        return violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    internal static List<string> EvaluateDirectoryBuildPropsForForbiddenPackages(string propsPath)
    {
        if (!File.Exists(propsPath))
        {
            throw new FileNotFoundException($"Directory.Build.props '{propsPath}' was not found.", propsPath);
        }

        var violations = new List<string>();
        var doc = XDocument.Load(propsPath);
        foreach (var pkgRef in doc.Descendants("PackageReference"))
        {
            foreach (var attrName in new[] { "Include", "Update" })
            {
                var value = (string?)pkgRef.Attribute(attrName);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                foreach (var item in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (IsForbiddenDataPackage(item))
                    {
                        violations.Add($"Directory.Build.props PackageReference {attrName}='{item}' globally injects a forbidden database package.");
                    }
                }
            }
        }

        return violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static (HashSet<string> Dependencies, List<string> Unresolved) GetTransitiveDependencies(
        IReadOnlyDictionary<string, ProjectNode> graph,
        string startPath)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unresolved = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(startPath);

        while (queue.Count > 0)
        {
            var currentPath = queue.Dequeue();
            if (!graph.TryGetValue(currentPath, out var current))
            {
                continue;
            }

            foreach (var edge in current.References)
            {
                // Sole documented build-ordering edge used by R2 to guarantee FlowPilot.DeviceHost.deps.json exists.
                if (string.Equals(current.RepoRelativePath, ArchitectureTestsPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(edge.TargetRepoRelativePath, DeviceHostPath, StringComparison.OrdinalIgnoreCase) &&
                    !edge.ReferenceOutputAssembly)
                {
                    continue;
                }

                if (!graph.ContainsKey(edge.TargetRepoRelativePath))
                {
                    unresolved.Add(edge.TargetRepoRelativePath);
                    continue;
                }

                if (!string.Equals(edge.TargetRepoRelativePath, startPath, StringComparison.OrdinalIgnoreCase) &&
                    visited.Add(edge.TargetRepoRelativePath))
                {
                    queue.Enqueue(edge.TargetRepoRelativePath);
                }
            }
        }

        return (visited, unresolved);
    }

    private static bool IsForbiddenDataPackage(string name) =>
        name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "Dapper", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Dapper.", StringComparison.OrdinalIgnoreCase);

    private static string ExtractPackageName(string key)
    {
        var slashIndex = key.IndexOf('/', StringComparison.Ordinal);
        return slashIndex >= 0 ? key[..slashIndex] : key;
    }

    private static string GetProjectName(string repoRelativePath) =>
        Path.GetFileNameWithoutExtension(repoRelativePath);

    private static string NormalizeRepoRelativePath(string path)
    {
        var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack);
    }

    private static Dictionary<string, ProjectNode> BuildSyntheticGraph(
        params (string Path, ProjectEdge[] Edges)[] entries) =>
        entries.ToDictionary(
            e => NormalizeRepoRelativePath(e.Path),
            e => new ProjectNode(NormalizeRepoRelativePath(e.Path), GetProjectName(e.Path), e.Edges),
            StringComparer.OrdinalIgnoreCase);

    internal sealed record ProjectEdge(string TargetRepoRelativePath, bool ReferenceOutputAssembly);

    internal sealed record ProjectNode(string RepoRelativePath, string Name, IReadOnlyList<ProjectEdge> References);
}
