using System.Text.Json.Nodes;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against a real synthetic Git history: rename maps apply only when an approval-only maintainer
// commit inside merge-base..HEAD introduced them and the history proves the rename.
[Trait("Category", "StaticChecks")]
public sealed class CheckRenameHistoryTests
{
    private const string Ledger = CheckChangeApprovals.RelativePath;

    private sealed class History : IDisposable
    {
        private readonly StaticTree tree = new();

        internal History()
        {
            Git("init", "--quiet", "--initial-branch=master");
            Write(Ledger, """{"format":2,"tasks":[]}""" + "\n");
        }

        internal string Root => tree.Root;

        internal string Git(params string[] args)
        {
            var result = ReviewChangeSet.Git("git",
                ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "core.autocrlf=false", .. args], Root);
            ProcessRunner.RequireSuccess(result, "Rename history fixture");
            return result.StandardOutput.Trim();
        }

        internal void Write(string path, string text) => tree.Write(path, text);

        internal void Delete(string path) => File.Delete(Path.Combine(Root, path));

        internal string Commit(string subject, params string[] paths)
        {
            Git(["add", "--all", "--", .. paths.Length == 0 ? ["."] : paths]);
            Git("commit", "--quiet", "-m", subject);
            return Git("rev-parse", "HEAD");
        }

        internal string Approve(string renames)
        {
            var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, Ledger)))!.AsObject();
            document["tasks"]!.AsArray().Add(new JsonObject
            {
                ["task"] = "RENAME-1", ["maintainerDate"] = "2026-12-11", ["reason"] = "RENAME-1.md: approved rename",
                ["items"] = new JsonArray(), ["renames"] = JsonNode.Parse(renames)
            });
            Write(Ledger, document.ToJsonString() + "\n");
            return Commit("Record maintainer approval for RENAME-1", Ledger);
        }

        internal JsonNode? Output { get; private set; }

        internal string[] Findings(string basis, params string[] extra)
        {
            string output = Path.Combine(Root, ".git", "check-loosening.json");
            CheckLoosening.Run(Root, Options.Parse(["-Base", basis, "-Output", output, .. extra], Program.BooleanOptions));
            Output = JsonNode.Parse(File.ReadAllText(output));
            return Output!["findings"]!.AsArray()
                .Select(row => row!["kind"]!.GetValue<string>() + " " + row["identifier"]!.GetValue<string>().Split(':')[0]).Order().ToArray();
        }

        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, ".git"), "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            tree.Dispose();
        }
    }

    private const string ReplyTests = """
        using Xunit;
        public sealed class ReplyTests
        {
            [Fact] public void Typed() { Assert.IsType<EngineReply>(EngineReply.Make()); }
            [Fact] public void OldName() { Assert.NotNull(typeof(EngineReply)); }
        }
        """;

    private static string RenameReply(History history)
    {
        history.Write("src/EngineReply.cs", "public sealed class EngineReply { public static EngineReply Make() => new(); }\n");
        history.Write("tests/ReplyTests.cs", ReplyTests);
        string basis = history.Commit("Base");
        history.Delete("src/EngineReply.cs");
        history.Write("src/HostWorkerReply.cs", "public sealed class HostWorkerReply { public static HostWorkerReply Make() => new(); }\n");
        history.Write("tests/ReplyTests.cs", ReplyTests.Replace("EngineReply", "HostWorkerReply", StringComparison.Ordinal)
            .Replace("OldName", "NewName", StringComparison.Ordinal));
        history.Commit("Rename EngineReply");
        return basis;
    }

    [Fact]
    public void An_approved_verified_type_rename_matches_the_renamed_assertion_and_the_renamed_test()
    {
        using var history = new History();
        string basis = RenameReply(history);
        Assert.Equal(["assertion-removed ReplyTests/Typed( )", "test-removed ReplyTests/OldName( )"], history.Findings(basis));
        history.Approve("""[{"from":"EngineReply","to":"HostWorkerReply"}]""");
        Assert.Empty(history.Findings(basis));
        var match = Assert.Single(history.Output!["renameMatches"]!.AsArray())!;
        Assert.Equal(("RENAME-1", 2), (match["task"]!.GetValue<string>(), match["matched"]!.GetValue<int>()));
        Assert.Equal("HostWorkerReply", match["renames"]![0]!["to"]!.GetValue<string>());
    }

    [Fact]
    public void Renames_are_refused_while_cs_files_differ_from_head()
    {
        using var history = new History();
        string basis = RenameReply(history);
        history.Approve("""[{"from":"EngineReply","to":"HostWorkerReply"}]""");
        history.Write("src/Scratch.cs", "public static class Scratch { }\n");
        Assert.Equal(["assertion-removed ReplyTests/Typed( )", "test-removed ReplyTests/OldName( )"], history.Findings(basis));
        Assert.Empty(history.Output!["renameMatches"]!.AsArray());
        history.Delete("src/Scratch.cs");
        Assert.Empty(history.Findings(basis));
    }

    [Fact]
    public void A_swap_to_a_name_that_already_existed_at_the_merge_base_is_rejected()
    {
        using var history = new History();
        const string test = """
            using Xunit;
            public sealed class ModeTests
            {
                [Fact] public void Default() { Assert.Equal(Mode.Strict, Modes.Current()); }
            }
            """;
        history.Write("src/Mode.cs", "public enum Mode { Strict, Lenient }\npublic static class Modes { public static Mode Current() => default; }\n");
        history.Write("tests/ModeTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("src/Mode.cs", "public enum Mode { Lenient }\npublic static class Modes { public static Mode Current() => default; }\n");
        history.Write("tests/ModeTests.cs", test.Replace("Mode.Strict", "Mode.Lenient", StringComparison.Ordinal));
        history.Commit("Drop the strict mode");
        history.Approve("""[{"from":"Strict","to":"Lenient"}]""");
        Assert.Equal(["assertion-removed ModeTests/Default( )"], history.Findings(basis));
    }

    [Fact]
    public void A_path_swap_into_a_folder_that_already_existed_at_the_merge_base_is_rejected()
    {
        using var history = new History();
        const string test = """
            using Xunit;
            public sealed class RulesTests
            {
                [Fact] public void Present() { Assert.True(System.IO.File.Exists("src/Strict/Rules.cs")); }
            }
            """;
        history.Write("src/Strict/Rules.cs", "public static class StrictRules { public const int Limit = 1; }\n");
        history.Write("src/Strict/Extra.cs", "public static class Extra { public const string Text = \"shared extra file\"; }\n");
        history.Write("src/Lenient/Rules.cs", "public static class LenientRules { public const int Limit = 1000; }\n");
        history.Write("tests/RulesTests.cs", test);
        string basis = history.Commit("Base");
        history.Git("rm", "--quiet", "src/Strict/Rules.cs");
        history.Git("mv", "src/Strict/Extra.cs", "src/Lenient/Extra.cs");
        history.Write("tests/RulesTests.cs", test.Replace("src/Strict/", "src/Lenient/", StringComparison.Ordinal));
        history.Commit("Drop the strict rules");
        history.Approve("""[{"from":"src/Strict","to":"src/Lenient"}]""");
        Assert.Equal(["assertion-removed RulesTests/Present( )"], history.Findings(basis));
    }

    [Fact]
    public void A_rename_of_a_member_invoked_on_an_assertion_receiver_is_rejected()
    {
        using var history = new History();
        const string helper = "public static class Assert { public static void Near(double a, double b) { } }\n";
        const string test = "public sealed class RangeTests { [Xunit.Fact] public void Close() { Assert.Near(1.0, Value.Read()); } }\n";
        history.Write("tests/Assert.cs", helper);
        history.Write("tests/RangeTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("tests/Assert.cs", helper.Replace("Near", "Within", StringComparison.Ordinal));
        history.Write("tests/RangeTests.cs", test.Replace("Near", "Within", StringComparison.Ordinal));
        history.Commit("Loosen the helper");
        history.Approve("""[{"from":"Near","to":"Within"}]""");
        Assert.Equal(["assertion-removed RangeTests/Close( )"], history.Findings(basis));
    }

    [Fact]
    public void Several_names_mapped_onto_one_target_are_rejected()
    {
        using var history = new History();
        const string test = """
            using Xunit;
            public sealed class ModeTests
            {
                [Fact] public void First() { Assert.Equal(Mode.Strict, Modes.First()); }
                [Fact] public void Second() { Assert.Equal(Mode.Lenient, Modes.Second()); }
            }
            """;
        const string modes = "public static class Modes { public static Mode First() => default; public static Mode Second() => default; }\n";
        history.Write("src/Mode.cs", "public enum Mode { Strict, Lenient }\n" + modes);
        history.Write("tests/ModeTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("src/Mode.cs", "public enum Mode { Any }\n" + modes);
        history.Write("tests/ModeTests.cs", test.Replace("Mode.Strict", "Mode.Any", StringComparison.Ordinal)
            .Replace("Mode.Lenient", "Mode.Any", StringComparison.Ordinal));
        history.Commit("Merge the modes");
        history.Approve("""[{"from":"Mode.Strict","to":"Mode.Any"},{"from":"Lenient","to":"Any"}]""");
        Assert.Equal(["assertion-removed ModeTests/First( )", "assertion-removed ModeTests/Second( )"], history.Findings(basis));
    }

    [Fact]
    public void A_member_called_on_an_assertion_receiver_across_two_lines_is_rejected()
    {
        using var history = new History();
        const string helper = "public static class Assert { public static void Near(double a, double b) { } }\n";
        const string test = "public sealed class RangeTests { [Xunit.Fact] public void Close() { Assert\n        .Near(1.0, Value.Read()); } }\n";
        history.Write("tests/Assert.cs", helper);
        history.Write("tests/RangeTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("tests/Assert.cs", helper.Replace("Near", "Within", StringComparison.Ordinal));
        history.Write("tests/RangeTests.cs", test.Replace("Near", "Within", StringComparison.Ordinal));
        history.Commit("Loosen the helper");
        history.Approve("""[{"from":"Near","to":"Within"}]""");
        Assert.Equal(["assertion-removed RangeTests/Close( )"], history.Findings(basis));
    }

    [Fact]
    public void An_old_name_still_present_at_head_through_unicode_escapes_is_rejected()
    {
        using var history = new History();
        const string test = """
            using Xunit;
            public sealed class LevelTests
            {
                [Fact] public void Default() { Assert.Equal(Level.Strict, Levels.Current()); }
            }
            """;
        const string levels = "public static class Levels { public static Level Current() => default; }\n";
        history.Write("src/Level.cs", "public enum Level { Strict }\n" + levels);
        history.Write("tests/LevelTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("src/Level.cs", "public enum Level { \\u0053trict, Relaxed }\n" + levels);
        history.Write("tests/LevelTests.cs", test.Replace("Level.Strict", "Level.Relaxed", StringComparison.Ordinal));
        history.Commit("Relax the default");
        history.Approve("""[{"from":"Strict","to":"Relaxed"}]""");
        Assert.Equal(["assertion-removed LevelTests/Default( )"], history.Findings(basis));
    }

    [Theory]
    [InlineData("--skip-worktree")]
    [InlineData("--assume-unchanged")]
    public void Renames_are_refused_while_a_cs_file_is_hidden_from_git_status(string flag)
    {
        using var history = new History();
        string basis = RenameReply(history);
        history.Approve("""[{"from":"EngineReply","to":"HostWorkerReply"}]""");
        history.Git("update-index", flag, "src/HostWorkerReply.cs");
        Assert.Equal(["assertion-removed ReplyTests/Typed( )", "test-removed ReplyTests/OldName( )"], history.Findings(basis));
        history.Git("update-index", flag.Replace("--", "--no-", StringComparison.Ordinal), "src/HostWorkerReply.cs");
        Assert.Empty(history.Findings(basis));
    }

    [Fact]
    public void A_second_recording_on_an_uncommitted_draft_keeps_only_renames_supplied_again()
    {
        using var history = new History();
        string basis = RenameReply(history);
        string ledger = Path.Combine(history.Root, Ledger);
        int Record(params string[] extra) => CheckLoosening.Run(history.Root, Options.Parse(["-Base", basis, "-RecordApprovals",
            "-Task", "RENAME-3", "-Reason", "RENAME-3.md", "-MaintainerDate", "2026-12-11", .. extra], Program.BooleanOptions));
        const string renames = """[{"from":"EngineReply","to":"HostWorkerReply"}]""";
        Assert.Equal(0, Record("-Renames", renames));
        Assert.Equal(0, Record("-Renames", renames));
        var task = Assert.Single(JsonNode.Parse(File.ReadAllText(ledger))!["tasks"]!.AsArray())!;
        Assert.Single(task["renames"]!.AsArray());
        Assert.Empty(task["items"]!.AsArray());
        Assert.Equal(0, Record());
        task = Assert.Single(JsonNode.Parse(File.ReadAllText(ledger))!["tasks"]!.AsArray())!;
        Assert.Null(task["renames"]);
        Assert.Equal(2, task["items"]!.AsArray().Count);
    }

    [Fact]
    public void A_renamed_source_path_in_a_string_literal_matches_with_a_path_entry_backed_by_a_git_rename()
    {
        using var history = new History();
        const string source = "public static class Thing { public const int Value = 1; }\n";
        const string test = """
            using Xunit;
            public sealed class LayoutTests
            {
                [Fact] public void SourceExists() { Assert.True(System.IO.File.Exists("src/Old/Thing.cs")); }
            }
            """;
        history.Write("src/Old/Thing.cs", source);
        history.Write("tests/LayoutTests.cs", test);
        string basis = history.Commit("Base");
        history.Git("mv", "src/Old", "src/New");
        history.Write("tests/LayoutTests.cs", test.Replace("src/Old/", "src/New/", StringComparison.Ordinal));
        history.Commit("Move Thing");
        Assert.Equal(["assertion-removed LayoutTests/SourceExists( )"], history.Findings(basis));
        history.Approve("""[{"from":"src/Old","to":"src/New"}]""");
        Assert.Empty(history.Findings(basis));
    }

    [Fact]
    public void A_value_swap_between_two_names_that_both_exist_at_head_is_rejected_and_the_finding_stays()
    {
        using var history = new History();
        const string test = """
            using Xunit;
            public sealed class ModeTests
            {
                [Fact] public void Default() { Assert.Equal(Mode.Enabled, Modes.Current()); }
            }
            """;
        history.Write("src/Mode.cs", "public enum Mode { Enabled, Disabled }\npublic static class Modes { public static Mode Current() => Mode.Enabled; }\n");
        history.Write("tests/ModeTests.cs", test);
        string basis = history.Commit("Base");
        history.Write("tests/ModeTests.cs", test.Replace("Mode.Enabled", "Mode.Disabled", StringComparison.Ordinal));
        history.Commit("Loosen the default");
        history.Approve("""[{"from":"Enabled","to":"Disabled"}]""");
        Assert.Equal(["assertion-removed ModeTests/Default( )"], history.Findings(basis));
    }

    [Fact]
    public void A_rename_map_recorded_at_or_before_the_merge_base_is_not_applied()
    {
        using var history = new History();
        history.Write("src/EngineReply.cs", "public sealed class EngineReply { public static EngineReply Make() => new(); }\n");
        history.Write("tests/ReplyTests.cs", ReplyTests);
        history.Commit("Base");
        string basis = history.Approve("""[{"from":"EngineReply","to":"HostWorkerReply"}]""");
        history.Delete("src/EngineReply.cs");
        history.Write("src/HostWorkerReply.cs", "public sealed class HostWorkerReply { public static HostWorkerReply Make() => new(); }\n");
        history.Write("tests/ReplyTests.cs", ReplyTests.Replace("EngineReply", "HostWorkerReply", StringComparison.Ordinal));
        history.Commit("Rename EngineReply");
        Assert.Equal(["assertion-removed ReplyTests/OldName( )", "assertion-removed ReplyTests/Typed( )"], history.Findings(basis));
    }

    [Fact]
    public void Recording_with_renames_writes_them_to_the_task_and_records_only_the_findings_they_leave()
    {
        using var history = new History();
        string basis = RenameReply(history);
        string draft = Path.Combine(history.Root, ".git", "approval-draft.json");
        Assert.Equal(0, CheckLoosening.Run(history.Root, Options.Parse(["-Base", basis, "-RecordApprovals", "-Task", "RENAME-2",
            "-Reason", "RENAME-2.md", "-MaintainerDate", "2026-12-11", "-ApprovalOutput", draft,
            "-Renames", """[{"from":"EngineReply","to":"HostWorkerReply"}]"""], Program.BooleanOptions)));
        var task = Assert.Single(JsonNode.Parse(File.ReadAllText(draft))!["tasks"]!.AsArray())!;
        Assert.Equal("RENAME-2", task["task"]!.GetValue<string>());
        Assert.Empty(task["items"]!.AsArray());
        var rename = Assert.Single(task["renames"]!.AsArray())!;
        Assert.Equal(("EngineReply", "HostWorkerReply"), (rename["from"]!.GetValue<string>(), rename["to"]!.GetValue<string>()));
    }

    [Fact]
    public void Record_keeps_existing_rename_lists_including_records_that_hold_only_renames()
    {
        using var tree = new StaticTree();
        tree.Write(Ledger, """
            {"format":2,"tasks":[
              {"task":"A","maintainerDate":"2026-12-01","reason":"A.md","items":[{"path":"tests/A.cs","kind":"test-removed","identifier":"a"}],
               "renames":[{"from":"OldA","to":"NewA"}]},
              {"task":"B","maintainerDate":"2026-12-02","reason":"B.md","items":[],"renames":[{"from":"src/Old","to":"src/New"}]}
            ]}
            """);
        CheckChangeApprovals.Record(tree.Root, "C", "2026-12-03", "C.md", [new("tests/C.cs", "test-removed", "c", "removed")], null);
        var tasks = JsonNode.Parse(File.ReadAllText(Path.Combine(tree.Root, Ledger)))!["tasks"]!.AsArray();
        Assert.Equal(["A", "B", "C"], tasks.Select(task => task!["task"]!.GetValue<string>()));
        Assert.Equal("NewA", tasks[0]!["renames"]![0]!["to"]!.GetValue<string>());
        Assert.Equal("src/New", tasks[1]!["renames"]![0]!["to"]!.GetValue<string>());
        Assert.Null(tasks[2]!["renames"]);
        Assert.Equal(2, CheckChangeApprovals.Load(tree.Root).Length);
    }
}
