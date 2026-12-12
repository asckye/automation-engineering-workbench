using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

// ARCH-4A-1: the session context keeps the engine's former gate order, owner-thread refusal and reset-chain semantics.
public sealed class OpennessSessionContextTests
{
    private sealed class RecordingGate : ISessionGate
    {
        public readonly List<string> Calls = new();
        public Exception? Disposed, Inactive, Lost, Unbound;
        public bool PortalLost { get; set; }
        public void RequireNotDisposed() { Calls.Add("disposed"); if (Disposed != null) throw Disposed; }
        public void RequireActive() { Calls.Add("active"); if (Inactive != null) throw Inactive; }
        public void RequirePortalAlive() { Calls.Add("alive"); if (Lost != null) throw Lost; }
        public void RequireBound() { Calls.Add("bound"); if (Unbound != null) throw Unbound; }
    }

    private sealed class RecordingPages : IDisposable
    {
        public int Disposals;
        public Exception? Failure;
        public void Dispose() { Disposals++; if (Failure != null) throw Failure; }
    }

    private static OpennessSessionContext Create(RecordingGate gate, string release = "21", PlcLifecycleState? lifecycle = null)
        => new(release, Environment.CurrentManagedThreadId, gate, lifecycle ?? new PlcLifecycleState());

    private static T OnOtherThread<T>(Func<T> action)
    {
        T result = default!;
        var thread = new Thread(() => result = action());
        thread.Start();
        thread.Join();
        return result;
    }

    private static Exception? Refusal(Action action)
        => OnOtherThread(() => { try { action(); return null; } catch (Exception error) { return error; } });

    [Fact]
    public void Gate_checks_run_in_the_former_engine_order()
    {
        var gate = new RecordingGate();
        var context = Create(gate);
        context.Check();
        Assert.Equal(new[] { "disposed", "active" }, gate.Calls);
        gate.Calls.Clear();
        context.Check(true);
        Assert.Equal(new[] { "disposed" }, gate.Calls);
        context.SetPortal(new global::Siemens.Engineering.TiaPortal());
        context.SetProject(new global::Siemens.Engineering.Project());
        gate.Calls.Clear();
        context.RequirePortal();
        // Former Portal(): Check() then disconnect.RequireActive() then RequirePortalAlive().
        Assert.Equal(new[] { "disposed", "active", "active", "alive" }, gate.Calls);
        gate.Calls.Clear();
        context.RequireProject();
        // Former Project(): Portal() then lifecycle.RequireBound().
        Assert.Equal(new[] { "disposed", "active", "active", "alive", "bound" }, gate.Calls);
    }

    [Theory]
    [InlineData("14sp1"), InlineData("17"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Wrong_thread_is_refused_with_the_owner_message(string release)
    {
        var context = Create(new RecordingGate(), release);
        context.SetPortal(new global::Siemens.Engineering.TiaPortal());
        context.OwnsPortal = false;
        string expected = Assert.Throws<InvalidOperationException>(() => PlcLifecyclePolicy.RequireOwner(release, -1)).Message;
        foreach (var action in new Action[] { () => context.Check(), () => context.Check(true), () => _ = context.Portal, () => _ = context.Project,
            () => context.SetPortal(null), () => context.SetProject(null), () => context.RequirePortal(), () => context.RequireProject(),
            () => context.AddObserver(new SessionResetObserver(() => { })), () => context.ResetObservers(),
            () => context.AddPortalObserver(new SessionResetObserver(() => { })) })
        {
            var error = Assert.IsType<InvalidOperationException>(Refusal(action));
            Assert.Equal(expected, error.Message);
        }
        // Flags without native state stay readable off the owner thread (process-loss and shutdown readers).
        Assert.True(OnOtherThread(() => context.HasPortal));
        Assert.False(OnOtherThread(() => context.HasProject));
        Assert.False(OnOtherThread(() => context.OwnsPortal));
        Assert.NotNull(context.Portal);
    }

    [Fact]
    public void Disposal_is_refused_before_the_thread_check_and_disconnect_unless_allowed()
    {
        var gate = new RecordingGate { Disposed = new ObjectDisposedException(nameof(AdapterRoot)) };
        var context = Create(gate);
        Assert.Same(gate.Disposed, Refusal(() => context.Check(true)));
        Assert.Same(gate.Disposed, Assert.Throws<ObjectDisposedException>(() => context.RequirePortal()));
        gate.Disposed = null;
        gate.Inactive = new InvalidOperationException("disconnected");
        Assert.Same(gate.Inactive, Assert.Throws<InvalidOperationException>(() => context.Check()));
        context.Check(true);
        Assert.Same(gate.Inactive, Refusal(() => context.Check()));
    }

    [Fact]
    public void Unbound_and_missing_handles_are_refused_exactly_as_before()
    {
        var gate = new RecordingGate();
        var lifecycle = new PlcLifecycleState();
        var context = Create(gate, "17", lifecycle);
        Assert.Equal("Attach to an explicitly selected TIA process first.",
            Assert.Throws<InvalidOperationException>(() => context.RequirePortal()).Message);
        context.SetPortal(new global::Siemens.Engineering.TiaPortal());
        gate.Unbound = new AdapterPreconditionException("Bind or open an explicit project/session first.", isArgument: false);
        Assert.Same(gate.Unbound, Assert.Throws<AdapterPreconditionException>(() => context.RequireProject()));
        gate.Unbound = null;
        Assert.Equal("Bind, open or create an explicit project first.",
            Assert.Throws<InvalidOperationException>(() => context.RequireProject()).Message);
        gate.Lost = new InvalidOperationException("portal lost");
        Assert.Same(gate.Lost, Assert.Throws<InvalidOperationException>(() => context.RequirePortal()));

        Assert.Equal(
            Assert.Throws<AdapterPreconditionException>(() => new PlcLifecycleState().RequireBound()).Message,
            Assert.Throws<AdapterPreconditionException>(() => context.Binding.RequireBound()).Message);
        lifecycle.Attached(4711);
        lifecycle.Bound(Path.Combine(Path.GetTempPath(), "P.ap17"), true, false);
        context.Binding.RequireBound();
        Assert.Equal(4711, context.Binding.ProcessId);
        Assert.Equal(lifecycle.ProjectFile, context.Binding.ProjectFile);
        Assert.True(context.Binding.OwnsProject);
        Assert.False(context.Binding.IsLocalSession);
    }

    [Fact]
    public void Observers_run_in_registration_order_and_the_first_exception_stops_later_ones()
    {
        var context = Create(new RecordingGate());
        Assert.False(context.HasObservers);
        context.ResetObservers();
        var calls = new List<string>();
        var failure = new InvalidOperationException("observer failed");
        bool fail = false;
        context.AddObserver(new SessionResetObserver(() => calls.Add("first")));
        context.AddObserver(new SessionResetObserver(() => { calls.Add("second"); if (fail) throw failure; }));
        context.AddObserver(new SessionResetObserver(() => calls.Add("third")));
        Assert.True(context.HasObservers);
        context.ResetObservers();
        Assert.Equal(new[] { "first", "second", "third" }, calls);
        calls.Clear();
        fail = true;
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => context.ResetObservers()));
        Assert.Equal(new[] { "first", "second" }, calls);
    }

    [Fact]
    public void No_family_state_resets_before_the_family_callbacks_are_configured()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        var pages = new RecordingPages();
        engine.UnifiedPagesForTest = pages;
        string token = engine.HmiTokenGenerationForTest;
        Assert.False(engine.HasSessionObserversForTest);
        engine.ClearWorkerSessionBinding();
        engine.RefreshWorkerSessionBinding();
        engine.ReleaseFamilyState();
        Assert.Equal(0, pages.Disposals);
        Assert.Same(pages, engine.UnifiedPagesForTest);
        Assert.Equal(token, engine.HmiTokenGenerationForTest);

        Configure(engine);
        Assert.True(engine.HasSessionObserversForTest);
        engine.ClearWorkerSessionBinding();
        Assert.Equal(1, pages.Disposals);
        Assert.Null(engine.UnifiedPagesForTest);
        Assert.NotEqual(token, engine.HmiTokenGenerationForTest);
    }

    [Fact]
    public void Family_observers_run_in_the_former_statement_order_at_every_linked_reset_site()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        Configure(engine);
        // Run each registered family observer alone: one registration each, effects in the former statement order.
        var observers = (List<IOpennessSessionObserver>)typeof(OpennessSessionContext)
            .GetField("observers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine.SessionContextForTest)!;
        Dirty();
        string dirtyToken = engine.HmiTokenGenerationForTest;
        string[] Cleared() => new[] {
            engine.BindingHmiFaultForTest == null && engine.HmiTokenGenerationForTest != dirtyToken ? "hmi" : "",
            engine.ReflectionLookupPathsForTest == null ? "reflection" : "", engine.WorkerAnalysisExportPath == null ? "export" : "",
            engine.UnifiedPagesForTest == null ? "pages" : "", !engine.EngineeringServices.HasEngineeringTransaction ? "transaction" : "",
            engine.VersionControl.teamcenter == null ? "teamcenter" : "" };
        var effects = new List<string>();
        var later = new List<string>();
        foreach (var (observer, index) in observers.ToArray().Select((observer, index) => (observer, index)))
        {
            var before = Cleared();
            observer.SessionReset();
            (index < 4 ? effects : later).Add(string.Join("+", Cleared().Where((name, i) => name.Length != 0 && before[i].Length == 0)));
        }
        Assert.Equal(new[] { "hmi", "reflection", "export", "pages" }, effects);
        // ARCH-TAIL-1a: the engineering transaction and Teamcenter observers follow the four former family observers.
        Assert.Equal(new[] { "teamcenter" }, later);
        var seen = new List<string>();
        engine.AddSessionObserverForTest(() => seen.Add(string.Join(",", engine.BindingHmiFaultForTest == null, engine.ReflectionLookupPathsForTest == null,
            engine.WorkerAnalysisExportPath == null, engine.UnifiedPagesForTest == null)));
        int expected = 0;
        void Dirty() { engine.DomainsForTest.Steps.HmiReadFault!(new Dictionary<string, object?> { ["error"] = "fault" });
            engine.EngineeringServices.UpdateEngineeringReflectionLookupPaths!("paths"); engine.PlcExchange.EngineeringRecordExportPath!("file.xml");
            engine.UnifiedPagesForTest = new RecordingPages(); engine.EngineeringServices.HasEngineeringTransaction = true;
            engine.VersionControl.teamcenter = new object(); }
        void Reset(Action site)
        {
            Dirty();
            string token = engine.HmiTokenGenerationForTest;
            site();
            Assert.Equal(++expected, seen.Count);
            // The appended observer runs last, after the family observers (HMI, reflection, export, pages).
            Assert.Equal("True,True,True,True", seen[^1]);
            Assert.NotEqual(token, engine.HmiTokenGenerationForTest);
        }
        Reset(engine.ClearWorkerSessionBinding);
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        Reset(() => engine.ProjectLifecycle.ProjectRetrieved!(engine.NewProject("ActualName")));
        Reset(() => engine.ProjectLifecycle.ProjectSavedAs!());
        engine.ReplaceProjectHandle(engine.NewProject("Other"));
        Reset(engine.RefreshWorkerSessionBinding);
        engine.ReplaceProjectHandle(null!);
        Reset(engine.RefreshWorkerSessionBinding);
        Reset(engine.ReleaseFamilyState);
    }

    [Fact]
    public void A_failing_observer_propagates_and_stops_the_later_observers_like_the_former_delegate()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        bool later = false;
        engine.AddSessionObserverForTest(() => later = true);
        engine.DomainsForTest.Steps.HmiReadFault!(new Dictionary<string, object?> { ["error"] = "fault" });
        engine.EngineeringServices.UpdateEngineeringReflectionLookupPaths!("paths");
        var pages = new RecordingPages { Failure = new IOException("pages") };
        engine.UnifiedPagesForTest = pages;
        Assert.Same(pages.Failure, Assert.Throws<IOException>(engine.ClearWorkerSessionBinding));
        Assert.Null(engine.BindingHmiFaultForTest);
        Assert.Null(engine.ReflectionLookupPathsForTest);
        Assert.Same(pages, engine.UnifiedPagesForTest);
        Assert.False(later);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void Binding_resets_the_hmi_fault_and_token_with_or_without_family_callbacks(bool configured)
    {
        var engine = new AdapterRoot("21");
        if (configured) { engine.ConfigureFixture(); Configure(engine); }
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        var primary = engine.NewProject("Line1");
        engine.Connection.Projects.Add(primary);
        var pages = new RecordingPages();
        engine.UnifiedPagesForTest = pages;
        engine.BindingHmiFaultForTest = new Dictionary<string, object?> { ["status"] = "unchanged" };
        string token = engine.HmiTokenGenerationForTest;
        Assert.Equal(configured, engine.HasSessionObserversForTest);
        engine.BindProject("Line1", primary.Path.FullName);
        Assert.Null(engine.BindingHmiFaultForTest);
        Assert.NotEqual(token, engine.HmiTokenGenerationForTest);
        Assert.Equal(1, pages.Disposals);
        Assert.Null(engine.UnifiedPagesForTest);
    }

    // ARCH-4C-1: the reflection lookup paths now live on the engineering-services facade. After the family callbacks are configured
    // the callbacks read and write that facade's paths, a session reset clears them, and their observer is still the second one.
    [Fact]
    public void Reflection_lookup_paths_live_on_the_engineering_services_facade_and_reset_second()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        Assert.Same(engine.EngineeringServices, engine.DomainsForTest.EngineeringServices);
        engine.EngineeringServices.UpdateEngineeringReflectionLookupPaths!(" Available PLC paths: PLC");
        Assert.Equal(" Available PLC paths: PLC", engine.EngineeringServices.reflectionLookupPaths);
        Assert.Equal(" Available PLC paths: PLC", engine.EngineeringServices.EngineeringReflectionLookupPaths!());
        var observers = (List<IOpennessSessionObserver>)typeof(OpennessSessionContext)
            .GetField("observers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine.SessionContextForTest)!;
        observers[0].SessionReset();
        Assert.NotNull(engine.EngineeringServices.reflectionLookupPaths);
        observers[1].SessionReset();
        Assert.Null(engine.EngineeringServices.reflectionLookupPaths);
        engine.EngineeringServices.UpdateEngineeringReflectionLookupPaths!("paths");
        engine.ClearWorkerSessionBinding();
        Assert.Null(engine.EngineeringServices.EngineeringReflectionLookupPaths!());
    }

    // ARCH-4C-3: the content-token generation and the Unified read pages now live on the HMI facade. The first family observer resets
    // the HMI read fault (EngineeringSteps) and then the facade's token; the fourth disposes the facade's pages.
    [Fact]
    public void Hmi_token_and_pages_live_on_the_hmi_facade_and_reset_first_and_fourth()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        Assert.Same(engine.Hmi, engine.DomainsForTest.Hmi);
        var observers = (List<IOpennessSessionObserver>)typeof(OpennessSessionContext)
            .GetField("observers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine.SessionContextForTest)!;
        Assert.Equal(5, observers.Count);
        engine.DomainsForTest.Steps.HmiReadFault!(new Dictionary<string, object?> { ["error"] = "fault" });
        var pages = new RecordingPages();
        engine.Hmi.unifiedPages = pages;
        string token = engine.Hmi._hmiTokenGeneration;
        observers[0].SessionReset();
        Assert.Null(engine.DomainsForTest.Steps.hmiReadFault);
        Assert.NotEqual(token, engine.Hmi._hmiTokenGeneration);
        Assert.Same(pages, engine.Hmi.unifiedPages);
        token = engine.Hmi._hmiTokenGeneration;
        observers[1].SessionReset();
        observers[2].SessionReset();
        Assert.Same(pages, engine.Hmi.unifiedPages);
        Assert.Equal(token, engine.Hmi._hmiTokenGeneration);
        observers[3].SessionReset();
        Assert.Equal(1, pages.Disposals);
        Assert.Null(engine.Hmi.unifiedPages);
        Assert.Equal(token, engine.Hmi._hmiTokenGeneration);
    }

    // ARCH-4C-3: without observers, binding resets the facade's read fault and token through HmiOperations.ResetReadFaultAndToken and
    // disposes the facade's pages unconditionally, as the engine did before.
    [Fact]
    public void Binding_without_observers_resets_the_hmi_facade_state()
    {
        var engine = new AdapterRoot("21");
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        var primary = engine.NewProject("Line1");
        engine.Connection.Projects.Add(primary);
        var pages = new RecordingPages();
        engine.Hmi.unifiedPages = pages;
        engine.DomainsForTest.Steps.hmiReadFault = new Dictionary<string, object?> { ["status"] = "unchanged" };
        string token = engine.Hmi._hmiTokenGeneration;
        Assert.False(engine.HasSessionObserversForTest);
        engine.BindProject("Line1", primary.Path.FullName);
        Assert.Null(engine.DomainsForTest.Steps.hmiReadFault);
        Assert.NotEqual(token, engine.Hmi._hmiTokenGeneration);
        Assert.Equal(1, pages.Disposals);
        Assert.Null(engine.Hmi.unifiedPages);
        engine.DomainsForTest.Steps.hmiReadFault = new Dictionary<string, object?> { ["status"] = "again" };
        token = engine.Hmi._hmiTokenGeneration;
        engine.Hmi.ResetReadFaultAndToken();
        Assert.Null(engine.DomainsForTest.Steps.hmiReadFault);
        Assert.NotEqual(token, engine.Hmi._hmiTokenGeneration);
    }

    // ARCH-TAIL-1a: a session reset drops the cached Teamcenter adapter with its connection (the observer after the four former family
    // observers); the open engineering transaction scope ends only when its portal is released or replaced.
    [Fact]
    public void Session_reset_drops_the_teamcenter_adapter_and_portal_loss_forgets_the_engineering_transaction()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        var observers = (List<IOpennessSessionObserver>)typeof(OpennessSessionContext)
            .GetField("observers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine.SessionContextForTest)!;
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        engine.EngineeringServices.HasEngineeringTransaction = true;
        engine.VersionControl.teamcenter = new object();
        observers[4].SessionReset();
        Assert.Null(engine.VersionControl.teamcenter);
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        engine.VersionControl.teamcenter = new object();
        engine.ClearWorkerSessionBinding();
        Assert.Null(engine.VersionControl.teamcenter);
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        string id = engine.EngineeringServices.BeginEngineeringTransactionForTest();
        engine.ReplacePortalHandle(null);
        Assert.False(engine.EngineeringServices.HasEngineeringTransaction);
        Assert.Throws<InvalidOperationException>(() => engine.EngineeringServices.DisposeEngineeringTransaction(id));
        engine.ReplacePortalHandle(engine.Connection);
        id = engine.EngineeringServices.BeginEngineeringTransactionForTest();
        engine.ReplacePortalHandle(new global::Siemens.Engineering.TiaPortal());
        Assert.False(engine.EngineeringServices.HasEngineeringTransaction);
        Assert.Throws<InvalidOperationException>(() => engine.EngineeringServices.DisposeEngineeringTransaction(id));
    }

    // ARCH-TAIL-1a review: resets that keep the same portal (binding a project, the path refresh after SaveAs, a refresh after the
    // project handle changed) leave the open transaction scope as it was, and its id still disposes it.
    [Fact]
    public void Engineering_transaction_survives_resets_that_keep_the_portal()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        var primary = engine.NewProject("Line1");
        engine.Connection.Projects.Add(primary);
        string id = engine.EngineeringServices.BeginEngineeringTransactionForTest();
        engine.BindProject("Line1", primary.Path.FullName);
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        engine.RenameProject("Copy");
        engine.ProjectLifecycle.ProjectSavedAs!();
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        engine.ReplaceProjectHandle(engine.NewProject("Other"));
        engine.RefreshWorkerSessionBinding();
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        engine.ReplacePortalHandle(engine.Connection);
        Assert.True(engine.EngineeringServices.HasEngineeringTransaction);
        engine.EngineeringServices.DisposeEngineeringTransaction(id);
        Assert.False(engine.EngineeringServices.HasEngineeringTransaction);
    }

    // ARCH-TAIL-1a review: portal observers run in registration order when a set portal is released or replaced, never when the same
    // portal is set again or the first portal is set, and never on a session reset.
    [Fact]
    public void Portal_observers_run_only_when_the_portal_is_released_or_replaced()
    {
        var context = Create(new RecordingGate());
        var calls = new List<string>();
        context.AddPortalObserver(new SessionResetObserver(() => calls.Add("first")));
        context.AddPortalObserver(new SessionResetObserver(() => calls.Add("second:" + (context.Portal == null ? "none" : "set"))));
        var first = new global::Siemens.Engineering.TiaPortal();
        context.SetPortal(first);
        context.SetPortal(first);
        context.ResetObservers();
        Assert.Empty(calls);
        context.SetPortal(new global::Siemens.Engineering.TiaPortal());
        Assert.Equal(new[] { "first", "second:set" }, calls);
        context.SetPortal(null);
        Assert.Equal(new[] { "first", "second:set", "first", "second:none" }, calls);
        context.SetPortal(null);
        Assert.Equal(4, calls.Count);
    }

    // ISSUE-29: a project closed in the TIA UI. Openness raises no event; the bound handle throws EngineeringObjectDisposedException.
    private static (OpennessSessionContext Context, global::Siemens.Engineering.Project Project) Bound(RecordingGate gate)
    {
        var context = Create(gate);
        context.SetPortal(new global::Siemens.Engineering.TiaPortal());
        var project = new global::Siemens.Engineering.Project { Path = new FileInfo(Path.Combine(Path.GetTempPath(), "Closed.ap21")) };
        context.SetProject(project);
        return (context, project);
    }

    private static Exception Disposed() => new TargetInvocationException(new global::Siemens.Engineering.EngineeringObjectDisposedException());

    [Fact]
    public void A_disposed_project_handle_marks_the_binding_closed_and_later_calls_are_refused_without_touching_it()
    {
        var (context, project) = Bound(new RecordingGate());
        project.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        Assert.True(context.ObserveProjectClosed(Disposed()));
        Assert.Equal(1, project.PathReads);
        Assert.True(context.ProjectClosed);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => context.RequireProject());
        Assert.Equal("project-closed", refusal.Condition);
        Assert.False(refusal.IsArgument);
        Assert.Equal(TiaMcp.Shared.SessionBehavior.ProjectClosed, refusal.Message);
        Assert.Equal(1, project.PathReads);
        // A new or released binding clears the flag; every portal release (InvalidateSharedSession, DisconnectCore, ShutdownPortal)
        // also releases the project.
        var reopened = new global::Siemens.Engineering.Project { Path = new FileInfo(Path.Combine(Path.GetTempPath(), "Reopened.ap21")) };
        context.SetProject(reopened);
        Assert.False(context.ProjectClosed);
        Assert.Same(reopened, context.RequireProject());
        reopened.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        Assert.True(context.ObserveProjectClosed(Disposed()));
        context.SetPortal(null);
        context.SetProject(null);
        Assert.False(context.ProjectClosed);
    }

    [Fact]
    public void A_disposed_sub_object_keeps_the_project_bound()
    {
        var (context, project) = Bound(new RecordingGate());
        Assert.False(context.ObserveProjectClosed(Disposed()));
        Assert.Equal(1, project.PathReads);
        Assert.False(context.ProjectClosed);
        Assert.Same(project, context.RequireProject());
    }

    [Fact]
    public void Other_failures_a_lost_portal_or_an_unbound_session_never_mark_the_project_closed()
    {
        var gate = new RecordingGate();
        var (context, project) = Bound(gate);
        project.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        Assert.False(context.ObserveProjectClosed(new InvalidOperationException("RemotingException: the channel closed")));
        Assert.Equal(0, project.PathReads);
        gate.PortalLost = true;
        Assert.False(context.ObserveProjectClosed(Disposed()));
        Assert.Equal(0, project.PathReads);
        gate.PortalLost = false;
        project.PathFailure = new IOException("transport");
        Assert.False(context.ObserveProjectClosed(Disposed()));
        Assert.Equal(1, project.PathReads);
        context.SetProject(null);
        Assert.False(context.ObserveProjectClosed(Disposed()));
        Assert.False(context.ProjectClosed);
    }

    [Fact]
    public void The_identity_gate_path_failure_is_the_probe_itself()
    {
        var (context, project) = Bound(new RecordingGate());
        project.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        var read = Assert.Throws<AdapterPreconditionException>(() => ProjectClosedState.ReadProjectFile(() => project.Path.FullName,
            context.ObserveProjectPathFailure));
        Assert.Equal("project-closed", read.Condition);
        Assert.Equal(1, project.PathReads);
        Assert.True(context.ProjectClosed);
        // Any other Path failure keeps its own exception and the binding.
        var (other, otherProject) = Bound(new RecordingGate());
        otherProject.PathFailure = new IOException("transport");
        Assert.IsType<IOException>(Assert.ThrowsAny<Exception>(() => ProjectClosedState.ReadProjectFile(() => otherProject.Path.FullName,
            other.ObserveProjectPathFailure)));
        Assert.False(other.ProjectClosed);
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void Release_closed_project_refuses_a_live_binding_and_releases_a_closed_one(bool configured)
    {
        var engine = new AdapterRoot("21");
        if (configured) { engine.ConfigureFixture(); Configure(engine); }
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        var primary = engine.NewProject("Line1");
        engine.Connection.Projects.Add(primary);
        engine.BindProject("Line1", primary.Path.FullName);
        var bound = engine.ReadState();
        var refused = Assert.Throws<AdapterPreconditionException>(() => engine.ReleaseClosedProject());
        Assert.False(refused.IsArgument);
        Assert.Equal(bound.ProjectFile, engine.ReadState().ProjectFile);
        // Detection never changes the binding (the worker channel would see an undeclared epoch change).
        primary.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        Assert.True(engine.ObserveProjectClosed(Disposed()));
        Assert.Equal(bound.ProjectFile, engine.ReadState().ProjectFile);
        var pages = new RecordingPages();
        engine.UnifiedPagesForTest = pages;
        engine.BindingHmiFaultForTest = new Dictionary<string, object?> { ["status"] = "unchanged" };
        string token = engine.HmiTokenGenerationForTest;
        int reads = primary.PathReads;
        engine.ReleaseClosedProject();
        Assert.Equal(reads, primary.PathReads);
        var released = engine.ReadState();
        Assert.Null(released.ProjectFile);
        Assert.Equal(bound.ProcessId, released.ProcessId);
        Assert.True(released.IsAttached);
        Assert.False(engine.SessionContextForTest.ProjectClosed);
        Assert.Null(engine.SessionContextForTest.Project);
        Assert.Null(engine.BindingHmiFaultForTest);
        Assert.NotEqual(token, engine.HmiTokenGenerationForTest);
        Assert.Equal(1, pages.Disposals);
        // The released session binds the reopened project again.
        var reopened = engine.NewProject("Line1");
        engine.Connection.Projects.Remove(primary);
        engine.Connection.Projects.Add(reopened);
        engine.BindProject("Line1", reopened.Path.FullName);
        Assert.Equal(bound.ProjectFile, engine.ReadState().ProjectFile);
    }

    [Fact]
    public void A_hardware_family_write_on_a_closed_project_is_refused_at_its_identity_gate()
    {
        var engine = new AdapterRoot("21");
        engine.ConfigureFixture();
        Configure(engine);
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        var primary = engine.NewProject("Line1");
        engine.Connection.Projects.Add(primary);
        engine.BindProject("Line1", primary.Path.FullName);
        string file = engine.ReadState().ProjectFile!;
        int reads = primary.PathReads;
        engine.HardwareDevice.SharedFamilyMutationIdentity!(file);
        Assert.Equal(reads + 1, primary.PathReads);
        // The Path it reads is compared like the PLC identity gate: another file is refused before the write.
        var bound = primary.Path;
        primary.Path = new FileInfo(Path.Combine(Path.GetTempPath(), "Moved.ap21"));
        var moved = Assert.Throws<ArgumentException>(() => engine.HardwareDevice.SharedFamilyMutationIdentity!(file));
        Assert.Equal(Assert.Throws<ArgumentException>(() => MutationIdentityPolicy.RequireSameProject(file, primary.Path.FullName)).Message,
            moved.Message);
        primary.Path = bound;
        reads = primary.PathReads - 1;
        primary.PathFailure = new global::Siemens.Engineering.EngineeringObjectDisposedException();
        var refusal = Assert.Throws<AdapterPreconditionException>(() => engine.HardwareDevice.SharedFamilyMutationIdentity!(file));
        Assert.Equal("project-closed", refusal.Condition);
        Assert.Equal(reads + 2, primary.PathReads);
        Assert.True(engine.SessionContextForTest.ProjectClosed);
        // Later family writes are refused without another native read.
        Assert.Equal("project-closed", Assert.Throws<AdapterPreconditionException>(() =>
            engine.HardwareDevice.SharedFamilyMutationIdentity!(file)).Condition);
        Assert.Equal(reads + 2, primary.PathReads);
    }

    private static void Configure(AdapterRoot engine)
        => engine.ConfigureWorkerFamilyCallbacks(text => "preflight:" + text, path => System.Text.Json.JsonSerializer.Deserialize<string[]>(path)!);
}
