using System.Text.Json.Nodes;
using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: moved-test weakening behind a file deletion, test data files, MSBuild and
// analyzer settings, approvals from before the merge base and changed renamed declarations.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningPartBTests
{
    private static void Has(Finding[] findings, string path, string kind, string identifierStart) =>
        Assert.Contains(findings, row => row.Path == path && row.Kind == kind && row.Identifier.StartsWith(identifierStart, StringComparison.Ordinal));

    [Fact]
    public void A_weakened_assertion_in_a_test_split_out_of_a_deleted_file_is_still_found()
    {
        using var repository = new Repository();
        const string bodies = """
                [Fact]
                public void First_limit_holds() { Assert.InRange(Measure("first", 10), 0, 100); Assert.True(Ready("first channel")); }

                [Fact]
                public void Second_limit_holds() { Assert.InRange(Measure("second", 20), 0, 200); Assert.True(Ready("second channel")); }
            """;
        repository.Write("tests/Limits/A.cs", "using Xunit;\n\nnamespace Demo.Tests;\n\npublic sealed class LimitTests\n{\n" + bodies +
            "\n    private static int Measure(string name, int value) => value;\n    private static bool Ready(string name) => true;\n}\n");
        string basis = repository.Commit("Base");
        repository.Delete("tests/Limits/A.cs");
        string first = bodies[..bodies.IndexOf("    [Fact]\n    public void Second", StringComparison.Ordinal)];
        string second = bodies[bodies.IndexOf("    [Fact]\n    public void Second", StringComparison.Ordinal)..];
        repository.Write("tests/Limits/B.cs", "using Xunit;\n\nnamespace Demo.Tests;\n\npublic sealed partial class LimitTests\n{\n" +
            first.Replace("Assert.True(Ready(\"first channel\")); ", "", StringComparison.Ordinal) + "}\n");
        repository.Write("tests/Limits/C.cs", "using Xunit;\n\nnamespace Demo.Tests;\n\npublic sealed partial class LimitTests\n{\n" + second +
            "\n    private static int Measure(string name, int value) => value;\n    private static bool Ready(string name) => true;\n}\n");
        var findings = repository.Findings(basis);
        Has(findings, "tests/Limits/A.cs", "check-file-deleted", "file:");
        Has(findings, "tests/Limits/A.cs", "assertion-removed", "Demo.Tests.LimitTests/First_limit_holds( ):");
    }

    [Fact]
    public void Edited_or_deleted_test_data_files_are_found_and_new_or_line_ending_only_changes_are_not()
    {
        using var repository = new Repository();
        repository.Write("tests/Fixtures/LadRung/expected.json", "{\n  \"rungs\": 3\n}\n");
        repository.Write("tests/Fixtures/CausalTraceParity/trace.txt", "step 1\nstep 2\n");
        repository.Write("tests/Fixtures/LadRung/stable.xml", "<rung>\n  <contact />\n</rung>\n");
        string basis = repository.Commit("Base");
        repository.Write("tests/Fixtures/LadRung/expected.json", "{\n  \"rungs\": 2\n}\n");
        repository.Delete("tests/Fixtures/CausalTraceParity/trace.txt");
        repository.Write("tests/Fixtures/LadRung/stable.xml", "<rung>\r\n  <contact />\r\n</rung>\r\n");
        repository.Write("tests/Fixtures/LadRung/added.scl", "FUNCTION_BLOCK Added\nEND_FUNCTION_BLOCK\n");
        var findings = repository.Findings(basis).Where(row => row.Kind == "fixture-changed").ToArray();
        Assert.Equal(["tests/Fixtures/CausalTraceParity/trace.txt", "tests/Fixtures/LadRung/expected.json"],
            findings.Select(row => row.Path).Order(StringComparer.Ordinal));
        Assert.EndsWith("->deleted", findings[0].Path.EndsWith(".txt", StringComparison.Ordinal) ? findings[0].Identifier : findings[1].Identifier);
    }

    private const string Registry = """
        {
          "tools": { "project": "tests/Tools/Tools.Tests.csproj", "minimumPassed": 1, "maximumSkipped": 0, "arguments": [] }
        }
        """;

    [Fact]
    public void A_condition_added_around_test_compile_items_is_an_exclusion()
    {
        using var repository = new Repository();
        const string project = "tests/Tools/Tools.Tests.csproj";
        repository.Write("tests/test-suites.json", Registry);
        repository.Write(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <Compile Include="../Shared/Guard*.cs" />
              </ItemGroup>
            </Project>
            """);
        string basis = repository.Commit("Base");
        repository.Edit(project, "  <ItemGroup>", "  <ItemGroup Condition=\"'$(OS)' == 'Unix'\">");
        Has(repository.Findings(basis), project, "test-excluded", "condition:");
    }

    [Fact]
    public void A_compile_remove_in_an_imported_props_file_is_an_exclusion_even_without_test_in_its_value()
    {
        using var repository = new Repository();
        const string props = "eng/msbuild/Shared.props";
        repository.Write("tests/test-suites.json", Registry);
        repository.Write("tests/Tools/Tools.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="../../eng/msbuild/Shared.props" />
            </Project>
            """);
        repository.Write(props, "<Project>\n  <PropertyGroup>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n");
        string basis = repository.Commit("Base");
        repository.Edit(props, "  </PropertyGroup>\n", "  </PropertyGroup>\n  <ItemGroup>\n    <Compile Remove=\"**/*Guard*.cs\" />\n  </ItemGroup>\n");
        Has(repository.Findings(basis), props, "test-excluded", "");
    }

    [Theory]
    [InlineData(".editorconfig", "[*.cs]\ndotnet_diagnostic.CA2000.severity = error\n", "[*.cs]\ndotnet_diagnostic.CA2000.severity = none\n",
        ".editorconfig:[*.cs]dotnet_diagnostic.ca2000.severity:error->none")]
    [InlineData("src/Directory.Build.props", "<Project><PropertyGroup><NoWarn>CS1591</NoWarn></PropertyGroup></Project>\n",
        "<Project><PropertyGroup><NoWarn>CS1591;xUnit1004</NoWarn></PropertyGroup></Project>\n",
        "src/Directory.Build.props:NoWarn/xUnit1004:absent->present")]
    [InlineData("src/Directory.Build.props", "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>\n",
        "<Project><PropertyGroup><TreatWarningsAsErrors>false</TreatWarningsAsErrors></PropertyGroup></Project>\n",
        "src/Directory.Build.props:TreatWarningsAsErrors:true->false")]
    public void Lowered_analyzer_settings_are_found(string path, string before, string after, string identifier)
    {
        using var repository = new Repository();
        repository.Write(path, before);
        string basis = repository.Commit("Base");
        repository.Write(path, after);
        Assert.Contains(new Finding(path, "analyzer-loosened", identifier), repository.Findings(basis));
    }

    [Fact]
    public void A_raised_analyzer_severity_is_not_found()
    {
        using var repository = new Repository();
        repository.Write(".editorconfig", "[*.cs]\ndotnet_diagnostic.CA2000.severity = warning\n");
        string basis = repository.Commit("Base");
        repository.Write(".editorconfig", "[*.cs]\ndotnet_diagnostic.CA2000.severity = error\n");
        Assert.DoesNotContain(repository.Findings(basis), row => row.Kind == "analyzer-loosened");
    }

    private const string Skipped = """
        using Xunit;

        namespace Demo.Tests;

        public sealed class GuardTests
        {
            [Fact]
            public void Guard_holds() { Assert.True(Guard()); }

            private static bool Guard() => true;
        }
        """;

    private static void Approve(Repository repository, string path, string kind, string identifier)
    {
        string ledger = Path.Combine(repository.Root, CheckChangeApprovals.RelativePath);
        var document = JsonNode.Parse(File.ReadAllText(ledger))!.AsObject();
        document["tasks"]!.AsArray().Add(new JsonObject
        {
            ["task"] = "OLD-1", ["maintainerDate"] = "2026-12-01", ["reason"] = "OLD-1.md: approved skip",
            ["items"] = new JsonArray(new JsonObject { ["path"] = path, ["kind"] = kind, ["identifier"] = identifier })
        });
        File.WriteAllText(ledger, document.ToJsonString() + "\n");
        repository.Git("add", "--", CheckChangeApprovals.RelativePath);
        repository.Git("commit", "--quiet", "-m", "Record maintainer approval for OLD-1");
    }

    private static string SkipIdentifier(Repository repository, string basis)
    {
        const string path = "tests/GuardTests.cs";
        repository.Edit(path, "    [Fact]\n", "    [Fact(Skip = \"slow\")]\n");
        var finding = Assert.Single(repository.Findings(basis), row => row.Kind == "test-skipped");
        return finding.Identifier;
    }

    [Fact]
    public void An_approval_recorded_before_the_merge_base_does_not_cover_a_recreated_finding()
    {
        using var repository = new Repository();
        const string path = "tests/GuardTests.cs";
        repository.Write(path, Skipped);
        string first = repository.Commit("Base");
        string identifier = SkipIdentifier(repository, first);
        repository.Commit("Skip the guard test");
        Approve(repository, path, "test-skipped", identifier);
        repository.Edit(path, "    [Fact(Skip = \"slow\")]\n", "    [Fact]\n");
        string basis = repository.Commit("Restore the guard test");
        repository.Edit(path, "    [Fact]\n", "    [Fact(Skip = \"slow\")]\n");
        string output = Path.Combine(repository.Root, ".git", "check-loosening.json");
        Assert.Equal(1, CheckLoosening.Run(repository.Root, Options.Parse(["-Base", basis, "-Output", output], Program.BooleanOptions)));
        Assert.Equal(identifier, Assert.Single(JsonNode.Parse(File.ReadAllText(output))!["unapproved"]!.AsArray())!["identifier"]!.GetValue<string>());
    }

    [Fact]
    public void An_approval_recorded_after_the_merge_base_covers_the_finding()
    {
        using var repository = new Repository();
        const string path = "tests/GuardTests.cs";
        repository.Write(path, Skipped);
        string basis = repository.Commit("Base");
        string identifier = SkipIdentifier(repository, basis);
        repository.Commit("Skip the guard test");
        Approve(repository, path, "test-skipped", identifier);
        string output = Path.Combine(repository.Root, ".git", "check-loosening.json");
        Assert.Equal(0, CheckLoosening.Run(repository.Root, Options.Parse(["-Base", basis, "-Output", output], Program.BooleanOptions)));
    }

    private static string RenameShape(Repository repository, string after)
    {
        repository.Write("src/Limits.cs", "public static class Limits\n{\n    public const double StrictTolerance = 1e-6;\n}\n");
        repository.Write("tests/LimitTests.cs", """
            using Xunit;

            public sealed class LimitTests
            {
                [Fact]
                public void Difference_is_within_tolerance() { Assert.True(Difference() < Limits.StrictTolerance); }

                private static double Difference() => 0;
            }
            """);
        string basis = repository.Commit("Base");
        repository.Write("src/Limits.cs", "public static class Limits\n{\n    " + after + "\n}\n");
        repository.Edit("tests/LimitTests.cs", "Limits.StrictTolerance", "Limits.Tolerance");
        repository.Commit("Rename the tolerance");
        string ledger = Path.Combine(repository.Root, CheckChangeApprovals.RelativePath);
        var document = JsonNode.Parse(File.ReadAllText(ledger))!.AsObject();
        document["tasks"]!.AsArray().Add(new JsonObject
        {
            ["task"] = "RENAME-9", ["maintainerDate"] = "2026-12-11", ["reason"] = "RENAME-9.md: approved rename",
            ["items"] = new JsonArray(), ["renames"] = JsonNode.Parse("""[{"from":"StrictTolerance","to":"Tolerance"}]""")
        });
        File.WriteAllText(ledger, document.ToJsonString() + "\n");
        repository.Git("add", "--", CheckChangeApprovals.RelativePath);
        repository.Git("commit", "--quiet", "-m", "Record maintainer approval for RENAME-9");
        return basis;
    }

    [Fact]
    public void An_approved_rename_that_also_changed_the_declaration_is_found()
    {
        using var repository = new Repository();
        string basis = RenameShape(repository, "public const double Tolerance = 1e3;");
        var finding = Assert.Single(repository.Findings(basis));
        Assert.Equal(("src/Limits.cs", "rename-declaration-changed"), (finding.Path, finding.Kind));
        Assert.StartsWith("StrictTolerance->Tolerance:", finding.Identifier);
    }

    [Fact]
    public void A_pure_approved_rename_is_not_found()
    {
        using var repository = new Repository();
        string basis = RenameShape(repository, "public const double Tolerance = 1e-6;");
        Assert.Empty(repository.Findings(basis));
    }
}
