using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4C-5: the project-lifecycle facade (ProjectLifecycleOperations) and the session-owner state that stays in the engine.
public sealed class ProjectLifecycleSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static string Native(string file) => File.ReadAllText(Path.Combine(Root, "src", "Adapters", "Native", file));

    private static IEnumerable<(string Relative, string Source)> AdapterSources()
        => new[] { Path.Combine(Root, "src", "Adapters", "Native"), Path.Combine(Root, "src", "Adapters", "Session") }
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Select(file => (Path.GetRelativePath(Root, file).Replace('\\', '/'), File.ReadAllText(file)));

    // ARCH-4C-5 (plan section 1.4 row 16, Q1): besides the engine and the context itself, only the project-lifecycle facade may
    // replace the session portal or project, and only engine partials record attach, bind, adopt, unbind and detach.
    [Fact]
    public void Only_the_engine_and_the_lifecycle_facade_replace_session_handles_and_only_the_engine_records_the_binding()
    {
        var handles = new List<string>();
        var bindings = new List<string>();
        foreach (var (relative, source) in AdapterSources())
        {
            string name = Path.GetFileName(relative);
            if (Regex.IsMatch(source, @"\b(?:SetPortal|SetProject)\(") && !name.StartsWith("PlcFoundationEngine", StringComparison.Ordinal)
                && name != "OpennessSessionContext.cs" && !name.StartsWith("ProjectLifecycleOperations", StringComparison.Ordinal))
                handles.Add(relative);
            if (Regex.IsMatch(source, @"\blifecycle\.(?:Attached|Bound|Unbound|Detached|Adopt)\(")
                && !Regex.IsMatch(source, @"\bpartial\s+class\s+PlcFoundationEngine\b"))
                bindings.Add(relative);
        }
        Assert.Empty(handles);
        Assert.Empty(bindings);
        string ports = Native("Session/ProjectLifecycleOperations.Ports.cs");
        Assert.Contains("private TiaPortal? portal { get => domains.Context.Portal; set => domains.Context.SetPortal(value); }", ports,
            StringComparison.Ordinal);
        Assert.Contains("private bool? ownsPortal { get => domains.Context.OwnsPortal; set => domains.Context.OwnsPortal = value; }", ports,
            StringComparison.Ordinal);
        Assert.Contains("private bool workerStartedPortal { get => domains.Engine.WorkerStartedPortal; set => domains.Engine.WorkerStartedPortal"
            + " = value; }", ports, StringComparison.Ordinal);
        Assert.Contains("private IPlcBindingView lifecycle => domains.Context.Binding;", ports, StringComparison.Ordinal);
        Assert.Contains("internal bool WorkerStartedPortal { get => workerStartedPortal; set => workerStartedPortal = value; }",
            Native("Session/PortalSessionGuards.cs"), StringComparison.Ordinal);
    }

    // ARCH-4C-5 (plan Q1): the four host-callback receivers stay engine members; the worker wires the lifecycle callbacks on the
    // facade in the former statement order, and HostObserve status, group and session.ValidateAutomationContext read the facade.
    [Fact]
    public void Lifecycle_host_callbacks_stay_on_the_engine_and_the_worker_reads_the_facade()
    {
        string adopters = Native("Session/PlcFoundationEngine.ProjectLifecycle.cs");
        Assert.Matches(@"\bpartial\s+class\s+PlcFoundationEngine\b", adopters);
        foreach (string method in new[] { "AdoptCreatedProjectLifecycleProcess(int processId, long processStartTicks)",
            "RefreshProjectLifecyclePath()", "AdoptProjectLifecycleRetrieved(object returned)", "ReleaseProjectLifecycleProject()" })
        {
            Assert.Contains("public void " + method, adopters, StringComparison.Ordinal);
            Assert.DoesNotContain("void " + method, Native("Session/ProjectLifecycleWorker.cs"), StringComparison.Ordinal);
        }
        string program = File.ReadAllText(Path.Combine(Root, "src", "PlcWorker", "Program.cs"));
        string[] order = { "engine.ProjectLifecycle.ProjectLaunchWithUserInterface = options.WithUi;",
            "engine.ProjectLifecycle.ProjectEnsureGroup = () =>", "engine.ProjectLifecycle.ProjectConnectionCreated = connection =>",
            "engine.AdoptCreatedProjectLifecycleProcess(processId, session.ReserveCreatedProcess(processId));",
            "engine.ProjectLifecycle.ProjectRetrieved = engine.AdoptProjectLifecycleRetrieved;",
            "engine.ProjectLifecycle.ProjectSavedAs = engine.RefreshProjectLifecyclePath;",
            "engine.ProjectLifecycle.ProjectReleased = engine.ReleaseProjectLifecycleProject;",
            "primitive => engine.ProjectLifecycle.ProjectScaffoldOperation = primitive" };
        int at = -1;
        foreach (string statement in order)
        {
            int next = program.IndexOf(statement, StringComparison.Ordinal);
            Assert.True(next > at, statement);
            at = next;
        }
        string observations = File.ReadAllText(Path.Combine(Root, "src", "PlcWorker", "WorkerObservations.cs"));
        Assert.Contains("var cached = JsonSerializer.SerializeToNode(engine.ProjectLifecycle.ReadProjectLifecycleBinding());", observations,
            StringComparison.Ordinal);
        Assert.Contains("FixGroup = engine.ProjectLifecycle.EnsureOpennessUserGroup,", observations, StringComparison.Ordinal);
        Assert.Contains(".SerializeToNode(engine.ProjectLifecycle.ValidateAutomationContext((string?)values[\"plc\"]!,"
            + " (string?)values[\"hmi\"]!));", observations, StringComparison.Ordinal);
    }
}
