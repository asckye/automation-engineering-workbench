using System.Text.Json.Nodes;

namespace TiaMcp.ReleaseTool;

// Sensitive partitions retain serial order. GUI input runs before the layout lanes.
internal static class PlainShards
{
    internal static IReadOnlyList<PipelineResult> RunLanes(string output, int parallelism,
        IReadOnlyList<(string Name, Func<PipelineResult> Run)> ordinary,
        IReadOnlyList<(string Name, Func<PipelineResult> Run)> sensitiveZero,
        IReadOnlyList<(string Name, Func<PipelineResult> Run)> sensitiveOne, bool sensitiveFirst = false)
    {
        var lanes = new[] { (Jobs: ordinary, Limit: parallelism), (Jobs: sensitiveZero, Limit: 1), (Jobs: sensitiveOne, Limit: 1) };
        IReadOnlyList<PipelineResult> RunLane(int index) => lanes[index].Jobs.Count == 0
            ? Array.Empty<PipelineResult>()
            : ParallelPipeline.Run(lanes[index].Jobs, Path.Combine(output, "lane-" + index), lanes[index].Limit, continueOnFailure: true);
        if (sensitiveFirst)
        {
            var sensitive = RunLane(1).Concat(RunLane(2)).ToArray();
            return RunLane(0).Concat(sensitive).ToArray();
        }
        return Task.WhenAll(Enumerable.Range(0, lanes.Length).Select(index => Task.Run(() => RunLane(index))))
            .GetAwaiter().GetResult().SelectMany(rows => rows).ToArray();
    }

    // One prepared shard plan: ordinary (layout) jobs and the sensitive jobs of each partition. Finish merges every shard.
    internal sealed record Shards(string Name, JsonObject Suite, string Directory, string History, string Output, int Parallelism,
        (string Name, Func<PipelineResult> Run)[] Ordinary, (string Name, Func<PipelineResult> Run)[] SensitiveZero,
        (string Name, Func<PipelineResult> Run)[] SensitiveOne)
    {
        internal int Count => Ordinary.Length + SensitiveZero.Length + SensitiveOne.Length;
    }

    internal static CommandResult Run(string root, Options options, JsonObject catalog, SuiteProcess? process = null)
    {
        var failures = new List<string>();
        var messages = new List<string>();
        foreach (var name in options.All("Suite").Distinct(StringComparer.Ordinal))
        {
            var shards = Plan(root, options, catalog, name, process);
            // Retain the input lane's serial order; each GUI process receives its own desktop.
            var rows = RunLanes(shards.Directory, shards.Parallelism, shards.Ordinary, shards.SensitiveZero, shards.SensitiveOne,
                sensitiveFirst: name == "workbench-gui");
            var finished = Finish(shards, rows);
            if (finished.StandardOutput.Length != 0) messages.Add(finished.StandardOutput);
            if (finished.ExitCode != 0) failures.Add(finished.StandardError);
        }
        return new(failures.Count == 0 ? 0 : 1, string.Join("\n", messages), string.Join("\n", failures));
    }

    internal static Shards Plan(string root, Options options, JsonObject catalog, string name, SuiteProcess? process = null)
    {
        var output = Path.GetFullPath(options.Get("ResultsDirectory", Path.Combine(root, "bin-build/merge-check/foundation")));
        int parallelism = FastSuites.Positive(options, "MaxParallelism", Math.Max(1, Environment.ProcessorCount - 4));
        var suite = catalog[name]!.AsObject();
        var unit = SuiteBuild.Suite(suite);
        var directory = Path.Combine(output, name);
        var history = Path.GetFullPath(options.Get("TimingHistory", Path.Combine(root, "bin-build/check-timings")));
        var api = PublicApiRoot(name, suite, options);
        var shards = suite["minimumPassed"]!.GetValue<int>() >= 100 ? FastSuites.Positive(options, "Shards", 8) : 1;
        bool studioGui = name == "workbench-gui";
        bool reserve = TimeSensitiveTests.ReserveShard(unit.Project) && (!studioGui || shards > 1);
        var plan = SuiteCosts.Prepare(name, directory, history, null, shards,
            reserve, reserve ? TimeSensitiveTests.ReservedShardCount(unit.Project) : 1,
            fixedShards: studioGui ? shards : null);
        int sensitiveCount = plan.SensitivePartitions?.Length ?? 0;
        int ordinaryCount = plan.Costs.Length - sensitiveCount;
        var jobs = Enumerable.Range(0, plan.Costs.Length).Select(index =>
            (Name: name + "-shard-" + index, Run: (Func<PipelineResult>)(() =>
            {
                var result = FastSuites.RunShard(root, name, suite, Path.Combine(directory, "shard-" + index),
                    options.Get("Dotnet", "dotnet"), api, unit, index, plan.Costs.Length,
                    plan: plan.Path, reserveSensitive: reserve, process: process, sensitiveShards: sensitiveCount);
                return new(name + "-shard-" + index, result.ExitCode, result.StandardOutput, result.StandardError);
            }))).ToArray();
        return new(name, suite, directory, history, output, studioGui ? Math.Max(1, parallelism - 1) : parallelism,
            jobs.Take(ordinaryCount).ToArray(),
            jobs.Skip(ordinaryCount).Where((_, i) => plan.SensitivePartitions![i] == 0).ToArray(),
            jobs.Skip(ordinaryCount).Where((_, i) => plan.SensitivePartitions![i] != 0).ToArray());
    }

    // Records the shard costs and merges every shard TRX into the registered minimumPassed/maximumSkipped gate.
    internal static CommandResult Finish(Shards shards, IEnumerable<PipelineResult> rows)
    {
        var failures = rows.Where(row => row.ExitCode != 0).Select(row => row.Name + ": " + row.StandardError).ToList();
        var messages = new List<string>();
        SuiteCosts.Record(shards.Name, shards.Directory, shards.History, shards.Count);
        try
        {
            var merged = SuiteSharding.Merge(shards.Name, shards.Suite, Enumerable.Range(0, shards.Count)
                .Select(index => Path.Combine(shards.Directory, "shard-" + index, shards.Name + ".trx")).ToArray(), shards.Output);
            messages.Add(merged.StandardOutput);
            if (merged.ExitCode != 0) failures.Add(merged.StandardError);
        }
        catch (ReleaseException ex) { failures.Add(ex.Message); }
        return new(failures.Count == 0 ? 0 : 1, string.Join("\n", messages), string.Join("\n", failures));
    }

    internal static string? PublicApiRoot(string name, JsonObject suite, Options options) =>
        name == "foundation-api" || suite["publicApiRoot"]?.GetValue<bool>() == true
            ? options.Get("PublicApiRoot") ?? Environment.GetEnvironmentVariable("TIA_MCP_TEST_PUBLIC_API_ROOT") : null;
}
