using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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

    // ARCH-4C-5 review: the engine's DisconnectCore hands the session's ownsPortal and workerStartedPortal flags to PlcDisconnectState
    // unchanged (the Adapters.Contracts disconnect test feeds the same two flags to the same call).
    [Fact]
    public void Disconnect_passes_the_portal_ownership_flags_to_the_disconnect_state()
    {
        string core = EngineSources.BlockAfter(Native("Session/PlcFoundationEngine.cs"), "private PlcDisconnectResult DisconnectCore(bool userRequested)");
        Assert.Contains("bool started = ownsPortal==true && workerStartedPortal && lifecycle.ProcessId.HasValue && disconnect.Result==null;", core,
            StringComparison.Ordinal);
        Assert.Contains("var result=disconnect.Execute(lifecycle.ProcessId,ownsPortal,()=>{ ReleasePortalEvents(); portal!.Dispose(); },false,"
            + "workerStartedPortal,", core, StringComparison.Ordinal);
    }

    private static readonly HashSet<string> KnownOwnershipSetters = new(StringComparer.Ordinal) {
        "src/Adapters/Native/Session/PlcFoundationEngine.cs:ownsPortal:OwnsPortal",
        "src/Adapters/Native/Session/ProjectLifecycleOperations.Ports.cs:ownsPortal:OwnsPortal",
        "src/Adapters/Native/Session/ProjectLifecycleOperations.Ports.cs:workerStartedPortal:WorkerStartedPortal"
    };

    // Every assignment to an OwnsPortal or WorkerStartedPortal property (other than false) in the adapter and worker sources, as
    // file:enclosing member:property. The lower-case field writes stay with NoSessionLockSources.RequireKnownPortalStarts.
    private static string[] OwnershipSetterSites(IEnumerable<(string Relative, string Source)> sources)
    {
        var found = new List<string>();
        foreach (var (relative, source) in sources)
        {
            // Every release branch, including branches inactive in this test build.
            string allBranches = Regex.Replace(source, @"(?m)^[ \t]*#(?:if|elif|else|endif|define|undef)\b[^\r\n]*", "");
            foreach (var assignment in CSharpSyntaxTree.ParseText(allBranches).GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                string? name = assignment.Left switch {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                    _ => null
                };
                if (name is not ("OwnsPortal" or "WorkerStartedPortal") || assignment.Right.IsKind(SyntaxKind.FalseLiteralExpression)) continue;
                var owner = assignment.Ancestors().FirstOrDefault(node => node is MemberDeclarationSyntax and not TypeDeclarationSyntax);
                string member = owner switch {
                    PropertyDeclarationSyntax property => property.Identifier.ValueText,
                    MethodDeclarationSyntax method => method.Identifier.ValueText,
                    ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                    _ => "?"
                };
                found.Add(relative + ":" + member + ":" + name);
            }
        }
        return found.Order(StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<(string Relative, string Source)> OwnershipSources()
        => AdapterSources().Concat(Directory.EnumerateFiles(Path.Combine(Root, "src", "PlcWorker"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Select(file => (Path.GetRelativePath(Root, file).Replace('\\', '/'), File.ReadAllText(file))));

    // ARCH-4C-5 review: portal ownership is written through a property only by the engine's own shim and the lifecycle facade's two
    // port shims; any other OwnsPortal or WorkerStartedPortal setter call bypasses the known portal starts.
    [Fact]
    public void Portal_ownership_properties_are_set_only_by_the_known_shims()
        => Assert.Equal(KnownOwnershipSetters.Order(StringComparer.Ordinal), OwnershipSetterSites(OwnershipSources()));

    [Fact]
    public void A_planted_portal_ownership_setter_fails_the_contract()
    {
        var sources = OwnershipSources().Append(("src/Adapters/Native/Session/NewPortal.cs",
            "class NewPortal { void Start() {\n#if TIA21\n domains.Engine.WorkerStartedPortal = true; domains.Context.OwnsPortal = started;\n#endif\n} }"));
        var sites = OwnershipSetterSites(sources);
        Assert.Contains("src/Adapters/Native/Session/NewPortal.cs:Start:WorkerStartedPortal", sites);
        Assert.Contains("src/Adapters/Native/Session/NewPortal.cs:Start:OwnsPortal", sites);
        Assert.NotEqual(KnownOwnershipSetters.Order(StringComparer.Ordinal), sites);
    }
}
