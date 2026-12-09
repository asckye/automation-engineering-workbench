using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TiaOpenness.Core.Inspection;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class StudioCoreResidueTests
{
    [Fact]
    public void StudioCoreHasNoBridgeTypes()
    {
        var names = typeof(InspectionEngine).Assembly.GetTypes().Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var retired in new[] { "RpcDispatcher", "BridgeChannel", "BridgeChannelDispatcher", "VciReadOnlyBinding",
            "ITiaSession", "ITiaSessionFactory", "IVciReadOnlySession", "MockTiaSession", "SessionFactoryLoader",
            "UnavailableSessionFactory", "OpennessAssemblyResolver" })
            Assert.DoesNotContain(retired, names);
    }

    [Fact]
    public void Environment_doctor_texts_do_not_mention_the_bridge()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src/Workbench/Core/Environment/OpennessDoctor.cs"));
        var literals = Regex.Matches(source, "\"(?:[^\"\\\\]|\\\\.)*\"").Select(match => match.Value).ToArray();
        Assert.NotEmpty(literals);
        Assert.DoesNotContain(literals, literal => literal.Contains("bridge", StringComparison.OrdinalIgnoreCase));
    }
}
