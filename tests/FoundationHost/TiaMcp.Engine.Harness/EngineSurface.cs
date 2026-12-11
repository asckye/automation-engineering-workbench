using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

// Resolve the supplied tool declarations and release-specific adapter without constructing a session.
internal sealed partial class EngineSurface
{
    private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    private const BindingFlags All = Public | BindingFlags.NonPublic;
    private readonly Type[] toolTypes;
    private readonly Type? sessionType;
    private readonly Type[] serviceTypes;
    internal Assembly? Adapter { get; private set; }

    internal static bool IsHostTool(Assembly engine, string name)
    {
        var families = Program.FindReferencedType(engine, "TiaMcp.Adapters.Contracts.ReleaseToolFamilies");
        if (!(bool)families.GetMethod("Contains")!.Invoke(null, new object[] { name })!) return false;
        var execution = (System.Collections.IDictionary)Program.FindReferencedType(engine,
            "TiaMcp.Logic.ModelContextProtocol.ToolExecution").GetField("Table", All)!.GetValue(null)!;
        return execution.Contains(name) && (string)execution[name]! == "host";
    }

    internal static string[] PortedTools(Assembly engine, string release)
    {
        var families = Program.FindReferencedType(engine, "TiaMcp.Adapters.Contracts.ReleaseToolFamilies");
        var available = families.GetMethod("Available", new[] { typeof(string), typeof(string) });
        return ((System.Collections.IEnumerable)families.GetField("All")!.GetValue(null)!).Cast<object>()
            .Where(f => (bool)f.GetType().GetMethod("Available")!.Invoke(f, new object[] { release })!)
            .SelectMany(f => (string[])f.GetType().GetProperty("Tools")!.GetValue(f)!)
            .Where(tool => available == null || (bool)available.Invoke(null, new object[] { release, tool })!).ToArray();
    }

    private static Assembly? LoadAdapter(Assembly engine)
    {
        var reference = engine.GetReferencedAssemblies().SingleOrDefault(name => name.Name!.StartsWith("TiaMcp.Adapter.", StringComparison.Ordinal));
        return reference == null ? null : Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(engine.Location)!, reference.Name + ".dll"));
    }

    internal static EngineSurface ForAdapter(Assembly engine)
    {
        var adapter = LoadAdapter(engine) ?? throw new InvalidOperationException("The engine has no shared adapter reference.");
        var plcServices = adapter.GetType("TiaMcp.Adapters.PlcServices", true)!;
        return new EngineSurface(Array.Empty<Type>(), null, plcServices) { Adapter = adapter };
    }

    // Explicit types let the harness exercise future instance tools and services without adding engine fixtures.
    internal EngineSurface(IEnumerable<Type> toolTypes, Type? sessionType, params Type[] serviceTypes)
    {
        this.toolTypes = toolTypes.Where(type => type.GetCustomAttribute<McpServerToolTypeAttribute>() != null).Distinct().ToArray();
        this.sessionType = sessionType;
        this.serviceTypes = serviceTypes.Distinct().Where(type => type != sessionType).ToArray();
    }

    internal MethodInfo Tool(string toolName) => Unique(
        toolTypes.SelectMany(type => type.GetMethods(Public)).Where(method =>
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            return attribute != null && string.Equals(attribute.Name ?? method.Name, toolName, StringComparison.OrdinalIgnoreCase);
        }), "MCP tool '" + toolName + "'", toolTypes);

    internal MethodInfo ToolMethod(string methodName, BindingFlags flags = All, Type[]? parameterTypes = null)
        => Unique(toolTypes.SelectMany(type => type.GetMethods(flags)).Where(method => Matches(method, methodName, parameterTypes)),
            "tool method '" + methodName + "'", toolTypes);

    internal MethodInfo ToolMethod(string methodName, Type[] parameterTypes) => ToolMethod(methodName, All, parameterTypes);

    internal MemberInfo Member(string name, BindingFlags flags = All)
        => SessionMember(name, type => type.GetMember(name, flags));

    internal FieldInfo Field(string name, BindingFlags flags = All)
        => SessionMember(name, type => type.GetFields(flags).Where(field => field.Name == name));

    internal PropertyInfo Property(string name, BindingFlags flags = Public)
        => SessionMember(name, type => type.GetProperties(flags).Where(property => property.Name == name));

    internal MethodInfo Method(string name, BindingFlags flags = Public, Type[]? parameterTypes = null)
        => SessionMember(name, type => type.GetMethods(flags).Where(method => Matches(method, name, parameterTypes)));

    internal MethodInfo Method(string name, Type[] parameterTypes) => Method(name, Public, parameterTypes);

    private T SessionMember<T>(string name, Func<Type, IEnumerable<T>> find) where T : MemberInfo
    {
        if (sessionType == null) return Unique(serviceTypes.SelectMany(find), "service member '" + name + "'", serviceTypes);
        var session = find(sessionType).ToArray();
        if (session.Length != 0) return Unique(session.Concat(serviceTypes.Where(type => type.Assembly == Adapter).SelectMany(find)),
            "session/adapter member '" + name + "'", new[] { sessionType }.Concat(serviceTypes));
        return Unique(serviceTypes.SelectMany(find), "session/service member '" + name + "'", new[] { sessionType }.Concat(serviceTypes));
    }

    private static bool Matches(MethodInfo method, string name, Type[]? parameterTypes)
        => method.Name == name && (parameterTypes == null || method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameterTypes));

    private static T Unique<T>(IEnumerable<T> candidates, string name, IEnumerable<Type> searched) where T : MemberInfo
    {
        var matches = candidates.GroupBy(member => (member.Module, member.MetadataToken)).Select(group => group.First()).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length == 0)
            throw new MissingMemberException("EngineSurface could not find " + name + ". Searched: " + string.Join(", ", searched.Select(type => type.FullName)));
        throw new AmbiguousMatchException("EngineSurface found ambiguous " + name + ": " + string.Join("; ", matches.Select(Describe)));
    }

    // Include compiler-generated delegate bodies on the resolved declaring type, even after a service move.
    internal static IEnumerable<MethodInfo> MethodFamily(MethodInfo method)
    {
        var type = method.DeclaringType!;
        return type.GetMethods(All).Concat(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(nested => nested.GetMethods(All)));
    }

    internal static string Describe(MemberInfo member) => member.DeclaringType!.FullName + "." + member;

    internal static void CheckIl(Action<bool, string> check, bool ok, string message, params MethodInfo[] methods)
        => check(ok, ok ? message : message + " [" + string.Join("; ", methods.Select(Describe)) + "]");
}
