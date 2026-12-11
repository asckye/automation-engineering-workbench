using System;
using System.Diagnostics;
using System.IO;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Core.Inspection;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class GitWorkspaceDiffTests
{
    [Fact]
    public void Tracked_block_edit_reports_added_and_removed_lines()
    {
        var root = CreateRepository();
        var file = Path.Combine(root, "FB_Axis.s7dcl");
        File.WriteAllText(file, "old block body\n");
        Git(root, "add", "FB_Axis.s7dcl");
        File.WriteAllText(file, "new block body\n");
        var diff = GitWorkspaceDiff.Read("test", root, "FB_Axis");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Removed && l.Text == "-old block body");
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Added && l.Text == "+new block body");
    }

    [Fact]
    public void New_mapped_block_without_extension_resolves_actual_unicode_filename()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "FB 轴.s7dcl"), "new mapped source\n");
        File.WriteAllText(Path.Combine(root, "unrelated.s7dcl"), "unrelated source\n");
        var diff = GitWorkspaceDiff.Read("test", root, Path.Combine(root, "FB 轴"));
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Added && l.Text == "+new mapped source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+unrelated source");
    }

    [Fact]
    public void Whole_workspace_shows_new_files_alongside_tracked_changes()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "existing.s7dcl"), "before\n");
        Git(root, "add", "existing.s7dcl");
        File.WriteAllText(Path.Combine(root, "existing.s7dcl"), "after\n");
        File.WriteAllText(Path.Combine(root, "new.s7dcl"), "new source\n");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+after");
        Assert.Contains(diff.Lines, l => l.Text == "+new source");
    }

    [Fact]
    public void Staged_only_block_is_visible_before_the_first_commit()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Staged.scl"), "staged source body\n");
        Git(root, "add", "Staged.scl");
        var diff = GitWorkspaceDiff.Read("test", root, "Staged");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+staged source body");
    }

    [Fact]
    public void Relative_workspace_path_still_reads_the_real_repository()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Relative.scl"), "relative workspace source\n");
        var relative = Path.GetRelativePath(System.Environment.CurrentDirectory, root);
        var diff = GitWorkspaceDiff.Read("test", relative, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, line => line.Text == "+relative workspace source");
    }

    [Fact]
    public void Repository_local_clean_filter_is_refused_before_status_runs_it()
    {
        var root = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-filter.marker");
        CommitFilteredFile(root);
        Git(root, "config", "filter.x.clean", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("filter.x.clean (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Partial_clone_is_refused_before_a_missing_object_is_fetched()
    {
        var source = CreateRepository();
        CommitFilteredFile(source);
        Git(source, "config", "uploadpack.allowFilter", "true");
        var root = source + "-partial";
        var marker = source + "-lazy-fetch.marker";
        Git(Path.GetDirectoryName(source)!, "clone", "--quiet", "--filter=blob:none", "--no-checkout",
            "file:///" + source.Replace('\\', '/'), Path.GetFileName(root));
        Git(root, "config", "remote.origin.uploadpack", MarkerCommand(marker) + "; git-upload-pack");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("remote.origin.promisor (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Repository_local_config_hook_is_refused_before_status_runs_it()
    {
        // Config-defined hooks (Git 2.54+) ignore core.hooksPath; status refreshes the index and fires post-index-change.
        var root = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-hook.marker");
        CommitFilteredFile(root);
        Git(root, "config", "hook.x.event", "post-index-change");
        Git(root, "config", "hook.x.command", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("hook.x.command (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Local_fsmonitor_and_external_diff_stay_allowed_and_do_not_run()
    {
        var root = CreateRepository();
        var monitor = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-fsmonitor.marker");
        var external = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-external.marker");
        CommitFilteredFile(root);
        Git(root, "config", "core.fsmonitor", MarkerCommand(monitor));
        Git(root, "config", "diff.external", MarkerCommand(external));
        File.AppendAllText(Path.Combine(root, "a.scl"), "changed body\n");
        File.WriteAllText(Path.Combine(root, "new.scl"), "new body\n");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+changed body");
        Assert.Contains(diff.Lines, l => l.Text == "+new body");
        Assert.False(File.Exists(monitor));
        Assert.False(File.Exists(external));
    }

    [Fact]
    public void Submodule_filter_does_not_run_from_the_superproject()
    {
        var root = CreateRepository();
        var library = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-submodule.marker");
        CommitFilteredFile(library);
        Git(root, "-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Replace('\\', '/'), "lib");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "submodule");
        Git(Path.Combine(root, "lib"), "config", "filter.x.clean", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "lib", "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Unreadable_local_configuration_leaves_the_review_unavailable()
    {
        // rev-parse already fails on this configuration; the filter check behind it fails closed as well.
        var root = CreateRepository();
        File.AppendAllText(Path.Combine(root, ".git", "config"), "[filter \"x\"\n\tclean");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Empty(diff.Lines);
    }

    // Every configured command only appends to a marker beside the temporary repository.
    private static string MarkerCommand(string marker) => "echo ran >> '" + marker.Replace('\\', '/') + "'";

    private static void CommitFilteredFile(string root)
    {
        Git(root, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(root, "a.scl"), "FUNCTION Test : Void\nEND_FUNCTION\n");
        File.WriteAllText(Path.Combine(root, ".gitattributes"), "* filter=x\n");
        Git(root, "add", "--", "a.scl", ".gitattributes");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
    }

    private static string CreateRepository()
    {
        var root = Path.Combine(Path.GetTempPath(), "studio-git-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Git(root, "init", "--quiet");
        return root;
    }

    private static void Git(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30000), "Temporary repository setup timed out.");
        System.Threading.Tasks.Task.WaitAll(output, errors);
        Assert.True(process.ExitCode == 0, errors.Result);
    }
}
