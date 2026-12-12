namespace TiaMcp.BuildCommon;

// Development output folders of repository projects: the only place in the build tooling that knows the artifacts/ root and the
// artifacts/bin/<ArtifactsProjectName>/<pivot> shape (eng/msbuild/ArtifactsOutput.props). Every eng/ anchor and skip list reads them here.
public static class ProjectOutputs
{
    public const string ArtifactsFolder = "artifacts";
    public const string OutputFolder = "bin";
    public const string IntermediateFolder = "obj";

    // Skipped path segments: the artifacts root, and project bin/obj folders left by builds before ARCH-6C-2 (kept until 6D).
    public static IReadOnlyList<string> FolderNames { get; } = [ArtifactsFolder, OutputFolder, IntermediateFolder];

    // The SDK pivot: lowercase configuration, plus _<framework> for a multi-targeted project. No repository project sets a
    // RuntimeIdentifier before the SDK computes the pivot (ArtifactsOutputSources evaluates every project against this).
    public static string Pivot(string configuration, string? framework = null) =>
        configuration.ToLowerInvariant() + (framework is null ? "" : "_" + framework.ToLowerInvariant());

    // Artifacts project name -> its output folder under an artifacts root (repository-relative by default), joined with '/'.
    public static string Directory(string projectName, string configuration, string? framework = null, string artifacts = ArtifactsFolder) =>
        artifacts.TrimEnd('/', '\\') + "/" + OutputFolder + "/" + projectName + "/" + Pivot(configuration, framework);

    // The adapter and the PlcWorker build once per release key, each under its own artifacts project name.
    public static string ReleaseProjectName(string projectName, string releaseKey) => projectName + "." + releaseKey;

    // Repository-relative outputs that several eng/ entry points run.
    public static string FoundationHost => Directory("TiaMcp.FoundationHost", "Release");
    public static string NativeCallWeaverDirectory => Directory("NativeCallWeaver", "Release");
    public static string NativeCallWeaver => NativeCallWeaverDirectory + "/NativeCallWeaver.dll";
    public static string PlcWorker(string releaseKey, string artifacts = ArtifactsFolder) =>
        Directory(ReleaseProjectName("TiaMcp.PlcWorker", releaseKey), "Release", artifacts: artifacts);

    // Skip-list predicate for one path segment (ordinal, as every skip list compared before).
    public static bool IsOutputFolder(string name) => name is ArtifactsFolder or OutputFolder or IntermediateFolder;
}
