using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed partial class MergeCheckTests
{
    [Theory]
    [InlineData("counts", false)]
    [InlineData("platform", false)]
    [InlineData("counts-and-filter", true)]
    [InlineData("added-entry", true)]
    [InlineData("invalid-base", true)]
    public void CountOnlyRegistryChangeKeepsThePlanNarrow(string change, bool wide)
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        Directory.CreateDirectory(Path.Combine(tree.Root, "eng"));
        tree.Write("src/one.cs", "class One { }");
        const string project = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        foreach (var name in new[] { "a", "b", "c", "release", "source" }) tree.Write("tests/" + name + ".csproj", project);
        var before = new JsonObject
        {
            ["fixture-a"] = Suite("tests/a.csproj"), ["fixture-b"] = Suite("tests/b.csproj"), ["fixture-c"] = Suite("tests/c.csproj"),
            ["release-tool"] = Suite("tests/release.csproj"), ["source-contracts"] = Suite("tests/source.csproj")
        };
        before["fixture-b"]!["platforms"] = new JsonObject
        {
            ["windows"] = new JsonObject { ["minimumPassed"] = 1, ["maximumSkipped"] = 0, ["reason"] = "Fixture override." }
        };
        var after = before.DeepClone().AsObject();
        if (change is "counts" or "counts-and-filter" or "invalid-base") after["fixture-b"]!["minimumPassed"] = 5;
        if (change == "platform")
        {
            after["fixture-b"]!["platforms"]!["windows"]!["minimumPassed"] = 4;
            after["fixture-b"]!["platforms"]!["windows"]!["maximumSkipped"] = 1;
        }
        if (change == "counts-and-filter") after["fixture-b"]!["arguments"] = new JsonArray("--filter", "FullyQualifiedName~B");
        if (change == "added-entry") after["fixture-d"] = Suite("tests/c.csproj");
        tree.Write("tests/test-suites.json", after.ToJsonString());
        int evaluations = 0;
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray();
            if (!args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                throw new InvalidOperationException("Dry run must not launch " + string.Join(' ', args));
            Interlocked.Increment(ref evaluations);
            return new(0, new JsonObject
            {
                ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("a.csproj", StringComparison.Ordinal)
                    ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, "src/one.cs") }) : new JsonArray() },
                ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
            }.ToJsonString(), "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args[0] == "show" ? (args[1] == "abc:tests/test-suites.json" ? change == "invalid-base" ? "{" : before.ToJsonString() : "")
            : args[0] == "diff" && args[^1] == "HEAD" ? "tests/test-suites.json\0src/one.cs\0"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git") : "", "");
        using var captured = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(captured);
            Assert.Equal(0, MergeCheck.Run(tree.Root, Options.Parse(["-DryRun", "-PublicApiRoot=" + sdk, "-Python=" + python],
                Program.BooleanOptions), Process, Git));
        }
        finally { Console.SetOut(previous); }
        var suites = captured.ToString().Split('\n').Where(line => line.StartsWith("SUITE ", StringComparison.Ordinal))
            .ToDictionary(line => line[6..line.IndexOf(':')], line => line[(line.IndexOf(':') + 2)..].TrimEnd('\r'), StringComparer.Ordinal);
        Assert.Equal(wide, captured.ToString().Contains("Affected build and test plan (wide:", StringComparison.Ordinal));
        if (wide)
        {
            Assert.Equal(0, evaluations);
            Assert.Contains("fixture-c", suites.Keys);
            Assert.Contains("tests/test-suites.json", suites["fixture-a"]);
            return;
        }
        Assert.True(evaluations > 0);
        Assert.Equal(new[] { "fixture-a", "fixture-b", "release-tool", "source-contracts" }, suites.Keys.Order(StringComparer.Ordinal));
        // The other changed path is mapped by its closure, not by the registry change.
        Assert.Equal("src/one.cs", suites["fixture-a"]);
        Assert.Equal("tests/test-suites.json count (fixture-b)", suites["fixture-b"]);
        Assert.Equal("tests/test-suites.json", suites["release-tool"]);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("check-repository")]
    [InlineData("wrap-long-lines")]
    [InlineData("build")]
    public void StaticChecksRunBesideTheBuildAndAFailureStopsBeforeTheSuites(string failure)
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("source.cs", "public class Source {}\n");
        tree.Write("tests/test-suites.json", new JsonObject
        {
            ["fixture"] = Suite("tests/one.csproj"), ["source-contracts"] = Suite("tests/two.csproj")
        }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        tree.Write("tests/two.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        using var overlap = new Barrier(2);
        var calls = new ConcurrentQueue<string[]>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, new JsonObject
                {
                    ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("one.csproj", StringComparison.Ordinal)
                        ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, "source.cs") }) : new JsonArray() },
                    ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
                }.ToJsonString(), "");
            bool build = args[0] == "msbuild" && args.Contains("-t:Build");
            // The build and check-repository each wait for the other: neither can finish unless both run at once.
            if (build || args.Contains("check-repository")) Assert.True(overlap.SignalAndWait(TimeSpan.FromSeconds(60)));
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                WriteTrx(Path.Combine(directory, args.Single(arg => arg.StartsWith("trx;LogFileName=", StringComparison.Ordinal))[16..]), ["Fixture"]);
            }
            bool failed = failure == "build" ? build : args.Length > 1 && args[1] == failure;
            return new(failed ? 1 : 0, "", failed ? "fixture failure" : "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args[0] == "rev-parse" ? "revision"
            : args[0] == "diff" && args[^1] == "HEAD" ? "source.cs\0" : "", "");
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-PublicApiRoot", sdk, "-Python", python], new HashSet<string>()), Process, Git,
            (_, _) => 0);
        var snapshot = calls.ToArray();
        var run = JsonNode.Parse(File.ReadAllLines(Path.Combine(tree.Root, MergeCheckRuns.RelativePath)).Last())!;
        if (failure == "none")
        {
            Assert.True(result == 0, run["failed"]!.ToJsonString());
            Assert.Equal(2, snapshot.Count(args => args[0] == "test"));
            Assert.Contains(snapshot, args => args.Contains("check-tools-list"));
            Assert.Empty(run["failed"]!.AsArray());
            return;
        }
        Assert.Equal(1, result);
        Assert.DoesNotContain(snapshot, args => args[0] == "test");
        Assert.DoesNotContain(snapshot, args => args.Contains("check-tools-list") || args.Contains("check-tia-features"));
        Assert.Equal(1, (int)run["exit"]!);
        Assert.Equal(new[] { failure }, run["failed"]!.AsArray().Select(name => (string)name!));
        Assert.True(File.Exists(Path.Combine(tree.Root, "bin-build/merge-check", failure + ".log")));
    }

    [Fact]
    public void CountOnlyDetectionComparesEveryValueExceptTheCounts()
    {
        var registry = new JsonObject
        {
            ["one"] = Suite("tests/one.csproj"), ["two"] = Suite("tests/two.csproj")
        };
        registry["two"]!["platforms"] = new JsonObject
        {
            ["linux"] = new JsonObject { ["minimumPassed"] = 1, ["maximumSkipped"] = 0, ["reason"] = "Fixture override." }
        };
        string Text(Action<JsonObject> edit)
        {
            var copy = registry.DeepClone().AsObject();
            edit(copy);
            return copy.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        var before = registry.ToJsonString();
        Assert.Empty(MergeCheck.CountOnlySuites(before, Text(_ => { }))!);
        Assert.Equal(new[] { "two" }, MergeCheck.CountOnlySuites(before, Text(copy => copy["two"]!["platforms"]!["linux"]!["maximumSkipped"] = 2)));
        Assert.Equal(new[] { "one", "two" }, MergeCheck.CountOnlySuites(before, Text(copy =>
        {
            copy["one"]!["maximumSkipped"] = 1; copy["two"]!["minimumPassed"] = 9;
        })));
        Assert.Null(MergeCheck.CountOnlySuites(before, Text(copy => copy["two"]!["platforms"]!["linux"]!["reason"] = "Other.")));
        Assert.Null(MergeCheck.CountOnlySuites(before, Text(copy => copy.Remove("one"))));
        Assert.Null(MergeCheck.CountOnlySuites(before, Text(copy => copy["one"]!.AsObject().Remove("maximumSkipped"))));
        Assert.Null(MergeCheck.CountOnlySuites(before, Text(copy => copy["one"]!["timeoutSeconds"] = 5)));
        Assert.Null(MergeCheck.CountOnlySuites(before, new JsonObject { ["two"] = registry["two"]!.DeepClone(), ["one"] = registry["one"]!.DeepClone() }
            .ToJsonString()));
        Assert.Null(MergeCheck.CountOnlySuites(before, "{\"one\":"));
        Assert.Null(MergeCheck.CountOnlySuites("[]", "[]"));
    }

    [Theory]
    [InlineData("workbench-control", "workbench-gui")]
    [InlineData("foundation", "foundation-api")]
    public void CountOnlyChangeOnADerivedSubsetRunsItThroughItsSuperset(string subset, string superset)
    {
        var catalog = Catalog();
        var plan = MergeCheck.Select([MergeCheck.SuiteRegistry], false, catalog, new Dictionary<string, HashSet<string>>(), (_, _) => false,
            [], "dotnet", "python", "sdk", "output", registryCounts: [subset]);
        Assert.False(plan.Wide);
        var reason = MergeCheck.SuiteRegistry + " count (" + subset + ")";
        Assert.Contains(reason, plan.Suites[superset]);
        Assert.Contains(reason, plan.Suites[subset]);
        Assert.Equal(superset, plan.Derived[subset]);
        Assert.DoesNotContain("offline", plan.Suites.Keys);
    }

    [Fact]
    public void BuildStageExceptionWaitsForTheCappedEarlyChecksAndRecordsTheRun()
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("source.cs", "public class Source {}\n");
        const string project = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        tree.Write("tests/plc.csproj", project);
        tree.Write("tests/two.csproj", project);
        // A variant without -p:EngineRelease makes the merge traversal throw while it is being written.
        tree.Write("tests/test-suites.json", new JsonObject
        {
            ["plc-exchange-worker-v20"] = Suite("tests/plc.csproj", "-p:TiaReleaseKey=20"), ["source-contracts"] = Suite("tests/two.csproj")
        }.ToJsonString());
        int active = 0, peak = 0, finished = 0;
        static bool Early(string[] args) => args.Length > 1 && MergeCheck.BuildFree(new(args[1], "dotnet", args));
        var calls = new ConcurrentQueue<string[]>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, new JsonObject
                {
                    ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("plc.csproj", StringComparison.Ordinal)
                        ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, "source.cs") }) : new JsonArray() },
                    ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
                }.ToJsonString(), "");
            if (Early(args))
            {
                int now = Interlocked.Increment(ref active);
                int seen;
                while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
                Thread.Sleep(200);
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref finished);
            }
            return new(0, "", "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args[0] == "rev-parse" ? "revision"
            : args[0] == "diff" && args[^1] == "HEAD" ? "source.cs\0" : "", "");
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-PublicApiRoot", sdk, "-Python", python, "-MaxParallelism", "16"],
            new HashSet<string>()), Process, Git, (_, _) => 0);
        Assert.Equal(1, result);
        var snapshot = calls.ToArray();
        int early = snapshot.Count(Early);
        Assert.True(early > 4);
        Assert.Equal(early, Volatile.Read(ref finished));
        Assert.InRange(Volatile.Read(ref peak), 1, 4);
        Assert.DoesNotContain(snapshot, args => args[0] == "test");
        var run = JsonNode.Parse(File.ReadAllLines(Path.Combine(tree.Root, MergeCheckRuns.RelativePath)).Last())!;
        Assert.Equal(new[] { "build-stage" }, run["failed"]!.AsArray().Select(name => (string)name!));
        Assert.True(run["jobs"]!.AsObject().ContainsKey("check-repository"));
        Assert.Contains("VariantProject", File.ReadAllText(Path.Combine(tree.Root, "bin-build/merge-check/build-stage.log")), StringComparison.Ordinal);
    }
}
