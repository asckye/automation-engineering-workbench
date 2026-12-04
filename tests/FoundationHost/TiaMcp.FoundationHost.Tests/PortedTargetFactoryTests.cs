extern alias toolpipeline;
using System.Reflection;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Engine.Tests.Shared;
using toolpipeline::TiaMcpServer.ModelContextProtocol;
using toolpipeline::TiaMcpServer.Siemens.Services;
using OptionalPorts = toolpipeline::TiaMcp.Shared;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

public sealed class PortedTargetFactoryTests
{
    // Reachable services selected by the pre-C7 switch, including its addressing fallback.
    private static readonly Dictionary<Type, Type?> ExpectedServices = new()
    {
        [typeof(SafetyValidationTools)] = typeof(SafetyValidationService),
        [typeof(SivarcTools)] = typeof(SivarcService),
        [typeof(OptionalEngineeringTools)] = typeof(OptionalEngineeringService),
        [typeof(StartdriveTools)] = typeof(StartdriveService),
        [typeof(DccTools)] = typeof(DccService),
        [typeof(SafetyManagementTools)] = typeof(SafetyManagementService),
        [typeof(AlarmsTools)] = typeof(AlarmsService),
        [typeof(OpcUaTools)] = typeof(OpcUaService),
        [typeof(EngineeringAuditTools)] = typeof(EngineeringAuditService),
        [typeof(SoftwareUnitDeepTools)] = typeof(SoftwareUnitDeepService),
        [typeof(SpecializedExchangeTools)] = typeof(SpecializedExchangeService),
        [typeof(PlcProDiagTools)] = typeof(PlcB5PortService),
        [typeof(PlcTechnologyTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcMotionTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcWatchTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcCausalTraceTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcIntegrityTools)] = typeof(PlcOrganisationPortService),
        [typeof(LibraryTools)] = typeof(LibraryPortService),
        [typeof(ProjectUserManagementTools)] = typeof(ProjectUserManagementPortService),
        [typeof(CertificateManagementTools)] = typeof(CertificateManagementPortService),
        [typeof(HardwareServicesTools)] = typeof(HardwareSecurityPortService),
        [typeof(HardwareSecurityTools)] = typeof(DeviceUserPortService),
        [typeof(SecurityDeepTools)] = typeof(SecurityDeepPortService),
        [typeof(ProjectSecurityTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectLifecycleSessionTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectLifecycleProjectTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectLifecycleInspectionTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectLifecycleDeviceTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectLifecycleExchangeTools)] = typeof(ProjectLifecyclePortService),
        [typeof(ProjectProtectionTools)] = typeof(ProjectProtectionPortService),
        [typeof(PlcSimAdvancedTools)] = typeof(PlcSimAdvancedPortService),
        [typeof(OnlineDownloadTools)] = typeof(OnlineDownloadService),
        [typeof(NativeExchangeTools)] = typeof(OnlineDownloadService),
        [typeof(OnlineDataTools)] = typeof(OnlineDownloadService),
        [typeof(VersionControlTools)] = typeof(VersionControlPortService),
        [typeof(TeamcenterTools)] = typeof(TeamcenterPortService),
        [typeof(GitWorkflowTools)] = null,
        [typeof(CfcTools)] = typeof(OptionalPorts.CfcPortService),
        [typeof(TestSuiteTools)] = typeof(OptionalPorts.TestSuitePortService),
        [typeof(V20OptionsTools)] = typeof(OptionalPorts.OptionalProductsPortService),
        [typeof(EngineeringServicesTools)] = typeof(EngineeringServicesPortService),
        [typeof(HmiDescribeTools)] = typeof(HmiDescribeService),
        [typeof(UnifiedObjectServicesTools)] = typeof(UnifiedObjectServicesService),
        [typeof(UnifiedUiModelTools)] = typeof(UnifiedUiModelService),
        [typeof(UnifiedEngineeringTools)] = typeof(UnifiedEngineeringService),
        [typeof(UnifiedEventsTools)] = typeof(UnifiedEventsService),
        [typeof(UnifiedExchangeTools)] = typeof(UnifiedExchangeService),
        [typeof(GlobalScriptEditTools)] = typeof(GlobalScriptEditService),
        [typeof(GraphicSelectionTools)] = typeof(GraphicSelectionService),
        [typeof(RuntimeSettingsTools)] = typeof(RuntimeSettingsService),
        [typeof(MigrationReadTools)] = typeof(MigrationReadService),
        [typeof(HmiExchangeTools)] = typeof(HmiExchangeService),
        [typeof(HmiInspectionPortTools)] = typeof(HmiInspectionPortService),
        [typeof(UnifiedHmiTools)] = typeof(UnifiedHmiService),
        [typeof(UnifiedHmiGroupsTools)] = typeof(UnifiedHmiGroupsService),
        [typeof(UnifiedScreenItemsTools)] = typeof(UnifiedScreenItemsService),
        [typeof(HmiInspectionTools)] = typeof(HmiInspectionService),
        [typeof(HmiTagDeletionTools)] = typeof(HmiTagDeletionService),
        [typeof(ClassicHmiFoldersTools)] = typeof(ClassicHmiFoldersService),
        [typeof(MotionProDiagClassicHmiTools)] = typeof(MotionProDiagClassicHmiService),
        [typeof(ReflectionTools)] = typeof(ReflectionPortService),
        [typeof(PlcCompilePortTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcBuildTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcReadModifyTools)] = typeof(PlcOrganisationPortService),
        [typeof(PlcOrganisationTools)] = typeof(PlcOrganisationPortService),
        [typeof(HardwareDevicesTools)] = typeof(HardwareDevicesService),
        [typeof(ModulesTools)] = typeof(HardwareModulesService),
        [typeof(HardwareManagementTools)] = typeof(HardwareManagementService),
        [typeof(HardwareNetworkTools)] = typeof(HardwareNetworkPortService),
        [typeof(HardwareServicesPortTools)] = typeof(HardwareServicesPortService),
        [typeof(HardwareAmlTools)] = typeof(HardwareAmlService),
        [typeof(AddressesTools)] = typeof(HardwareAddressingService),
    };

    private static readonly string[] Releases = ["14sp1", "15.1", "16", "17", "18", "19", "20", "21"];

    public static TheoryData<string> ReleaseCases => new(Releases);

    [Theory, MemberData(nameof(ReleaseCases))]
    public void Catalog_preserves_tool_order_and_constructs_the_declared_targets(string release)
    {
        using var worker = new MetadataWorker();
        var catalog = PortedToolContract.Create(worker, release).Cast<FoundationTool>().ToArray();
        string root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        var expectedNames = File.ReadLines(Path.Combine(root, "tests/FoundationHost/TiaMcp.FoundationHost.Tests/PortedTargetCatalog.txt"))
            .SkipWhile(line => line != "[" + release + "]").Skip(1).TakeWhile(line => !line.StartsWith('['));
        Assert.Equal(expectedNames, catalog.Select(tool => tool.ProtocolTool.Name));

        var calls = new List<string>();
        var services = RecordingServices(calls);
        foreach (var tool in catalog)
            AssertTarget(tool.PortedMethod!.DeclaringType!, services);
        Assert.Empty(calls);
    }

    [Fact]
    public void Every_factory_wires_the_supplied_worker_call()
    {
        var calls = new List<string>();
        var services = RecordingServices(calls);
        Assert.All(ExpectedServices.Keys, declaringType =>
        {
            var service = AssertTarget(declaringType, services);
            if (service == null) return;
            // Optional engineering and optional product services store their delegates on the contained port.
            object callOwner = InstanceFields(service.GetType()).Select(field => field.GetValue(service))
                .SingleOrDefault(value => value is OptionalEngineeringPort or OptionalPorts.OptionalProductPort) ?? service;
            Assert.Contains(InstanceFields(callOwner.GetType()), field => ReferenceEquals(field.GetValue(callOwner), services.Call));
        });
        Assert.Empty(calls);
    }

    private static PortedToolContract.PortedServices RecordingServices(List<string> calls) => new(
        (operation, _) => { calls.Add(operation); return null; },
        () => { calls.Add("HasProject"); return true; },
        () => { calls.Add("Identity"); return "fixture"; });

    private static object? AssertTarget(Type declaringType, PortedToolContract.PortedServices services)
    {
        object target = PortedToolContract.CreateTarget(declaringType, services);
        Assert.IsType(declaringType, target);
        Type? serviceType = ExpectedServices[declaringType];
        if (serviceType == null)
        {
            Assert.Empty(InstanceFields(declaringType));
            return null;
        }
        // PlcBuildTools keeps its service in its artifact session.
        object owner = InstanceFields(declaringType).Select(field => field.GetValue(target)).OfType<PlcArtifactPortSession>().SingleOrDefault()
            ?? target;
        var serviceField = Assert.Single(InstanceFields(owner.GetType()),
            field => field.FieldType.IsAssignableFrom(serviceType) && field.GetValue(owner) != null);
        object service = serviceField.GetValue(owner)!;
        Assert.IsType(serviceType, service);
        return service;
    }

    [Fact]
    public void Every_expected_target_is_used_by_a_release()
    {
        using var worker = new MetadataWorker();
        var used = Releases.SelectMany(release => PortedToolContract.Create(worker, release)).Cast<FoundationTool>()
            .Select(tool => tool.PortedMethod!.DeclaringType!).ToHashSet();
        Assert.Empty(ExpectedServices.Keys.Except(used));
        Assert.Empty(used.Except(ExpectedServices.Keys));
    }

    [Theory, MemberData(nameof(ReleaseCases))]
    public void Hosted_families_preserve_order_and_worker_tools(string release)
    {
        var expected = PortedFamilies.All.Where(f => f.Available(release) && f.Name is not ("F00" or "F01" or "F02" or "F03")).ToArray();
        var hosted = PortedToolContract.Families(release).ToArray();
        Assert.Equal(expected.Select(f => f.Name), hosted.Select(f => f.Name));
        foreach (var (original, family) in expected.Zip(hosted))
            Assert.Equal(TiaMcp.PlcWorker.WorkerOperations.FamilyTools(original), family.Tools);
    }

    [Theory, InlineData("20"), InlineData("21")]
    public void Foundation_serves_the_four_document_tools_without_a_ported_factory(string release)
    {
        var documents = typeof(DocumentsTools);
        var error = Assert.Throws<InvalidOperationException>(() => PortedToolContract.CreateTarget(documents, RecordingServices([])));
        Assert.Equal("No ported target factory for " + documents.FullName + ".", error.Message);

        using var worker = new MetadataWorker();
        var catalog = FoundationTools.Create(worker, release).Concat(PortedToolContract.Create(worker, release)).Cast<FoundationTool>();
        var byName = catalog.ToLookup(tool => tool.ProtocolTool.Name, StringComparer.Ordinal);
        foreach (string name in new[] { "ExportPlcBlockDocuments", "ExportPlcBlocksDocuments", "ImportPlcBlockDocuments", "ImportPlcBlocksDocuments" })
            Assert.False(Assert.Single(byName[name]).Ported);
    }

    [Fact]
    public void Unknown_declaring_type_is_named_in_the_factory_error()
    {
        var unknown = typeof(PortedTargetFactoryTests);
        var services = new PortedToolContract.PortedServices((_, _) => null, () => false, () => "");
        var error = Assert.Throws<InvalidOperationException>(() => PortedToolContract.CreateTarget(unknown, services));
        Assert.Equal("No ported target factory for " + unknown.FullName + ".", error.Message);
    }

    private static IEnumerable<FieldInfo> InstanceFields(Type type)
    {
        for (Type? current = type; current != null; current = current.BaseType)
            foreach (var field in current.GetFields(BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Instance))
                yield return field;
    }

    private sealed class MetadataWorker : IFoundationWorker
    {
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Catalog construction must not dispatch a worker call.");
        public void Dispose() { }
    }
}
