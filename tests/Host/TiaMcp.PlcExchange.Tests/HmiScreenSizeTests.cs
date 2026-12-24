using System.Reflection;
using System.Text;
using System.Text.Json;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace PlcExchangeTests;

// Issue #55: the panel size of a classic screen import, driven through the worker's ExecuteHmi with synthetic native objects.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class HmiScreenSizeTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // The runtime failure classification goes by type name.
    private sealed class RemotingException(string message) : Exception(message);
    private sealed class EngineeringObjectDisposedException(string message) : Exception(message);
    private sealed class EngineeringTargetInvocationException(string message, Exception inner) : Exception(message, inner);

    public sealed class Trace
    {
        public List<string> Calls { get; } = [];
        public List<string> ExportPaths { get; } = [];
        public IEnumerable<string> WithoutNames => Calls.Where(call => !call.StartsWith("name ", StringComparison.Ordinal));
        public IEnumerable<string> Exports => Calls.Where(call => call.StartsWith("export ", StringComparison.Ordinal));
        public IEnumerable<string> Imports => Calls.Where(call => call.StartsWith("import ", StringComparison.Ordinal));
    }

    // Implements the SDK's IEngineeringObject through DispatchProxy; Name and Export are found by reflection like those of a native screen.
    public class ScreenProxy<TOptions> : DispatchProxy
    {
        internal Trace Trace = null!;
        internal Func<string, object?> Read = null!;
        internal Action<FileInfo> Write = null!;
        internal string ScreenName = "";
        public string Name { get { Trace.Calls.Add("name " + ScreenName); return ScreenName; } }
        public void Export(FileInfo file, TOptions options)
        {
            Trace.Calls.Add("export " + ScreenName + " " + options);
            Trace.ExportPaths.Add(file.FullName);
            Write(file);
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != "GetAttribute") throw new InvalidOperationException("Unexpected native screen call: " + method?.Name);
            Trace.Calls.Add("get " + ScreenName + "." + args![0]);
            return Read((string)args[0]!);
        }
    }

    // An HmiTarget without display attributes and without a device item.
    public class SoftwareProxy : DispatchProxy
    {
        internal List<string> Calls = null!;
        public object ScreenFolder { get; internal set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_Parent") return null;
            if (method?.Name != "GetAttribute") throw new InvalidOperationException("Unexpected native software call: " + method?.Name);
            Calls.Add("get HMI." + args![0]);
            return Unreadable((string)args[0]!);
        }
    }

    public sealed class ScreenCollection<TOptions>(Trace trace) : List<object>
    {
        public void Import(FileInfo file, TOptions options) => trace.Calls.Add("import " + file.Name + " " + options);
    }

    private sealed class Panel(Assembly core, Trace trace)
    {
        private readonly Type exportOptions = core.GetType("Siemens.Engineering.ExportOptions", true)!;
        private readonly Type engineeringObject = core.GetType("Siemens.Engineering.IEngineeringObject", true)!;
        internal System.Collections.IList Screens { get; } = Collection(core, trace);
        internal System.Collections.IList Nested { get; } = Collection(core, trace);

        private static System.Collections.IList Collection(Assembly core, Trace trace) => (System.Collections.IList)Activator.CreateInstance(
            typeof(ScreenCollection<>).MakeGenericType(core.GetType("Siemens.Engineering.ImportOptions", true)!), trace)!;

        internal void Add(string name, Func<string, object?> read, Action<FileInfo> export, bool nested = false)
        {
            var type = typeof(ScreenProxy<>).MakeGenericType(exportOptions);
            var screen = DispatchProxy.Create(engineeringObject, type);
            type.GetField("Trace", All)!.SetValue(screen, trace);
            type.GetField("ScreenName", All)!.SetValue(screen, name);
            type.GetField("Read", All)!.SetValue(screen, read);
            type.GetField("Write", All)!.SetValue(screen, export);
            (nested ? Nested : Screens).Add(screen);
        }

        internal object Software
        {
            get
            {
                var software = DispatchProxy.Create(engineeringObject, typeof(SoftwareProxy));
                ((SoftwareProxy)software).Calls = trace.Calls;
                ((SoftwareProxy)software).ScreenFolder =
                    new { Screens, Folders = new[] { new { Name = "Sub", Screens = Nested, Folders = Array.Empty<object>() } } };
                return software;
            }
        }
    }

    private static object? Unreadable(string name) => throw new NotSupportedException("Attribute '" + name + "' is not supported by the screen.");
    private static void NoExport(FileInfo file) => throw new InvalidOperationException("Unexpected export.");
    private static Func<string, object?> Size(object? width, object? height) => name => name == "Width" ? width : height;
    private static Action<FileInfo> Exported(string name, int width, int height)
        => file => File.WriteAllText(file.FullName, ScreenXml(name, width, height), new UTF8Encoding(true));

    // The shape of a V15.1 WinCC Comfort export.
    private static string ScreenXml(string name, int width, int height) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Document>
          <Engineering version="V15.1" />
          <DocumentInfo>
            <Created>2026-12-23T08:15:30.1234567Z</Created>
            <ExportSetting>WithDefaults</ExportSetting>
          </DocumentInfo>
          <Hmi.Screen.Screen ID="0">
            <AttributeList>
              <ActiveLayer>0</ActiveLayer>
              <BackColor>182, 182, 182</BackColor>
              <GridColor>0, 0, 0</GridColor>
              <Height>{height}</Height>
              <Name>{name}</Name>
              <Number>1</Number>
              <Visible>true</Visible>
              <Width>{width}</Width>
            </AttributeList>
            <ObjectList>
              <MultilingualText ID="1" CompositionName="HelpText">
                <ObjectList>
                  <MultilingualTextItem ID="2" CompositionName="Items">
                    <AttributeList>
                      <Culture>zh-CN</Culture>
                      <Text />
                    </AttributeList>
                  </MultilingualTextItem>
                </ObjectList>
              </MultilingualText>
              <Hmi.Screen.ScreenLayer ID="3" CompositionName="Layers">
                <AttributeList>
                  <Index>0</Index>
                  <Name />
                  <VisibleES>true</VisibleES>
                </AttributeList>
                <ObjectList>
                  <Hmi.Screen.Button ID="4" CompositionName="ScreenItems">
                    <AttributeList>
                      <Height>40</Height>
                      <Left>20</Left>
                      <ObjectName>Button_1</ObjectName>
                      <Top>20</Top>
                      <Width>120</Width>
                    </AttributeList>
                  </Hmi.Screen.Button>
                </ObjectList>
              </Hmi.Screen.ScreenLayer>
            </ObjectList>
          </Hmi.Screen.Screen>
        </Document>
        """;

    private static async Task<HmiReply> Import(Trace trace, Action<Panel> arrange, bool batch, params (string Name, int Width, int Height)[] inputs)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string release = PlcExchangeTarget.Release;
        string relative = release == "14sp1" ? "TIA_V14SP1_PublicAPI/V14 SP1" : $"TIA_V{release}_PublicAPI/V{release}";
        string api = Path.Combine(Environment.GetEnvironmentVariable("TIA_MCP_TEST_PUBLIC_API_ROOT")!, relative);
        if (release is "21" or "21.1") api = Path.Combine(api, "net48");
        Assembly? Resolve(object? sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name!;
            var path = Path.Combine(api, name + ".dll");
            return name.StartsWith("Siemens.Engineering", StringComparison.Ordinal) && File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
        HmiReply InvokeWorker()
        {
            var core = Assembly.LoadFrom(Path.Combine(api, release is "21" or "21.1" ? "Siemens.Engineering.Base.dll" : "Siemens.Engineering.dll"));
            var panel = new Panel(core, trace);
            arrange(panel);
            var software = panel.Software;
            var engineType = PlcExchangeTarget.Adapter.GetType("TiaMcp.Adapters.AdapterRoot", true)!;
            using var engine = (IDisposable)Activator.CreateInstance(engineType, release, api)!;
            var organisation = engineType.GetProperty("PlcOrganisation")!.GetValue(engine)!;
            var port = organisation.GetType().GetProperty("EngineeringPlcOrganisationSession")!;
            var session = (HmiDirectoryImportTests.ImportSession)DispatchProxy.Create(port.PropertyType, typeof(HmiDirectoryImportTests.ImportSession));
            session.Software = software;
            port.SetValue(organisation, session);
            var domains = engineType.GetField("domains", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
            var steps = domains.GetType().GetProperty("Steps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(domains)!;
            steps.GetType().GetProperty("ResolveEngineeringHmiSoftware")!.SetValue(steps, (Func<string, object>)(_ => software));
            var request = new HmiRequest { Operation = batch ? "ImportHmiScreensFromDirectory" : "ImportHmiScreen", SoftwarePath = "HMI_RT_1",
                Dir = root, ImportPath = Path.Combine(root, inputs[0].Name + ".xml"), Overwrite = true, DryRun = false };
            var hmi = engineType.GetProperty("Hmi")!.GetValue(engine)!;
            return (HmiReply)hmi.GetType().GetMethod("ExecuteHmi")!.Invoke(hmi, [request, false])!;
        }
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try
        {
            foreach (var input in inputs)
                File.WriteAllText(Path.Combine(root, input.Name + ".xml"), ScreenXml(input.Name, input.Width, input.Height), new UTF8Encoding(true));
            var result = new TaskCompletionSource<HmiReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() => {
                try { result.SetResult(InvokeWorker()); }
                catch (Exception error) { result.SetException(error); }
            });
            thread.SetApartmentState(release is "20" or "21" or "21.1" ? ApartmentState.MTA : ApartmentState.STA);
            thread.Start();
            var reply = await result.Task;
            // The temporary export of every scenario is gone, whatever its outcome.
            Assert.All(trace.ExportPaths, path => Assert.False(Directory.Exists(Path.GetDirectoryName(path)), path));
            return reply;
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= Resolve;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Unreadable_attributes_take_the_size_from_an_exported_screen()
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable, Exported("Overview", 800, 480)), false, ("Motor", 800, 480));
        Assert.Null(reply.Failure);
        Assert.Equal(["get Overview.Width", "export Overview WithDefaults", "import Motor.xml Override"], trace.WithoutNames);
    }

    [Theory]
    [InlineData(640, 480)]
    [InlineData(800, 600)]
    public async Task A_size_other_than_the_exported_one_is_refused_before_import(int width, int height)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable, Exported("Overview", 800, 480)), false, ("Motor", width, height));
        Assert.Equal("InvalidParams", reply.Failure!.Code);
        Assert.Contains($"Screen size {width}x{height} in the XML does not match the panel (800x480 from existing screen 'Overview' (exported))",
            reply.Failure.Message);
        Assert.False(reply.MayHaveChanged);
        Assert.Single(trace.Exports);
        Assert.Empty(trace.Imports);
    }

    [Theory]
    [InlineData(800, true)]
    [InlineData(640, false)]
    public async Task Readable_attributes_need_no_export(int width, bool accepted)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => {
            panel.Add("Overview", Size(800, 480), NoExport);
            panel.Add("Motor", Size(800, 480), NoExport);
        }, false, ("Motor", width, 480));
        Assert.Equal(accepted, reply.Failure == null);
        // The native calls of releases with readable attributes, in their former order.
        string[] reads = ["get Overview.Width", "get Overview.Height", "name Overview"];
        Assert.Equal(accepted ? [.. reads, "import Motor.xml Override"] : reads, trace.Calls);
        if (!accepted) Assert.Contains("(800x480 from existing screen 'Overview')", reply.Failure!.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData("wide")]
    public async Task An_attribute_without_a_positive_integer_is_unreadable(object? width)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Size(width, 480), Exported("Overview", 800, 480)), false, ("Motor", 800, 480));
        Assert.Null(reply.Failure);
        Assert.Single(trace.Exports);
        Assert.Single(trace.Imports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_screen_of_the_same_name_is_exported_first(bool nested)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => {
            panel.Add("Overview", Unreadable, NoExport);
            panel.Add("motor", Unreadable, Exported("motor", 800, 480), nested);
        }, false, ("Motor", 800, 480));
        Assert.Null(reply.Failure);
        Assert.Equal(["export motor WithDefaults"], trace.Exports);
        Assert.Single(trace.Imports);
    }

    [Fact]
    public async Task A_directory_import_exports_one_screen_for_all_files()
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable, Exported("Overview", 800, 480)), true,
            ("A", 800, 480), ("B", 800, 480), ("C", 640, 480));
        Assert.Null(reply.Failure);
        Assert.Single(trace.Exports);
        Assert.Equal(["import A.xml Override", "import B.xml Override"], trace.Imports);
        var batch = Assert.IsType<HmiImportBatch>(reply.Value);
        Assert.Equal(["A", "B"], batch.Imported);
        Assert.Contains("Screen size 640x480", Assert.Single(batch.Failed).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_export_is_refused_with_the_reason_of_every_method(bool batch)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable, file => {
            File.WriteAllText(file.FullName, "<Document");
            throw new IOException("Export of the screen failed: " + file.FullName);
        }), batch, ("Motor", 800, 480));
        Assert.Single(trace.Exports);
        Assert.Empty(trace.Imports);
        Assert.False(reply.MayHaveChanged);
        Assert.False(reply.OutcomeUnknown);
        string message;
        if (batch)
        {
            var row = JsonSerializer.SerializeToNode(Assert.IsType<HmiImportBatch>(reply.Value).Meta)!["items"]![0]!["evidence"]!;
            Assert.Equal("classic-screen-size-unverifiable", (string?)row["precondition"]);
            Assert.False((bool?)row["mayHaveChanged"]);
            message = (string)row["refusal"]!;
        }
        else
        {
            Assert.Equal("PreconditionFailed", reply.Failure!.Code);
            Assert.Equal("classic-screen-size-unverifiable", reply.Failure.Evidence["condition"]);
            message = reply.Failure.Message;
        }
        Assert.Contains("Screen size 800x480 could not be checked against the panel, because no source gave its size, and a mismatch",
            message);
        Assert.Contains("existing screen 'Overview' Width/Height: NotSupportedException: Attribute 'Width' is not supported by the screen.", message);
        Assert.Contains("existing screen 'Overview' (exported): IOException: Export of the screen failed: <path>", message);
        Assert.Equal(["get Overview.Width", "export Overview WithDefaults", "get HMI.ScreenWidth", "get HMI.DisplayWidth", "get HMI.ResolutionWidth"],
            trace.WithoutNames);
        foreach (string prefix in new[] { "Screen", "Display", "Resolution" })
            Assert.Contains($"HMI attributes {prefix}Width/{prefix}Height: NotSupportedException: ", message);
        Assert.Contains("hardware catalog description: ", message);
        Assert.DoesNotContain(Path.GetDirectoryName(trace.ExportPaths.Single())!, message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_export_without_a_size_does_not_confirm_the_panel()
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable, Exported("Overview", 0, 480)), false, ("Motor", 800, 480));
        Assert.Equal("classic-screen-size-unverifiable", reply.Failure!.Evidence["condition"]);
        Assert.Contains("existing screen 'Overview' (exported): no positive Width and Height", reply.Failure.Message);
        Assert.Empty(trace.Imports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_connection_is_not_an_unverifiable_size(bool whileExporting)
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview",
            whileExporting ? Unreadable : _ => throw new RemotingException("The TIA Portal channel is closed."),
            _ => throw new RemotingException("The TIA Portal channel is closed.")), false, ("Motor", 800, 480));
        Assert.Equal("ImportFailed", reply.Failure!.Code);
        Assert.Equal("The TIA Portal channel is closed.", reply.Failure.Message);
        Assert.False(reply.Failure.Evidence.ContainsKey("condition"));
        // A failed attribute read alone does not prove the loss; the export that follows does.
        Assert.Single(trace.Exports);
        Assert.Empty(trace.Imports);
    }

    [Theory]
    [InlineData(false, 800)]
    [InlineData(false, 640)]
    [InlineData(true, 800)]
    [InlineData(true, 640)]
    public async Task A_COM_failure_of_the_attributes_still_exports_the_screen(bool wrapped, int width)
    {
        var trace = new Trace();
        var com = new System.Runtime.InteropServices.COMException("The attribute call failed.");
        var reply = await Import(trace, panel => panel.Add("Overview",
            _ => throw (wrapped ? new EngineeringTargetInvocationException("Error when calling method 'GetAttribute'.", com) : com),
            Exported("Overview", 800, 480)), false, ("Motor", width, 480));
        Assert.Equal(["get Overview.Width", "export Overview WithDefaults"], trace.WithoutNames.Take(2));
        Assert.Single(trace.Exports);
        if (width == 800)
        {
            Assert.Null(reply.Failure);
            Assert.Equal(["import Motor.xml Override"], trace.Imports);
            return;
        }
        Assert.Equal("InvalidParams", reply.Failure!.Code);
        Assert.Contains("(800x480 from existing screen 'Overview' (exported))", reply.Failure.Message);
        Assert.False(reply.MayHaveChanged);
        Assert.Empty(trace.Imports);
    }

    [Fact]
    public async Task A_released_screen_handle_in_an_open_project_is_one_failed_method()
    {
        var trace = new Trace();
        var reply = await Import(trace, panel => panel.Add("Overview", Unreadable,
            _ => throw new EngineeringObjectDisposedException("The screen was released.")), false, ("Motor", 800, 480));
        Assert.Equal("classic-screen-size-unverifiable", reply.Failure!.Evidence["condition"]);
        Assert.Contains("EngineeringObjectDisposedException: The screen was released.", reply.Failure.Message);
        Assert.Empty(trace.Imports);
    }
}
