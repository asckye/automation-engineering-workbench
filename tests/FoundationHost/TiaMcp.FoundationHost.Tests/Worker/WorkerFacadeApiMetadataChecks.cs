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
// - Facade isolation: no field, base type or method signature of a registered facade names an optional Siemens product namespace
//   or a type defined in an optional product assembly, so reflecting or creating the facade at start-up never loads an optional assembly before admission.
// - HostObserve "reflection" reports probe = true: the facade that serves plc-online.ExecuteOnline has that method.
public sealed class WorkerFacadeApiMetadataChecks
{
    private static readonly Regex OptionalNamespace = new(
        "(^|[^A-Za-z0-9_.])Siemens\\.Engineering\\.(Sivarc|Startdrive|DCC|Safety|SafetyValidation|TeamcenterGateway|CFC|TestSuite)($|[^A-Za-z0-9_])",
        RegexOptions.CultureInvariant);

    // The optional product assemblies the namespace rule names. A type counts as optional when its reference resolves to one of them,
    // whatever its namespace: SiVArc types live in Siemens.Engineering.SiVArc and Startdrive/DCC types in
    // Siemens.Engineering.MC.Drives, which the namespace rule alone misses.
    private static readonly HashSet<string> OptionalAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Siemens.Engineering.Sivarc", "Siemens.Engineering.Startdrive", "Siemens.Engineering.DCC", "Siemens.Engineering.Safety",
        "Siemens.Engineering.SafetyValidation", "Siemens.Engineering.TeamcenterGateway", "Siemens.Engineering.CFC", "Siemens.Engineering.TestSuite"
    };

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
        var found = new List<string>();
        foreach (string facade in WorkerOperations.FacadesFor(release).Select(row => row.Facade).Distinct(StringComparer.Ordinal))
        {
            var (reader, type) = binaries.Facade(facade);
            found.AddRange(OptionalReferences(reader, type, facade));
        }
        Assert.True(found.Count == 0, release + " registered facades name optional product types:\n" + string.Join("\n", found));
        Assert.True(OptionalNamespace.IsMatch("System.Func<Siemens.Engineering.Safety.SafetyAdministration>"));
        Assert.False(OptionalNamespace.IsMatch("Siemens.Engineering.SafetyAdministrationX.Item"));
    }

    // The assembly rule catches what the namespace rule misses: the V21 SiVArc and Startdrive adapters (never registered facades)
    // name Siemens.Engineering.SiVArc and Siemens.Engineering.MC.Drives types, which the optional assemblies define.
    [Theory]
    [InlineData("TiaMcp.Adapters.Native.Optional.SivarcAdapter", "Siemens.Engineering.Sivarc", "Siemens.Engineering.SiVArc.")]
    [InlineData("TiaMcp.Adapters.Native.Optional.StartdriveAdapter", "Siemens.Engineering.Startdrive", "Siemens.Engineering.MC.Drives.")]
    public void Optional_isolation_reports_optional_assembly_types_outside_the_namespace_rule(string adapter, string assembly, string ns)
    {
        using var binaries = new Binaries("21");
        var (reader, type) = binaries.Facade(adapter);
        var reported = OptionalReferences(reader, type, adapter).Where(line => line.Contains("[" + assembly + "]" + ns, StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(reported);
        Assert.Contains(reported, line => !OptionalNamespace.IsMatch(line.Replace("[" + assembly + "]", "", StringComparison.Ordinal)));
    }

    // Base type, fields (static included) and method signatures (property accessors included) of one type. A member is reported
    // when its type name matches the namespace rule or names a type that an optional product assembly defines (union of both).
    private static List<string> OptionalReferences(MetadataReader reader, TypeDefinition type, string label)
    {
        var names = new FamilyReplyApiMetadataChecks.TypeNames();
        var scoped = new AssemblyScopedNames();
        var found = new List<string>();
        void Inspect(string member, string typeName, string scopedName)
        {
            bool optionalAssembly = Regex.Matches(scopedName, @"\[([^\]]+)\]").Any(match => OptionalAssemblies.Contains(match.Groups[1].Value));
            if (OptionalNamespace.IsMatch(typeName) || optionalAssembly) found.Add(label + " " + member + ": " + scopedName);
        }
        if (!type.BaseType.IsNil) Inspect("base type", Name(reader, type.BaseType, names), Name(reader, type.BaseType, scoped));
        foreach (var field in type.GetFields().Select(reader.GetFieldDefinition))
            Inspect("field " + reader.GetString(field.Name), field.DecodeSignature(names, null), field.DecodeSignature(scoped, null));
        foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
        {
            var signature = method.DecodeSignature(names, null);
            var scopedSignature = method.DecodeSignature(scoped, null);
            var parts = signature.ParameterTypes.Prepend(signature.ReturnType).ToArray();
            var scopedParts = scopedSignature.ParameterTypes.Prepend(scopedSignature.ReturnType).ToArray();
            for (int i = 0; i < parts.Length; i++) Inspect("method " + reader.GetString(method.Name), parts[i], scopedParts[i]);
        }
        return found;
    }

    // Type names with the defining assembly of every referenced type in front ("[assembly]namespace.name"), for the assembly rule.
    private sealed class AssemblyScopedNames : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature)
            => "<function pointer " + string.Join(",", signature.ParameterTypes.Prepend(signature.ReturnType)) + ">";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
            => genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            var declaring = type.GetDeclaringType();
            return declaring.IsNil ? reader.GetString(type.Namespace) + "." + reader.GetString(type.Name)
                : GetTypeFromDefinition(reader, declaring, rawTypeKind) + "+" + reader.GetString(type.Name);
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            if (type.ResolutionScope.Kind == HandleKind.TypeReference)
                return GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, rawTypeKind) + "+" + reader.GetString(type.Name);
            string scope = type.ResolutionScope.Kind == HandleKind.AssemblyReference
                ? "[" + reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) + "]" : "";
            return scope + reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
            => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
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

    private static string Name(MetadataReader reader, EntityHandle handle, ISignatureTypeProvider<string, object?> types) => handle.Kind switch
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
