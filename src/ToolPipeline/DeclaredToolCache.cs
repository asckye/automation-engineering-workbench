using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4;
using TiaMcpServer.ModelContextProtocol;

namespace TiaMcp.FoundationHost;

// Process-level read-only cache of declared tool metadata (ARCH-5C). A declaration depends on its method, tool name, release and
// the host's ambient release key, all part of the key; the rest comes from embedded catalogs. Callers only ever receive copies,
// because catalogs and ported tools rewrite descriptions, annotations and schemas of the descriptor they hold.
internal static class DeclaredToolCache
{
    private static readonly ProcessCache<(string Name, MethodInfo Method, string Release, string AmbientRelease), ToolDescriptor> Declarations =
        new(key => Build(key.Name, key.Method, key.Release, key.AmbientRelease));

    private static readonly ProcessCache<(string Release, string AmbientRelease), IReadOnlyList<ToolDescriptor>> Catalogs =
        new(key => ReleaseCatalogData.Releases[key.Release].Declarations(key.Release)
            .ToDictionary(ReleaseCatalogData.Name, method => Declarations.Get((ReleaseCatalogData.Name(method), method, key.Release,
                key.AmbientRelease)), StringComparer.Ordinal).Values.ToArray());

    // The metadata-only result of DeclaredToolMetadata.Create, as a private copy.
    internal static ToolDescriptor Describe(string name, MethodInfo method, string release)
    {
        string ambient = EngineHostConfiguration.ReleaseKey;
        return Copy(Declarations.Get((name, method, release, ambient)));
    }

    // Every declared descriptor of the release catalog in declaration order, as private copies.
    internal static IReadOnlyList<ToolDescriptor> Catalog(string release)
    {
        string ambient = EngineHostConfiguration.ReleaseKey;
        return Catalogs.Get((release, ambient)).Select(Copy).ToArray();
    }

    // Uncached construction. The ambient release read once for the key is the one the build sees, so a stored entry
    // always matches its key even when another thread changes the host's release key meanwhile.
    internal static ToolDescriptor Build(string name, MethodInfo method, string release, string ambientRelease)
    {
        using var ambient = HardwareContract.UseRelease(ambientRelease);
        DeclaredToolMetadata.Create(name, method, _ => throw new InvalidOperationException("Metadata only."), out var descriptor, release);
        return descriptor;
    }

    internal static ToolDescriptor Copy(ToolDescriptor source)
    {
        var tool = source.Tool;
        var annotations = tool.Annotations;
        var copy = new Tool { Name = tool.Name, Title = tool.Title, Description = tool.Description,
            InputSchema = tool.InputSchema, OutputSchema = tool.OutputSchema,
            Annotations = annotations == null ? null : new ToolAnnotations { Title = annotations.Title, ReadOnlyHint = annotations.ReadOnlyHint,
                DestructiveHint = annotations.DestructiveHint, IdempotentHint = annotations.IdempotentHint, OpenWorldHint = annotations.OpenWorldHint },
            Meta = tool.Meta?.DeepClone().AsObject() };
        return new ToolDescriptor(source.Name, source.RawDescription, copy, source.Classification, source.Signature, source.Parameters,
            source.DryRun, source.CandidateFamily, source.Execution) {
                ImplementationRequired = source.ImplementationRequired.ToArray(), ImplementationSchema = source.ImplementationSchema };
    }
}
