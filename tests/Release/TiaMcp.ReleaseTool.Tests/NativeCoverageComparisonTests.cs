using System.Text.Json.Nodes;
using Mono.Cecil;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class NativeCoverageComparisonTests
{
    private const string Engine = "TiaMcp.Adapters.PlcFoundationEngine";
    private const string Network = "TiaMcp.Adapters.HardwareNetworkOperations";
    private const string Subnets = "Siemens.Engineering.HW.SubnetComposition Siemens.Engineering.Project::get_Subnets()";
    private const string Create = "Siemens.Engineering.HW.Subnet Siemens.Engineering.HW.SubnetComposition::Create(System.String,System.String)";
    private const string Find = "Siemens.Engineering.HW.Subnet Siemens.Engineering.HW.SubnetComposition::Find(System.String)";
    private const string Name = "System.String Siemens.Engineering.HW.Subnet::get_Name()";
    private const string Projects = "Siemens.Engineering.ProjectComposition Siemens.Engineering.TiaPortal::get_Projects()";

    private static (string Caller, string Member, string Category, string Opcode)[] Base(string type = Engine, int ordinal = 12) =>
    [
        ($"System.Object {type}::HardwareCreateSubnet(System.String,System.String)", Subnets, "direct", "callvirt"),
        ($"System.Object {type}::HardwareCreateSubnet(System.String,System.String)", Create, "direct", "callvirt"),
        ($"System.Boolean {type}/<>c__DisplayClass{ordinal}_0::<HardwareFindSubnet>b__0(Siemens.Engineering.HW.Subnet)", Name,
            "direct", "callvirt"),
        ($"System.String {type}/<>c::<HardwareListSubnets>b__{ordinal + 1}_0(Siemens.Engineering.HW.Subnet)", Name, "direct", "callvirt"),
        ($"System.Void {Engine}::Attach(System.String)", Projects, "direct", "callvirt"),
        ("System.Void TiaMcp.Adapters.OnlineAdapter::Go()", Find, "interface", "callvirt"),
    ];

    private static JsonObject Inventory(IEnumerable<(string Caller, string Member, string Category, string Opcode)> sites, int? count = null)
    {
        var array = new JsonArray();
        int offset = 0;
        foreach (var (caller, member, category, opcode) in sites)
        {
            string id = (offset * 7919).ToString("x20");
            array.Add(new JsonObject { ["id"] = id, ["caller"] = caller, ["offset"] = offset++, ["opcode"] = opcode, ["member"] = member,
                ["category"] = category, ["wrapper"] = "Call_" + id });
        }
        return new JsonObject { ["schemaVersion"] = 1, ["instrumenter"] = "native-call-weaver/1", ["instrumenterSha256"] = "abc",
            ["count"] = count ?? array.Count, ["sites"] = array };
    }

    private static NativeCoverageComparison.NativeMap Map(string json) => NativeCoverageComparison.ReadMap(json);

    private static readonly string NetworkMap = $$"""
        [{ "from": "{{Engine}}", "to": "{{Network}}", "methods": ["HardwareCreateSubnet", "HardwareFindSubnet", "HardwareListSubnets"] }]
        """;

    /// <summary>The head after the network methods moved: same bodies, new class, other compiler ordinals. Attach and
    /// OnlineAdapter keep their callers.</summary>
    private static (string Caller, string Member, string Category, string Opcode)[] MovedHead() => Base(Network, 3);

    [Fact]
    public void IdenticalInputsPass()
    {
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(Base()), Map("[]"));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        Assert.Equal(6, result.Report["totals"]!["head"]!.GetValue<int>());
        Assert.Empty(result.Report["movedMethods"]!.AsArray());
        Assert.Empty(result.Report["oneSidedKeys"]!.AsArray());
    }

    [Fact]
    public void MovedMethodWithCorrectMapPasses()
    {
        var head = MovedHead();
        Assert.Contains(head, s => s.Caller == $"System.Void {Engine}::Attach(System.String)");
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map(NetworkMap));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        var moved = result.Report["movedMethods"]!.AsArray();
        Assert.Equal(3, moved.Count);
        var create = Assert.Single(moved, m => m!["oldCaller"]!.GetValue<string>().Contains("::HardwareCreateSubnet", StringComparison.Ordinal));
        Assert.Equal($"System.Object {Network}::HardwareCreateSubnet(System.String,System.String)", create!["newCaller"]!.GetValue<string>());
        Assert.Equal(2, create["sites"]!.GetValue<int>());
        Assert.Equal(2, create["categories"]!["direct"]!.GetValue<int>());
    }

    [Fact]
    public void MovedMethodWithoutMapFails()
    {
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(MovedHead()), Map("[]"));
        Assert.False(result.Passed);
        Assert.Contains(result.Problems, p => p.StartsWith("only in base", StringComparison.Ordinal)
            && p.Contains($"{Engine}::HardwareCreateSubnet", StringComparison.Ordinal));
        Assert.Contains(result.Problems, p => p.StartsWith("only in head", StringComparison.Ordinal)
            && p.Contains($"{Network}::HardwareCreateSubnet", StringComparison.Ordinal));
    }

    [Fact]
    public void DroppedSiteFails()
    {
        var head = MovedHead().Where(s => s.Item2 != Create).ToArray();
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map(NetworkMap));
        Assert.Equal($"only in base x1: System.Object {Network}::HardwareCreateSubnet(System.String,System.String) -> {Create} [direct, callvirt]",
            Assert.Single(result.Problems, p => p.StartsWith("only in", StringComparison.Ordinal)));
    }

    [Fact]
    public void ChangedCategoryFails()
    {
        var head = MovedHead().Select(s => s.Item2 == Create ? (s.Item1, s.Item2, "interface", s.Item4) : s).ToArray();
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map(NetworkMap));
        Assert.Equal(2, result.Problems.Count);
        Assert.Contains(result.Problems, p => p.StartsWith("only in base", StringComparison.Ordinal)
            && p.EndsWith("[direct, callvirt]", StringComparison.Ordinal));
        Assert.Contains(result.Problems, p => p.StartsWith("only in head", StringComparison.Ordinal)
            && p.EndsWith("[interface, callvirt]", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtraSiteFails()
    {
        var head = MovedHead().Append(($"System.Object {Network}::HardwareCreateSubnet(System.String,System.String)", Create, "direct", "callvirt"))
            .ToArray();
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map(NetworkMap));
        Assert.StartsWith("only in head x1: ", Assert.Single(result.Problems));
        var key = Assert.Single(result.Report["oneSidedKeys"]!.AsArray());
        Assert.Equal(1, key!["base"]!.GetValue<int>());
        Assert.Equal(2, key["head"]!.GetValue<int>());
    }

    [Fact]
    public void CountMismatchFails()
    {
        var error = Assert.Throws<ReleaseException>(() => NativeCoverageComparison.Compare(Inventory(Base()), Inventory(Base(), 7), Map("[]")));
        Assert.Contains("head: count 7 does not equal the 6 listed sites", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DriftOutsideTheMapFails()
    {
        // Attach is not in the method list; moving it as well must not pass under the network map.
        var head = MovedHead().Select(s => s.Item1.Contains("::Attach", StringComparison.Ordinal)
            ? (s.Item1.Replace(Engine, Network, StringComparison.Ordinal), s.Item2, s.Item3, s.Item4) : s).ToArray();
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map(NetworkMap));
        Assert.Equal(2, result.Problems.Count);
        Assert.All(result.Problems, p => Assert.Contains("::Attach(System.String)", p, StringComparison.Ordinal));

        // A caller in an unmapped class that changes is drift as well.
        var renamed = Base().Select(s => (s.Caller.Replace("OnlineAdapter::Go", "OnlineAdapter::Run", StringComparison.Ordinal),
            s.Member, s.Category, s.Opcode));
        Assert.Equal(2, NativeCoverageComparison.Compare(Inventory(Base()), Inventory(renamed), Map("[]")).Problems.Count);
    }

    [Fact]
    public void DisplayClassReNestingUnderTheNewTypePasses()
    {
        // A local function takes its display class by reference, so the parameter list names the nested type too.
        string Local(string type, int ordinal) => $"System.Void {type}::<HardwareFindSubnet>g__Visit|{ordinal}_1"
            + $"(Siemens.Engineering.HW.Subnet,{type}/<>c__DisplayClass{ordinal}_0&)";
        string Machine(string type, int ordinal) => $"System.Boolean {type}/<HardwareFindSubnet>d__{ordinal}::MoveNext()";
        var before = Base().Append((Local(Engine, 40), Name, "direct", "callvirt")).Append((Machine(Engine, 41), Find, "direct", "callvirt"));
        var after = MovedHead().Append((Local(Network, 2), Name, "direct", "callvirt")).Append((Machine(Network, 9), Find, "direct", "callvirt"));
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map(NetworkMap));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        Assert.Contains(result.Report["movedMethods"]!.AsArray(), m => m!["newCaller"]!.GetValue<string>()
            == $"System.Void {Network}::<HardwareFindSubnet>g__Visit|#_1(Siemens.Engineering.HW.Subnet,{Network}/<>c__DisplayClass#_0&)");
    }

    [Fact]
    public void NestedTypePrefixAndRenamedMethodMap()
    {
        const string session = Engine + "/OrganisationSession";
        const string port = "TiaMcp.Adapters.PlcSessionPort";
        string map = $$"""
            [{ "from": "{{session}}", "to": "{{port}}" },
             { "from": "{{Engine}}", "to": "{{Network}}", "methods": [{ "method": "Attach(System.String)", "as": "Bind(System.String)" }] }]
            """;
        var before = Base().Append(($"System.Void {session}/<>c::<Open>b__3_0()", Projects, "direct", "callvirt"));
        var after = Base().Select(s => s.Caller.Contains("::Attach", StringComparison.Ordinal)
                ? ($"System.Void {Network}::Bind(System.String)", s.Member, s.Category, s.Opcode) : s)
            .Append(($"System.Void {port}/<>c::<Open>b__7_0()", Projects, "direct", "callvirt"));
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map(map));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        Assert.Empty(result.Report["mappedMethodsWithoutSites"]!.AsArray());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""[{ "from": "A", "to": "B", "methods": [] }]""")]
    [InlineData("""[{ "from": "A", "to": "B", "method": ["M"] }]""")]
    [InlineData("""[{ "from": "", "to": "B" }]""")]
    public void InvalidMapsAreRefused(string json) => Assert.Throws<ReleaseException>(() => Map(json));

    [Fact]
    public void ReadsTheEmbeddedInventoryOfAnAdapterDllAndRunsTheCommand()
    {
        string root = Path.Combine(Path.GetTempPath(), "native-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dll = Path.Combine(root, "TiaMcp.Adapter.21.dll");
            byte[] json = System.Text.Encoding.UTF8.GetBytes(Inventory(Base()).ToJsonString());
            using (var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("TiaMcp.Adapter.21", new Version(4, 5)),
                       "TiaMcp.Adapter.21", ModuleKind.Dll))
            {
                assembly.MainModule.Resources.Add(new EmbeddedResource("Other.json", ManifestResourceAttributes.Public, [1, 2, 3]));
                assembly.MainModule.Resources.Add(new EmbeddedResource(NativeCoverageComparison.ResourceName,
                    ManifestResourceAttributes.Public, json));
                assembly.Write(dll);
            }
            Assert.True(JsonNode.DeepEquals(Inventory(Base()), NativeCoverageComparison.ReadInventory(dll)));

            string jsonPath = Path.Combine(root, "head.json");
            File.WriteAllText(jsonPath, Inventory(MovedHead()).ToJsonString());
            string mapPath = Path.Combine(root, "map.json");
            File.WriteAllText(mapPath, NetworkMap);
            string report = Path.Combine(root, "out", "report.json");
            var options = Options.Parse(["-Base", dll, "-Head", jsonPath, "-Map", mapPath, "-Report", report], Program.BooleanOptions);
            Assert.Equal(0, NativeCoverageComparison.Run(root, options));
            Assert.True(JsonNode.Parse(File.ReadAllText(report))!["passed"]!.GetValue<bool>());

            File.WriteAllText(mapPath, "[]");
            Assert.Equal(1, NativeCoverageComparison.Run(root, options));
            Assert.False(JsonNode.Parse(File.ReadAllText(report))!["passed"]!.GetValue<bool>());

            string empty = Path.Combine(root, "Empty.dll");
            using (var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Empty", new Version(1, 0)), "Empty", ModuleKind.Dll))
                assembly.Write(empty);
            Assert.Contains("No embedded", Assert.Throws<ReleaseException>(() => NativeCoverageComparison.ReadInventory(empty)).Message,
                StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    private const string Located = Engine + "/Located`1";
    private const string TopLocated = "TiaMcp.Adapters.Located`1";
    private const string Source = Engine + "/ExternalSource";
    private const string MovedSource = Network + "/ExternalSource";

    private static string TypeMap(string types) => $$"""{ "types": [{{types}}], "callers": {{NetworkMap}} }""";

    private static readonly string TypeRenames = $$"""
        { "from": "{{Located}}", "to": "{{TopLocated}}" }, { "from": "{{Source}}", "to": "{{MovedSource}}" }
        """;

    /// <summary>Sites that name the renamed types in a caller return type, a parameter, a member generic argument and as the
    /// caller's own (nested) type, plus a type whose name only starts with a renamed name.</summary>
    private static (string Caller, string Member, string Category, string Opcode)[] Typed(string located, string source,
        IEnumerable<(string Caller, string Member, string Category, string Opcode)>? sites = null) =>
        (sites ?? Base()).Concat(
        [
            ($"{located}<Siemens.Engineering.SW.PlcSoftware> {Engine}::Software()", Projects, "direct", "callvirt"),
            ($"System.Object {Engine}::Walk()", $"System.Boolean System.Linq.Enumerable::Any<{located}<Siemens.Engineering.HW.Subnet>>"
                + $"(System.Collections.Generic.IEnumerable`1<{located}<Siemens.Engineering.HW.Subnet>>)", "direct", "call"),
            ($"System.String {located}/<>c::<get_Name>b__#_0(T)", Name, "direct", "callvirt"),
            ($"System.Void {Engine}::Import({source})", Find, "direct", "callvirt"),
            ($"System.Void {Engine}::List({Engine}/ExternalSourceList)", Find, "direct", "callvirt"),
        ]).ToArray();

    [Fact]
    public void TypeRenamesApplyToCallersMembersReturnTypesAndGenericArguments()
    {
        var before = Typed(Located, Source);
        var after = Typed(TopLocated, MovedSource, MovedHead());
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map(TypeMap(TypeRenames)));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        var renames = result.Report["typeRenames"]!.AsArray();
        Assert.Equal(2, renames.Count);
        Assert.Equal(Located, renames[0]!["from"]!.GetValue<string>());
        Assert.Equal(TopLocated, renames[0]!["to"]!.GetValue<string>());
        Assert.Equal(3, renames[0]!["keys"]!.GetValue<int>());
        Assert.Equal(1, renames[1]!["keys"]!.GetValue<int>());

        // The caller map alone leaves every site that names a renamed type one-sided.
        var untyped = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map(NetworkMap));
        Assert.Equal(8, untyped.Problems.Count);
        Assert.All(untyped.Problems, p => Assert.StartsWith("only in ", p, StringComparison.Ordinal));
    }

    [Fact]
    public void TypeRenameFromMissingInTheBaseFails()
    {
        // A part of a type name is not a type name.
        string types = $$"""{ "from": "{{Engine}}/Locat", "to": "{{TopLocated}}" }""";
        var result = NativeCoverageComparison.Compare(Inventory(Typed(Located, Source)), Inventory(Typed(TopLocated, Source)),
            Map($$"""{ "types": [{{types}}], "callers": [] }"""));
        Assert.Contains($"type rename from not found in the base inventory: {Engine}/Locat", result.Problems);
        Assert.False(result.Report["passed"]!.GetValue<bool>());
        Assert.Equal(0, result.Report["typeRenames"]![0]!["keys"]!.GetValue<int>());
    }

    [Fact]
    public void TypeRenameToMissingInTheHeadFails()
    {
        string types = $$"""{ "from": "{{Located}}", "to": "TiaMcp.Adapters.Nowhere`1" }""";
        var result = NativeCoverageComparison.Compare(Inventory(Typed(Located, Source)), Inventory(Typed(TopLocated, Source)),
            Map($$"""{ "types": [{{types}}], "callers": [] }"""));
        Assert.Contains("type rename to not found in the head inventory: TiaMcp.Adapters.Nowhere`1", result.Problems);
        Assert.DoesNotContain(result.Problems, p => p.StartsWith("type rename from", StringComparison.Ordinal));
    }

    [Fact]
    public void TypeRenameThatCollapsesBaseKeysFails()
    {
        // The base already names both types in otherwise equal keys; the rename would merge them and hide a lost site.
        var use = (Caller: $"System.Void {Engine}::Use({Located}<T>)", Member: Projects, Category: "direct", Opcode: "callvirt");
        var before = Base().Append(use).Append(use with { Caller = $"System.Void {Engine}::Use({TopLocated}<T>)" });
        var after = Base().Append(use with { Caller = $"System.Void {Engine}::Use({TopLocated}<T>)" })
            .Append(use with { Caller = $"System.Void {Engine}::Use({TopLocated}<T>)" });
        string types = $$"""{ "from": "{{Located}}", "to": "{{TopLocated}}" }""";
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map($$"""{ "types": [{{types}}], "callers": [] }"""));
        Assert.Equal($"type renames collapse 2 distinct base keys into one: System.Void {Engine}::Use({TopLocated}<T>) -> {Projects} "
            + "[direct, callvirt]", Assert.Single(result.Problems));
        Assert.False(result.Passed);
    }

    [Fact]
    public void TypeRenameCoversArrayPointerAndRefSuffixesAndNestedTypes()
    {
        (string Caller, string Member, string Category, string Opcode)[] Sites(string source) =>
        [
            ($"{source}[] {Engine}::All()", Projects, "direct", "callvirt"),
            ($"System.Void {Engine}::Fill({source}&,{source}*)", Find, "direct", "callvirt"),
            ($"System.Void {source}/<>c::<Read>b__#_0({source}/Part)", Name, "direct", "callvirt"),
            ($"System.Void {Engine}::Own({source})", Name, "direct", "callvirt"),
        ];
        string types = $$"""{ "from": "{{Source}}", "to": "{{MovedSource}}" }""";
        var result = NativeCoverageComparison.Compare(Inventory(Base().Concat(Sites(Source))), Inventory(Base().Concat(Sites(MovedSource))),
            Map($$"""{ "types": [{{types}}], "callers": [] }"""));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        Assert.Equal(4, result.Report["typeRenames"]![0]!["keys"]!.GetValue<int>());
    }

    [Fact]
    public void TypeRenameNamesMustOccurAsTheTypeItselfNotOnlyAsAnOuterType()
    {
        // Each side names only a type nested in the renamed type, never the type itself.
        string inner = Source + "/Part", movedInner = MovedSource + "/Part";
        var before = Base().Append(($"System.Void {inner}::Go()", Name, "direct", "callvirt"));
        var after = Base().Append(($"System.Void {movedInner}::Go()", Name, "direct", "callvirt"));
        string types = $$"""{ "from": "{{Source}}", "to": "{{MovedSource}}" }""";
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map($$"""{ "types": [{{types}}], "callers": [] }"""));
        Assert.Equal([$"type rename from not found in the base inventory: {Source}",
            $"type rename to not found in the head inventory: {MovedSource}"], result.Problems);
        Assert.Equal(1, result.Report["typeRenames"]![0]!["keys"]!.GetValue<int>());
    }

    [Fact]
    public void MapWithoutTypesIsUnchanged()
    {
        var map = Map(NetworkMap);
        Assert.Empty(map.Types);
        var callers = Map($$"""{ "callers": {{NetworkMap}} }""");
        var before = Typed(Located, Source);
        var after = Typed(TopLocated, MovedSource);
        var array = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), map);
        var named = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), callers);
        Assert.True(JsonNode.DeepEquals(array.Report, named.Report));
        Assert.False(array.Report.ContainsKey("typeRenames"));
        Assert.Equal(array.Problems, named.Problems);
    }

    [Fact]
    public void CompiledMemberSetsMustMatch()
    {
        // Only the member text changes, so the compiled (kind, owner, member) sets differ as well as the keys.
        var head = Base().Select(s => s.Member == Find ? (s.Caller, Create, s.Category, s.Opcode) : s).ToArray();
        var result = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(head), Map("[]"));
        Assert.Contains("compiled member only in base: M:Siemens.Engineering.HW.SubnetComposition.Find", result.Problems);
        Assert.Empty(result.Report["compiledMembers"]!["onlyInHead"]!.AsArray());
    }

    [Fact]
    public void WeaverMismatchFailsByName()
    {
        var head = Inventory(Base());
        head["instrumenterSha256"] = "def";
        var result = NativeCoverageComparison.Compare(Inventory(Base()), head, Map("[]"));
        Assert.Equal("instrumenterSha256 differs: base \"abc\", head \"def\"; build both sides with the same -p:NativeCallWeaverPath",
            Assert.Single(result.Problems));
        Assert.False(result.Report["passed"]!.GetValue<bool>());

        var unknown = Inventory(Base());
        unknown.Remove("instrumenterSha256");
        Assert.StartsWith("instrumenterSha256 differs: base missing", Assert.Single(
            NativeCoverageComparison.Compare(unknown, Inventory(Base()), Map("[]")).Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaVersionMismatchOrUnsupportedVersionFails()
    {
        var head = Inventory(Base());
        head["schemaVersion"] = 2;
        Assert.Equal(["unsupported schemaVersion on head: 2 (supported: 1)", "schemaVersion differs: base 1, head 2"],
            NativeCoverageComparison.Compare(Inventory(Base()), head, Map("[]")).Problems);

        var both = Inventory(Base());
        both["schemaVersion"] = 2;
        Assert.Equal(["unsupported schemaVersion on base: 2 (supported: 1)", "unsupported schemaVersion on head: 2 (supported: 1)"],
            NativeCoverageComparison.Compare(both, head, Map("[]")).Problems);
    }

    [Fact]
    public void GenericLambdaCacheOrdinalShiftPasses()
    {
        // Removing an unrelated method shifts the ordinal of a generic method's <>c__N`1 cache class (4A-1 evidence).
        string Cache(int ordinal) => $"System.Object {Engine}/<>c__{ordinal}`1::<HardwareRequireUtility>b__{ordinal}_0(T)";
        var before = Base().Append((Cache(57), Name, "direct", "callvirt"));
        var after = Base().Append((Cache(56), Name, "direct", "callvirt"));
        var result = NativeCoverageComparison.Compare(Inventory(before), Inventory(after), Map("[]"));
        Assert.True(result.Passed, string.Join("\n", result.Problems));
        Assert.Equal($"System.Object {Engine}/<>c__#`1::<HardwareRequireUtility>b__#_0(T)", CompilerNames.Normalize(Cache(57)));
        Assert.Equal("<>c__DisplayClass#_2", CompilerNames.Normalize("<>c__DisplayClass12_2"));
    }

    [Fact]
    public void OverloadLimitIsReported()
    {
        var notes = NativeCoverageComparison.Compare(Inventory(Base()), Inventory(Base()), Map("[]")).Report["notes"]!.AsArray();
        Assert.Equal(NativeCoverageComparison.OverloadNote, Assert.Single(notes)!.GetValue<string>());
    }

    [Theory]
    [InlineData("[", "The map is not valid JSON")]
    [InlineData("", "The map is not valid JSON")]
    [InlineData("null", "The map must be a JSON array")]
    [InlineData("""[{ "from": 1, "to": "B" }]""", "Map field 'from' must be a non-empty string.")]
    [InlineData("""[{ "from": "A", "to": "B", "methods": "M" }]""", "methods must be an array")]
    [InlineData("""[{ "from": "A", "to": "B", "methods": [1] }]""", "Map field 'method' must be a non-empty string.")]
    [InlineData("""[{ "from": "A", "to": "B", "methods": [{ "method": "M", "as": 2 }] }]""", "Map field 'as' must be a non-empty string.")]
    [InlineData("""[1]""", "Every map entry must be an object.")]
    [InlineData("""{ "types": [], "callers": [] }""", "Map field 'types' is empty.")]
    [InlineData("""{ "types": [{ "from": "A", "to": "A" }], "callers": [] }""", "Type rename A: from and to are equal.")]
    [InlineData("""{ "types": [{ "from": "A", "to": "B" }] }""", "Map field 'callers' must be an array.")]
    [InlineData("""{ "types": [{ "from": "A", "to": "B" }, { "from": "A", "to": "C" }], "callers": [] }""",
        "Type rename A is listed twice.")]
    [InlineData("""{ "types": [{ "from": "A", "to": "C" }, { "from": "B", "to": "C" }], "callers": [] }""",
        "Type renames A and B both rename to C.")]
    [InlineData("""{ "types": [{ "from": "A", "to": "B", "methods": ["M"] }], "callers": [] }""", "Unknown type rename field 'methods'.")]
    public void MapInputErrorsAreUsageErrors(string json, string message)
    {
        var error = Assert.Throws<ReleaseException>(() => Map(json));
        Assert.Equal(64, error.ExitCode);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "Cannot read the map")]
    [InlineData("missing-base", "Cannot read the coverage inventory")]
    [InlineData("{", "Invalid coverage inventory")]
    [InlineData("[]", "the document must be a JSON object")]
    [InlineData("""{"count":1,"sites":[{"caller":1,"member":"M","category":"direct","opcode":"call"}]}""",
        "base: every site needs a string caller")]
    [InlineData("""{"count":1,"sites":[2]}""", "base: every site needs a string caller")]
    [InlineData("""{"count":"1","sites":[]}""", "base: inventory has no count")]
    [InlineData("MZ-not-a-pe", "Invalid assembly")]
    public void InputFileErrorsNameTheProblem(string? baseContent, string message)
    {
        string root = Path.Combine(Path.GetTempPath(), "native-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string basePath = Path.Combine(root, "base.json"), headPath = Path.Combine(root, "head.json");
            string mapPath = Path.Combine(root, "map.json");
            File.WriteAllText(headPath, Inventory(Base()).ToJsonString());
            if (baseContent == null) File.WriteAllText(basePath, Inventory(Base()).ToJsonString());
            else
            {
                File.WriteAllText(mapPath, "[]");
                if (baseContent != "missing-base") File.WriteAllText(basePath, baseContent);
            }
            var options = Options.Parse(["-Base", basePath, "-Head", headPath, "-Map", mapPath], Program.BooleanOptions);
            var error = Assert.Throws<ReleaseException>(() => NativeCoverageComparison.Run(root, options));
            Assert.Equal(baseContent == null ? 64 : 1, error.ExitCode);
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }
}
