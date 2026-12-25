using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace FlowPilot.Tests.Architecture
{
public sealed class IntegrationBoundaryTests
{
    private static readonly string[] AllBusinessModules =
    [
        "FlowPilot.Modules.Workflow",
        "FlowPilot.Modules.Samples",
        "FlowPilot.Modules.Methods",
        "FlowPilot.Modules.Measurement",
        "FlowPilot.Modules.Instruments",
        "FlowPilot.Modules.ScientificProcessing",
        "FlowPilot.Modules.ScientificData",
        "FlowPilot.Modules.Reporting",
    ];

    [Fact]
    public void DeviceHostProtocolHasZeroBusinessModuleDependencies()
    {
        var project = LoadHostProject("FlowPilot.DeviceHost.Protocol");
        var projectRefs = GetProjectReferences(project);
        var assemblyRefs = Assembly.Load("FlowPilot.DeviceHost.Protocol").GetReferencedAssemblies();

        Assert.DoesNotContain(projectRefs, path =>
            AllBusinessModules.Any(module => path.Contains(module, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(assemblyRefs, name =>
            AllBusinessModules.Any(module => string.Equals(name.Name, module, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void HostRuntimeHasZeroBusinessModuleDependencies()
    {
        var project = LoadHostProject("FlowPilot.HostRuntime");
        var projectRefs = GetProjectReferences(project);
        var assemblyRefs = Assembly.Load("FlowPilot.HostRuntime").GetReferencedAssemblies();

        Assert.DoesNotContain(projectRefs, path =>
            AllBusinessModules.Any(module => path.Contains(module, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(assemblyRefs, name =>
            AllBusinessModules.Any(module => string.Equals(name.Name, module, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void InstrumentsModuleHasZeroGrpcProtobufOrSdkDependencies()
    {
        var project = LoadModuleProject("Instruments");
        var projectRefs = GetProjectReferences(project);
        var packageRefs = GetPackageReferences(project);
        var assemblyRefs = Assembly.Load("FlowPilot.Modules.Instruments").GetReferencedAssemblies();

        Assert.Empty(projectRefs);
        Assert.DoesNotContain(packageRefs, pkg => IsForbiddenProtocolOrSdkDependency(pkg));
        Assert.DoesNotContain(assemblyRefs, name => IsForbiddenProtocolOrSdkDependency(name.Name ?? string.Empty));
    }

    [Fact]
    public void DeviceHostHasZeroBusinessModuleDependencies()
    {
        var project = LoadHostProject("FlowPilot.DeviceHost");
        var projectRefs = GetProjectReferences(project);

        Assert.DoesNotContain(projectRefs, path =>
            AllBusinessModules.Any(module => path.Contains(module, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ServerDeviceHostAdapterOnlyReferencesInstrumentsAndProtocolAndPublicContracts()
    {
        var project = LoadHostProject("FlowPilot.Server.DeviceHostAdapter");
        var projectRefs = GetProjectReferences(project);

        Assert.All(projectRefs, path =>
            Assert.True(
                path.Contains("FlowPilot.Modules.Instruments", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("FlowPilot.DeviceHost.Protocol", StringComparison.OrdinalIgnoreCase),
                $"FlowPilot.Server.DeviceHostAdapter must not reference '{path}'."));

        foreach (var module in AllBusinessModules)
        {
            AssertDoesNotExposeInternalsToAdapter(module, "FlowPilot.Server.DeviceHostAdapter");
        }

        AssertAdapterOnlyUsesPublicModuleContracts("FlowPilot.Server.DeviceHostAdapter");
    }

    [Fact]
    public void ServerIntegrationOnlyReferencesBusinessModulesHostRuntimeAndPublicContracts()
    {
        var project = LoadHostProject("FlowPilot.Server.Integration");
        var projectRefs = GetProjectReferences(project);
        var packageRefs = GetPackageReferences(project);

        Assert.All(projectRefs, path =>
            Assert.True(
                AllBusinessModules.Any(module => path.Contains(module, StringComparison.OrdinalIgnoreCase)) ||
                path.Contains("FlowPilot.HostRuntime", StringComparison.OrdinalIgnoreCase),
                $"FlowPilot.Server.Integration must not reference '{path}'."));

        Assert.DoesNotContain(packageRefs, pkg =>
            pkg.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pkg, "Dapper", StringComparison.OrdinalIgnoreCase) ||
            pkg.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));

        foreach (var module in AllBusinessModules)
        {
            AssertDoesNotExposeInternalsToAdapter(module, "FlowPilot.Server.Integration");
        }

        AssertAdapterOnlyUsesPublicModuleContracts("FlowPilot.Server.Integration");
    }

    [Fact]
    public void R7_ServerIntegrationIlMethodBodiesOnlyUsePublicModuleContractsAndNoDatabaseOrAspNetCore()
    {
        var integrationAssembly = Assembly.Load("FlowPilot.Server.Integration");
        var violations = EndpointIsolationTests.FindForbiddenTypeReferences(
            integrationAssembly,
            namespacePrefix: null,
            GetServerIntegrationViolationReason,
            requireTargetTypes: true);

        Assert.Empty(violations);
    }

    [Fact]
    public void R7_Negative_DetectsForbiddenDatabaseAspNetCoreAndNonContractCallsInServerIntegration()
    {
        var violations = EndpointIsolationTests.FindForbiddenTypeReferences(
            typeof(IntegrationBoundaryTests).Assembly,
            "FlowPilot.Tests.Architecture.Fixtures.BadIntegration",
            GetServerIntegrationViolationReason,
            requireTargetTypes: true);

        Assert.Contains(violations, v => v.Contains("CallsNpgsql", StringComparison.Ordinal) && v.Contains("Npgsql.", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("CallsDapper", StringComparison.Ordinal) && v.Contains("Dapper.", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("CallsAspNetCore", StringComparison.Ordinal) && v.Contains("Microsoft.AspNetCore.", StringComparison.Ordinal));

        var nonContractType = Assembly.Load("FlowPilot.Modules.Workflow")
            .GetType("FlowPilot.Modules.Workflow.Domain.WorkflowScanTransitions", throwOnError: true)!;
        var contractType = typeof(FlowPilot.Modules.Workflow.Contracts.IWorkflowScanTransitions);
        var moduleType = typeof(FlowPilot.Modules.Workflow.WorkflowModule);

        Assert.NotNull(GetServerIntegrationViolationReason(nonContractType));
        Assert.Null(GetServerIntegrationViolationReason(contractType));
        Assert.Null(GetServerIntegrationViolationReason(moduleType));
    }

    private static string? GetServerIntegrationViolationReason(Type type)
    {
        if (type.Namespace is not null &&
            (IsInNamespace(type.Namespace, "Npgsql") ||
             IsInNamespace(type.Namespace, "Dapper") ||
             IsInNamespace(type.Namespace, "Microsoft.AspNetCore")))
        {
            return $"forbidden infrastructure namespace '{type.Namespace}'";
        }

        var assemblyName = type.Assembly.GetName().Name;
        if (assemblyName is null || !assemblyName.StartsWith("FlowPilot.Modules.", StringComparison.Ordinal))
        {
            return null;
        }

        var moduleShortName = assemblyName["FlowPilot.Modules.".Length..];
        var normalizedNs = type.Namespace ?? string.Empty;
        var isContract = normalizedNs == $"{assemblyName}.Contracts" ||
                         normalizedNs.StartsWith($"{assemblyName}.Contracts.", StringComparison.Ordinal);
        var isRegistration = normalizedNs == assemblyName &&
                             string.Equals(type.Name, $"{moduleShortName}Module", StringComparison.Ordinal);

        return type.IsPublic && (isContract || isRegistration)
            ? null
            : $"non-contract module type in '{assemblyName}'";
    }

    private static bool IsInNamespace(string actualNamespace, string targetNamespace) =>
        string.Equals(actualNamespace, targetNamespace, StringComparison.Ordinal) ||
        actualNamespace.StartsWith(targetNamespace + ".", StringComparison.Ordinal);

    [Fact]
    public void ServerIntegrationUsesModulePairSubdirectoriesAndServerRootHasNoAdaptersOrCoordinators()
    {
        var repoRoot = FindRepositoryRoot();
        var integrationRoot = Path.Combine(repoRoot, "src", "Hosts", "FlowPilot.Server.Integration");
        var serverRoot = Path.Combine(repoRoot, "src", "Hosts", "FlowPilot.Server");

        var integrationRelativePaths = Directory.GetFiles(integrationRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifactPath(path))
            .Select(path => Path.GetRelativePath(integrationRoot, path).Replace('\\', '/'))
            .ToArray();

        var serverRootFiles = Directory.GetFiles(serverRoot, "*.cs", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Cast<string>()
            .ToArray();

        Assert.Empty(FindIntegrationLayoutViolations(integrationRelativePaths));
        Assert.Empty(FindServerRootAdapterViolations(serverRootFiles));
    }

    [Fact]
    public void R5_Negative_DetectsDisallowedModuleTypeReference()
    {
        var violations = new List<string>();
        CheckModuleTypeReference(
            "FlowPilot.Modules.Workflow",
            "FlowPilot.Modules.Workflow.Domain",
            "WorkflowScanTransitions",
            isPublic: true,
            "FlowPilot.Modules.Workflow.Domain.WorkflowScanTransitions",
            "TestAdapter",
            violations);
        CheckModuleTypeReference(
            "FlowPilot.Modules.Workflow",
            "FlowPilot.Modules.Workflow.Contracts",
            "InternalHelper",
            isPublic: false,
            "FlowPilot.Modules.Workflow.Contracts.InternalHelper",
            "TestAdapter",
            violations);
        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, v => v.Contains("WorkflowScanTransitions", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("InternalHelper", StringComparison.Ordinal));
    }

    [Fact]
    public void R5_Negative_AllowsPublicContractAndModuleRegistrationTypes()
    {
        var violations = new List<string>();
        CheckModuleType(typeof(FlowPilot.Modules.Workflow.Contracts.IWorkflowScanTransitions), "TestAdapter", violations);
        CheckModuleType(typeof(FlowPilot.Modules.Workflow.WorkflowModule), "TestAdapter", violations);
        Assert.Empty(violations);
    }

    [Fact]
    public void R5_Negative_DetectsStrayIntegrationAndServerRootFiles()
    {
        var layoutViolations = FindIntegrationLayoutViolations(
        [
            "ServerIntegrationRegistration.cs",
            "LooseAdapter.cs",
            "RandomFolder/MyAdapter.cs",
            "Measurement_Instruments/InstrumentAcquisitionPortAdapter.cs",
            "Workflow_UnknownModule/Foo.cs",
        ]);
        Assert.Contains(layoutViolations, v => v.Contains("LooseAdapter.cs", StringComparison.Ordinal));
        Assert.Contains(layoutViolations, v => v.Contains("RandomFolder/MyAdapter.cs", StringComparison.Ordinal));
        Assert.Contains(layoutViolations, v => v.Contains("Workflow_UnknownModule/Foo.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(layoutViolations, v => v.Contains("ServerIntegrationRegistration.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(layoutViolations, v => v.Contains("InstrumentAcquisitionPortAdapter.cs", StringComparison.Ordinal));

        var serverViolations = FindServerRootAdapterViolations(
        [
            "Program.cs",
            "DeviceHostStartup.cs",
            "WorkflowScanCoordinator.cs",
            "MethodInstrumentCatalogAdapter.cs",
            "RuntimeGateDeviceHostObserver.cs",
        ]);
        Assert.Contains("WorkflowScanCoordinator.cs", serverViolations);
        Assert.Contains("MethodInstrumentCatalogAdapter.cs", serverViolations);
        Assert.Contains("RuntimeGateDeviceHostObserver.cs", serverViolations);
        Assert.DoesNotContain("Program.cs", serverViolations);
        Assert.DoesNotContain("DeviceHostStartup.cs", serverViolations);
    }

    private static XDocument LoadHostProject(string hostProjectName)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "HostProjects",
            hostProjectName,
            $"{hostProjectName}.csproj");
        return XDocument.Load(path);
    }

    private static XDocument LoadModuleProject(string moduleName)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "ModuleProjects",
            $"FlowPilot.Modules.{moduleName}",
            $"FlowPilot.Modules.{moduleName}.csproj");
        return XDocument.Load(path);
    }

    private static string[] GetProjectReferences(XDocument project) =>
        project.Descendants("ProjectReference")
            .Select(node => (string?)node.Attribute("Include") ?? string.Empty)
            .ToArray();

    private static string[] GetPackageReferences(XDocument project) =>
        project.Descendants("PackageReference")
            .Select(node => (string?)node.Attribute("Include") ?? string.Empty)
            .ToArray();

    private static bool IsForbiddenProtocolOrSdkDependency(string name) =>
        name.StartsWith("Grpc.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Google.Protobuf", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("FlowPilot.DeviceHost.Protocol", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("FlowPilot.Integrations.PhoenixProtocol", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("FlowPilot.InstrumentSimulator", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("FlowPilot.S0Probe", StringComparison.OrdinalIgnoreCase);

    private static void AssertDoesNotExposeInternalsToAdapter(string moduleAssemblyName, string adapterAssemblyName)
    {
        var moduleAssembly = Assembly.Load(moduleAssemblyName);
        var internalsVisibleAttributes = moduleAssembly.GetCustomAttributes<InternalsVisibleToAttribute>();

        Assert.DoesNotContain(internalsVisibleAttributes, attr =>
            attr.AssemblyName.Equals(adapterAssemblyName, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly HashSet<string> KnownModuleShortNames = new(StringComparer.Ordinal)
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

    internal static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FlowPilot.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate repository root containing FlowPilot.sln.");
    }

    internal static bool IsBuildArtifactPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> FindIntegrationLayoutViolations(IEnumerable<string> relativePaths)
    {
        var violations = new List<string>();
        foreach (var rel in relativePaths)
        {
            var segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 1)
            {
                if (!string.Equals(segments[0], "ServerIntegrationRegistration.cs", StringComparison.Ordinal))
                {
                    violations.Add($"Root-level file '{rel}' must live in a module-pair subdirectory.");
                }

                continue;
            }

            if (segments.Length != 2)
            {
                violations.Add($"File '{rel}' must live directly under a module-pair subdirectory.");
                continue;
            }

            var pairParts = segments[0].Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (pairParts.Length < 2 || pairParts.Any(part => !KnownModuleShortNames.Contains(part)))
            {
                violations.Add($"File '{rel}' uses invalid module-pair folder '{segments[0]}'.");
            }
        }

        return violations;
    }

    private static List<string> FindServerRootAdapterViolations(IEnumerable<string> fileNames) =>
        fileNames
            .Where(name =>
                name.EndsWith("Adapter.cs", StringComparison.Ordinal) ||
                name.EndsWith("Adapters.cs", StringComparison.Ordinal) ||
                name.EndsWith("Coordinator.cs", StringComparison.Ordinal) ||
                string.Equals(name, "RuntimeGateDeviceHostObserver.cs", StringComparison.Ordinal))
            .ToList();

    private static void AssertAdapterOnlyUsesPublicModuleContracts(string adapterAssemblyName)
    {
        var adapterAssembly = Assembly.Load(adapterAssemblyName);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var violations = new List<string>();

        foreach (var type in adapterAssembly.GetTypes())
        {
            CheckModuleType(type.BaseType, adapterAssemblyName, violations);
            foreach (var iface in type.GetInterfaces())
            {
                CheckModuleType(iface, adapterAssemblyName, violations);
            }

            foreach (var field in type.GetFields(flags))
            {
                CheckModuleType(field.FieldType, adapterAssemblyName, violations);
            }

            foreach (var property in type.GetProperties(flags))
            {
                CheckModuleType(property.PropertyType, adapterAssemblyName, violations);
            }

            foreach (var ctor in type.GetConstructors(flags))
            {
                foreach (var param in ctor.GetParameters())
                {
                    CheckModuleType(param.ParameterType, adapterAssemblyName, violations);
                }
            }

            foreach (var method in type.GetMethods(flags))
            {
                CheckModuleType(method.ReturnType, adapterAssemblyName, violations);
                foreach (var param in method.GetParameters())
                {
                    CheckModuleType(param.ParameterType, adapterAssemblyName, violations);
                }
            }
        }

        Assert.Empty(violations);
    }

    private static void CheckModuleType(Type? referencedType, string adapterAssemblyName, List<string> violations)
    {
        if (referencedType is null)
        {
            return;
        }

        if (referencedType.IsGenericType)
        {
            foreach (var arg in referencedType.GetGenericArguments())
            {
                CheckModuleType(arg, adapterAssemblyName, violations);
            }
        }

        if (referencedType.HasElementType)
        {
            CheckModuleType(referencedType.GetElementType(), adapterAssemblyName, violations);
        }

        var assemblyName = referencedType.Assembly.GetName().Name;
        if (assemblyName is null)
        {
            return;
        }

        CheckModuleTypeReference(
            assemblyName,
            referencedType.Namespace,
            referencedType.Name,
            referencedType.IsPublic,
            referencedType.FullName ?? referencedType.Name,
            adapterAssemblyName,
            violations);
    }

    private static void CheckModuleTypeReference(
        string assemblyName,
        string? ns,
        string typeName,
        bool isPublic,
        string fullName,
        string adapterAssemblyName,
        List<string> violations)
    {
        if (!assemblyName.StartsWith("FlowPilot.Modules.", StringComparison.Ordinal))
        {
            return;
        }

        var normalizedNs = ns ?? string.Empty;
        var moduleShortName = assemblyName["FlowPilot.Modules.".Length..];
        var isContract = normalizedNs == $"{assemblyName}.Contracts" ||
                         normalizedNs.StartsWith($"{assemblyName}.Contracts.", StringComparison.Ordinal);
        var isRegistration = normalizedNs == assemblyName &&
                             string.Equals(typeName, $"{moduleShortName}Module", StringComparison.Ordinal);

        if (!(isPublic && (isContract || isRegistration)))
        {
            violations.Add(
                $"{adapterAssemblyName} must only reference public Contracts or {{Module}}Module registration types from {assemblyName}, but referenced '{fullName}'.");
        }
    }
}
}

namespace FlowPilot.Tests.Architecture.Fixtures.BadIntegration
{
    internal sealed class CallsNpgsql
    {
        public string Create() => new Npgsql.NpgsqlConnectionStringBuilder().ConnectionString;
    }

    internal sealed class CallsDapper
    {
        public object Create() => new Dapper.DynamicParameters();
    }

    internal sealed class CallsAspNetCore
    {
        public int Status() => new Microsoft.AspNetCore.Http.DefaultHttpContext().Response.StatusCode;
    }
}
