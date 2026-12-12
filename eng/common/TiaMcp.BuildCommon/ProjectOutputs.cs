namespace TiaMcp.BuildCommon;

// Development output folders of repository projects: the only place in the build tooling that knows the bin/obj folder
// names and the <project>/bin[/<release>]/<configuration>/<framework> shape. Every eng/ anchor and skip list reads them here.
public static class ProjectOutputs
{
    public const string OutputFolder = "bin";
    public const string IntermediateFolder = "obj";

    public static IReadOnlyList<string> FolderNames { get; } = [OutputFolder, IntermediateFolder];

    // Project folder (repository-relative or absolute) -> its output folder, joined with '/' like the anchors it replaces.
    public static string Directory(string project, string configuration, string framework, string? releaseKey = null) =>
        project.TrimEnd('/', '\\') + "/" + OutputFolder + "/" + (releaseKey is null ? "" : releaseKey + "/") + configuration + "/" + framework;

    // Project-relative intermediate folder, for builds that set IntermediateOutputPath themselves.
    public static string IntermediateDirectory(string configuration, string framework) =>
        IntermediateFolder + "/" + configuration + "/" + framework;

    // Repository-relative outputs that several eng/ entry points run.
    public static string FoundationHost => Directory("src/Host/FoundationHost", "Release", "net10.0");
    public static string NativeCallWeaverDirectory => Directory("eng/native-call-weaver", "Release", "net10.0");
    public static string NativeCallWeaver => NativeCallWeaverDirectory + "/NativeCallWeaver.dll";
    public static string PlcWorker(string releaseKey) => Directory("src/Openness/PlcWorker", "Release", "net48", releaseKey);

    // Skip-list predicate for one path segment (ordinal, as every skip list compared before).
    public static bool IsOutputFolder(string name) => name is OutputFolder or IntermediateFolder;
}
