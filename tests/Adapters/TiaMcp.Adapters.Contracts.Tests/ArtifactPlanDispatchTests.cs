extern alias plcpathfixture;
using PathEngine = plcpathfixture::TiaMcp.Adapters.AdapterRoot;
using Block = plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlock;
using PlcType = plcpathfixture::Siemens.Engineering.SW.Types.PlcType;
using TagTable = plcpathfixture::Siemens.Engineering.SW.Tags.PlcTagTable;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

// The worker's artifact actions (PlcOrganisationAdapter.DispatchArtifactImport, called by PlcOrganisationOperations) on the PlcPath
// fixture: BuildAndImportPlcArtifact needs the target half of its preview hash to replace an existing object; other callers do not.
public sealed class ArtifactPlanDispatchTests : IDisposable
{
    private const string Build = "BuildAndImportPlcArtifact";
    private readonly string root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "artifact-plan-" + Guid.NewGuid().ToString("N")))
        .FullName;
    private readonly PathEngine engine = new("19");
    private int imports;

    public ArtifactPlanDispatchTests()
    {
        engine.Plc.BlockGroup.OnCall = call => { if (call.StartsWith("import", StringComparison.OrdinalIgnoreCase)) imports++; };
        engine.Plc.TagTableGroup.TagTables.OnImport = _ => imports++;
    }

    public void Dispose() => Directory.Delete(root, true);

    private string File(string kind)
    {
        string element = kind switch { "block" => "SW.Blocks.FC", "type" => "SW.Types.PlcStruct", _ => "SW.Tags.PlcTagTable" };
        string path = Path.Combine(root, kind + ".xml");
        System.IO.File.WriteAllText(path, "<Document><Engineering version='V19'/><" + element + " ID='0'><AttributeList><Name>Existing</Name>" +
            "</AttributeList></" + element + "></Document>");
        return path;
    }

    private void Exists(string kind)
    {
        if (kind == "block") engine.Plc.BlockGroup.Blocks.Add(new Block { Name = "Existing", Parent = engine.Plc.BlockGroup });
        else if (kind == "type") engine.Plc.TypeGroup.Types.Add(new PlcType { Name = "Existing" });
        else engine.Plc.TagTableGroup.TagTables.Add(new TagTable { Name = "Existing" });
    }

    private int Count(string kind) => kind == "type" ? engine.Plc.TypeGroup.Types.Count : imports;

    private PlcSoftwareReply Dispatch(string operation, string action, bool dryRun, string expectedPlanHash = "")
    {
        var reply = new PlcSoftwareReply();
        var request = new PlcSoftwareRequest { Operation = operation, Action = action, SoftwarePath = "PLC", GroupPath = "", Name = "Existing",
            FilePath = action.StartsWith("import", StringComparison.Ordinal) ? File(action switch { "importBlock" => "block", "importType" => "type",
                _ => "tagtable" }) : "", Overwrite = true, DryRun = dryRun, ExpectedPlanHash = expectedPlanHash };
        Assert.True(engine.Artifacts.DispatchArtifactImport(request, dryRun, reply));
        return reply;
    }

    private static string Import(string kind) => kind switch { "block" => "importBlock", "type" => "importType", _ => "importTagTable" };
    private static string Read(string kind) => kind switch { "block" => "readBlockTarget", "type" => "readTypeTarget", _ => "readTagTableTarget" };

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void Replacing_an_existing_object_needs_the_preview_target_half(string kind)
    {
        Exists(kind);
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false));
        Assert.True(refusal.IsArgument);
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));

        var preview = Dispatch(Build, Read(kind), true);
        var states = Assert.IsType<TargetState[]>(preview.Data!["TargetState"]);
        Assert.Equal("Existing", Assert.Single(states).Name);
        string hash = new string('a', 32) + (string)preview.Data["StateDigest"]!;
        Assert.True(Dispatch(Build, Import(kind), false, hash).Found);
        Assert.NotEqual(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void An_object_that_appeared_after_the_preview_is_stale(string kind)
    {
        string hash = new string('a', 32) + (string)Dispatch(Build, Read(kind), true).Data!["StateDigest"]!;
        Exists(kind);
        int before = Count(kind);
        var stale = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false, hash));
        Assert.Equal("target-changed", stale.Condition);
        Assert.Equal(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void Other_artifact_callers_import_without_a_plan(string kind)
    {
        Exists(kind);
        int before = Count(kind);
        Assert.True(Dispatch("RepairAndReimportPlcBlock", Import(kind), false).Found);
        Assert.NotEqual(before, Count(kind));
        var other = new PlcSoftwareReply();
        Assert.False(engine.Artifacts.DispatchArtifactImport(new PlcSoftwareRequest { Operation = "SeedProjectFromReference",
            Action = Read(kind), DryRun = true }, true, other));
    }
}
