using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using FlowPilot.Server.Endpoints;

namespace FlowPilot.Tests.Architecture
{
public sealed class EndpointIsolationTests
{
    private static readonly string[] ForbiddenDataNamespaces = ["Npgsql", "Dapper"];

    private static readonly Dictionary<short, OpCode> OpCodeMap = BuildOpCodeMap();

    [Fact]
    public void R6_ServerEndpointsDoNotReferenceNpgsqlOrDapper()
    {
        var serverAssembly = typeof(MethodEndpoints).Assembly;
        var violations = FindForbiddenTypeReferences(
            serverAssembly,
            "FlowPilot.Server.Endpoints",
            ForbiddenDataNamespaces);

        Assert.Empty(violations);
    }

    [Fact]
    public void R6_Negative_DetectsAsyncCatchLambdaAndSignatureViolations()
    {
        var violations = FindForbiddenTypeReferences(
            typeof(EndpointIsolationTests).Assembly,
            "FlowPilot.Tests.Architecture.Fixtures.BadEndpoints",
            ForbiddenDataNamespaces);

        Assert.Contains(violations, v => v.Contains("AsyncCatchEndpoint", StringComparison.Ordinal) && v.Contains("Npgsql.PostgresException", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("LambdaDapperEndpoint", StringComparison.Ordinal) && v.Contains("Dapper.DynamicParameters", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("SignatureNpgsqlEndpoint", StringComparison.Ordinal) && v.Contains("Npgsql.", StringComparison.Ordinal));
    }

    [Fact]
    public void R6_Negative_AllowsCleanEndpointFixture()
    {
        var violations = FindForbiddenTypeReferences(
            typeof(EndpointIsolationTests).Assembly,
            "FlowPilot.Tests.Architecture.Fixtures.CleanEndpoints",
            ForbiddenDataNamespaces);

        Assert.Empty(violations);
    }

    internal static List<string> FindForbiddenTypeReferences(
        Assembly assembly,
        string namespacePrefix,
        string[] forbiddenNamespacePrefixes) =>
        FindForbiddenTypeReferences(
            assembly,
            namespacePrefix,
            type =>
            {
                if (type.Namespace is null)
                {
                    return null;
                }

                var forbidden = forbiddenNamespacePrefixes.FirstOrDefault(ns => IsInNamespace(type.Namespace, ns));
                return forbidden is null ? null : $"forbidden namespace '{forbidden}'";
            },
            requireTargetTypes: true);

    internal static List<string> FindForbiddenTypeReferences(
        Assembly assembly,
        string? namespacePrefix,
        Func<Type, string?> getViolationReason,
        bool requireTargetTypes)
    {
        var targetTypes = namespacePrefix is null
            ? assembly.GetTypes()
            : assembly.GetTypes()
                .Where(type => IsInNamespace(GetEnclosingRootType(type).Namespace, namespacePrefix))
                .ToArray();

        if (requireTargetTypes)
        {
            Assert.NotEmpty(targetTypes);
        }

        var violations = new List<string>();
        const BindingFlags DeclaredMembers = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;

        foreach (var type in targetTypes)
        {
            var rootType = GetEnclosingRootType(type);
            var structuralTypes = new HashSet<Type>();

            void CollectType(Type? candidate)
            {
                if (candidate is null || !structuralTypes.Add(candidate))
                {
                    return;
                }

                if (candidate.IsArray || candidate.IsByRef || candidate.IsPointer)
                {
                    CollectType(candidate.GetElementType());
                    return;
                }

                if (candidate.IsGenericType)
                {
                    if (!candidate.IsGenericTypeDefinition)
                    {
                        CollectType(candidate.GetGenericTypeDefinition());
                    }

                    foreach (var arg in candidate.GetGenericArguments())
                    {
                        CollectType(arg);
                    }
                }
            }

            void RecordIfForbidden(Type candidate, string memberName)
            {
                var reason = getViolationReason(candidate);
                if (reason is not null)
                {
                    violations.Add($"{rootType.FullName} ({type.FullName}.{memberName}) -> {candidate.FullName} ({reason})");
                }
            }

            void InspectAttributes(IEnumerable<CustomAttributeData> attributes)
            {
                foreach (var attribute in attributes)
                {
                    CollectType(attribute.AttributeType);
                    foreach (var arg in attribute.ConstructorArguments)
                    {
                        CollectType(arg.ArgumentType);
                        if (arg.Value is Type typeValue)
                        {
                            CollectType(typeValue);
                        }
                    }

                    foreach (var named in attribute.NamedArguments)
                    {
                        CollectType(named.TypedValue.ArgumentType);
                        if (named.TypedValue.Value is Type typeValue)
                        {
                            CollectType(typeValue);
                        }
                    }
                }
            }

            void InspectMethodBase(MethodBase method)
            {
                InspectAttributes(method.GetCustomAttributesData());
                if (method is MethodInfo methodInfo)
                {
                    CollectType(methodInfo.ReturnType);
                    InspectAttributes(methodInfo.ReturnParameter.GetCustomAttributesData());

                    if (methodInfo.IsGenericMethodDefinition)
                    {
                        foreach (var genericArg in methodInfo.GetGenericArguments())
                        {
                            InspectAttributes(genericArg.GetCustomAttributesData());
                            foreach (var constraint in genericArg.GetGenericParameterConstraints())
                            {
                                CollectType(constraint);
                            }
                        }
                    }
                }

                foreach (var parameter in method.GetParameters())
                {
                    CollectType(parameter.ParameterType);
                    InspectAttributes(parameter.GetCustomAttributesData());
                }

                MethodBody? body;
                try
                {
                    body = method.GetMethodBody();
                }
                catch (InvalidOperationException)
                {
                    body = null;
                }

                if (body is null)
                {
                    return;
                }

                foreach (var local in body.LocalVariables)
                {
                    CollectType(local.LocalType);
                }

                foreach (var clause in body.ExceptionHandlingClauses)
                {
                    if (clause.Flags == ExceptionHandlingClauseOptions.Clause && clause.CatchType is not null)
                    {
                        CollectType(clause.CatchType);
                    }
                }

                var il = body.GetILAsByteArray();
                if (il is null || il.Length == 0)
                {
                    return;
                }

                var typeGenericArgs = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
                var methodGenericArgs = method is MethodInfo { IsGenericMethod: true } gm
                    ? gm.GetGenericArguments()
                    : Type.EmptyTypes;

                foreach (var token in ReadMetadataTokensFromIl(il))
                {
                    MemberInfo? member;
                    try
                    {
                        member = method.Module.ResolveMember(token, typeGenericArgs, methodGenericArgs);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    switch (member)
                    {
                        case Type resolvedType:
                            CollectType(resolvedType);
                            break;
                        case FieldInfo fieldInfo:
                            CollectType(fieldInfo.DeclaringType);
                            CollectType(fieldInfo.FieldType);
                            break;
                        case MethodInfo resolvedMethod:
                            CollectType(resolvedMethod.DeclaringType);
                            CollectType(resolvedMethod.ReturnType);
                            foreach (var p in resolvedMethod.GetParameters())
                            {
                                CollectType(p.ParameterType);
                            }

                            if (resolvedMethod.IsGenericMethod)
                            {
                                foreach (var arg in resolvedMethod.GetGenericArguments())
                                {
                                    CollectType(arg);
                                }
                            }

                            break;
                        case ConstructorInfo resolvedCtor:
                            CollectType(resolvedCtor.DeclaringType);
                            foreach (var p in resolvedCtor.GetParameters())
                            {
                                CollectType(p.ParameterType);
                            }

                            break;
                    }
                }
            }

            CollectType(type.BaseType);
            InspectAttributes(type.GetCustomAttributesData());
            foreach (var iface in type.GetInterfaces())
            {
                CollectType(iface);
            }

            foreach (var field in type.GetFields(DeclaredMembers))
            {
                CollectType(field.FieldType);
                InspectAttributes(field.GetCustomAttributesData());
            }

            foreach (var property in type.GetProperties(DeclaredMembers))
            {
                CollectType(property.PropertyType);
                InspectAttributes(property.GetCustomAttributesData());
            }

            foreach (var ev in type.GetEvents(DeclaredMembers))
            {
                CollectType(ev.EventHandlerType);
                InspectAttributes(ev.GetCustomAttributesData());
            }

            foreach (var ctor in type.GetConstructors(DeclaredMembers))
            {
                InspectMethodBase(ctor);
            }

            foreach (var method in type.GetMethods(DeclaredMembers))
            {
                InspectMethodBase(method);
            }

            foreach (var referenced in structuralTypes)
            {
                RecordIfForbidden(referenced, type.Name);
            }
        }

        return violations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<int> ReadMetadataTokensFromIl(byte[] il)
    {
        var offset = 0;
        while (offset < il.Length)
        {
            short value = il[offset++];
            if (value == 0xFE)
            {
                if (offset >= il.Length)
                {
                    yield break;
                }

                value = (short)((value << 8) | il[offset++]);
            }

            if (!OpCodeMap.TryGetValue(value, out var opCode))
            {
                yield break;
            }

            switch (opCode.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    offset += 1;
                    break;
                case OperandType.InlineVar:
                    offset += 2;
                    break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.ShortInlineR:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                    offset += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    offset += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (offset + 4 > il.Length)
                    {
                        yield break;
                    }

                    var count = BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4 + (count * 4);
                    break;
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                    if (offset + 4 > il.Length)
                    {
                        yield break;
                    }

                    yield return BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(offset, 4));
                    offset += 4;
                    break;
            }
        }
    }

    private static Dictionary<short, OpCode> BuildOpCodeMap()
    {
        var map = new Dictionary<short, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode opCode)
            {
                map[opCode.Value] = opCode;
            }
        }

        return map;
    }

    private static Type GetEnclosingRootType(Type type)
    {
        var current = type;
        while (current.DeclaringType is not null)
        {
            current = current.DeclaringType;
        }

        return current;
    }

    private static bool IsInNamespace(string? actualNamespace, string targetNamespace) =>
        actualNamespace is not null &&
        (string.Equals(actualNamespace, targetNamespace, StringComparison.Ordinal) ||
         actualNamespace.StartsWith(targetNamespace + ".", StringComparison.Ordinal));
}
}

namespace FlowPilot.Tests.Architecture.Fixtures.BadEndpoints
{
    internal sealed class AsyncCatchEndpoint
    {
        public async Task<bool> HandleAsync(Func<Task> next)
        {
            try
            {
                await next();
                return true;
            }
            catch (Npgsql.PostgresException)
            {
                return false;
            }
        }
    }

    internal sealed class LambdaDapperEndpoint
    {
        public Func<int> CreateHandler() => () =>
        {
            var p = new Dapper.DynamicParameters();
            p.Add("x", 1);
            return p.ParameterNames.Count();
        };
    }

    internal sealed class SignatureNpgsqlEndpoint
    {
        public Npgsql.NpgsqlConnection? Connection { get; set; }
    }
}

namespace FlowPilot.Tests.Architecture.Fixtures.CleanEndpoints
{
    internal sealed class CleanEndpoint
    {
        public async Task<bool> HandleAsync(Func<Task> next)
        {
            try
            {
                await next();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}
