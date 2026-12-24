using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using Xunit;

// Issue #54: TIA Portal V21 reports an open multiuser local session by its inner file, <session>\LS\<project>.amc21.
public sealed class LocalSessionTests
{
    private const string Folder = @"C:\Sessions\MyProject_LS_1";
    private const string SessionFile = Folder + @"\MyProject_LS_1.als21";
    private const string Reported = Folder + @"\LS\MyProject.amc21";

    [Theory]
    [InlineData(SessionFile, Reported, true)]
    [InlineData(Reported, SessionFile, true)]
    [InlineData(Reported, Reported, true)]
    [InlineData("c:/sessions/myproject_ls_1/MYPROJECT_LS_1.ALS21", Reported, true)]
    [InlineData(@"C:\S\A.als21_1", @"C:\S\LS\P.amc21_1", true)]
    [InlineData(@"C:\Sessions\Other_LS_1\MyProject_LS_1.als21", Reported, false)]
    [InlineData(@"C:\Sessions\MyProject_LS_2\LS\MyProject.amc21", Reported, false)]
    [InlineData(Folder + @"\MyProject_LS_1.als20", Reported, false)]
    [InlineData(Folder + @"\MyProject_LS_1.als21_1", Reported, false)]
    [InlineData(Folder + @"\MyProject_LS_1.als", Folder + @"\LS\MyProject.amc", false)]
    [InlineData(SessionFile, Folder + @"\MyProject.amc21", false)]
    [InlineData(SessionFile, Folder + @"\LS\Deeper\MyProject.amc21", false)]
    [InlineData(SessionFile, Folder + @"\LS\MyProject.ap21", false)]
    [InlineData(Folder + @"\MyProject_LS_1.ap21", Reported, false)]
    [InlineData(@"C:\P\Line1.ap21", @"c:\p\LINE1.AP21", true)]
    [InlineData(@"C:\P\Line1.ap21", @"C:\P\LS\Line1.ap21", false)]
    public void Two_files_name_one_session_by_layout_and_ordinary_projects_by_path_only(string expected, string actual, bool same)
    {
        Assert.Equal(same, ProjectFileIdentity.Same(expected, actual));
        Assert.Equal(same, Record.Exception(() => MutationIdentityPolicy.RequireSameProject(expected, actual)) == null);
    }

    [Fact]
    public void Releases_with_the_session_api_bind_both_files_and_open_only_the_session_file()
    {
        foreach (var release in TiaRelease.All)
        {
            string session = @"C:\S\A.als" + release.ProjectSuffix, inner = @"C:\S\LS\P.amc" + release.ProjectSuffix;
            bool supported = release.MajorVersion >= 17;
            Assert.Equal(supported, Record.Exception(() => Assert.True(PlcLifecyclePolicy.IsOpenSessionFile(release.Key, session))) == null);
            Assert.Equal(supported, Record.Exception(() => Assert.True(PlcLifecyclePolicy.IsOpenSessionFile(release.Key, inner))) == null);
            string refusal = Assert.Throws<AdapterPreconditionException>(() => PlcLifecyclePolicy.IsSessionFile(release.Key, inner)).Message;
            Assert.Equal(supported, refusal.Contains("Use the session's .als" + release.ProjectSuffix + " file, or open the session in TIA Portal"));
        }
        Assert.Equal("21", OlderProjectRules.Older("21.1", Reported)?.Key);
        Assert.True(PlcLifecyclePolicy.IsOpenSessionFile("21.1", Reported));
        Assert.Null(OlderProjectRules.Older("21", Reported));
    }

    private static AdapterRoot Connected(string release = "21")
    {
        var engine = new AdapterRoot(release);
        engine.ConfigureFixture();
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        return engine;
    }

    [Theory]
    [InlineData("21", Reported)]
    [InlineData("21", SessionFile)]
    [InlineData("21.1", Reported)]
    [InlineData("21.1", SessionFile)]
    public void An_open_session_is_bound_by_either_file_under_the_path_that_TIA_reports(string release, string named)
    {
        var engine = Connected(release);
        engine.Connection.AddLocalSession("Other", @"C:\Sessions\Other_LS_1\LS\Other.amc21");
        var session = engine.Connection.AddLocalSession("MyProject", Reported);
        // An ordinary project with the same name in the same instance is never taken for the session.
        engine.Connection.Projects.Add(new Siemens.Engineering.Project { Name = "MyProject", Path = new FileInfo(@"C:\P\MyProject.ap21") });
        var result = engine.BindProject("MyProject", named);
        Assert.Equal(Reported, result.ProjectFile);
        var state = engine.ReadState();
        Assert.Equal(Reported, state.ProjectFile);
        Assert.True(state.IsLocalSession);
        Assert.False(state.OwnsProject);
        // The worker identity is taken from the same path, so reads after the binding find it unchanged.
        engine.RefreshWorkerSessionBinding();
        Assert.False(engine.HardwareDevice.EngineeringProjectMissing!());
        Assert.Equal(0, session.WriteCalls);
    }

    [Fact]
    public void A_restarted_worker_binds_the_session_again_from_the_recorded_path()
    {
        var first = Connected();
        first.Connection.AddLocalSession("MyProject", Reported);
        first.BindProject("MyProject", SessionFile);
        var second = Connected();
        second.Connection.AddLocalSession("MyProject", Reported);
        second.BindProject("MyProject", first.ReadState().ProjectFile!);
        Assert.Equal(Reported, second.ReadState().ProjectFile);
    }

    [Theory]
    [InlineData("MyProject_LS_1", SessionFile, "projectName")]
    [InlineData("MyProject_LS_1", Reported, "projectName")]
    [InlineData("MyProject", @"C:\Sessions\MyProject_LS_2\MyProject_LS_2.als21", "expectedProjectFile")]
    [InlineData("MyProject", @"C:\Sessions\MyProject_LS_2\LS\MyProject.amc21", "expectedProjectFile")]
    public void A_mismatch_names_the_wrong_field_and_the_open_sessions(string name, string file, string field)
    {
        var engine = Connected();
        engine.Connection.AddLocalSession("MyProject", Reported);
        var error = Assert.Throws<AdapterPreconditionException>(() => engine.BindProject(name, file));
        Assert.Equal(field, error.ParamName);
        Assert.StartsWith(field + " is not", error.Message);
        Assert.Contains("MyProject, " + Reported, error.Message);
        Assert.Null(engine.ReadState().ProjectFile);
    }

    [Fact]
    public void Another_release_and_an_instance_without_a_session_are_refused()
    {
        var engine = Connected();
        Assert.Contains("No local session is open", Assert.Throws<AdapterPreconditionException>(() => engine.BindProject("MyProject", SessionFile)).Message);
        engine.Connection.AddLocalSession("MyProject", Reported);
        foreach (string file in new[] { SessionFile.Replace("als21", "als20"), Reported.Replace("amc21", "amc20"), Reported + "_1" })
            Assert.Throws<AdapterPreconditionException>(() => engine.BindProject("MyProject", file));
        Assert.Null(engine.ReadState().ProjectFile);
    }

    [Fact]
    public void The_bound_session_is_found_again_by_either_file()
    {
        var engine = Connected();
        var session = engine.Connection.AddLocalSession("MyProject", Reported);
        engine.BindProject("MyProject", Reported);
        Assert.Same(session.Project, engine.ExactOpenProject(Reported));
        Assert.Same(session.Project, engine.ExactOpenProject(SessionFile));
    }

    // Siemens does not document IsPrimary for a session's project; only an ordinary project can be a secondary reference.
    [Fact]
    public void A_session_binds_whatever_IsPrimary_says_and_an_ordinary_secondary_project_stays_refused()
    {
        var engine = Connected();
        engine.Connection.AddLocalSession("MyProject", Reported).Project.IsPrimary = false;
        engine.Connection.Projects.Add(new Siemens.Engineering.Project { Name = "Line1", IsPrimary = false, Path = new FileInfo(@"C:\P\Line1.ap21") });
        Assert.Contains("requires a primary project",
            Assert.Throws<AdapterPreconditionException>(() => engine.BindProject("Line1", @"C:\P\Line1.ap21")).Message);
        engine.BindProject("MyProject", SessionFile);
        Assert.Equal(Reported, engine.ReadState().ProjectFile);
    }

    [Theory]
    [InlineData("read", true)]
    [InlineData("listServerProjects", true)]
    [InlineData("readLockState", true)]
    [InlineData("listLocalSessions", true)]
    [InlineData("commit", false)]
    [InlineData("Commit", false)]
    [InlineData("READ", false)]
    [InlineData("Read", false)]
    [InlineData("export", false)]
    [InlineData("exportAll", false)]
    [InlineData("Export", false)]
    [InlineData("selectiveExport", false)]
    [InlineData("connectServer", false)]
    [InlineData("disconnectServer", false)]
    [InlineData("somethingNew", false)]
    [InlineData("", false)]
    public void A_multiuser_action_runs_only_as_one_of_its_four_reads_or_as_a_preview(string action, bool allowed)
    {
        const string name = "project-lifecycle.ExecuteMultiuserSession";
        Assert.Equal(allowed, LocalSessionRules.WorkerAllows(name, false, "", action, false));
        // An outer dryRun is not part of this request and does not make it a read.
        Assert.Equal(allowed, LocalSessionRules.WorkerAllows(name, true, "", action, false));
        Assert.Equal(allowed, LocalSessionRules.WorkerAllows(name, false, "ExportSomething", action, false));
        Assert.True(LocalSessionRules.WorkerAllows(name, false, "", action, true));
    }

    // The native code of these writes has no preview, so a preview flag must not let them through.
    [Theory]
    [InlineData("plc-online.ExecuteOnline", "DownloadPlc", "")]
    [InlineData("plc-online.ExecuteOnline", "ConnectOnlinePlc", "")]
    [InlineData("plc-compile.ExecutePlcOrganisation", "CompileDevice", "")]
    [InlineData("plc-alarms.ExecutePlcB5", "ImportAlarmClasses", "")]
    [InlineData("hmi-generic.ExecuteHmi", "ImportHmiConnection", "")]
    [InlineData("hmi-unified.ExecuteUnifiedHmi", "EnsureUnifiedHmiButtonAction", "")]
    [InlineData("plc-software.ExecutePlcOrganisation", "BuildAndImportPlcArtifact", "importBlock")]
    [InlineData("plc-software.ExecutePlcOrganisation", "SeedProjectFromReference", "importBlockDirectory")]
    public void A_write_without_a_native_preview_is_refused_also_with_a_preview_flag(string name, string operation, string action)
    {
        Assert.False(LocalSessionRules.WorkerAllows(name, true, operation, action, true));
        Assert.True(LocalSessionRules.WorkerAllows("plc-software.ExecutePlcOrganisation", true, "BuildAndImportPlcArtifact", "readBlockTarget", true));
    }
}
