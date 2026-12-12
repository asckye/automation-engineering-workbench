using ModelContextProtocol.Server;
using System;
using System.Linq;
using System.Reflection;

internal static class EngineSurfaceChecks
{
    [McpServerToolType]
    public sealed class InstanceTools
    {
        private readonly string dependency;
        internal int Calls;
        public InstanceTools(string dependency) { this.dependency = dependency; }
        [McpServerTool(Name = "SurfaceAlias")]
        public string Read(string suffix) => dependency + ":" + suffix + ":" + ++Calls;
        [McpServerTool(Name = "SurfaceDuplicate")]
        public void FirstDuplicate() { }
        private string Helper(int value) => value.ToString();
        public string Overload(int value) => value.ToString();
        public string Overload(string value) => value;
    }

    [McpServerToolType]
    public static class StaticTools
    {
        [McpServerTool]
        public static string SurfaceFallback() => "static";
        [McpServerTool(Name = "surfaceduplicate")]
        public static void SecondDuplicate() { }
    }

    public sealed class UnmarkedTools
    {
        [McpServerTool]
        public static void SurfaceUnmarked() { }
    }

    public sealed class Session
    {
        public void Shared() { }
        public void Signature(string value) { }
    }

    public sealed class Service
    {
        private int value = 7;
        public int Value => value;
        public void Shared() { }
        public void Signature(int value) { }
        public void Collision() { }
        public Func<int> WithDelegate(int offset) => () => value + offset;
    }

    public sealed class OtherService { public void Collision() { } }

    internal static void Run(Assembly server, Action<bool, string> check)
    {
        var surface = new EngineSurface(typeof(EngineSurfaceChecks).Assembly.GetTypes(), typeof(Session), typeof(Service), typeof(OtherService));
        bool Missing(Action lookup, string name)
        {
            try { lookup(); return false; }
            catch (MissingMemberException ex) { return ex.Message.Contains(name) && ex.Message.Contains("Searched:"); }
        }
        bool Ambiguous(Action lookup, params string[] names)
        {
            try { lookup(); return false; }
            catch (AmbiguousMatchException ex) { return names.All(ex.Message.Contains); }
        }

        var instance = surface.Tool("surfacealias");
        check(instance.Name == "Read" && instance.DeclaringType == typeof(InstanceTools), "EngineSurface resolves MCP aliases case-insensitively with the declaring type");
        var fallback = surface.Tool("SurfaceFallback");
        check(fallback.DeclaringType == typeof(StaticTools) && fallback.IsStatic, "EngineSurface falls back to the CLR name across tool types");
        check(Missing(() => surface.Tool("Read"), "Read"), "EngineSurface does not expose an aliased tool by its CLR name");
        check(Missing(() => surface.Tool("SurfaceUnmarked"), "SurfaceUnmarked"), "EngineSurface ignores methods on types without the tool-type attribute");
        check(Missing(() => surface.Tool("Overload"), "Overload"), "EngineSurface excludes non-tool helpers from MCP name lookup");
        check(surface.ToolMethod("Helper", BindingFlags.NonPublic | BindingFlags.Instance).IsPrivate, "EngineSurface finds private CLR helpers");
        check(surface.ToolMethod("Overload", new[] { typeof(int) }).GetParameters()[0].ParameterType == typeof(int), "EngineSurface selects CLR overloads by parameter types");
        check(Ambiguous(() => surface.ToolMethod("Overload"), typeof(InstanceTools).FullName!, "Int32", "String"), "EngineSurface reports ambiguous CLR overloads with declaring types and signatures");
        check(Ambiguous(() => surface.Tool("SURFACEDUPLICATE"), typeof(InstanceTools).FullName!, "FirstDuplicate", typeof(StaticTools).FullName!, "SecondDuplicate"), "EngineSurface reports case-insensitive MCP name collisions across types");
        check(Missing(() => surface.ToolMethod("Helper", BindingFlags.Public | BindingFlags.Instance), "Helper"), "EngineSurface preserves explicit method visibility flags");

        check(surface.Method("Shared").DeclaringType == typeof(Session), "EngineSurface searches the session before services");
        check(surface.Method("Signature", new[] { typeof(int) }).DeclaringType == typeof(Service), "EngineSurface searches services for the requested overload");
        check(surface.Member("value").DeclaringType == typeof(Service) && surface.Field("value").IsPrivate
            && surface.Property("Value").DeclaringType == typeof(Service), "EngineSurface resolves members, private fields and properties on services");
        check(Missing(() => surface.Method("Absent"), "Absent"), "EngineSurface reports missing session members with the search set");
        check(Ambiguous(() => surface.Method("Collision"), typeof(Service).FullName!, typeof(OtherService).FullName!), "EngineSurface rejects ambiguous members across services");
        var family = surface.Method("WithDelegate");
        check(EngineSurface.MethodFamily(family).Any(method => method.DeclaringType!.DeclaringType == typeof(Service) && method.Name.Contains("WithDelegate")), "EngineSurface follows delegate IL on the resolved service type");
        string? failure = null;
        EngineSurface.CheckIl((ok, message) => failure = message, false, "original assertion", family);
        check(failure != null && failure.StartsWith("original assertion") && failure.Contains(typeof(Service).FullName!) && failure.Contains("WithDelegate"), "EngineSurface IL failures retain the assertion and name its declaring type");

        AdapterIntegrationChecks.Surface(server, EngineSurface.ForAdapter(server), check);
        PilotToolChecks.UsageServesEveryMigratedExampleAgainstItsActualSchema(server, check);
    }
}
