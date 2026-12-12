using TiaMcp.Tests.Shared;
using TiaMcp.FoundationHost;
using Xunit;
using Xunit.Sdk;

[XunitTestCaseDiscoverer("TiaMcp.Tests.Shared.CheckTheoryDiscoverer", "TiaMcp.ToolPipeline.Tests")]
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
            string previous = HostConfiguration.ReleaseKey;
            var session = HostConfiguration.CurrentOrNull;
            var worker = session?.Worker;
            var results = new List<(bool Ok, string Name)>();
            // --domain-shape sets HostConfiguration.Worker (a new session context) and configures that context's tool bridge with an
            // empty catalog; the finally puts the previous session back, and with it the previous worker and bridge, and the release key.
            var scope = HostConfiguration.Enter(session!);
            try
            {
                HostConfiguration.ReleaseKey = release;
                DomainShapeProgram.Checks([mode, .. arguments], (ok, name) => results.Add((ok, name)));
            }
            finally
            {
                HostConfiguration.ReleaseKey = previous;
                scope.Dispose();
            }
            check(ReferenceEquals(HostConfiguration.CurrentOrNull, session) && HostConfiguration.ReleaseKey == previous,
                mode + " restores the previous engine session, tool bridge and release key");
            check(ReferenceEquals(HostConfiguration.CurrentOrNull?.Worker, worker), mode + " restores the previous host worker");
            if (exactCount is int count) check(results.Count == count, "Moved host domain receipt has the exact reviewed result count");
            else check(results.Count != 0, "Host check receipt is not empty for " + mode);
            foreach (var (ok, name) in results) check(ok, name);
        });
}
