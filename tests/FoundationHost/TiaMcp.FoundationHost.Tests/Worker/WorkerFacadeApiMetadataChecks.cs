using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcp.PlcWorker;
using TiaMcp.Versioning;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// Metadata checks over the built workers (src/PlcWorker/bin/<key>/Release/net48, bytes only, no load) for every facade type that
// the worker registry binds in a release. Like ApiMetadataChecks they need the built workers, so they run in the foundation-api suite.
// - worker-operation-signatures: per release, sorted operation -> return type and parameters (name, type, default) of the bound
//   method (the "<name>Scoped" overload where the module selects it), without the declaring type. Parameter binding is by name, so
//   moving an operation to another facade must leave this golden unchanged. Capture with TIA_MCP_UPDATE_GOLDEN=1.
// - Facade isolation: no field, base type or method signature of a registered facade names an optional Siemens product namespace,
//   so reflecting or creating the facade at start-up never loads an optional assembly before admission.
// - HostObserve "reflection" reports probe = true: the facade that serves plc-online.ExecuteOnline has that method.
public sealed class WorkerFacadeApiMetadataChecks
{
    private static readonly Regex OptionalNamespace = new(
        "(^|[^A-Za-z0-9_.])Siemens\\.Engineering\\.(Sivarc|Startdrive|DCC|Safety|SafetyValidation|TeamcenterGateway|CFC|TestSuite)($|[^A-Za-z0-9_])",
        RegexOptions.CultureInvariant);

    public static IEnumerable<object[]> Releases() => TiaVersionCatalog.Runnable.Select(release => new object[] { release.Key });

    [Theory, MemberData(nameof(Releases))]
    public void Worker_operation_signatures_match_the_golden(string release)
    {
        using var binaries = new Binaries(release);
        var lines = new List<string>();
        foreach (var row in WorkerOperations.FacadesFor(release))
        {
            var (reader, type) = binaries.Facade(row.Facade);
            var methods = type.GetMethods().Select(reader.GetMethodDefinition)
                .Where(m => (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public && (m.Attributes & MethodAttributes.Static) == 0)
                .ToArray();
            foreach (string name in row.Names)
            {
                var bound = methods.Where(m => reader.GetString(m.Name) == name + "Scoped").ToArray();
                if (!WorkerOperations.ScopedOperations.Contains(name) || bound.Length == 0)
                    bound = methods.Where(m => reader.GetString(m.Name) == name).ToArray();
                var method = Assert.Single(bound);
                var signature = method.DecodeSignature(new FamilyReplyApiMetadataChecks.TypeNames(), null);
                var parameters = method.GetParameters().Select(reader.GetParameter).Where(p => p.SequenceNumber > 0)
                    .OrderBy(p => p.SequenceNumber).ToArray();
                Assert.Equal(signature.ParameterTypes.Length, parameters.Length);
                lines.Add((row.Prefix.Length == 0 ? name : row.Prefix + "." + name) + " -> " + signature.ReturnType + " ("
                    + string.Join(", ", parameters.Select((p, i) => reader.GetString(p.Name) + ": " + signature.ParameterTypes[i] + Default(reader, p)))
                    + ")");
            }
        }
        lines.Sort(StringComparer.Ordinal);
        string actual = string.Join("\n", lines) + "\n";
        string golden = Path.Combine(Root, "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Fixtures/WorkerOperationSignatures", release + ".txt");
        if (Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.WriteAllText(golden, actual, new UTF8Encoding(false));
            Assert.Fail($"Captured {golden}. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
        Assert.True(File.Exists(golden), "Missing worker-operation-signatures golden: " + golden);
        Assert.Equal(File.ReadAllText(golden).Replace("\r\n", "\n", StringComparison.Ordinal), actual);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Registered_facades_reference_no_optional_product_namespace(string release)
    {
        using var binaries = new Binaries(release);
        var types = new FamilyReplyApiMetadataChecks.TypeNames();
        var found = new List<string>();
        foreach (string facade in WorkerOperations.FacadesFor(release).Select(row => row.Facade).Distinct(StringComparer.Ordinal))
        {
            var (reader, type) = binaries.Facade(facade);
            void Inspect(string member, string typeName)
            {
                if (OptionalNamespace.IsMatch(typeName)) found.Add(facade + " " + member + ": " + typeName);
            }
            if (!type.BaseType.IsNil) Inspect("base type", Name(reader, type.BaseType, types));
            foreach (var field in type.GetFields().Select(reader.GetFieldDefinition))
                Inspect("field " + reader.GetString(field.Name), field.DecodeSignature(types, null));
            foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
            {
                var signature = method.DecodeSignature(types, null);
                foreach (string part in signature.ParameterTypes.Prepend(signature.ReturnType))
                    Inspect("method " + reader.GetString(method.Name), part);
            }
        }
        Assert.True(found.Count == 0, release + " registered facades name optional product types:\n" + string.Join("\n", found));
        Assert.True(OptionalNamespace.IsMatch("System.Func<Siemens.Engineering.Safety.SafetyAdministration>"));
        Assert.False(OptionalNamespace.IsMatch("Siemens.Engineering.SafetyAdministrationX.Item"));
    }

    [Theory, MemberData(nameof(Releases))]
    public void HostObserve_reflection_probe_finds_ExecuteOnline_on_its_registered_facade(string release)
    {
        using var binaries = new Binaries(release);
        var (reader, type) = binaries.Facade(WorkerOperations.FacadeOf("plc-online", "ExecuteOnline"));
        Assert.Contains(type.GetMethods().Select(reader.GetMethodDefinition), method => reader.GetString(method.Name) == "ExecuteOnline"
            && (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public);
    }

    private static string Root => TiaMcp.Engine.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);

    private static string Name(MetadataReader reader, EntityHandle handle, FamilyReplyApiMetadataChecks.TypeNames types) => handle.Kind switch
    {
        HandleKind.TypeDefinition => types.GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => types.GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
        _ => types.GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)handle, 0)
    };

    private static string Default(MetadataReader reader, Parameter parameter)
    {
        if ((parameter.Attributes & ParameterAttributes.HasDefault) == 0)
            return (parameter.Attributes & ParameterAttributes.Optional) != 0 ? " = <optional>" : "";
        var constant = reader.GetConstant(parameter.GetDefaultValue());
        var value = reader.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode);
        return " = " + (value is null ? "null" : value is string text ? JsonSerializer.Serialize(text)
            : value is bool flag ? (flag ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    // The adapter, the worker executable and the PLCSIM Advanced module of one release; a facade type lives in exactly one of them.
    private sealed class Binaries : IDisposable
    {
        private readonly List<(PEReader Pe, MetadataReader Reader)> files = new();

        internal Binaries(string release)
        {
            string folder = Path.Combine(Root, "src/PlcWorker/bin", release, "Release/net48");
            foreach (string file in new[] { "TiaMcp.Adapter." + release + ".dll", "TiaMcp.PlcWorker." + release + ".exe", "TiaMcp.PlcSimAdvanced.dll" })
            {
                string path = Path.Combine(folder, file);
                Assert.True(File.Exists(path), "Build the PlcWorker projects first: " + path);
                var pe = new PEReader(File.ReadAllBytes(path).ToImmutableArray());
                files.Add((pe, pe.GetMetadataReader()));
            }
        }

        internal (MetadataReader Reader, TypeDefinition Type) Facade(string fullName)
        {
            var matches = files.SelectMany(file => file.Reader.TypeDefinitions.Select(file.Reader.GetTypeDefinition)
                .Where(t => t.GetDeclaringType().IsNil && file.Reader.GetString(t.Namespace) + "." + file.Reader.GetString(t.Name) == fullName)
                .Select(t => (file.Reader, t))).ToArray();
            Assert.True(matches.Length == 1, "Expected one compiled facade type " + fullName + ", found " + matches.Length);
            return matches[0];
        }

        public void Dispose()
        {
            foreach (var file in files) file.Pe.Dispose();
        }
    }
}
