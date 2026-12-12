using System;
using System.IO;
using System.Linq;
using System.Reflection;

internal static partial class Program
{
    internal static string ReleaseKey(Assembly worker) => worker.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "TiaReleaseKey").Value!;

    internal static Type FindServerType(Assembly server, string name)
        => FindReferencedType(server, name);

    // Set by --host-directory: the Foundation host build whose net10 assemblies sit beside the worker in a package.
    internal static string? HostDirectoryOverride;

    internal static string HostDirectory(Assembly worker)
    {
        if (HostDirectoryOverride != null) return HostDirectoryOverride;
        var directory = new FileInfo(worker.Location).Directory!;
        return directory.Name.Equals("worker", StringComparison.OrdinalIgnoreCase) ? directory.Parent!.FullName : directory.FullName;
    }

    internal static Assembly LoadSibling(Assembly source, string name)
    {
        string path = Path.Combine(Path.GetDirectoryName(source.Location)!, name + ".dll");
#if NETFRAMEWORK
        var assembly = Assembly.LoadFrom(path);
#else
        var assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(source)!.LoadFromAssemblyPath(path);
#endif
        if (!string.Equals(assembly.Location, path, StringComparison.OrdinalIgnoreCase))
            throw new FileLoadException("Expected " + path + " but loaded " + assembly.Location);
        return assembly;
    }

    // The worker does not ship TiaMcp.Logic or TiaMcp.Core.Protocol; the harness copies its own net48 Logic build (with Core.Protocol) here.
    internal static string LogicDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logic-net48");

    internal static Type FindReferencedType(Assembly server, string name)
    {
        var direct = server.GetType(name, false);
        if (direct != null) return direct;

        // Shared logic can be a transitive worker dependency.
        var references = new[] { new AssemblyName("TiaMcp.Logic"), new AssemblyName("TiaMcp.Core.Protocol"), new AssemblyName("TiaMcp.Adapters.Contracts") }
            .Concat(server.GetReferencedAssemblies());
        foreach (var reference in references)
        {
            Assembly assembly;
            if (File.Exists(Path.Combine(Path.GetDirectoryName(server.Location)!, reference.Name + ".dll")))
                assembly = LoadSibling(server, reference.Name!);
            else if ((reference.Name is "TiaMcp.Logic" or "TiaMcp.Core.Protocol")
                && File.Exists(Path.Combine(LogicDirectory, reference.Name + ".dll")))
                assembly = Assembly.LoadFrom(Path.Combine(LogicDirectory, reference.Name + ".dll"));
            else
            {
                if (reference.Name!.StartsWith("TiaMcp.", StringComparison.Ordinal)) continue;
                try { assembly = Assembly.Load(reference); }
                catch (Exception error) when (error is FileNotFoundException || error is FileLoadException
                    || error is BadImageFormatException || error is TypeLoadException) { continue; }
            }

            var type = assembly.GetType(name, false);
            if (type != null) return type;
        }

        throw new TypeLoadException("Could not find type '" + name + "' in the engine or any of its referenced assemblies.");
    }
}
