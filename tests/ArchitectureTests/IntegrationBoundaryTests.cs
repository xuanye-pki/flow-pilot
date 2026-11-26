using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace FlowPilot.Tests.Architecture;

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

        AssertDoesNotExposeInternalsToAdapter("FlowPilot.Modules.Instruments", "FlowPilot.Server.DeviceHostAdapter");
        AssertAdapterOnlyUsesPublicModuleContracts("FlowPilot.Server.DeviceHostAdapter");
    }

    [Fact]
    public void ServerIntegrationOnlyReferencesS1BusinessModulesAndPublicContracts()
    {
        var project = LoadHostProject("FlowPilot.Server.Integration");
        var projectRefs = GetProjectReferences(project);

        string[] allowedModules =
        [
            "FlowPilot.Modules.Measurement",
            "FlowPilot.Modules.Instruments",
            "FlowPilot.Modules.ScientificData",
        ];

        Assert.All(projectRefs, path =>
            Assert.True(
                allowedModules.Any(module => path.Contains(module, StringComparison.OrdinalIgnoreCase)),
                $"FlowPilot.Server.Integration must not reference '{path}'."));

        foreach (var module in allowedModules)
        {
            AssertDoesNotExposeInternalsToAdapter(module, "FlowPilot.Server.Integration");
        }

        AssertAdapterOnlyUsesPublicModuleContracts("FlowPilot.Server.Integration");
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

    private static void AssertAdapterOnlyUsesPublicModuleContracts(string adapterAssemblyName)
    {
        var adapterAssembly = Assembly.Load(adapterAssemblyName);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in adapterAssembly.GetTypes())
        {
            CheckModuleType(type.BaseType, adapterAssemblyName);
            foreach (var iface in type.GetInterfaces())
            {
                CheckModuleType(iface, adapterAssemblyName);
            }

            foreach (var field in type.GetFields(flags))
            {
                CheckModuleType(field.FieldType, adapterAssemblyName);
            }

            foreach (var property in type.GetProperties(flags))
            {
                CheckModuleType(property.PropertyType, adapterAssemblyName);
            }

            foreach (var ctor in type.GetConstructors(flags))
            {
                foreach (var param in ctor.GetParameters())
                {
                    CheckModuleType(param.ParameterType, adapterAssemblyName);
                }
            }

            foreach (var method in type.GetMethods(flags))
            {
                CheckModuleType(method.ReturnType, adapterAssemblyName);
                foreach (var param in method.GetParameters())
                {
                    CheckModuleType(param.ParameterType, adapterAssemblyName);
                }
            }
        }
    }

    private static void CheckModuleType(Type? referencedType, string adapterAssemblyName)
    {
        if (referencedType is null)
        {
            return;
        }

        if (referencedType.IsGenericType)
        {
            foreach (var arg in referencedType.GetGenericArguments())
            {
                CheckModuleType(arg, adapterAssemblyName);
            }
        }

        if (referencedType.HasElementType)
        {
            CheckModuleType(referencedType.GetElementType(), adapterAssemblyName);
        }

        var assemblyName = referencedType.Assembly.GetName().Name;
        if (assemblyName is null || !assemblyName.StartsWith("FlowPilot.Modules.", StringComparison.Ordinal))
        {
            return;
        }

        var ns = referencedType.Namespace ?? string.Empty;
        var isContract = ns == $"{assemblyName}.Contracts" ||
                         ns.StartsWith($"{assemblyName}.Contracts.", StringComparison.Ordinal);

        Assert.True(
            referencedType.IsPublic && isContract,
            $"{adapterAssemblyName} must only reference public Contracts types from {assemblyName}, but referenced '{referencedType.FullName}'.");
    }
}
