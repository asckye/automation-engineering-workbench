using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;

namespace TiaMcp.Generation.Planning.Tests
{
    // P8-31f: globalLibrary and masterCopy implementations become steps of the real instantiate tools, selected by observed facts only.
    public sealed class LibraryPlacementTests
    {
        private const string Udt = "lib.std|Types/UDT_Status", Fc = "lib.std|Types/FC_Helper", Fb = "lib.std|Blocks/FB_Valve";

        private static PlanningFixture Fixture(string release = "21")
        {
            var fixture = new PlanningFixture(release);
            fixture.AddLibraryTypes();
            fixture.Options.LibraryObservations = new GenerationLibraryObservations {
                OpenLibraries = new Dictionary<string, string> { ["lib.std"] = "Std_V" + release },
                TypeVersions = new Dictionary<string, List<GenerationLibraryTypeVersion>> {
                    [Udt] = new List<GenerationLibraryTypeVersion> { Version("1.0.0", "Committed"), Version("1.1.0", "Committed"), Version("1.2.0", "InWork"),
                        Version("2.0.0", "Committed") },
                    [Fc] = new List<GenerationLibraryTypeVersion> { Version("1.0.0", "Committed") } },
                MasterCopies = new List<string> { Fb } };
            return fixture;
        }

        private static GenerationLibraryTypeVersion Version(string version, string state)
            => new GenerationLibraryTypeVersion { Version = version, State = state };
        private static GenerationPlanStepsItem Step(GenerationPlanningResult result, string name) => result.Plan.Steps.Single(s => s.Expect.Contains == name);
        private static string Argument(GenerationPlanStepsItem step, string name) => step.Arguments[name].ToString();

        private static string Reason(GenerationPlanningResult result, string phase) => result.Plan.Unavailable.Single(u => u.Phase == phase).Reason;
        private static readonly string[] LibraryTools = { "ManagePlcDocuments", "ManageLibraryTypeVersion", "ManageLibraryMasterCopy" };

        [Fact]
        public void Library_types_and_master_copies_plan_the_instantiate_tools_in_dependency_order()
        {
            var result = Fixture().Build();
            Assert.Empty(result.Plan.Unavailable);
            var udt = Step(result, "UDT_Status"); var fc = Step(result, "FC_Helper"); var fb = Step(result, "FB_Valve");
            Assert.Equal("ManagePlcDocuments", udt.Tool);
            Assert.Equal("plcLibraryTypes", udt.Phase);
            Assert.Equal(new[] { "plcTypes", "plcLibraryTypes", "plcLibrary" }, result.Plan.Phases.Skip(4).Take(3));
            Assert.Equal(new Dictionary<string, string> { ["softwarePath"] = "PLC1", ["action"] = "createFromLibraryType", ["objectKind"] = "type",
                ["name"] = "UDT_Status", ["groupPath"] = "", ["libraryName"] = "Std_V21", ["typePath"] = "Types/UDT_Status", ["version"] = "1.1.0",
                ["updatePathsMode"] = "", ["dryRun"] = "False" }, udt.Arguments.ToDictionary(p => p.Key, p => p.Value.ToString()));
            Assert.Null(udt.Review);
            Assert.Equal("ManageLibraryTypeVersion", fc.Tool);
            Assert.Equal(new Dictionary<string, string> { ["typePath"] = "Types/FC_Helper", ["version"] = "1.0.0", ["action"] = "instantiate",
                ["libraryName"] = "Std_V21", ["targetSoftwarePath"] = "PLC1", ["targetGroupPath"] = "", ["updatePathsMode"] = "", ["dryRun"] = "False" },
                fc.Arguments.ToDictionary(p => p.Key, p => p.Value.ToString()));
            Assert.Equal("ManageLibraryMasterCopy", fb.Tool);
            Assert.Equal(new Dictionary<string, string> { ["sourcePath"] = "Blocks/FB_Valve", ["action"] = "instantiate", ["libraryName"] = "Std_V21",
                ["targetKind"] = "block", ["targetSoftwarePath"] = "PLC1", ["targetGroupPath"] = "", ["copyMode"] = "", ["dryRun"] = "False" },
                fb.Arguments.ToDictionary(p => p.Key, p => p.Value.ToString()));
            foreach (var step in new[] { fc, fb })
            {
                Assert.Equal(StepReviewRules.WritePreview, step.Review!.Rule);
                Assert.Equal(new[] { "expectedPlanHash" }, step.Review.LateArguments);
                Assert.True(StepReviewRules.Supports(step));
            }
            var order = result.Plan.Steps.Select(s => s.Id).ToList();
            Assert.True(order.IndexOf(udt.Id) < order.IndexOf(fc.Id) && order.IndexOf(fc.Id) < order.IndexOf(fb.Id));
            Assert.Contains(udt.Id, fc.DependsOn);
            Assert.Contains(fc.Id, fb.DependsOn);
            Assert.Contains(udt.Id, fb.DependsOn);
            Assert.Equal(new[] { ("globalLibrary", Udt), ("globalLibrary", Fc), ("masterCopy", Fb) }.OrderBy(r => r.Item2, StringComparer.Ordinal),
                result.LibraryRequests.Select(r => (r.Kind, r.Library + "|" + r.Path)).OrderBy(r => r.Item2, StringComparer.Ordinal));
            Assert.All(result.LibraryRequests, r => Assert.Equal("libs/Std_V21.al21", r.FileName));
            // Semantic plan validation accepts the new phase and the WritePreview rule on both library tools.
            Assert.Equal(result.Plan.PlanHash, GenerationDocuments.Load<GenerationPlan>(result.CanonicalPlan).PlanHash);
        }

        [Fact]
        public void Observed_exact_version_changes_the_plan_hash_but_not_the_object_fingerprint()
        {
            var first = Fixture().Build();
            var fixture = Fixture();
            fixture.Options.LibraryObservations!.TypeVersions[Udt].Add(Version("1.1.5", "Committed"));
            var second = fixture.Build();
            Assert.Equal("1.1.5", Argument(Step(second, "UDT_Status"), "version"));
            Assert.NotEqual(first.Plan.PlanHash, second.Plan.PlanHash);
            Assert.Equal(first.Plan.Objects.Single(o => o.Path == "UDT_Status").ExpectedFingerprint,
                second.Plan.Objects.Single(o => o.Path == "UDT_Status").ExpectedFingerprint);
        }

        [Theory, InlineData("closed"), InlineData("newer")]
        public void Placed_library_objects_stay_owned_when_the_library_is_closed_or_newer(string change)
        {
            var fixture = Fixture();
            fixture.Machine.Target.Project.ProjectIdentity = "C:/Projects/Fixture/Fixture.ap21";
            fixture.Observed.ProjectIdentity = fixture.Machine.Target.Project.ProjectIdentity;
            var initial = fixture.Build();
            fixture.Observed = PlanningFixture.Copy(initial.Expected);
            fixture.Options.Ownership = initial.Plan.Objects;
            foreach (var item in fixture.Options.Ownership)
            {
                item.State = "owned"; item.Witness = new GenerationWitness { Kind = "content", Tool = "read-fixture" };
                fixture.Options.Witnesses[item.Key] = item.Witness;
            }
            if (change == "closed") fixture.Options.LibraryObservations!.OpenLibraries.Clear();
            else fixture.Options.LibraryObservations!.TypeVersions[Udt].Add(Version("1.9.0", "Committed"));
            var replan = fixture.Build().Plan;
            foreach (var name in new[] { "UDT_Status", "FC_Helper", "FB_Valve" })
            {
                var key = initial.Plan.Objects.Single(o => o.Path == name).Key;
                Assert.Contains(replan.Skipped, s => s.Key == key && s.Reason == "owned-unchanged");
                Assert.DoesNotContain(replan.Conflicts, c => c.Key == key);
            }
            Assert.Empty(replan.Unavailable);
            Assert.DoesNotContain(replan.Steps, s => LibraryTools.Contains(s.Tool));
        }

        [Fact]
        public void Required_types_go_to_the_root_and_may_be_shared_by_blocks_in_different_groups()
        {
            var fixture = Fixture();
            fixture.Documents["library.json"]["types"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"fb.pump","kind":"FB","version":"1.0.0","interface":{},"requires":["udt.status"],
                 "implementations":[{"releases":"*","kind":"masterCopy","library":"lib.std","masterCopyPath":"Blocks/FB_Pump"}]}
                """));
            fixture.Emits.RemoveAt(fixture.Emits.Count - 1);
            fixture.Emits.Add(JsonNode.Parse("""{"kind":"plc.type","type":"lib:fixture.planning/fb.valve@^1","group":"Valves"}"""));
            fixture.Emits.Add(JsonNode.Parse("""{"kind":"plc.type","type":"lib:fixture.planning/fb.pump@^1","group":"Pumps"}"""));
            fixture.Options.LibraryObservations!.MasterCopies.Add("lib.std|Blocks/FB_Pump");
            var result = fixture.Build();
            Assert.Empty(result.Plan.Unavailable);
            Assert.Equal("", Argument(Step(result, "UDT_Status"), "groupPath"));
            Assert.Equal("", Argument(Step(result, "FC_Helper"), "targetGroupPath"));
            Assert.Equal("Valves", Argument(Step(result, "FB_Valve"), "targetGroupPath"));
            Assert.Equal("Pumps", Argument(Step(result, "FB_Pump"), "targetGroupPath"));
            Assert.Contains(Step(result, "UDT_Status").Id, Step(result, "FB_Pump").DependsOn);
            Assert.Contains(Step(result, "UDT_Status").Id, Step(result, "FB_Valve").DependsOn);
        }

        [Fact]
        public void Releases_without_ManagePlcDocuments_refuse_library_UDTs_but_not_SCL_UDTs()
        {
            var fixture = Fixture("17");
            fixture.Documents["library.json"]["types"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"udt.scl","kind":"UDT","version":"1.0.0","interface":{},"implementations":[{"releases":"*","kind":"sclSource","files":["sources/udt.scl"]}]}
                """));
            fixture.Sources["sources/udt.scl"] = "TYPE \"UDT_Scl\"\nVERSION : 1.0\nSTRUCT\n    Ready : Bool;\nEND_STRUCT;\nEND_TYPE\n";
            fixture.Emits.Add(JsonNode.Parse("""{"kind":"plc.type","type":"lib:fixture.planning/udt.scl@^1"}"""));
            var result = fixture.Build();
            Assert.Contains("Release 17 has no ManagePlcDocuments tool.", Reason(result, "plcLibraryTypes"));
            Assert.Contains("is conflicting or unavailable", Reason(result, "plcLibrary"));
            Assert.DoesNotContain(result.Plan.Unavailable, u => u.Phase == "plcTypes");
            Assert.Equal("plcTypes", Step(result, "UDT_Scl").Phase);
            Assert.DoesNotContain(result.Plan.Steps, s => LibraryTools.Contains(s.Tool));
        }

        [Fact]
        public void A_library_that_is_not_open_names_the_open_call_and_the_name_match()
        {
            var fixture = Fixture();
            fixture.Options.LibraryObservations!.OpenLibraries.Clear();
            var result = fixture.Build();
            Assert.Contains("Open library libs/Std_V21.al21 with ManageGlobalLibrary(action=open, openMode=ReadOnly) and replan. Open libraries are " +
                "matched by name: the name must equal Std_V21 (the file name without extension).", Reason(result, "plcLibraryTypes"));
            Assert.DoesNotContain(result.Plan.Steps, s => LibraryTools.Contains(s.Tool));
        }

        [Fact]
        public void Missing_observations_and_versions_outside_the_range_are_unavailable()
        {
            var unobserved = Fixture();
            unobserved.Options.LibraryObservations = null;
            var result = unobserved.Build();
            Assert.Contains("Library libs/Std_V21.al21 was not observed", Reason(result, "plcLibraryTypes"));
            Assert.Equal(3, result.LibraryRequests.Count);

            var outside = Fixture();
            outside.Options.LibraryObservations!.TypeVersions[Udt] = new List<GenerationLibraryTypeVersion> { Version("2.0.0", "Committed"),
                Version("1.5.0", "InWork") };
            Assert.Contains("GetLibraryType found no Committed version of Types/UDT_Status in library Std_V21 within ^1; "
                + "observed: 2.0.0 Committed, 1.5.0 InWork.",
                Reason(outside.Build(), "plcLibraryTypes"));

            var missing = Fixture();
            missing.Options.LibraryObservations!.MasterCopies.Clear();
            Assert.Contains("ManageLibraryMasterCopy(action=read) found no master copy Blocks/FB_Valve in library Std_V21.",
                Reason(missing.Build(), "plcLibrary"));

            Assert.Contains("Library lib.std declares no file for release 19.", Reason(Fixture("19").Build(), "plcLibraryTypes"));
        }

        [Theory]
        [InlineData(new[] { "FB_Valve" }, null)]
        [InlineData(new[] { "FB_Other" }, "contains FB_Other; the plan expects exactly the block FB_Valve.")]
        [InlineData(new[] { "FB_Valve", "DB_Valve" }, "contains FB_Valve, DB_Valve; the plan expects exactly the block FB_Valve.")]
        public void Master_copy_contents_must_be_exactly_the_expected_block(string[] contents, string? reason)
        {
            var fixture = Fixture();
            fixture.Options.LibraryObservations!.MasterCopyContents[Fb] = contents.ToList();
            var result = fixture.Build();
            if (reason == null) { Assert.Empty(result.Plan.Unavailable); return; }
            Assert.Contains("GetLibraryOverview shows master copy Blocks/FB_Valve in library Std_V21 " + reason, Reason(result, "plcLibrary"));
        }

        [Fact]
        public void A_requires_cycle_is_an_entry_reason_not_a_plan_failure()
        {
            var fixture = Fixture();
            var types = fixture.Documents["library.json"]["types"]!.AsArray();
            types.Single(t => (string?)t!["id"] == "fc.helper")!["requires"] = new JsonArray("udt.status", "fb.valve");
            var result = fixture.Build();
            var reason = Reason(result, "plcLibrary");
            Assert.Contains("Library type fc.helper requires a dependency cycle FC_Helper -> FB_Valve -> FC_Helper; a requires cycle cannot be ordered.",
                reason);
            Assert.Contains("Library type fb.valve requires a dependency cycle FB_Valve -> FC_Helper -> FB_Valve; a requires cycle cannot be ordered.", reason);
            Assert.Equal("ManagePlcDocuments", Step(result, "UDT_Status").Tool);
        }

        [Fact]
        public void A_cycle_closed_through_an_SCL_call_is_an_entry_reason_not_a_plan_failure()
        {
            var fixture = Fixture();
            // The SCL FB calls the library FC, and the library FC requires the SCL FB.
            fixture.Sources["sources/motor.scl"] = fixture.Sources["sources/motor.scl"].Replace("    #Run := #Feedback;\n",
                "    #Run := #Feedback;\n    \"FC_Helper\"();\n");
            var types = fixture.Documents["library.json"]["types"]!.AsArray();
            types.Single(t => (string?)t!["id"] == "fc.helper")!["requires"] = new JsonArray("udt.status", "fb.motor");
            var result = fixture.Build();
            Assert.Contains("Library type fc.helper requires a dependency cycle FC_Helper -> FB_Motor -> FC_Helper; a requires cycle cannot be ordered.",
                Reason(result, "plcLibrary"));
            Assert.Equal("ManagePlcDocuments", Step(result, "UDT_Status").Tool);
            Assert.DoesNotContain(result.Plan.Steps, s => s.Expect.Contains is "FC_Helper" or "FB_Motor");
        }

        [Fact]
        public void Plans_without_library_entries_request_no_observations()
        {
            var fixture = new PlanningFixture("21");
            var result = fixture.Build();
            Assert.Empty(result.LibraryRequests);
            Assert.DoesNotContain("plcLibraryTypes", result.Plan.Phases);
        }
    }
}
