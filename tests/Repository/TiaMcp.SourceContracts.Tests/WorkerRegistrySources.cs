using TiaMcp.BuildCommon;
using TiaMcp.Tests.Shared;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// The worker dispatcher binds every operation through the registry rows: no facade type is special-cased at invocation.
public sealed class WorkerRegistrySources
{
    [Fact]
    public void Dispatcher_invokes_registry_instances_without_facade_special_cases()
    {
        string source = SourceFamily.Read(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src/Openness/PlcWorker/FoundationWorkerDispatcher.cs"));
        Assert.DoesNotContain("typeof(ProjectTextProbeWorker)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DeclaringType ==", source, StringComparison.Ordinal);
        Assert.Contains("WorkerOperations.FacadesFor(releaseKey)", source, StringComparison.Ordinal);
        Assert.Contains("method.Invoke(provider(), call)", source, StringComparison.Ordinal);
    }
}
