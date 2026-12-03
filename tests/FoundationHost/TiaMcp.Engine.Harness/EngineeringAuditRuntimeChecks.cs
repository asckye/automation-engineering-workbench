using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;

// Exercises actual compiled guards and native result traversal with local failure injection, never a TIA process.
internal static class EngineeringAuditRuntimeChecks
{
    internal static void Run(Assembly server, Action<bool, string> check)
    {
        var adapter = EngineSurface.ForAdapter(server).Adapter!;
        var crossReferences = adapter.GetType("TiaMcp.Adapters.Native.Plc.PlcCrossReferences", true)!;
        CheckNativeQueryFilter(crossReferences, check);
        var api = crossReferences.GetMethod("BuildPlcCrossReference", BindingFlags.NonPublic | BindingFlags.Static)!.GetParameters()[0].ParameterType.Assembly;
        var read = adapter.GetType("TiaMcpServer.Siemens.CrossReferenceTreeReader", true)!.GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(object), typeof(object), typeof(object), typeof(object));
        Func<object, System.Collections.Generic.IEnumerable<object>> noRows = _ => Array.Empty<object>();
        Func<object, object, object, object> entry = (s, r, l) => new object();
        var empty = (IList)read.Invoke(null, new object[] { Array.Empty<object>(), noRows, noRows, noRows, entry })!;
        check(empty.Count == 0, "complete native-adapter traversal can report zero");
        bool incomplete = false; int collected = 0;
        Func<object, System.Collections.Generic.IEnumerable<object>> oneReference = _ => new object[] { new object() };
        Func<object, System.Collections.Generic.IEnumerable<object>> failedChildren = _ => throw new InvalidOperationException("Injected child-read failure");
        Func<object, object, object, object> countedEntry = (s, r, l) => { collected++; return new object(); };
        try { read.Invoke(null, new object[] { new object[] { new object() }, oneReference, noRows, failedChildren, countedEntry }); }
        catch (TargetInvocationException ex) { incomplete = ex.GetBaseException().Message.Contains("Injected child-read failure"); }
        check(incomplete && collected == 1, "actual native-adapter walker throws after collecting a row instead of returning successful partial results");

        bool v20 = api.GetName().Version!.Major == 20;
        if (v20)
        {
            Type T(string n) => api.GetType(n, true)!;
            const string archiveName = "Siemens.Engineering.HW.Utilities.SinumerikArchiveProvider";
            var archive = T(archiveName); var device = T("Siemens.Engineering.HW.DeviceItem"); var file = typeof(FileInfo); var secure = typeof(SecureString);
            var mode = T("Siemens.Engineering.MC.Sinumerik.SinumerikArchivationMode");
            check(archive.GetMethod("Archive", new[] { device, file, mode, typeof(string), typeof(string), secure }) != null, "V20 SINUMERIK archive password/comment/author signature");
            check(archive.GetMethod("CreateFAddressAssignmentArchive", new[] { device, device, file, typeof(string), typeof(string), secure }) != null, "V20 F-address archive signature");
            check(archive.GetMethod("Retrieve", new[] { file, secure })!.ReturnType.Name == "Device", "V20 SINUMERIK retrieval returns Device");
            check(T("Siemens.Engineering.MC.Sinumerik.AlarmTextImporter").GetMethod("ImportAlarmTexts")!.GetParameters()[0].ParameterType == typeof(System.Collections.Generic.IEnumerable<FileInfo>), "V20 alarm importer accepts typed file sequence");
            check(T("Siemens.Engineering.MC.Sinumerik.SafetyModeProvider").GetMethod("SetSafetyMode") != null, "V20 safety mode setter exists");
            check(T("Siemens.Engineering.Simotion.SimotionProvider").GetMethod("Initialize")!.ReturnType == typeof(string), "V20 SIMOTION initialization returns a string, never executable code in this tool");
            check(T("Siemens.Engineering.SCADAExporter.ScadaExportProvider").GetMethod("Export", new[] { file }) != null, "V20 SCADA export signature");
        }
    }

    internal static void CheckNativeQueryFilter(Type crossReferences, Action<bool, string> check)
    {
        var query = crossReferences.GetMethod("GetCrossReferences")!;
        object?[] args = { "PLC", "Table/Tag", "Tag", "invalid-filter", null, false, "", "unit" };
        check(EngineSurface.InvokeUninitialized(query, args) == null && (string?)args[4] == "Invalid CrossReferenceFilter name: invalid-filter"
            && (bool)args[5]! == false, "the default native path validates the filter before accessing the project");
    }
}

internal sealed partial class EngineSurface
{
    // Exercise the guard before the adapter can acquire a native project.
    internal static object? InvokeUninitialized(MethodInfo method, object?[] arguments)
        => method.Invoke(method.IsStatic ? null : System.Runtime.Serialization.FormatterServices.GetUninitializedObject(method.DeclaringType!), arguments);
}
