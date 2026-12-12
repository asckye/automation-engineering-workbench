using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.PlcWorker;
using TiaMcp.Versioning;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// Every family operation that a release's PlcWorker dispatches (WorkerOperationModule over the facade type of its registry row, or the
// PLCSIM Advanced adapter for F04) gets its handler's return type from the built worker binaries (bytes only, no load),
// and the host's reply check must accept that type's documented shape and refuse a bare number. A family operation whose
// reply type has no accepted shape fails with its name. Like ApiMetadataChecks it needs the built workers
// (src/Openness/PlcWorker/bin/<key>/Release/net48), so it runs in the foundation-api suite.
public sealed class FamilyReplyApiMetadataChecks
{
    public static IEnumerable<object[]> Operations() =>
        from release in TiaVersionCatalog.Runnable.Select(r => r.Key)
        from family in ReleaseToolFamilies.All.Where(f => f.Available(release))
        from name in WorkerOperations.FamilyNames(family.Name)
        select new object[] { release, family.OperationPrefix + "." + name };

    [Theory, MemberData(nameof(Operations))]
    public void Host_accepts_the_reply_type_of_every_family_operation(string release, string operation)
    {
        Assert.True(WorkerOperations.IsFamilyOperation(operation), operation);
        string returnType = Handlers.ReturnType(release, operation);
        if (FamilyReplyShapes.Reviewed.TryGetValue(operation, out var reason))
        {
            Assert.False(string.IsNullOrWhiteSpace(reason));
            return;
        }
        var samples = FamilyReplyShapes.For(operation, returnType);
        Assert.True(samples.Count > 0, operation + " (" + returnType + ") has no documented reply shape.");
        foreach (var (arguments, reply) in samples)
        {
            var error = Record.Exception(() => WorkerProtocol.ValidateExchangeResult(operation, arguments.DeepClone().AsObject(), reply?.DeepClone()));
            Assert.True(error == null, operation + " (" + returnType + ") rejects its documented reply " + (reply?.ToJsonString() ?? "null")
                + " with " + arguments.ToJsonString() + ": " + error?.Message);
        }
        Assert.Throws<IOException>(() => WorkerProtocol.ValidateExchangeResult(operation, samples[0].Arguments.DeepClone().AsObject(), JsonValue.Create(12345)));
    }

    [Fact]
    public void Reviewed_exceptions_are_family_operations_of_some_release()
    {
        var all = Operations().Select(row => (string)row[1]).ToHashSet(StringComparer.Ordinal);
        Assert.All(FamilyReplyShapes.Reviewed.Keys, operation => Assert.Contains(operation, all));
        Assert.Empty(FamilyReplyShapes.Reviewed);
    }

    // Return types of the public instance methods that WorkerOperationModule registers (it reflects DeclaredOnly).
    private static class Handlers
    {
        private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Engines = new();
        private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Simulators = new();

        internal static string ReturnType(string release, string operation)
        {
            string method = operation[(operation.IndexOf('.') + 1)..];
            bool simulator = operation.StartsWith("runtime-channels.", StringComparison.Ordinal);
            // The handler type and namespace come from the worker registry row that serves the operation.
            string facade = WorkerOperations.FacadeOf(operation[..operation.IndexOf('.')], method);
            string ns = facade[..facade.LastIndexOf('.')], typeName = facade[(facade.LastIndexOf('.') + 1)..];
            var table = simulator
                ? Read(Simulators, release, "TiaMcp.PlcSimAdvanced.dll", ns, typeName)
                : Read(Engines, release, "TiaMcp.Adapter." + release + ".dll", ns, typeName);
            Assert.True(table.TryGetValue(method, out var type), release + " worker has no handler for " + operation);
            return type!;
        }

        private static IReadOnlyDictionary<string, string> Read(Dictionary<string, IReadOnlyDictionary<string, string>> cache, string release,
            string file, string ns, string typeName)
        {
            lock (cache)
            {
                string key = release + "|" + ns + "." + typeName;
                if (cache.TryGetValue(key, out var known)) return known;
                string path = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
                    TiaMcp.Tests.Shared.TestPaths.ProjectOutput("src/Openness/PlcWorker", release, "Release", "net48"), file);
                Assert.True(File.Exists(path), "Build the PlcWorker projects first: " + path);
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                var reader = pe.GetMetadataReader();
                var type = reader.TypeDefinitions.Select(reader.GetTypeDefinition)
                    .Single(t => reader.GetString(t.Namespace) == ns && reader.GetString(t.Name) == typeName);
                var methods = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var handle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(handle);
                    if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public || (method.Attributes & MethodAttributes.Static) != 0)
                        continue;
                    string name = reader.GetString(method.Name);
                    string returns = method.DecodeSignature(new TypeNames(), null).ReturnType;
                    // WorkerOperationModule refuses overloaded operation names; ignore them here only if no family uses the name.
                    methods[name] = methods.ContainsKey(name) ? "<overloaded>" : returns;
                }
                return cache[key] = methods;
            }
        }
    }

    internal sealed class TypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "<function pointer>";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType + "<" + string.Join(",", typeArguments) + ">";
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
            string name = Strip(reader.GetString(type.Name));
            return declaring.IsNil ? Qualify(reader.GetString(type.Namespace), name) : GetTypeFromDefinition(reader, declaring, rawTypeKind) + "+" + name;
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            string name = Strip(reader.GetString(type.Name));
            return type.ResolutionScope.Kind == HandleKind.TypeReference
                ? GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, rawTypeKind) + "+" + name
                : Qualify(reader.GetString(type.Namespace), name);
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
            => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
        private static string Qualify(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
        private static string Strip(string name) => name.IndexOf('`') is var tick and >= 0 ? name[..tick] : name;
    }
}
