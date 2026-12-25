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
        { "Methods", true },
        { "ScientificData", false },
        { "ScientificProcessing", true },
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

    private static void AssertLayerDependencies(
        Assembly assembly,
        string layerNamespace,
        string[] forbiddenNamespaces,
        bool requireTypes)
    {
        var layerTypes = assembly.GetTypes()
            .Where(type => IsInNamespace(type.Namespace, layerNamespace))
            .ToArray();

        if (requireTypes)
        {
            Assert.NotEmpty(layerTypes);
        }

        // Structural/signature reflection intentionally does not scan IL method bodies for static calls.
        var violations = new List<string>();
        foreach (var type in layerTypes)
        {
            foreach (var referenced in CollectStructuralTypeReferences(type))
            {
                if (referenced.Namespace is null)
                {
                    continue;
                }

                var forbidden = forbiddenNamespaces.FirstOrDefault(ns => IsInNamespace(referenced.Namespace, ns));
                if (forbidden is not null)
                {
                    violations.Add($"{type.FullName} -> {referenced.FullName} (forbidden namespace '{forbidden}')");
                }
            }
        }

        Assert.Empty(violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    private static bool IsInNamespace(string? actualNamespace, string targetNamespace) =>
        actualNamespace is not null &&
        (string.Equals(actualNamespace, targetNamespace, StringComparison.Ordinal) ||
         actualNamespace.StartsWith(targetNamespace + ".", StringComparison.Ordinal));

    private static HashSet<Type> CollectStructuralTypeReferences(Type type)
    {
        var visited = new HashSet<Type>();
        const BindingFlags DeclaredMembers = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;

        void AddType(Type? candidate)
        {
            if (candidate is null || !visited.Add(candidate))
            {
                return;
            }

            if (candidate.IsArray || candidate.IsByRef || candidate.IsPointer)
            {
                AddType(candidate.GetElementType());
                return;
            }

            if (candidate.IsGenericType)
            {
                if (!candidate.IsGenericTypeDefinition)
                {
                    AddType(candidate.GetGenericTypeDefinition());
                }

                foreach (var arg in candidate.GetGenericArguments())
                {
                    AddType(arg);
                }
            }
        }

        void AddAttributes(IEnumerable<CustomAttributeData> attributes)
        {
            foreach (var attribute in attributes)
            {
                AddType(attribute.AttributeType);
                foreach (var arg in attribute.ConstructorArguments)
                {
                    AddType(arg.ArgumentType);
                    if (arg.Value is Type typeValue)
                    {
                        AddType(typeValue);
                    }
                }

                foreach (var named in attribute.NamedArguments)
                {
                    AddType(named.TypedValue.ArgumentType);
                    if (named.TypedValue.Value is Type typeValue)
                    {
                        AddType(typeValue);
                    }
                }
            }
        }

        void AddMethodBase(MethodBase method)
        {
            AddAttributes(method.GetCustomAttributesData());
            if (method is MethodInfo methodInfo)
            {
                AddType(methodInfo.ReturnType);
                AddAttributes(methodInfo.ReturnParameter.GetCustomAttributesData());

                if (methodInfo.IsGenericMethodDefinition)
                {
                    foreach (var genericArg in methodInfo.GetGenericArguments())
                    {
                        AddAttributes(genericArg.GetCustomAttributesData());
                        foreach (var constraint in genericArg.GetGenericParameterConstraints())
                        {
                            AddType(constraint);
                        }
                    }
                }
            }

            foreach (var parameter in method.GetParameters())
            {
                AddType(parameter.ParameterType);
                AddAttributes(parameter.GetCustomAttributesData());
            }

            try
            {
                if (method.GetMethodBody() is { LocalVariables: var locals })
                {
                    foreach (var local in locals)
                    {
                        AddType(local.LocalType);
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Ignore dynamic or unavailable method bodies.
            }
        }

        AddType(type.BaseType);
        AddAttributes(type.GetCustomAttributesData());
        foreach (var iface in type.GetInterfaces())
        {
            AddType(iface);
        }

        foreach (var field in type.GetFields(DeclaredMembers))
        {
            AddType(field.FieldType);
            AddAttributes(field.GetCustomAttributesData());
        }

        foreach (var property in type.GetProperties(DeclaredMembers))
        {
            AddType(property.PropertyType);
            AddAttributes(property.GetCustomAttributesData());
        }

        foreach (var ev in type.GetEvents(DeclaredMembers))
        {
            AddType(ev.EventHandlerType);
            AddAttributes(ev.GetCustomAttributesData());
        }

        foreach (var ctor in type.GetConstructors(DeclaredMembers))
        {
            AddMethodBase(ctor);
        }

        foreach (var method in type.GetMethods(DeclaredMembers))
        {
            AddMethodBase(method);
        }

        return visited;
    }
}
