using System;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Safety;
using TiaMcp.PlcWorker;
using TiaMcp.WorkerChannel;

// ISSUE-29: the product dispatcher's failure boundary when the user closed the bound project in the TIA UI. The engine stand-in
// answers the closed-project probe with the linked ProjectClosedState, as AdapterRoot does over its session context.
internal static class ProjectClosedFixture
{
    // Issue #54: every operation that the caller lists, each through a new product dispatcher over a bound local session. One facade
    // method stands for all native code, so a call that passes the dispatcher is counted.
    private static int RunLocalSession()
    {
        var input = JsonNode.Parse(Console.ReadLine()!)!.AsObject();
        var rows = new JsonArray();
        foreach (var call in input["calls"]!.AsArray())
        {
            var engine = new AdapterRoot(new SafetySession(new Siemens.Engineering.Safety.SafetyAdministration()), false)
                { BoundFile = (string)input["file"]!, LocalSession = true };
            // As the product worker: the family operations check only the project, not the kind of binding.
            engine.HardwareDevice.SharedFamilyMutationIdentity = engine.RequireBoundIdentity;
            var facade = new AnyOperationFacade();
            string name = (string)call!["name"]!;
            var response = new FoundationWorkerDispatcher(engine, facade, name, (string)input["release"]!)
                .Dispatch(new ChannelRequest(1, "adapter." + name, call["arguments"]!.ToJsonString(), (_, _) => { }));
            rows.Add(new JsonObject { ["calls"] = facade.Calls, ["probes"] = engine.ProjectPathReads, ["message"] = response.Failure?.Message,
                ["outcome"] = response.Failure?.Outcome.ToString(),
                ["condition"] = response.Failure == null ? null : (string?)JsonNode.Parse(response.Failure.EvidenceJson)?["condition"] });
        }
        Console.WriteLine(new JsonObject { ["framework"] = AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName, ["rows"] = rows }.ToJsonString());
        return 0;
    }

    internal static int Run(string scenario)
    {
        if (scenario == "local-session") return RunLocalSession();
        // The real TIA text of the exception every member of a closed project throws.
        Exception Disposed() => new Siemens.Engineering.EngineeringObjectDisposedException("The object has either been disposed or stopped running.");
        var engine = new AdapterRoot(new SafetySession(new Siemens.Engineering.Safety.SafetyAdministration()), false);
        var facade = new ProjectClosedFacade();
        switch (scenario)
        {
            case "read-closed": facade.Failure = Disposed(); engine.ProjectPathFailure = Disposed(); break;
            case "read-sub-object": facade.Failure = Disposed(); break;
            case "identity-closed": engine.ProjectPathFailure = Disposed(); break;
            case "identity-other": engine.ProjectPathFailure = new IOException("Synthetic transport failure."); break;
            case "older-save" or "older-save-preview" or "older-write" or "older-read" or "older-export" or "older-own-save": break;
            case "write-closed": facade.Failure = Disposed(); facade.ClosesProject = engine; break;
            default: throw new ArgumentException("Unknown project-closed scenario.");
        }
        // "older-own-save" keeps the release that wrote the .ap21 file; the other scenarios run as the release after it.
        bool older = scenario.StartsWith("older-", StringComparison.Ordinal);
        var dispatcher = new FoundationWorkerDispatcher(engine, facade, older && scenario != "older-own-save" ? "21.1" : null);
        bool write = scenario.StartsWith("identity-", StringComparison.Ordinal) || scenario == "write-closed"
            || older && scenario != "older-read";
        string arguments = write
            ? new JsonObject { ["dryRun"] = scenario == "older-save-preview", ["confirm"] = true,
                ["expectedProjectFile"] = AdapterRoot.ProjectPath }.ToJsonString()
            : new JsonObject { ["softwarePath"] = "CPU" }.ToJsonString();
        var response = dispatcher.Dispatch(new ChannelRequest(1, scenario switch
        {
            "older-write" => "adapter.CompileSoftware", "older-export" => "adapter.ExportBlock", _ => write ? "adapter.SaveProject" : "adapter.ReadBlocks"
        }, arguments, (_, _) => { }));
        var row = new JsonObject { ["framework"] = AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName,
            ["operationCalls"] = facade.Calls, ["projectClosed"] = engine.ProjectClosedForTest, ["probes"] = engine.ProjectPathReads };
        if (response.Failure is { } failure)
        {
            row["message"] = failure.Message;
            row["code"] = failure.Code;
            row["outcome"] = failure.Outcome.ToString();
            row["evidence"] = JsonNode.Parse(failure.EvidenceJson);
        }
        else row["result"] = JsonNode.Parse(response.ResultJson);
        Console.WriteLine(row.ToJsonString());
        return 0;
    }
}

namespace TiaMcp.Adapters
{
    // One read and one confirmed write facade; each throws the scripted native failure.
    public sealed class ProjectClosedFacade
    {
        internal Exception? Failure;
        internal AdapterRoot? ClosesProject;
        internal int Calls;
        private string[] Answer() { Calls++; return Failure == null ? new[] { "ok" } : throw Failure; }
        public string[] ReadBlocks(string softwarePath) => Answer();
        public string[] CompileSoftware(bool dryRun) => Answer();
        public string[] ExportBlock(bool dryRun) => Answer();
        public object SaveProject(bool dryRun)
        {
            if (Failure == null) return Answer();
            Calls++;
            // The user closes the project while the write runs: from now on the bound handle is disposed as well.
            if (ClosesProject != null) ClosesProject.ProjectPathFailure = Failure;
            throw Failure!;
        }
    }

    public sealed class AnyOperationFacade
    {
        internal int Calls;
        public string[] Any(System.Text.Json.JsonElement request = default, bool dryRun = true, string action = "") { Calls++; return new[] { "ok" }; }
    }

    public sealed partial class AdapterRoot
    {
        // The bound project's Path read: null while the handle is alive.
        internal Exception? ProjectPathFailure;
        internal int ProjectPathReads;
        private readonly ProjectClosedState projectClosed = new ProjectClosedState();
        internal bool ProjectClosedForTest => projectClosed.Closed;
        private string ReadProjectPath()
        {
            ProjectPathReads++;
            if (ProjectPathFailure != null) throw ProjectPathFailure;
            return BoundFile;
        }
        private Exception? ProbeProjectPath()
        {
            try { ReadProjectPath(); return null; }
            catch (Exception error) { return error; }
        }
        // As OpennessSessionContext.ObserveProjectClosed and ObserveProjectPathFailure over a bound project and a live portal.
        internal bool ObserveProjectClosed(Exception cause) => projectClosed.Observe(cause, true, false, ProbeProjectPath);
        private bool ObserveProjectPathFailure(Exception failure) => projectClosed.Observe(failure, true, false, () => failure);
        // As AdapterRoot.RequireProjectIdentity.
        internal void RequireProjectIdentity(string expected)
        {
            if (LocalSession) throw new AdapterPreconditionException("Local-session mutation is blocked.", isArgument: false);
            RequireBoundIdentity(expected);
        }
        internal void RequireBoundIdentity(string expected)
            => MutationIdentityPolicy.RequireSameProject(expected, ProjectClosedState.ReadProjectFile(ReadProjectPath, ObserveProjectPathFailure));
    }
}

namespace TiaMcp.PlcWorker
{
    internal sealed partial class FoundationWorkerDispatcher
    {
        internal FoundationWorkerDispatcher(AdapterRoot engine, ProjectClosedFacade facade, string? release)
        {
            this.engine = engine;
            releaseKey = release ?? engine.ReleaseKey;
            policyAssembly = typeof(SafetyLoginFailure).Assembly;
            methods = WorkerOperationModule.Register(new[] { new WorkerOperationModule("", typeof(ProjectClosedFacade), () => facade,
                new[] { "ReadBlocks", "CompileSoftware", "ExportBlock", "SaveProject" }) });
        }
        internal FoundationWorkerDispatcher(AdapterRoot engine, AnyOperationFacade facade, string operation, string release)
        {
            this.engine = engine;
            releaseKey = release;
            policyAssembly = typeof(SafetyLoginFailure).Assembly;
            methods = new System.Collections.Generic.Dictionary<string, (MethodInfo Method, Func<object> Instance)>(StringComparer.Ordinal)
                { [operation] = (typeof(AnyOperationFacade).GetMethod(nameof(AnyOperationFacade.Any))!, () => facade) };
        }
    }
}
