using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4 (ADR 0056 stage 4): each moved partial file declares its domain class and no longer a part of the foundation engine.
// Every 4B-4D step adds its rows (plan section 4, recipe R7a).
public sealed class EngineDomainSplitSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static string Native(string file) => File.ReadAllText(Path.Combine(Root, "src", "Adapters", "Native", file));

    [Theory]
    [InlineData("Hmi/HmiEngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Engineering/EngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Plc/PlcSessionPort.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcSessionPort.Paths.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcSessionPort.Services.cs", "PlcSessionPort")]
    [InlineData("Vci/VersionControlWorker.cs", "VersionControlOperations")]
    [InlineData("Collaboration/TeamcenterWorker.cs", "VersionControlOperations")]
    [InlineData("Vci/VersionControlOperations.Ports.cs", "VersionControlOperations")]
    [InlineData("Safety/SafetyWorker.cs", "SafetyOperations")]
    [InlineData("Safety/SafetyOperations.Ports.cs", "SafetyOperations")]
    [InlineData("Online/OnlineWorker.cs", "OnlineOperations")]
    [InlineData("Online/OnlineOperations.Ports.cs", "OnlineOperations")]
    [InlineData("Options/OptionalProductWorker.cs", "OptionalProductOperations")]
    [InlineData("Options/OptionalProductOperations.Ports.cs", "OptionalProductOperations")]
    [InlineData("Engineering/EngineeringServices.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringServicesWorker.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringTransaction.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringServicesOperations.Ports.cs", "EngineeringServicesOperations")]
    [InlineData("Reflection/OpennessReflectionWorker.cs", "EngineeringServicesOperations")]
    [InlineData("Reflection/OpennessObjectResolver.cs", "EngineeringServicesOperations")]
    [InlineData("Libraries/LibraryInstantiation.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryInstantiation.Targets.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryPrimitives.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.DocumentImport.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Global.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Manage.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Selection.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryOperations.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryOperations.Ports.cs", "LibraryOperations")]
    [InlineData("Hmi/HmiWorker.cs", "HmiOperations")]
    [InlineData("Hmi/UnifiedHmiWorker.cs", "HmiOperations")]
    [InlineData("Hmi/UnifiedWorker.cs", "HmiOperations")]
    [InlineData("Hmi/UnifiedWorker.Dispatch.cs", "HmiOperations")]
    [InlineData("Hmi/UnifiedHmiHardware.cs", "HmiOperations")]
    [InlineData("Hmi/HmiOperations.Ports.cs", "HmiOperations")]
    [InlineData("Optional/OptionalWorker.cs", "OptionalEngineeringOperations")]
    [InlineData("Optional/OptionalEngineeringOperations.Ports.cs", "OptionalEngineeringOperations")]
    [InlineData("Security/SecurityWorker.cs", "ProjectSecurityOperations")]
    [InlineData("Security/ProjectProtection.cs", "ProjectSecurityOperations")]
    [InlineData("Security/ProjectSecurityOperations.Ports.cs", "ProjectSecurityOperations")]
    [InlineData("Session/ProjectLifecycleWorker.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectAutomationContext.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectPortalInfo.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectLifecycleOperations.Ports.cs", "ProjectLifecycleOperations")]
    [InlineData("Plc/PlcNativeReadContracts.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcNativeSoftwareRead.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcSupplementaryRead.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcOfflineChecks.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcReadOperations.Software.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcReadOperations.Ports.cs", "PlcReadOperations")]
    [InlineData("Plc/BlockDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchDocumentImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcDocumentImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceDelete.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceWorkflow.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcSpecialExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Software.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Software.Import.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Ports.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcOrganisationWorker.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationWorker.Outcome.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationWorker.Native.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcB5Worker.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Compile.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Ports.cs", "PlcOrganisationOperations")]
    [InlineData("Hardware/HardwareNetwork.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetwork.MappingRules.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetwork.TransferAreas.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Connect.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Probes.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Read.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkPrimitives.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkOperations.Ports.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareDevices.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDevices.Catalog.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareModules.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDeviceTree.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareObjectLocation.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareLegacyWrites.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareLegacyWrites.Scalars.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/PlcDeviceAdd.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/PlcHardwareCatalog.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDeviceOperations.Ports.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareServices.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAddressing.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAddressingSteps.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAml.cs", "HardwareDeviceOperations")]
    public void Moved_file_declares_its_domain_class_only(string file, string type)
    {
        string source = Native(file);
        Assert.Matches(@"\bpartial\s+class\s+" + type + @"\b", source);
        Assert.DoesNotMatch(@"\bpartial\s+class\s+PlcFoundationEngine\b", source);
    }

    // ARCH-4D-1: PlcFoundationEngine.Software.cs keeps only the exchange part (Plc/PlcExchangeOperations.Software.cs since ARCH-4D-2); the navigation
    // core and the list reads live in PlcReadOperations, Located<T> is a top-level type and the shared result helpers are engine members
    // in PlcFoundationEngine.cs (Mutation internal since ARCH-4D-2, for the exchange port shim).
    [Fact]
    public void Software_split_keeps_the_navigation_core_in_the_read_class()
    {
        string software = Native("Plc/PlcExchangeOperations.Software.cs");
        Assert.DoesNotMatch(@"\bPlcObjectInfo\[\]\s+ListTags\s*\(", software);
        Assert.DoesNotMatch(@"\bclass\s+Located\b", software);
        Assert.DoesNotMatch(@"\bIEnumerable<Located<PlcSoftware>>\s+Plcs\s*\(", software);
        string read = Native("Plc/PlcReadOperations.Software.cs");
        Assert.Matches(@"\bpublic\s+PlcObjectInfo\[\]\s+ListTags\s*\(string plc, string table\)", read);
        Assert.Matches(@"\binternal\s+IEnumerable<Located<PlcSoftware>>\s+Plcs\s*\(\)", read);
        Assert.Matches(@"(?m)^    internal sealed class Located<T>$", Native("Plc/Located.cs"));
        string engine = Native("Session/PlcFoundationEngine.cs");
        foreach (string helper in new[] { "internal static string Child(", "internal static PlcObjectInfo Info(", "internal PlcMutationResult Mutation(",
            "internal static void Depth(" })
            Assert.Contains(helper, engine, StringComparison.Ordinal);
        var nested = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+Located<"))
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/')).ToArray();
        Assert.Equal(new[] { "src/Adapters/Native/Plc/Located.cs" }, nested);
    }

    // ARCH-4D-5b (plan section 1.5): after the domain moves the foundation engine is declared only in its root files (the 12 of the
    // plan, plus the project-lifecycle receivers that stayed with the session owner in ARCH-4C-5) and in the transitional forwarder
    // files that ARCH-4D-5c retires.
    [Fact]
    public void Engine_is_declared_only_in_its_root_and_forwarder_files()
    {
        string[] root = {
            "src/Adapters/Native/Engineering/WorkerFamilyCallbacks.cs",
            "src/Adapters/Native/Session/BindingSnapshotAdapter.cs",
            "src/Adapters/Native/Session/NativeCrashProbeAdapter.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.CloseProject.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.Project.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.ProjectLifecycle.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.ProjectSelection.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.cs",
            "src/Adapters/Native/Session/PlcRuntimeQueries.cs",
            "src/Adapters/Native/Session/PlcSecondaryProjects.cs",
            "src/Adapters/Native/Session/PortalDialogHandlers.cs",
            "src/Adapters/Native/Session/PortalSessionGuards.cs",
            "src/Adapters/Session/WorkerSessionCallbacks.cs",
        };
        string[] forwarders = {
            "src/Adapters/Native/Session/PlcFoundationEngine.Forwarders.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.HardwareForwarders.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.PlcForwarders.cs",
        };
        var declaring = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bpartial\s+class\s+PlcFoundationEngine\b"))
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/')).OrderBy(file => file, StringComparer.Ordinal).ToArray();
        Assert.Equal(root.Concat(forwarders).OrderBy(file => file, StringComparer.Ordinal), declaring);
        foreach (string file in forwarders)
            Assert.DoesNotContain("ARCH-4D-5b:", File.ReadAllText(Path.Combine(Root, file)), StringComparison.Ordinal);
    }

    // ARCH-4D-5s: the Studio native residue (src/Adapters/Native/Studio and Policy/StudioThreadGuard.cs) had no production caller
    // and is retired; no build input may compile or link it again.
    [Fact]
    public void Studio_native_residue_is_retired_and_named_by_no_build_input()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "src", "Adapters", "Native", "Studio")));
        Assert.False(File.Exists(Path.Combine(Root, "src", "Adapters", "Policy", "StudioThreadGuard.cs")));
        var inputs = new[] { "src", "tests", "eng" }.SelectMany(folder => SourceFiles(Path.Combine(Root, folder)))
            .Where(file => Path.GetExtension(file) is ".csproj" or ".props" or ".targets" or ".proj").ToArray();
        Assert.Contains(inputs, file => file.EndsWith("Adapter.Sources.props", StringComparison.Ordinal));
        foreach (string file in inputs)
        {
            string text = File.ReadAllText(file).Replace('\\', '/');
            Assert.False(text.Contains("Adapters/Native/Studio/", StringComparison.Ordinal), file);
            Assert.False(text.Contains("StudioThreadGuard", StringComparison.Ordinal), file);
        }
    }

    // ARCH-4D-5s (plan section 1.1; the 4D-5c spec then narrows the allowance to the session context alone): a session handle is
    // held in a field only by the 4A-1 session context and the engine's root files. Every #if branch counts, because the
    // directive lines are dropped before the file is parsed.
    [Fact]
    public void Only_the_session_context_and_engine_root_files_hold_a_session_handle_field()
    {
        string[] allowed = {
            "src/Adapters/Native/Session/OpennessSessionContext.cs",
            "src/Adapters/Native/Engineering/WorkerFamilyCallbacks.cs",
            "src/Adapters/Native/Session/BindingSnapshotAdapter.cs",
            "src/Adapters/Native/Session/NativeCrashProbeAdapter.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.CloseProject.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.Project.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.ProjectLifecycle.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.ProjectSelection.cs",
            "src/Adapters/Native/Session/PlcFoundationEngine.cs",
            "src/Adapters/Native/Session/PlcRuntimeQueries.cs",
            "src/Adapters/Native/Session/PlcSecondaryProjects.cs",
            "src/Adapters/Native/Session/PortalDialogHandlers.cs",
            "src/Adapters/Native/Session/PortalSessionGuards.cs",
            "src/Adapters/Session/WorkerSessionCallbacks.cs",
        };
        string[] handles = { "TiaPortal", "Project", "ProjectBase", "LocalSession" };
        var holders = new List<string>();
        foreach (string file in SourceFiles(Path.Combine(Root, "src", "Adapters")).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)))
        {
            string text = string.Join("\n", File.ReadAllLines(file).Select(line => line.TrimStart().StartsWith('#') ? "" : line));
            var syntax = CSharpSyntaxTree.ParseText(text).GetRoot();
            var names = new HashSet<string>(handles, StringComparer.Ordinal);
            foreach (var alias in syntax.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias != null))
                if (handles.Contains(Rightmost(alias.NamespaceOrType))) names.Add(alias.Alias!.Name.Identifier.Text);
            string relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            foreach (var field in syntax.DescendantNodes().OfType<FieldDeclarationSyntax>().Where(f => names.Contains(Rightmost(f.Declaration.Type))))
                holders.AddRange(field.Declaration.Variables.Select(variable => relative + ": " + variable.Identifier.Text));
        }
        Assert.Contains("src/Adapters/Native/Session/OpennessSessionContext.cs: portal", holders);
        string[] outside = holders.Where(holder => !allowed.Contains(holder[..holder.IndexOf(": ", StringComparison.Ordinal)])).ToArray();
        Assert.Equal(Array.Empty<string>(), outside);
    }

    private static string Rightmost(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => Rightmost(nullable.ElementType),
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
        SimpleNameSyntax simple => simple.Identifier.Text,
        _ => type.ToString(),
    };

    private static IEnumerable<string> SourceFiles(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder)) yield return file;
        foreach (string child in Directory.EnumerateDirectories(folder))
            if (Path.GetFileName(child) is not ("bin" or "obj"))
                foreach (string file in SourceFiles(child)) yield return file;
    }

    [Fact]
    public void No_source_declares_the_nested_organisation_session()
    {
        var declarations = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+OrganisationSession\b"))
            .Select(file => Path.GetRelativePath(Root, file)).ToArray();
        Assert.Empty(declarations);
    }

    // ARCH-4B-2: the collaboration binding is replaced by the session context.
    [Fact]
    public void Collaboration_session_reads_the_context_not_the_engine()
    {
        Assert.False(File.Exists(Path.Combine(Root, "src", "Adapters", "Native", "Collaboration", "CollaborationBinding.cs")));
        string source = Native("Collaboration/CollaborationSession.cs");
        Assert.DoesNotContain("PlcFoundationEngine", source, StringComparison.Ordinal);
        Assert.Contains("domains.Context.Portal", source, StringComparison.Ordinal);
        Assert.Contains("domains.Context.Project", source, StringComparison.Ordinal);
    }

    // ARCH-4B-2 (plan Q4): the moved Safety facade keeps each admission wrapper and its non-inlined core word for word, so the
    // optional Safety assemblies still load only after admission.
    [Theory]
    [InlineData("ExecuteSafety", "SafetyRequest", "Siemens.Engineering.Safety")]
    [InlineData("ExecuteSafetyValidation", "SafetyValidationRequest", "Siemens.Engineering.SafetyValidation")]
    public void Safety_facade_keeps_the_admission_wrapper_and_non_inlined_core(string operation, string request, string assembly)
    {
        string source = Native("Safety/SafetyWorker.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("public HardwareAddressingReply " + operation + "(" + request + " request, bool dryRun = true)\n"
            + "        => OptionalAssemblyAdmission.Run(ReleaseKey, \"" + assembly + "\", () => " + operation + "Core(request, dryRun));",
            source, StringComparison.Ordinal);
        Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private HardwareAddressingReply " + operation + "Core(" + request
            + " request, bool dryRun)", source, StringComparison.Ordinal);
    }

    // ARCH-4C-4 (plan Q4): the moved SiVArc, Startdrive and DCC facades keep each admission wrapper (DCC nested inside the Startdrive
    // admission) and its non-inlined core word for word in OptionalEngineeringOperations, so the optional assemblies still load only
    // after admission.
    [Theory]
    [InlineData("ExecuteSivarc",
        "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Sivarc\", () => ExecuteSivarcCore(request, dryRun));")]
    [InlineData("ExecuteStartdrive",
        "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Startdrive\", () => ExecuteStartdriveCore(request, dryRun));")]
    [InlineData("ExecuteDcc", "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Startdrive\",\n"
        + "            () => OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.DCC\", () => ExecuteDccCore(request, dryRun)));")]
    public void Optional_engineering_facade_keeps_the_admission_wrapper_and_non_inlined_core(string operation, string wrapper)
    {
        string source = Native("Optional/OptionalWorker.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+OptionalEngineeringOperations\b", source);
        Assert.Contains("public HardwareAddressingReply " + operation + "(OptionalEngineeringRequest request, bool dryRun = true)\n        "
            + wrapper, source, StringComparison.Ordinal);
        Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private HardwareAddressingReply " + operation
            + "Core(OptionalEngineeringRequest request, bool dryRun)", source, StringComparison.Ordinal);
    }

    // ARCH-4C-4: each non-inlined core saves the ambient OptionalInputs.Current, sets the request, runs the V20+ dispatch inside
    // try and restores the saved value in finally; before V20 it runs the legacy adapter. Compared with whitespace collapsed.
    [Theory]
    [InlineData("ExecuteSivarc")]
    [InlineData("ExecuteStartdrive")]
    [InlineData("ExecuteDcc")]
    public void Optional_engineering_core_restores_the_ambient_inputs_in_finally(string operation)
    {
        string source = Native("Optional/OptionalWorker.cs");
        int start = source.IndexOf("private HardwareAddressingReply " + operation + "Core(", StringComparison.Ordinal);
        Assert.True(start >= 0, operation + "Core not found");
        int end = source.IndexOf("throw new NotSupportedException(\"The requested optional-product operation is unavailable on this release.\");",
            start, StringComparison.Ordinal);
        Assert.True(end > start, operation + "Core has no closing refusal");
        string body = Regex.Replace(source[start..end], @"\s+", " ");
        const string save = "#if OPTIONAL_V20_PLUS var previous = OptionalInputs.Current; OptionalInputs.Current = request; try "
            + "{ var session = new OptionalSession(Engine); switch (request.Operation) {";
        const string restore = "} } finally { OptionalInputs.Current = previous; } #else return new LegacyOptionalAdapter(Engine, request)"
            + ".Execute(); #endif ";
        Assert.Contains(save, body, StringComparison.Ordinal);
        Assert.EndsWith(restore, body, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(body, @"OptionalInputs\.Current = ").Count);
        Assert.Single(Regex.Matches(body, @"\bfinally\b"));
    }

    // ARCH-4C-3 (plan section 1.1, Q5): without session observers, binding falls back to HmiOperations.ResetReadFaultAndToken, which
    // runs the two former engine statements in their order (HMI read fault first, then the content-token generation). The
    // Adapters.Contracts stand-in, which the observer tests run against, repeats the same body.
    [Fact]
    public void Hmi_binding_fallback_resets_the_read_fault_before_the_token()
    {
        static string Body(string source)
        {
            int start = source.IndexOf("internal void ResetReadFaultAndToken()", StringComparison.Ordinal);
            Assert.True(start >= 0, "ResetReadFaultAndToken not found");
            int open = source.IndexOf('{', start), close = source.IndexOf('}', open);
            return Regex.Replace(source[(open + 1)..close], @"\s+", " ").Trim();
        }
        const string expected = "domains.Steps.hmiReadFault = null; _hmiTokenGeneration = Guid.NewGuid().ToString(\"N\");";
        Assert.Equal(expected, Body(Native("Hmi/HmiOperations.Ports.cs")));
        Assert.Equal(expected, Body(File.ReadAllText(Path.Combine(Root, "tests", "Adapters", "TiaMcp.Adapters.Contracts.Tests",
            "WorkerFamilyStandIns.cs"))));
        Assert.Contains("if (sessionContext.HasObservers) sessionContext.ResetObservers();\n            else domains.Hmi.ResetReadFaultAndToken();\n",
            Native("Session/PlcFoundationEngine.ProjectSelection.cs").Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // ARCH-4C-3: the Adapters.Contracts stand-in's DefaultUnifiedHmiToken, which the token tests run against, keeps the real body
    // (UnifiedHmiHardware.cs) word for word.
    [Fact]
    public void Hmi_stand_in_content_token_keeps_the_real_body()
    {
        static string Member(string source)
        {
            int start = source.IndexOf("internal string DefaultUnifiedHmiToken(", StringComparison.Ordinal);
            Assert.True(start >= 0, "DefaultUnifiedHmiToken not found");
            return Regex.Replace(source[start..(source.IndexOf(';', start) + 1)], @"\s+", " ").Trim();
        }
        const string expected = "internal string DefaultUnifiedHmiToken(string scope, Dictionary<string, object?> content) => "
            + "HmiContentTokenPolicy.Compute(_hmiTokenGeneration, scope, content, EngineeringPlcSession.SerializeEvidence);";
        Assert.Equal(expected, Member(Native("Hmi/UnifiedHmiHardware.cs")));
        Assert.Equal(expected, Member(File.ReadAllText(Path.Combine(Root, "tests", "Adapters", "TiaMcp.Adapters.Contracts.Tests",
            "WorkerFamilyStandIns.cs"))));
    }

    // ARCH-4D-3: CompileSelected moved into PlcOrganisationOperations word for word. Its Safety login path (the admitted optional
    // Safety reference that WorkerFacadeApiMetadataChecks names as its one nested-type exception) and the issue marking around the
    // native compile are pinned by the SHA-256 of the whole method text (LF line ends) as it stood in the engine at e28650d66.
    [Fact]
    public void Organisation_compile_keeps_the_safety_login_path_word_for_word()
    {
        string source = Native(CompileFile).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+PlcOrganisationOperations\b", source);
        int start = source.IndexOf("        private PlcCompileResult CompileSelected(", StringComparison.Ordinal);
        int end = source.IndexOf("        private static IEnumerable<PlcDiagnostic> Messages(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "CompileSelected not found");
        string method = source[start..end];
        Assert.Contains("admin=((IEngineeringServiceProvider)(DeviceItem)selected.Context!).GetService<Siemens.Engineering.Safety"
            + ".SafetyAdministration>()", method, StringComparison.Ordinal);
        Assert.Contains("var failure = SafetyLoginFailure.Attempt(() => admin.LoginToSafetyOfflineProgram(secure),", method, StringComparison.Ordinal);
        Assert.Equal("50bbaedcd35491bab45aeec1b02ba6e544ee28949cb8b5967a6136b38acc5754",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(method))).ToLowerInvariant());
    }

    // ARCH-4D-3: the second admitted nested-type exception of WorkerFacadeApiMetadataChecks, the V21 ReadProbeSivarc crash-probe
    // binding on PlcFoundationEngine (diagnostics row), is pinned word for word like CompileSelected: the SHA-256 of the method text
    // (LF line ends, from its signature to its closing brace) as it stands at e28650d66, plus the SiVArc calls the binding makes.
    [Fact]
    public void Engine_sivarc_probe_keeps_its_binding_word_for_word()
    {
        string source = Native("Session/NativeCrashProbeAdapter.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+PlcFoundationEngine\b", source);
        Assert.Equal("60546e1d36d6f613658cb5f7d51050f2f7aa693ee288ed2a9747c60f3ae937d2", SivarcProbeHash(source));
        string method = SivarcProbeMethod(source);
        foreach (string call in new[] { "((CodeBlock)block).GetService<SivarcDataProvider>()", "((SivarcDataProvider)provider).TagDefinitions",
            "((SivarcDataProvider)provider).TextDefinitions", "tags.Count : ((TextDefinitionComposition)definitions).Count",
            "tags.Find(key) : ((TextDefinitionComposition)definitions).Find(key)",
            "tags[index] : ((TextDefinitionComposition)definitions)[index]", "tag.Name : ((TextDefinition)item).Name" })
            Assert.Contains(call, method, StringComparison.Ordinal);
        // A one-byte edit of the method text changes the pinned hash.
        int at = source.IndexOf("TagDefinitions = provider", StringComparison.Ordinal);
        Assert.NotEqual(SivarcProbeHash(source), SivarcProbeHash(source[..at] + "X" + source[(at + 1)..]));
    }

    private static string SivarcProbeMethod(string source)
    {
        int start = source.IndexOf("        public Dictionary<string, object?> ReadProbeSivarc(", StringComparison.Ordinal);
        Assert.True(start >= 0, "ReadProbeSivarc not found");
        int end = source.IndexOf("\n        }\n", start, StringComparison.Ordinal) + "\n        }\n".Length;
        return source[start..end];
    }

    private static string SivarcProbeHash(string source) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(SivarcProbeMethod(source)))).ToLowerInvariant();

    private const string CompileFile = "Plc/PlcOrganisationOperations.Compile.cs";
}
