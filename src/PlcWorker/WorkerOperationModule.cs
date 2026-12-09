using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace TiaMcp.PlcWorker
{
    // Modules register only reviewed application methods. Neither caller-supplied
    // type names nor Siemens object handles participate in dispatch.
    internal sealed class WorkerOperationModule
    {
        internal string Family { get; }
        internal IReadOnlyDictionary<string, MethodInfo> Methods { get; }
        internal Func<object> Instance { get; }

        internal WorkerOperationModule(string family, Type facade, Func<object> instance, IEnumerable<string> names)
        {
            Family = family;
            Instance = instance;
            var allowed = new HashSet<string>(names, StringComparer.Ordinal);
            var methods = facade.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => allowed.Contains(m.Name)).ToDictionary(m => m.Name, StringComparer.Ordinal);
            if (methods.Count != allowed.Count)
                throw new InvalidOperationException("Worker operation module does not match the compiled facade: " + family);
            // Keep legacy entry signatures and wire names; only these reviewed operations bind the extended scope arguments.
            foreach (var name in allowed.Where(WorkerOperations.ScopedOperations.Contains))
            {
                var scoped = facade.GetMethod(name + "Scoped", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (scoped == null) continue;
                var original = methods[name];
                var parameters = original.GetParameters();
                var extended = scoped.GetParameters();
                if (original.ReturnType != scoped.ReturnType || extended.Length < parameters.Length
                    || !parameters.Select(p => (p.Name, p.ParameterType, p.DefaultValue))
                        .SequenceEqual(extended.Take(parameters.Length).Select(p => (p.Name, p.ParameterType, p.DefaultValue)))
                    || extended.Skip(parameters.Length).Any(p => !p.IsOptional))
                    throw new InvalidOperationException("Scoped worker operation changed its legacy contract: " + name);
                methods[name] = scoped;
            }
            Methods = methods;
        }

        internal static Dictionary<string, (MethodInfo Method, Func<object> Instance)> Register(IEnumerable<WorkerOperationModule> modules)
        {
            var result = new Dictionary<string, (MethodInfo Method, Func<object> Instance)>(StringComparer.Ordinal);
            foreach (var module in modules)
                foreach (var method in module.Methods)
                    result.Add(module.Family.Length == 0 ? method.Key : module.Family + "." + method.Key, (method.Value, module.Instance));
            return result;
        }

        // One module per registry row. Every row needs a bound facade of exactly its compiled type. An instance that already exists
        // (lazy == false) is checked now; a lazy instance is checked when it is first provided, so binding never creates it.
        internal static List<WorkerOperationModule> Bind(IEnumerable<WorkerOperations.WorkerFacade> rows,
            IEnumerable<(Type Type, Func<object> Instance, bool Lazy)> facades)
        {
            var bound = facades.ToDictionary(facade => facade.Type.FullName!, StringComparer.Ordinal);
            var modules = new List<WorkerOperationModule>();
            foreach (var row in rows)
            {
                if (!bound.TryGetValue(row.Facade, out var facade))
                    throw new InvalidOperationException("No facade instance is bound for worker operation row: " + row.Facade);
                if (!facade.Lazy) RequireInstance(row.Facade, facade.Instance());
                Func<object> provider = facade.Lazy ? () => RequireInstance(row.Facade, facade.Instance()) : facade.Instance;
                modules.Add(new WorkerOperationModule(row.Prefix, facade.Type, provider, row.Names));
            }
            return modules;
        }

        private static object RequireInstance(string facade, object instance) => instance.GetType().FullName == facade ? instance
            : throw new InvalidOperationException("Worker facade instance " + instance.GetType().FullName
                + " does not match its registry row " + facade);
    }
}
