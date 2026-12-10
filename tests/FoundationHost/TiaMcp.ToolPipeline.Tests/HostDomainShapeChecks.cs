using TiaMcp.Engine.Tests.Shared;
using TiaMcp.FoundationHost;
using Xunit;
using Xunit.Sdk;

[XunitTestCaseDiscoverer("TiaMcp.Engine.Tests.Shared.CheckTheoryDiscoverer", "TiaMcp.ToolPipeline.Tests")]
public sealed class CheckTheoryAttribute : TheoryAttribute { }

[CollectionDefinition(nameof(HostDomainShapeChecks), DisableParallelization = true)]
public sealed class HostDomainShapeChecksCollection { }

// The host domain shape modes the net48 engine harness starts as a child process (DomainShapeProgram), run in-process:
// one counted row per check. The modes set the process-global release key, so this class runs alone and restores it.
[Collection(nameof(HostDomainShapeChecks))]
public sealed class HostDomainShapeChecks
{
    private static readonly string[] Releases = ["20", "21"];

    [CheckTheory]
    [MemberData(nameof(DomainShapeRows), DisableDiscoveryEnumeration = true)]
    public void DomainShape(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(RuntimeChannelShapeRows), DisableDiscoveryEnumeration = true)]
    public void RuntimeChannelShape(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(RuntimeAssemblyShapeRows), DisableDiscoveryEnumeration = true)]
    public void RuntimeAssemblyShape(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(RuntimeChannelApiShapeRows), DisableDiscoveryEnumeration = true)]
    public void RuntimeChannelApiShape(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(HardwareContractRows), DisableDiscoveryEnumeration = true)]
    public void HardwareContracts(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(EngineeringShapeRows), DisableDiscoveryEnumeration = true)]
    public void EngineeringShape(CheckRow row) => row.Verify();

    // The harness runs the release-independent modes in a fresh helper process, whose release key is the default 21.
    public static IEnumerable<object[]> DomainShapeRows() => Rows("--domain-shape", "21", [], 50);

    public static IEnumerable<object[]> RuntimeChannelShapeRows() => Rows("--runtime-channel-shape", "21", [], 16);

    public static IEnumerable<object[]> RuntimeAssemblyShapeRows() => Rows("--runtime-assembly-shape", "21", [], null);

    public static IEnumerable<object[]> RuntimeChannelApiShapeRows() => Rows("--runtime-channel-api-shape", "21", [], null);

    public static IEnumerable<object[]> HardwareContractRows() => Releases.SelectMany(key => Rows("--hardware-contracts", key, [key], null));

    public static IEnumerable<object[]> EngineeringShapeRows() => Releases.SelectMany(key => Rows("--engineering-shape", key, [key], null));

    // exactCount keeps the harness's "exact reviewed result count" row for the moved host domain receipts (50 and 16).
    private static IEnumerable<object[]> Rows(string mode, string release, string[] arguments, int? exactCount) =>
        CheckSuite.Run("host domain " + mode + " V" + release, check =>
        {
            string previous = EngineHostConfiguration.ReleaseKey;
            var session = EngineHostConfiguration.CurrentOrNull;
            var results = new List<(bool Ok, string Name)>();
            // --domain-shape replaces the engine session and its tool bridge (ConfigureToolBridge with an empty catalog);
            // the scope puts the previous session, and with it the previous bridge configuration, back afterwards.
            using (EngineHostConfiguration.Enter(session!))
            {
                try
                {
                    EngineHostConfiguration.ReleaseKey = release;
                    DomainShapeProgram.Checks([mode, .. arguments], (ok, name) => results.Add((ok, name)));
                }
                finally { EngineHostConfiguration.ReleaseKey = previous; }
            }
            check(ReferenceEquals(EngineHostConfiguration.CurrentOrNull, session) && EngineHostConfiguration.ReleaseKey == previous,
                mode + " restores the previous engine session, tool bridge and release key");
            if (exactCount is int count) check(results.Count == count, "Moved host domain receipt has the exact reviewed result count");
            else check(results.Count != 0, "Host check receipt is not empty for " + mode);
            foreach (var (ok, name) in results) check(ok, name);
        });
}
