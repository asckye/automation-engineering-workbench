using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using TiaMcp.BuildCommon;

namespace TiaMcp.Tests.Shared;

// ARCH-6C-2: evaluates the output properties of many projects in one MSBuild run (no restore, no build). Each project runs a probe
// target imported after the common targets; a multi-targeted project reports once per framework (its inner builds).
public static class ArtifactsProbe
{
    public sealed record Request(string Project, string Properties = "");

    public sealed record Row(Request Request, string UseArtifactsOutput, string ArtifactsPath, string ArtifactsProjectName,
        string TargetFramework, string OutputPath, string IntermediateOutputPath, string ProjectAssetsFile);

    private static readonly string[] Fields = ["TiaProbeIndex", "UseArtifactsOutput", "ArtifactsPath", "ArtifactsProjectName", "TargetFramework",
        "OutputPath", "IntermediateOutputPath", "ProjectAssetsFile"];

    private static readonly Dictionary<string, string> Values = new()
    {
        ["TiaProbeIndex"] = "$(TiaProbeIndex)",
        ["UseArtifactsOutput"] = "$(UseArtifactsOutput)",
        ["ArtifactsPath"] = "$(ArtifactsPath)",
        ["ArtifactsProjectName"] = "$(ArtifactsProjectName)",
        ["TargetFramework"] = "$(TargetFramework)",
        ["OutputPath"] = "$([MSBuild]::NormalizeDirectory('$(MSBuildProjectDirectory)', '$(OutputPath)'))",
        ["IntermediateOutputPath"] = "$([MSBuild]::NormalizeDirectory('$(MSBuildProjectDirectory)', '$(IntermediateOutputPath)'))",
        ["ProjectAssetsFile"] = "$([MSBuild]::NormalizePath('$(MSBuildProjectDirectory)', '$(ProjectAssetsFile)'))",
    };

    private static XElement ProbeTarget() => new("Project",
        new XElement("Target", new XAttribute("Name", "TiaArtifactsProbe"), new XAttribute("Returns", "@(_TiaArtifactsProbe)"),
            new XElement("ItemGroup", new XAttribute("Condition", "'$(TargetFrameworks)' != '' and '$(TargetFramework)' == ''"),
                new XElement("_TiaArtifactsProbeFramework", new XAttribute("Include", "$(TargetFrameworks)"))),
            new XElement("MSBuild", new XAttribute("Condition", "'@(_TiaArtifactsProbeFramework)' != ''"),
                new XAttribute("Projects", "$(MSBuildProjectFullPath)"), new XAttribute("Targets", "TiaArtifactsProbe"),
                new XAttribute("Properties", "TargetFramework=%(_TiaArtifactsProbeFramework.Identity)"),
                new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", "_TiaArtifactsProbe"))),
            new XElement("ItemGroup", new XAttribute("Condition", "'@(_TiaArtifactsProbeFramework)' == ''"),
                new XElement("_TiaArtifactsProbe", new XAttribute("Include", "$(MSBuildProjectFullPath)"),
                    Fields.Select(field => new XElement(field, Values[field]))))));

    // Evaluates every request (one project may appear with different properties) and returns one row per request and framework.
    public static IReadOnlyList<Row> Evaluate(string root, IReadOnlyList<Request> requests)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tia-artifacts-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var probe = Path.Combine(directory, "probe.targets");
            ProbeTarget().Save(probe);
            var output = Path.Combine(directory, "rows.txt");
            var traversal = new XElement("Project",
                new XElement("ItemGroup", requests.Select((request, index) => new XElement("TiaProbeProject",
                    new XAttribute("Include", request.Project), new XElement("AdditionalProperties",
                        (request.Properties.Length == 0 ? "" : request.Properties + ";") + "TiaProbeIndex=" + index)))),
                new XElement("Target", new XAttribute("Name", "Probe"),
                    new XElement("MSBuild", new XAttribute("Projects", "@(TiaProbeProject)"), new XAttribute("Targets", "TiaArtifactsProbe"),
                        new XAttribute("BuildInParallel", "true"), new XAttribute("Properties",
                            "CustomAfterMicrosoftCommonTargets=" + probe + ";CustomAfterMicrosoftCommonCrossTargetingTargets=" + probe),
                        new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", "TiaProbeRow"))),
                    new XElement("WriteLinesToFile", new XAttribute("File", output), new XAttribute("Overwrite", "true"),
                        new XAttribute("Lines", "@(TiaProbeRow->'" + string.Join("|", Fields.Select(field => "%(" + field + ")")) + "')"))));
            var project = Path.Combine(directory, "probe.proj");
            traversal.Save(project);
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                WorkingDirectory = root };
            foreach (var argument in new[] { "msbuild", project, "-t:Probe", "-nologo", "-v:quiet", "-m:4", "-nodeReuse:false" })
                start.ArgumentList.Add(argument);
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            var result = ProcessDeadline.Capture(start, 900000);
            if (result.ExitCode != 0)
                throw new InvalidOperationException("Project evaluation failed:\n" + result.StandardOutput + result.StandardError);
            return File.ReadAllLines(output).Select(line => line.Split('|')).Select(parts => new Row(requests[int.Parse(parts[0],
                System.Globalization.CultureInfo.InvariantCulture)], parts[1], parts[2], parts[3], parts[4], parts[5], parts[6], parts[7])).ToArray();
        }
        finally { Directory.Delete(directory, true); }
    }
}
