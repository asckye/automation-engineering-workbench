using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed class BatchReplacementPolicyTests
    {
        [Theory, InlineData(false), InlineData(true)]
        public void No_file_matching_regex_explains_the_extension(bool program)
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "batch-regex-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "A.xml"),
                    "<Document><Engineering version=\"V17\"/><SW.Blocks.FC><AttributeList><Name>A</Name><Number>1</Number>" +
                    "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>");
                var request = new PlcBatchImportRequest { Release = "17", Project = "C:/fixture.ap17", Software = "PLC",
                    Directory = folder, Program = program, Regex = "^A$" };
                int calls = 0;
                var error = Assert.Throws<AdapterPreconditionException>(() => PlcBatchImportPolicy.Run(request,
                    Array.Empty<PlcBatchImportObject>(), () => calls++, (_, item) => { calls++; return new[] { item }; }));
                Assert.StartsWith("No file in dir matches regexName; it is matched against file names including the .xml extension.", error.Message,
                    StringComparison.Ordinal);
                Assert.Equal(0, calls);
            }
            finally { Directory.Delete(folder, true); }
        }

        [Theory, InlineData(false), InlineData(true)]
        public void State_is_bound_only_for_replacements_and_checked_after_every_backup_before_any_import(bool program)
        {
            using var files = new AdmissionFixture("", program);
            var folder = (string)files.Arguments()[program ? "sourceDir" : "dir"]!;
            var original = File.ReadAllText(Path.Combine(folder, "A.xml"));
            File.WriteAllText(Path.Combine(folder, "B.xml"), original.Replace(">A<", ">B<").Replace(">1<", ">2<"));
            var request = new PlcBatchImportRequest { Release = "19", Project = "C:/fixture.ap19", Directory = folder,
                Software = "CPU/PLC_1", Program = program, Overwrite = true };
            var inventory = new[] { "A", "B", "Unrelated" }.Select((name, i) =>
                new PlcBatchImportObject { Name = name, Kind = "FC", Number = i + 1 }).ToArray();
            var calls = new List<string>();
            int revision = 1;
            bool editDuringBackup = false;
            PlcBatchImportResult Run(IEnumerable<PlcBatchImportObject> existing) => PlcBatchImportPolicy.Run(request, existing, () => { },
                (_, item) => { calls.Add("import " + item.Name); return new[] { item }; },
                (item, backup) => {
                    calls.Add("backup " + item.Name);
                    File.Copy(Path.Combine(folder, item.Name + ".xml"), backup.FullName);
                    if (editDuringBackup && item.Name == "B") revision++;
                },
                (_, item) => { calls.Add("restore " + item.Name); return new[] { item }; },
                () => Directory.CreateDirectory(Path.Combine(folder, "recovery")).FullName,
                readState: item => {
                    calls.Add("read " + item.Name);
                    return new TargetState(item.Kind, item.Name, item.GroupPath, new DateTime(item.Name == "B" ? revision : 1));
                });

            var createHash = Run(inventory.Skip(2)).PlanHash;
            revision++;
            Assert.Equal(createHash, Run(inventory.Skip(2)).PlanHash);
            Assert.Empty(calls);
            var preview = Run(inventory);
            Assert.Equal(new[] { "read A", "read B" }, calls);
            revision++;
            Assert.NotEqual(preview.PlanHash, Run(inventory).PlanHash);
            request.ExpectedHash = preview.PlanHash;
            request.ExpectedProject = request.Project;
            request.Order = preview.Items.Select(item => item.RelativePath).ToArray();
            request.DryRun = false;
            request.Confirm = true;
            calls.Clear();
            var staleHash = Assert.Throws<AdapterPreconditionException>(() => Run(inventory));
            Assert.False(staleHash.IsArgument);
            Assert.Equal("target-changed", staleHash.Condition);
            Assert.Equal("expectedPlanHash", staleHash.ParamName);
            Assert.Equal(new[] { "read A", "read B" }, calls);
            revision--;
            calls.Clear();
            editDuringBackup = true;
            var changed = Assert.Throws<AdapterPreconditionException>(() => Run(inventory));
            Assert.False(changed.IsArgument);
            Assert.Equal("target-changed", changed.Condition);
            var recovery = Assert.IsType<string>(changed.Data["recoveryDirectory"]);
            Assert.Equal(Path.Combine(folder, "recovery"), recovery);
            Assert.Equal(new[] { "000.xml", "001.xml" }, Directory.GetFiles(recovery).Select(Path.GetFileName).OrderBy(name => name));
            Assert.Equal(new[] { "read A", "read B", "backup A", "backup B", "read A", "read B" }, calls);
        }

        [Theory]
        [InlineData(false, "b", 8), InlineData(true, "Other", 2)]
        public void Create_collision_after_replacement_backup_refuses_before_first_import(bool program, string name, int number)
        {
            using var fixture = new AdmissionFixture("", program);
            string folder = (string)fixture.Arguments()[program ? "sourceDir" : "dir"]!;
            string xml = File.ReadAllText(Path.Combine(folder, "A.xml"));
            File.WriteAllText(Path.Combine(folder, "B.xml"), xml.Replace(">A<", ">B<").Replace(">1<", ">2<"));
            var request = new PlcBatchImportRequest { Release = "19", Project = "C:/fixture.ap19", Directory = folder,
                Software = "CPU/PLC_1", Program = program, Overwrite = true };
            var inventory = new List<PlcBatchImportObject> { new() { Name = "A", Kind = "FC", Number = 1 } };
            var calls = new List<string>();
            PlcBatchImportResult Run() => PlcBatchImportPolicy.Run(request, inventory.ToArray(), () => { },
                (_, item, dispatch) => { dispatch(); calls.Add("import"); return new[] { item }; },
                (item, output) => {
                    calls.Add("backup " + item.Name);
                    File.WriteAllText(output.FullName, xml);
                    inventory.Add(new PlcBatchImportObject { Kind = "FC", Name = name, Number = number, GroupPath = "OtherGroup" });
                },
                (_, item) => { calls.Add("restore"); return new[] { item }; },
                () => Directory.CreateDirectory(Path.Combine(folder, "recovery")).FullName,
                refreshInventory: () => { calls.Add("inventory"); return inventory; });
            var preview = Run();
            request.ExpectedHash = preview.PlanHash;
            request.Order = preview.Items.Select(item => item.RelativePath).ToArray();
            request.ExpectedProject = request.Project;
            request.DryRun = false;
            request.Confirm = true;
            var error = Assert.Throws<AdapterPreconditionException>(() => Run());
            Assert.Equal("target-changed", error.Condition);
            Assert.Equal("expectedPlanHash", error.ParamName);
            Assert.Equal(Path.Combine(folder, "recovery"), error.Data["recoveryDirectory"]);
            Assert.Equal(new[] { "backup A", "inventory" }, calls);
        }

        [Theory]
        [InlineData(false, "know-how-protected"), InlineData(true, "inconsistent"), InlineData(true, "unknown-consistency")]
        public void Blocked_replacement_preserves_the_preview_without_observing_its_state(bool program, string blocker)
        {
            using var fixture = new AdmissionFixture("", program);
            var request = new PlcBatchImportRequest { Release = "19", Project = "C:/fixture.ap19", Software = "CPU/PLC_1",
                Directory = (string)fixture.Arguments()[program ? "sourceDir" : "dir"]!, Program = program, Overwrite = true };
            PlcBatchImportResult Preview(Func<PlcBatchImportObject, TargetState>? read) => PlcBatchImportPolicy.Run(request,
                new[] { new PlcBatchImportObject { Kind = "FC", Name = "A", Number = 1 } }, () => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(), inspectBlocker: _ => blocker, readState: read);
            var original = Preview(null);
            var guarded = Preview(_ => throw new InvalidOperationException("Blocked target state was read."));
            var row = Assert.Single(guarded.Items);
            Assert.Equal("replace-blocked", row.Status);
            Assert.Equal(blocker, row.Failure);
            Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(guarded));
        }

        // Both host fixtures execute this production policy; every backup/import callback is observed.
        public sealed class AdmissionFixture : IDisposable
        {
            private readonly string folder = Path.GetFullPath(Path.Combine("bin-build/P6-68/apply-admission", Guid.NewGuid().ToString("N")));
            private readonly string scenario;
            private readonly bool program;
            public readonly List<string> Calls = new List<string>();
            private readonly PlcBatchImportObject target = new PlcBatchImportObject { Name = "A", Kind = "FC", Number = 1 };
            public AdmissionFixture(string scenario, bool program)
            {
                this.scenario=scenario;this.program=program; Directory.CreateDirectory(folder);
                File
                    .WriteAllText(Path.Combine(folder,"A.xml"),
                        "<Document><Engineering " +
                        "version=\"V19\"/><SW.Blocks.FC><AttributeList><Name>A</Name><Number>1</Number>" +
                        "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>");
                target.BackupBlocker=scenario.Contains("inconsistent") ? "inconsistent" : scenario.Contains("protected") ? "know-how-protected" : scenario
                    .Contains("unknown-consistency") ? "unknown-consistency" : "";
            }
            private PlcBatchImportRequest Request() => new PlcBatchImportRequest {
                Release="19",Project="C:/fixture.ap19",Software="CPU/PLC_1",Directory=folder,Program=program,Overwrite=true };
            public JsonObject Arguments()
            {
                var preview=PlcBatchImportPolicy
                    .Run(Request(),new[]{target},()=>throw new Exception("Preview recheck"),(_,_)=>throw new Exception("Preview import"));
                var args=new JsonObject {
                    ["softwarePath"]="CPU/PLC_1", [program ? "sourceDir" : "dir"]=folder, [program ? "blockGroupPath" : "groupPath"]="", ["overwrite"]=true,
                    ["dryRun"]=false,["confirm"]=true,["expectedProjectFile"]="C:/fixture.ap19",["expectedPlanHash"]=scenario.Contains("stale")
                        ? new string('0',64) : preview.PlanHash,["importOrder"]=new JsonArray("A.xml") };
                if(scenario=="confirm") args.Remove("confirm");
                if(scenario=="hash") args.Remove("expectedPlanHash");
                if(scenario=="malformed-hash") args["expectedPlanHash"]=new string('z',64);
                if(scenario=="project") args["expectedProjectFile"]="C:/other.ap19";
                if(scenario=="order") args["importOrder"]=new JsonArray("Missing.xml");
                if(scenario=="compile") args["compileAfter"]=true;
                if(scenario=="continue") args["stopOnImportFailure"]=false;
                if(scenario=="technology") args["technologyFolderPath"]="TO";
                return args;
            }
            public PlcBatchImportResult Execute(JsonObject args)
            {
                var r=Request();r.DryRun=(bool?)args["dryRun"] ?? true;r.Confirm=(bool?)args["confirm"] ?? false;
                r.ExpectedHash=(string?)args["expectedPlanHash"] ?? "";r.ExpectedProject=(string?)args["expectedProjectFile"] ?? "";
                r.Order=args["importOrder"]?.Deserialize<string[]>() ?? Array.Empty<string>();
                r.CompileAfter=(bool?)args["compileAfter"] ?? false;r.StopOnImportFailure=(bool?)args["stopOnImportFailure"] ?? true;r.TechnologyGroup=
                    (string?)args["technologyFolderPath"] ?? "";
                IEnumerable<PlcBatchImportObject> Inventory() {
                    if(scenario=="inventory-io") throw new IOException("Inventory cannot be observed.");yield return target; }
                return PlcBatchImportPolicy.Run(r,Inventory(),()=>{ if(scenario=="recheck-io") throw new IOException("Target recheck unavailable."); },
                    (_,item)=>{ Calls.Add("import");return new[]{item}; },
                    (_,_)=>{ Calls.Add("backup");throw new IOException("Recovery export refused for inconsistent object."); },
                    (_,item)=>{ Calls.Add("restore");return new[]{item}; },
                    ()=>{ Calls.Add("directory");return folder; },
                    ()=>{ if(scenario=="precheck-io") throw new IOException("Recovery location unavailable."); });
            }
            public void Dispose() { Directory.Delete(folder,true); }
        }
        [Theory]
        [InlineData(false,"inconsistent-stale")][InlineData(true,"inconsistent-stale")]
        [InlineData(false,"stale")][InlineData(true,"stale")]
        [InlineData(false,"precheck-io")][InlineData(true,"precheck-io")]
        [InlineData(false,"inventory-io")][InlineData(true,"inventory-io")]
        public void Apply_admission_is_typed_before_recovery_or_native_callbacks(bool program,string scenario)
        {
            using var fixture=new AdmissionFixture(scenario,program);
            var refusal=Assert.Throws<AdapterPreconditionException>(()=>fixture.Execute(fixture.Arguments()));
            Assert.False(refusal.IsArgument);
            if (scenario.Contains("stale"))
            {
                Assert.Equal("target-changed", refusal.Condition);
                Assert.Equal("expectedPlanHash", refusal.ParamName);
            }
            Assert.Empty(fixture.Calls);
        }
        [Theory]
        [InlineData(false)][InlineData(true)]
        public void Create_only_first_recheck_failure_is_typed_without_import_or_session_poisoning(bool program)
        {
            using var fixture=new AdmissionFixture("stale",program);
            var args=fixture.Arguments();
            var request=new PlcBatchImportRequest {
                Release="19",Project="C:/fixture.ap19",ExpectedProject="C:/fixture.ap19",Software="CPU/PLC_1",Directory=
                    (string)args[program ? "sourceDir" : "dir"]!,Program=program
            };
            int calls=0;
            var preview=PlcBatchImportPolicy.Run(request,Array.Empty<PlcBatchImportObject>(),()=>{},(_,item)=>new[]{item});
            request.DryRun=false;request.Confirm=true;request.Order=new[]{"A.xml"};request.ExpectedHash=preview.PlanHash;
            var refusal=Assert
                .Throws<AdapterPreconditionException>(()=>PlcBatchImportPolicy
                    .Run(request,Array.Empty<PlcBatchImportObject>(),()=>throw new IOException("Target became unavailable."),(_,item)=>{
                        calls++;return new[]{item};}));
            Assert.False(refusal.IsArgument);Assert.Contains("before any import",refusal.Message);Assert.Equal(0,calls);
        }
        [Theory]
        [InlineData(false)][InlineData(true)]
        public void Only_overwrite_collisions_inspect_properties_and_unknown_consistency_blocks_before_callbacks(bool program)
        {
            string folder = Path.GetFullPath(Path.Combine("bin-build/P6-68/batch-properties", Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(folder);
            try
            {
                File
                    .WriteAllText(Path.Combine(folder, "A.xml"),
                        "<Document><Engineering " +
                        "version=\"V17\"/><SW.Blocks.FC><AttributeList><Name>A</Name><Number>1</Number>" +
                        "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>");
                var target = new PlcBatchImportObject { Name = "A", Kind = "FC", Number = 1 };
                var unrelated = new PlcBatchImportObject { Name = "Unrelated", Kind = "FC", Number = 99 };
                var request = new PlcBatchImportRequest {
                    Release = "17", Project = "C:/fixture.ap17", Software = "CPU/PLC", Directory = folder, Program = program, Overwrite = true };
                var inspected = new List<string>(); int mutations = 0;
                PlcBatchImportResult Run(IEnumerable<PlcBatchImportObject> inventory) => PlcBatchImportPolicy.Run(request, inventory,
                    () => mutations++, (_, item) => { mutations++; return new[] { item }; },
                    (_, _) => mutations++, (_, item) => { mutations++; return new[] { item }; }, () => { mutations++; return folder; }, () => mutations++,
                    item => { inspected.Add(item.Name); throw new IOException("Native property getter refused"); });
                var result = Run(new[] { target, unrelated });
                Assert.Equal(new[] { "A" }, inspected); Assert.Equal("replace-blocked: unknown-consistency", result.Items[0].Action); Assert
                    .Equal(0, mutations);
                request.DryRun = false; request.Confirm = true; request.ExpectedProject = request.Project; request.ExpectedHash = result.PlanHash; request
                    .Order = new[] { "A.xml" };
                Assert.False(Assert.Throws<AdapterPreconditionException>(()=>Run(new[] { target, unrelated })).IsArgument); Assert.Equal(0, mutations);
                request.DryRun = true; request.Overwrite = false; inspected.Clear();
                Assert.Throws<AdapterPreconditionException>(() => Run(new[] { target, unrelated })); Assert.Empty(inspected);
                Assert.Equal("create", Run(new[] { unrelated }).Items[0].Action); Assert.Empty(inspected);
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
