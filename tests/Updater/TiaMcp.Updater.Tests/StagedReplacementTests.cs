using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

namespace TiaMcp.Updater.Tests;

public sealed class StagedReplacementTests
{
    private sealed class SwitchInterruption : Exception { }

    [Fact]
    public void Interruption_at_every_switch_step_leaves_the_old_or_the_new_version()
    {
        using var f = new Fixture();
        // Include both directions of a one-sided switch as well as ordinary replacements.
        f.Write("retired.exe", "owned");
        var inventory = f.Json("manifest/release-file-hashes.json").GetProperty("files").Deserialize<Dictionary<string, string>>();
        inventory.Add("retired.exe", f.Hash("retired.exe"));
        f.Write("manifest/release-file-hashes.json", JsonSerializer.Serialize(new { files = inventory }));
        var original = f.CurrentInventory().OrderBy(p => p.Key).ToArray();
        var options = SmallDelivery(f, oneSidedUnits: true);
        var steps = new List<string>();
        options.BeforeSwitchStep = steps.Add;
        Assert.Equal(0, Run(options));
        Assert.Contains("in:new.txt", steps);
        Assert.Contains("out:retired.exe", steps);
        Assert.DoesNotContain("out:new.txt", steps);
        Assert.DoesNotContain("in:retired.exe", steps);
        Assert.Equal(new[] { "out:runtime", "in:runtime", "out:TiaOpenness.exe", "in:TiaOpenness.exe" }, steps.TakeLast(4));
        var updated = f.CurrentInventory().OrderBy(p => p.Key).ToArray();
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));

        foreach (bool crash in new[] { false, true })
        {
            options.SimulateSwitchCrashForTest = crash;
            // The extra boundary is after the final rename, before the commit record.
            for (int stop = 0; stop <= steps.Count; stop++)
            {
                InterruptBeforeCommit(options, steps, stop);
                if (crash)
                {
                    Assert.False(f.Json(".staged/switch.json").GetProperty("committed").GetBoolean());
                    Assert.Equal(1, f.Json(".staged/switch.json").GetProperty("formatVersion").GetInt32());
                    Assert.True(f.Exists(".staged/TiaMcp.Updater.exe"));
                    UpdaterEngine.RecoverInterruptedSwitch(f.Root, _ => { });
                }
                Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
                Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));
            }
        }

        options.SimulateSwitchCrashForTest = false;
        InterruptUndo(f, options);
        UpdaterEngine.RecoverInterruptedSwitch(f.Root, _ => { });
        Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));

        InterruptCommittedCleanup(f, options);
        Assert.Equal(0, Run(options));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        Assert.Equal(updated, f.CurrentInventory().OrderBy(p => p.Key));
        Assert.Equal(0, f.Run(check: true));
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));
    }

    private static void InterruptBeforeCommit(UpdaterOptions options, List<string> steps, int stop)
    {
        int visited = 0;
        options.BeforeSwitchStep = step =>
        {
            Assert.Equal(steps[visited], step);
            if (visited++ == stop) throw new SwitchInterruption();
        };
        Assert.Throws<SwitchInterruption>(() => Run(options, message =>
        {
            if (stop == steps.Count && message.Contains(" / DONE")) throw new SwitchInterruption();
        }));
    }

    private static void InterruptUndo(Fixture f, UpdaterOptions options)
    {
        // Block a reverse rename after later units have already been restored.
        FileStream lockedUnit = null;
        options.BeforeSwitchStep = step =>
        {
            if (step != "out:runtime") return;
            File.SetAttributes(Path.Combine(f.Root, ".staged/new/runtime/v21/user.dll"), FileAttributes.ReadOnly);
            lockedUnit = File.OpenRead(Path.Combine(f.Root, "new.txt"));
            throw new SwitchInterruption();
        };
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => Run(options));
            Assert.Contains("rollback also failed", error.Message);
            Assert.Contains("new.txt", error.Message);
            Assert.False(f.Json(".staged/switch.json").GetProperty("committed").GetBoolean());
        }
        finally { lockedUnit?.Dispose(); }
    }

    private static void InterruptCommittedCleanup(Fixture f, UpdaterOptions options)
    {
        // An open recovery executable interrupts cleanup after the commit record is durable.
        options.BeforeSwitchStep = null;
        string recovery = Path.Combine(f.Root, ".staged", "TiaMcp.Updater.exe");
        var messages = new List<string>();
        FileStream held = null;
        try
        {
            Assert.Equal(0, Run(options, message =>
            {
                messages.Add(message);
                if (message.Contains(" / DONE")) held = File.OpenRead(recovery);
            }));
            Assert.Contains(messages, message => message.Contains("warning: update committed, cleanup incomplete") && message.Contains(recovery));
            Assert.True(f.Json(".staged/switch.json").GetProperty("committed").GetBoolean());
        }
        finally { held?.Dispose(); }
    }

    [Fact]
    public void Held_data_file_and_unknown_files_survive_the_switch()
    {
        using var f = new Fixture();
        f.Write("docs/old.md", "retired documentation");
        var inventory = f.Json("manifest/release-file-hashes.json").GetProperty("files").Deserialize<Dictionary<string, string>>();
        inventory.Add("docs/old.md", f.Hash("docs/old.md"));
        f.Write("manifest/release-file-hashes.json", JsonSerializer.Serialize(new { files = inventory }));
        f.Write("runtime/user.dll", "custom");
        f.Write("scripts/operations/Update-Engine.ps1", "edited");
        using var held = File.Open(Path.Combine(f.Root, "data/config/user.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, Run(f.Options()));
        held.WriteByte(42);
        Assert.Equal("custom", f.Text("runtime/user.dll"));
        Assert.Equal("edited", f.Text("scripts/operations/Update-Engine.ps1"));
        Assert.Equal("retired documentation", f.Text("docs/old.md"));
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        Assert.Equal("old-launcher", File.ReadAllText(Path.Combine(backup, "TiaOpenness.exe")));
        Assert.Equal("custom", File.ReadAllText(Path.Combine(backup, "runtime/user.dll")));
        Assert.False(File.Exists(Path.Combine(backup, "notes.txt")));
        Assert.Equal("unknown", f.Text("notes.txt"));
    }

    private static void MoveManifestAsInterruptedSwitch(Fixture f)
    {
        var package = f.Json("manifest/delivery.json").GetProperty("package").GetString();
        f.Write(".staged/new/manifest/delivery.json", "pending");
        f.Write(".staged/switch.json", JsonSerializer.Serialize(new { formatVersion = 1, package, committed = false,
            units = new[] { new { name = "manifest", hadOld = true, hasNew = true } } }));
        var backup = Directory.CreateDirectory(Path.Combine(f.Root, ".previous", package));
        Directory.Move(Path.Combine(f.Root, "manifest"), Path.Combine(backup.FullName, "manifest"));
    }

    [Fact]
    public void Check_refuses_while_a_switch_journal_exists()
    {
        using var f = new Fixture();
        MoveManifestAsInterruptedSwitch(f);
        var before = f.Inventory().OrderBy(p => p.Key).ToArray();
        var error = Assert.Throws<InvalidOperationException>(() => f.Run(check: true));
        Assert.Contains("switch.json", error.Message);
        Assert.Contains(@".staged\TiaMcp.Updater.exe -InstallRoot .", error.Message);
        Assert.Contains("继续正常更新", error.Message);
        Assert.Contains("continues with a normal update", error.Message);
        Assert.Equal(before, f.Inventory().OrderBy(p => p.Key));
        Assert.False(f.Source.SawRequest);
    }

    [Fact]
    public void Unknown_journal_format_is_refused_before_reading_its_units_or_changing_files()
    {
        using var f = new Fixture();
        MoveManifestAsInterruptedSwitch(f);
        f.Write(".staged/switch.json", "{\"formatVersion\":2,\"futureLayout\":true}");
        var before = f.Inventory().OrderBy(p => p.Key).ToArray();
        var error = Assert.Throws<InvalidDataException>(() => f.Run());
        Assert.Contains("formatVersion 2", error.Message);
        Assert.Equal(before, f.Inventory().OrderBy(p => p.Key));
        Assert.False(f.Source.SawRequest);
    }

    [WindowsFact]
    public void Recovery_waits_for_the_launching_process_and_refuses_other_running_processes()
    {
        using var f = new Fixture();
        MoveManifestAsInterruptedSwitch(f);
        var start = new ProcessStartInfo("cmd.exe", "/d /q")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using var child = Process.Start(start);
        var options = SmallDelivery(f);
        options.WaitForPid = child.Id;
        bool sawLiveProcess = false;
        options.ProcessExists = pid =>
        {
            Assert.Equal(child.Id, pid);
            if (child.HasExited) return false;
            Assert.True(f.Exists(".staged/switch.json"));
            Assert.False(f.Exists("manifest/delivery.json"));
            if (!sawLiveProcess) child.StandardInput.WriteLine("exit");
            sawLiveProcess = true;
            return true;
        };
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => UpdaterEngine.Run(options, _ => { }, _ =>
            {
                Assert.True(child.HasExited);
                Assert.False(f.Exists("manifest/delivery.json"));
                return new[] { "busy fixture process" };
            }));
            Assert.Contains("busy fixture process", error.Message);
            Assert.True(sawLiveProcess);
            Assert.True(f.Exists(".staged/switch.json"));
            Assert.Equal(0, Run(options));
            Assert.False(f.Exists(".staged/switch.json"));
            Assert.Equal("4.0.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        }
        finally
        {
            child.StandardInput.Close();
            Assert.True(child.WaitForExit(TestDeadlines.HangMilliseconds));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unit_rename_retries_transient_access_denied(bool unauthorized)
    {
        using var f = new Fixture();
        var options = SmallDelivery(f);
        int attempts = 0;
        options.BeforeSwitchStep = step =>
        {
            if (step != "out:TiaOpenness.exe" || ++attempts > 2) return;
            if (unauthorized) throw new UnauthorizedAccessException("held by scanner");
            throw new IOException("held by scanner", unchecked((int)0x80070005));
        };
        Assert.Equal(0, Run(options));
        Assert.Equal(3, attempts);
        Assert.Equal("new", f.Text("TiaOpenness.exe"));
    }

    [WindowsFact]
    public void Committed_stage_cleanup_warns_and_a_later_run_can_reuse_the_recovery_executable()
    {
        using var f = new Fixture();
        var options = SmallDelivery(f);
        string recovery = Path.Combine(f.Root, ".staged/TiaMcp.Updater.exe");
        FileStream held = null;
        var messages = new List<string>();
        try
        {
            Assert.Equal(0, Run(options, message =>
            {
                messages.Add(message);
                if (message.Contains(" / DONE")) held = File.OpenRead(recovery);
            }));
            Assert.True(f.Json(".staged/switch.json").GetProperty("committed").GetBoolean());
            Assert.Contains(messages, message => message.Contains("warning") && message.Contains(Path.Combine(f.Root, ".staged")));
            messages.Clear();
            UpdaterEngine.RecoverInterruptedSwitch(f.Root, messages.Add);
            Assert.Contains(messages, message => message.Contains("warning"));
            Assert.Equal(0, f.Run(check: true));
            Assert.Equal(0, f.Run(rollback: true));
            Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
            Assert.Equal(0, Run(options));
            Assert.Equal("new", f.Text("TiaOpenness.exe"));
        }
        finally { held?.Dispose(); }
        Assert.Equal(0, Run(options));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
    }

    [WindowsFact]
    public void A_locked_readonly_file_in_an_older_backup_warns_without_blocking_update_check_or_rollback()
    {
        using var f = new Fixture();
        f.Write("runtime/old-user.ini", "user bytes");
        string userFile = Path.Combine(f.Root, "runtime/old-user.ini");
        File.SetAttributes(userFile, FileAttributes.ReadOnly);
        var options = SmallDelivery(f);
        Assert.Equal(0, Run(options));
        string previous = Path.Combine(f.Root, ".previous");
        string oldest = Assert.Single(Directory.GetDirectories(previous));
        string carried = Path.Combine(oldest, "runtime/old-user.ini");
        Assert.True(File.GetAttributes(carried).HasFlag(FileAttributes.ReadOnly));
        Directory.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddDays(-2));
        Directory.CreateDirectory(Path.Combine(previous, "intermediate"));
        options.Force = true;
        var messages = new List<string>();
        using (File.OpenRead(carried))
        {
            Assert.Equal(0, Run(options, messages.Add));
            Assert.Contains(messages, message => message.Contains(" / DONE"));
            Assert.Contains(messages, message => message.Contains("warning", StringComparison.OrdinalIgnoreCase) && message.Contains(Path.GetFileName(oldest)));
            Assert.True(File.Exists(carried));
            options.Force = false;
            Assert.Equal(0, Run(options));
            Assert.Equal(0, f.Run(check: true));
            Assert.Equal(0, f.Run(rollback: true));
            Assert.Equal("4.0.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
            Assert.Equal("user bytes", f.Text("runtime/old-user.ini"));
            Assert.True(File.GetAttributes(userFile).HasFlag(FileAttributes.ReadOnly));
        }
        File.SetAttributes(carried, FileAttributes.ReadOnly);
        options.Force = true;
        Assert.Equal(0, Run(options));
        Assert.False(Directory.Exists(oldest));
        foreach (string copy in Directory.GetFiles(f.Root, "old-user.ini", SearchOption.AllDirectories))
            File.SetAttributes(copy, FileAttributes.Normal);
    }

    [Fact]
    public void Next_run_recovers_before_reading_the_delivery_manifest()
    {
        using var f = new Fixture();
        var original = f.CurrentInventory().OrderBy(p => p.Key).ToArray();
        MoveManifestAsInterruptedSwitch(f);
        var options = f.Options();
        options.ReadTextForTest = (url, timeout) =>
        {
            Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));
            return f.Source.ReadText(url, timeout).Replace("4.0.0", "3.3.0");
        };
        Assert.Equal(0, Run(options));
        Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
    }

    [WindowsFact]
    public void Recovery_executable_accepts_the_documented_command_while_the_manifest_is_missing()
    {
        using var f = new Fixture();
        string repo = Fixture.FindRepositoryRoot();
        Fixture.BuildUpdater(repo, true);
        MoveManifestAsInterruptedSwitch(f);
        string image = UpdaterFileStaging.CopyTo(Path.Combine(repo, "bin-build/updater-test/TiaMcp.Updater.exe"), Path.Combine(f.Root, ".staged"));
        string source = Path.Combine(f.Root, "data");
        Fixture.WriteLocalPackage(source, image, image + ".config");
        var expectedUpdater = File.ReadAllBytes(image);
        var check = new ProcessStartInfo(image, "-Check")
        {
            WorkingDirectory = f.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        check.Environment["TIA_MCP_UPDATER_TEST_SOURCE"] = source;
        using (var process = Process.Start(check))
        {
            Assert.True(process.WaitForExit(TestDeadlines.HangMilliseconds));
            Assert.Equal(1, process.ExitCode);
            Assert.Contains(@".staged\TiaMcp.Updater.exe -InstallRoot .", process.StandardError.ReadToEnd());
        }
        Assert.False(f.Exists("manifest/delivery.json"));
        Fixture.RunBuiltUpdater(image, f.Root, source, "-InstallRoot .", omitInstallRoot: true);
        Fixture.WaitForInstall(f.Root, "4.0.0", "new-launcher", expectedUpdater);
        Assert.True(System.Threading.SpinWait.SpinUntil(() => !Directory.Exists(Path.Combine(f.Root, ".staged")), TestDeadlines.HangMilliseconds));
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        Assert.Equal("old-launcher", File.ReadAllText(Path.Combine(backup, "TiaOpenness.exe")));
    }

    [Fact]
    public void Corrupt_install_volume_staging_is_rejected_before_any_rename()
    {
        using var f = new Fixture();
        var original = f.CurrentInventory().OrderBy(p => p.Key).ToArray();
        var options = SmallDelivery(f);
        options.BeforeDeployFile = path =>
        {
            if (path == "TiaOpenness.exe") f.Write(".staged/new/" + path, "corrupted");
        };
        var steps = new List<string>();
        options.BeforeSwitchStep = steps.Add;
        var error = Assert.Throws<InvalidDataException>(() => Run(options));
        Assert.Contains("Staged file verification failed", error.Message);
        Assert.Empty(steps);
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".previous")));
        Assert.Equal(original, f.CurrentInventory().OrderBy(p => p.Key));
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Failed_replacement_restores_all_bytes_at_each_file_boundary(bool holdData, bool afterCopy)
    {
        using var f = new Fixture();
        var options = SmallDelivery(f);
        var original = f.CurrentInventory();
        var sequence = new List<string>();
        options.BeforeDeployFile = sequence.Add;
        Assert.Equal(0, Run(options));
        Assert.True(sequence.Count >= 5);
        Assert.Equal("new", f.Text("TiaOpenness.exe"));
        Assert.False(f.Exists("runtime/v21/old.dll"));
        Assert.Equal("kept", f.Text("data/config/user.json"));
        Assert.Equal("user-runtime", f.Text("runtime/v21/user.dll"));
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        Assert.Equal("old-launcher", File.ReadAllText(Path.Combine(backup, "TiaOpenness.exe")));
        Assert.Contains("TiaOpenness.exe", File.ReadAllText(backup + ".update-receipt.json"));
        Assert.Equal(0, f.Run(rollback: true));
        for (int index = 0; index < sequence.Count; index++)
        {
            int visited = 0;
            using (holdData ? File.OpenRead(Path.Combine(f.Root, "data/config/user.json")) : null)
            {
                options.BeforeDeployFile = path =>
                {
                    Assert.Equal(sequence[visited], path);
                    Assert.True(f.Exists("TiaOpenness.exe"));
                    Assert.Equal("kept", f.Text("data/config/user.json"));
                    if (visited++ == index + (afterCopy ? 1 : 0)) throw new IOException("boundary");
                };
                var error = Assert.Throws<IOException>(() => Run(options, message =>
                {
                    if (afterCopy && index == sequence.Count - 1 && message.Contains(" / DONE")) throw new IOException("boundary");
                }));
                Assert.Equal("boundary", error.Message);
            }
            Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_missing_required_file_or_wrong_version_is_rejected_before_backup(bool wrongVersion)
    {
        using var f = new Fixture();
        var original = f.Inventory();
        var options = SmallDelivery(f, wrongVersion ? "3.9.0" : "4.0.0", missing: !wrongVersion);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Run(options));
            Assert.Contains(wrongVersion ? "selected release" : "missing", error.Message);
            Assert.False(Directory.Exists(Path.Combine(f.Root, ".previous")));
            ExpectDownload(original, options, f, attempt);
            Assert.Equal(original.OrderBy(p => p.Key), f.Inventory().OrderBy(p => p.Key));
        }
    }

    [Fact]
    public void New_user_files_in_a_runtime_directory_survive_a_failed_replacement_with_data_open()
    {
        using var f = new Fixture();
        var original = f.CurrentInventory();
        var options = SmallDelivery(f);
        using (File.OpenRead(Path.Combine(f.Root, "data/config/user.json")))
        {
            options.BeforeDeployFile = _ => { f.Write("runtime/local.ini", "user addition"); throw new IOException("interrupted"); };
            Assert.Throws<IOException>(() => Run(options));
        }
        Assert.Equal("user addition", f.Text("runtime/local.ini"));
        original["runtime/local.ini"] = f.Hash("runtime/local.ini");
        Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
    }

    [Fact]
    public void Verified_staging_uses_TEMP_and_an_interruption_there_leaves_the_install_untouched()
    {
        using var f = new Fixture(longPath: true);
        var original = f.Inventory();
        string staged = null;
        var options = SmallDelivery(f);
        Assert.Throws<IOException>(() => Run(options, message =>
        {
            if (!Extracted(message, out var package)) return;
            staged = package;
            Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(package), StringComparison.OrdinalIgnoreCase);
            Assert.False(Path.GetFullPath(package).StartsWith(Directory.GetParent(f.Root)!.FullName, StringComparison.OrdinalIgnoreCase));
            Assert.False(Directory.Exists(Path.Combine(f.Root, ".update")));
            Assert.False(Directory.Exists(Path.Combine(f.Root, ".previous")));
            throw new IOException("staging interrupted");
        }));
        Assert.NotNull(staged);
        Assert.False(Directory.Exists(staged));
        ExpectDownload(original, options, f);
        Assert.Equal(original.OrderBy(p => p.Key), f.Inventory().OrderBy(p => p.Key));
    }

    [WindowsFact]
    public void A_failed_rollback_keeps_its_backup_and_can_be_retried_after_unlock()
    {
        using var f = new Fixture();
        var original = f.CurrentInventory();
        var options = SmallDelivery(f);
        Assert.Equal(0, Run(options));
        options.Rollback = true;
        using (File.Open(Path.Combine(f.Root, "TiaOpenness.exe"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => Run(options));
            Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
            Assert.True(f.Exists("data/config/user.json"));
        }
        Assert.Equal(0, Run(options));
        Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Damaged_staged_bytes_or_a_locked_install_file_leave_the_original_install(bool locked)
    {
        using var f = new Fixture();
        var original = f.CurrentInventory();
        var options = SmallDelivery(f);
        using (locked ? File.Open(Path.Combine(f.Root, "TiaOpenness.exe"), FileMode.Open, FileAccess.Read, FileShare.Read) : null)
        {
            var error = Record.Exception(() => Run(options, message =>
            {
                if (!locked && Extracted(message, out var package)) File.WriteAllText(Path.Combine(package, "TiaOpenness.exe"), "corrupted");
            }));
            if (locked)
            {
                Assert.IsType<IOException>(error);
                Assert.Contains("TiaOpenness.exe", error.Message);
            }
            else
            {
                Assert.IsType<InvalidDataException>(error);
                Assert.Contains("Staged file verification failed", error.Message);
                Assert.False(Directory.Exists(Path.Combine(f.Root, ".previous")));
            }
        }
        Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
    }

    [Theory]
    [InlineData("inventory")] [InlineData("unexpected")] [InlineData("missing")]
    public void Archive_inventory_and_staged_file_set_are_verified_before_any_install_write(string damage)
    {
        using var f = new Fixture();
        var original = f.Inventory();
        var options = SmallDelivery(f, badInventory: damage == "inventory");
        var error = Record.Exception(() => Run(options, message =>
        {
            if (!Extracted(message, out var package)) return;
            if (damage == "unexpected") File.WriteAllText(Path.Combine(package, "runtime/v21/extra.dll"), "unverified");
            if (damage == "missing") File.Delete(Path.Combine(package, "runtime/v21/optional.dll"));
        }));
        if (damage == "unexpected") Assert.Contains("outside delivery set", Assert.IsType<InvalidOperationException>(error).Message);
        else Assert.Contains(damage == "missing" ? "missing files" : "inventory mismatch", Assert.IsType<InvalidDataException>(error).Message);
        ExpectDownload(original, options, f);
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".previous")));
        Assert.Equal(original.OrderBy(p => p.Key), f.Inventory().OrderBy(p => p.Key));
    }

    [Fact]
    public void A_file_added_to_the_install_after_staging_stays_at_its_original_path()
    {
        using var f = new Fixture();
        var original = f.CurrentInventory();
        var options = SmallDelivery(f);
        Assert.Equal(0, Run(options, message =>
        {
            if (Extracted(message, out _)) f.Write("runtime/user-added.ini", "keep");
        }));
        Assert.Equal("keep", f.Text("runtime/user-added.ini"));
        options.Rollback = true;
        Assert.Equal(0, Run(options));
        original["runtime/user-added.ini"] = f.Hash("runtime/user-added.ini");
        Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
    }

    [WindowsFact]
    public void Installed_updater_runs_a_check_at_its_original_path_after_an_interrupted_update()
    {
        using var f = new Fixture();
        string repo = Fixture.FindRepositoryRoot();
        Fixture.BuildUpdater(repo, true);
        var image = Path.Combine(f.Root, "runtime/tools/TiaMcp.Updater.exe");
        var built = Path.Combine(repo, "bin-build/updater-test/TiaMcp.Updater.exe");
        File.Copy(built, image, true);
        File.Copy(built + ".config", image + ".config", true);
        var original = f.CurrentInventory();
        var options = SmallDelivery(f);
        options.BeforeDeployFile = path => { if (path == "runtime/v21/engine.dll") throw new IOException("interrupted"); };
        Assert.Throws<IOException>(() => Run(options));
        Assert.Equal(original.OrderBy(p => p.Key), f.CurrentInventory().OrderBy(p => p.Key));
        string source = Path.Combine(f.Root, "data");
        const string package = "TIA_MCP_Delivery_v4.0.0_20261006";
        var assets = new[] { ".zip", ".sha256" }.Select(ext => new { name = package + ext, browser_download_url = "fake://release/" + package + ext });
        File.WriteAllText(Path.Combine(source, "latest.json"), JsonSerializer.Serialize(new { tag_name = "v4.0.0", assets }));
        var start = new ProcessStartInfo(image)
        {
            WorkingDirectory = f.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-Check");
        start.Environment["TIA_MCP_UPDATER_TEST_SOURCE"] = source;
        start.Environment["TIA_MCP_DATA_DIRECTORY"] = source;
        using var launcher = Process.Start(start);
        Assert.True(launcher.WaitForExit(TestDeadlines.HangMilliseconds));
        Assert.Equal(0, launcher.ExitCode);
        Assert.Contains("release asset", launcher.StandardOutput.ReadToEnd());
        Assert.False(Directory.Exists(Path.Combine(source, "logs", "updater")));
        Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
        Assert.Equal("kept", f.Text("data/config/user.json"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Failed_bytes_survive_check_and_are_removed_only_after_success(bool missingSidecar)
    {
        using var f = new Fixture();
        var options = SmallDelivery(f);
        var read = options.ReadBytesForTest;
        byte[] partial = { 80, 75, 3 };
        options.ReadBytesForTest = (url, timeout) =>
        {
            if (url.EndsWith("/bundle", StringComparison.Ordinal)) return partial;
            if (missingSidecar) throw new IOException("interrupted sidecar download");
            return read(url, timeout);
        };
        var error = Record.Exception(() => Run(options));
        if (missingSidecar) Assert.IsType<IOException>(error);
        else Assert.Contains("SHA-256 mismatch", Assert.IsType<InvalidOperationException>(error).Message);
        const string asset = ".update/TIA_MCP_Delivery_v4.0.0_20261006";
        Assert.Equal(partial, f.Read(asset + ".zip"));
        Assert.Equal(!missingSidecar, f.Exists(asset + ".sha256"));
        if (!missingSidecar) Assert.Equal(read("/hash", 1), f.Read(asset + ".sha256"));
        Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
        options.Check = true;
        Assert.Equal(0, Run(options));
        Assert.Equal(partial, f.Read(asset + ".zip"));
        options.Check = false;
        options.ReadBytesForTest = read;
        Assert.Equal(0, Run(options));
        Assert.Equal("new", f.Text("TiaOpenness.exe"));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".update")));
    }

    [Fact]
    public void An_unwritable_diagnostic_directory_preserves_the_original_error_and_the_download_after_rollback()
    {
        using var f = new Fixture();
        f.Write(".update", "occupied");
        var options = SmallDelivery(f);
        options.TemporaryDirectoryForTest = Path.Combine(f.Root, "data", "test-temp");
        string retained = null;
        var error = Assert.Throws<IOException>(() => Run(options, message =>
        {
            if (message.Contains(" / DONE")) throw new IOException("replacement interrupted");
            if (!message.Contains("Failed downloads retained in ", StringComparison.Ordinal)) return;
            Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
            retained = Assert.Single(Directory.GetDirectories(options.TemporaryDirectoryForTest));
            Assert.Contains(retained, message);
        }));
        Assert.Equal("replacement interrupted", error.Message);
        Assert.NotNull(retained);
        Assert.Empty(Directory.GetDirectories(retained));
        Assert.Equal(options.ReadBytesForTest("/bundle", 1), File.ReadAllBytes(Assert.Single(Directory.GetFiles(retained, "*.zip"))));
        Assert.Equal(options.ReadBytesForTest("/hash", 1), File.ReadAllBytes(Assert.Single(Directory.GetFiles(retained, "*.sha256"))));
        Assert.Equal("occupied", f.Text(".update"));
    }

    private static UpdaterOptions RollbackOptions(Fixture f)
    {
        var options = f.Options();
        options.Rollback = true;
        return options;
    }

    private static KeyValuePair<string, string>[] Sorted(Dictionary<string, string> files) => files.OrderBy(p => p.Key).ToArray();

    // Hashes without reading excluded paths, such as the switch lock that a running switch holds open.
    private static KeyValuePair<string, string>[] Snapshot(Fixture f, params string[] excluded) =>
        Directory.GetFiles(f.Root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(f.Root, path).Replace('\\', '/'))
            .Where(path => !excluded.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)))
            .Select(path => new KeyValuePair<string, string>(path, f.Hash(path))).OrderBy(p => p.Key).ToArray();

    [Fact]
    public void Interruption_at_every_rollback_switch_step_leaves_the_installed_or_the_restored_version()
    {
        using var f = new Fixture();
        f.Write("retired.exe", "owned");
        var inventory = f.Json("manifest/release-file-hashes.json").GetProperty("files").Deserialize<Dictionary<string, string>>();
        inventory.Add("retired.exe", f.Hash("retired.exe"));
        f.Write("manifest/release-file-hashes.json", JsonSerializer.Serialize(new { files = inventory }));
        var original = Sorted(f.CurrentInventory());
        Assert.Equal(0, Run(SmallDelivery(f, oneSidedUnits: true)));
        var updated = Sorted(f.CurrentInventory());
        var options = RollbackOptions(f);
        var steps = new List<string>();
        options.BeforeSwitchStep = steps.Add;
        Assert.Equal(0, Run(options));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
        // Both directions of a one-sided unit, and the launcher last, as in an update.
        Assert.Contains("in:retired.exe", steps);
        Assert.Contains("out:new.txt", steps);
        Assert.DoesNotContain("in:new.txt", steps);
        Assert.DoesNotContain("out:retired.exe", steps);
        Assert.Equal(new[] { "out:runtime", "in:runtime", "out:TiaOpenness.exe", "in:TiaOpenness.exe" }, steps.TakeLast(4));
        options.BeforeSwitchStep = null;
        Assert.Equal(0, Run(options));
        Assert.Equal(updated, Sorted(f.CurrentInventory()));

        foreach (bool crash in new[] { false, true })
        {
            options.SimulateSwitchCrashForTest = crash;
            // The extra boundary is after the final rename, before the commit record.
            for (int stop = 0; stop <= steps.Count; stop++)
            {
                InterruptBeforeCommit(options, steps, stop);
                if (crash)
                {
                    var journal = f.Json(".staged/switch.json");
                    Assert.False(journal.GetProperty("committed").GetBoolean());
                    Assert.Equal(1, journal.GetProperty("formatVersion").GetInt32());
                    Assert.Equal("rollback", journal.GetProperty("operation").GetString());
                    UpdaterEngine.RecoverInterruptedSwitch(f.Root, _ => { });
                }
                Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
                Assert.Equal(updated, Sorted(f.CurrentInventory()));
            }
        }

        options.SimulateSwitchCrashForTest = false;
        options.BeforeSwitchStep = null;
        int copied = 0;
        options.BeforeDeployFile = _ => { if (++copied == 2) throw new IOException("staging interrupted"); };
        Assert.Throws<IOException>(() => Run(options));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        Assert.Equal(updated, Sorted(f.CurrentInventory()));
        options.BeforeDeployFile = null;
        Assert.Equal(0, Run(options));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
    }

    [Fact]
    public void An_interrupted_rollback_leaves_a_format_1_journal_that_the_next_run_recovers()
    {
        using var f = new Fixture();
        var original = Sorted(f.CurrentInventory());
        Assert.Equal(0, Run(SmallDelivery(f)));
        var updated = Sorted(f.CurrentInventory());
        var options = RollbackOptions(f);
        options.SimulateSwitchCrashForTest = true;
        options.BeforeSwitchStep = step => { if (step == "in:runtime") throw new SwitchInterruption(); };
        Assert.Throws<SwitchInterruption>(() => Run(options));

        // Only the members of format 1 plus the two optional members, which a format-1 reader ignores.
        var journal = f.Json(".staged/switch.json");
        Assert.Equal(new[] { "committed", "formatVersion", "operation", "package", "restoredBackup", "units" },
            journal.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(1, journal.GetProperty("formatVersion").GetInt32());
        Assert.Equal("fixture-v2", journal.GetProperty("package").GetString());
        Assert.Equal("rollback", journal.GetProperty("operation").GetString());
        Assert.Equal("TIA_MCP_Delivery_v3.3.0_20260101", journal.GetProperty("restoredBackup").GetString());
        Assert.False(journal.GetProperty("committed").GetBoolean());
        foreach (var unit in journal.GetProperty("units").EnumerateArray())
            Assert.Equal(new[] { "hadOld", "hasNew", "name" },
                unit.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.True(f.Exists(".staged/TiaMcp.Updater.exe"));
        Assert.False(Directory.Exists(Path.Combine(f.Root, "runtime")));

        // The next run undoes the interrupted rollback first, then performs the requested rollback.
        var messages = new List<string>();
        options.SimulateSwitchCrashForTest = false;
        options.BeforeSwitchStep = null;
        Assert.Equal(0, Run(options, message =>
        {
            messages.Add(message);
            if (message.Contains("rolling back")) Assert.Equal(updated, Snapshot(f, ".previous/", ".update/"));
        }));
        Assert.Contains(messages, message => message.Contains("interrupted replacement rolled back from"));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
    }

    [Fact]
    public void Rolling_back_twice_rolls_forward_to_the_replaced_version()
    {
        using var f = new Fixture();
        var original = Sorted(f.CurrentInventory());
        Assert.Equal(0, f.Run());
        var updated = Sorted(f.CurrentInventory());
        var messages = new List<string>();
        Assert.Equal(0, UpdaterEngine.Run(RollbackOptions(f), messages.Add, _ => Array.Empty<string>()));
        Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Contains(messages, message => message.Contains("-Rollback restores TIA_MCP_Delivery_v4.0.0_20261006"));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        Assert.Equal("TIA_MCP_Delivery_v4.0.0_20261006", Path.GetFileName(backup));
        Assert.True(File.Exists(backup + ".update-receipt.json"));

        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal("4.0.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Equal(updated, Sorted(f.CurrentInventory()));
        Assert.Equal("TIA_MCP_Delivery_v3.3.0_20260101", Path.GetFileName(Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")))));
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
    }

    [Fact]
    public void Rollback_result_equals_removing_receipt_files_and_copying_the_backup_over_the_install()
    {
        using var f = new Fixture();
        const string bridge = "runtime/studio/bridge/";
        f.Write("runtime/studio/TiaOpenness.Client.dll", "old-client");
        foreach (string name in new[] { "TiaOpenness.Bridge.exe", "TiaOpenness.Bridge.exe.config", "adapters/v21/TiaOpenness.Openness.dll" })
            f.Write(bridge + name, "old-bridge: " + name);
        f.Write("schemas/standards/v1/package.schema.json", "{\"type\":\"object\"}");
        f.Write("runtime/README.md", "old runtime readme");
        f.Write("runtime/v21/previous.log", "log kept in the backup");
        f.Write("manifest/release-file-hashes.json", JsonSerializer.Serialize(new { files = f.CurrentInventory() }));
        f.Write(bridge + "TiaOpenness.Bridge.exe.config", "edited before the update");
        Assert.Equal(0, f.Run());

        // User changes after the update: added, modified delivered-only, modified in both versions, logs and data.
        string decoder = "runtime/decoder-python/" + Path.GetFileName(Directory.EnumerateFiles(DecoderRuntimeFixture.Ensure()).First());
        f.Write(decoder, "edited decoder file");
        f.Write("TiaOpenness.exe", "edited launcher");
        f.Write("user-added.txt", "keep");
        f.Write("runtime/v21/user-added.ini", "keep");
        f.Write("runtime/v21/current.log", "current log");
        f.Write("data/config/user.json", "changed after the update");
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        var receipt = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(backup + ".update-receipt.json"));
        var expected = f.CurrentInventory();
        foreach (var file in receipt)
            if (!File.Exists(Path.Combine(backup, file.Key)) && expected.TryGetValue(file.Key, out var hash) && hash == file.Value)
                expected.Remove(file.Key);
        foreach (string file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(backup, file).Replace('\\', '/');
            if (relative.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
            using var sha = SHA256.Create();
            expected[relative] = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(file))).ToLowerInvariant();
        }

        var messages = new List<string>();
        Assert.Equal(0, UpdaterEngine.Run(RollbackOptions(f), messages.Add, _ => Array.Empty<string>()));
        Assert.Equal(Sorted(expected), Sorted(f.CurrentInventory()));
        Assert.Contains(messages, message => message.Contains("preserving modified file") && message.Contains(decoder));
        Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
        Assert.Equal("edited before the update", f.Text(bridge + "TiaOpenness.Bridge.exe.config"));
        Assert.Equal("current log", f.Text("runtime/v21/current.log"));
        Assert.False(f.Exists("runtime/v21/previous.log"));
        Assert.Equal("changed after the update", f.Text("data/config/user.json"));
        Assert.Equal("unknown", f.Text("notes.txt"));
    }

    [WindowsFact]
    public void A_rollback_cannot_start_while_another_updater_holds_the_switch_lock()
    {
        using var f = new Fixture();
        var original = Sorted(f.CurrentInventory());
        Assert.Equal(0, Run(SmallDelivery(f)));
        var options = RollbackOptions(f);
        using (new FileStream(Path.Combine(f.Root, ".previous", "switch in progress.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            const string held = ".previous/switch in progress.lock";
            var before = Snapshot(f, held);
            Assert.ThrowsAny<IOException>(() => Run(options));
            Assert.Equal(before, Snapshot(f, held));
        }
        Assert.Equal(0, Run(options));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
    }

    [Fact]
    public void A_switch_journal_is_recovered_before_a_rollback_and_one_that_appears_during_it_is_refused()
    {
        using var f = new Fixture();
        var original = Sorted(f.CurrentInventory());
        Assert.Equal(0, Run(SmallDelivery(f)));
        var updated = Sorted(f.CurrentInventory());

        // An interrupted forced reinstall left a journal: the rollback run recovers it first.
        var reinstall = SmallDelivery(f);
        reinstall.Force = true;
        reinstall.SimulateSwitchCrashForTest = true;
        reinstall.BeforeSwitchStep = step => { if (step == "in:runtime") throw new SwitchInterruption(); };
        Assert.Throws<SwitchInterruption>(() => Run(reinstall));
        Assert.True(f.Exists(".staged/switch.json"));
        Assert.Equal(0, Run(RollbackOptions(f), message =>
        {
            if (message.Contains("rolling back")) Assert.Equal(updated, Snapshot(f, ".previous/", ".update/"));
        }));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal(updated, Sorted(f.CurrentInventory()));

        // A journal written after the start check is refused under the lock, and the next run recovers it before rolling back.
        KeyValuePair<string, string>[] planted = null;
        var error = Assert.Throws<IOException>(() => UpdaterEngine.Run(RollbackOptions(f), _ => { }, _ =>
        {
            MoveManifestAsInterruptedSwitch(f);
            planted = Snapshot(f, ".previous/switch in progress.lock");
            return Array.Empty<string>();
        }));
        Assert.Contains("installation changed", error.Message);
        Assert.Equal(planted, Snapshot(f, ".previous/switch in progress.lock"));
        Assert.Equal(0, Run(RollbackOptions(f)));
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        Assert.Equal(original, Sorted(f.CurrentInventory()));
    }

    [Fact]
    public void A_backup_that_does_not_match_its_hash_list_is_refused_before_anything_changes()
    {
        using var f = new Fixture();
        // Changed and deleted before the update: the update records both, so they do not count as damage.
        f.Write("scripts/operations/Update-Engine.ps1", "user edit");
        File.Delete(Path.Combine(f.Root, "runtime/v21/old.dll"));
        Assert.Equal(0, f.Run());
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        var recorded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(backup + ".changed-files.json"));
        Assert.Equal(new[] { "runtime/v21/old.dll", "scripts/operations/Update-Engine.ps1" }, recorded.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("", recorded["runtime/v21/old.dll"]);

        File.WriteAllText(Path.Combine(backup, "runtime/v20/TiaMcp.Engine.V20.exe"), "damaged");
        File.Delete(Path.Combine(backup, "runtime/v21/TiaMcp.Engine.V21.exe"));
        File.WriteAllText(Path.Combine(backup, "scripts/operations/Update-Engine.ps1"), "not what the update recorded");
        var before = Sorted(f.Inventory());
        var error = Assert.Throws<InvalidDataException>(() => f.Run(rollback: true));
        Assert.Contains("runtime/v20/TiaMcp.Engine.V20.exe (hash differs)", error.Message);
        Assert.Contains("runtime/v21/TiaMcp.Engine.V21.exe (missing)", error.Message);
        Assert.Contains("scripts/operations/Update-Engine.ps1 (hash differs)", error.Message);
        Assert.DoesNotContain("old.dll", error.Message);
        Assert.Equal(before, Sorted(f.Inventory()));

        File.WriteAllText(Path.Combine(backup, "runtime/v20/TiaMcp.Engine.V20.exe"), "old-engine20");
        File.WriteAllText(Path.Combine(backup, "runtime/v21/TiaMcp.Engine.V21.exe"), "old-engine21");
        File.WriteAllText(Path.Combine(backup, "scripts/operations/Update-Engine.ps1"), "user edit");
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Equal("user edit", f.Text("scripts/operations/Update-Engine.ps1"));
        Assert.False(f.Exists("runtime/v21/old.dll"));
    }

    [Fact]
    public void A_backup_whose_deletion_started_is_never_chosen_and_is_finished_by_pruning()
    {
        using var f = new Fixture();
        Assert.Equal(0, Run(SmallDelivery(f)));
        string deleting = Path.Combine(f.Root, ".previous", "TIA_MCP_Delivery_v2.0.0_20250101.deleting-0123456789abcdef");
        Directory.CreateDirectory(Path.Combine(deleting, "manifest"));
        File.WriteAllText(Path.Combine(deleting, "manifest/delivery.json"), "{\"release\":\"2.0.0\",\"package\":\"TIA_MCP_Delivery_v2.0.0_20250101\"}");
        Directory.SetLastWriteTimeUtc(deleting, DateTime.UtcNow.AddDays(1));
        Assert.Equal(0, f.Run(rollback: true));
        Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Equal(new[] { "fixture-v2" }, Directory.GetDirectories(Path.Combine(f.Root, ".previous")).Select(Path.GetFileName));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(f.Root, ".previous")), path => path.Contains(".deleting-"));
    }

    [WindowsFact]
    public void Cleanup_after_a_committed_rollback_keeps_the_same_backups_as_an_uninterrupted_run()
    {
        using var f = new Fixture();
        Assert.Equal(0, Run(SmallDelivery(f)));
        string previous = Path.Combine(f.Root, ".previous");
        string restored = Path.Combine(previous, "TIA_MCP_Delivery_v3.3.0_20260101");
        string older = Directory.CreateDirectory(Path.Combine(previous, "older")).FullName;
        File.WriteAllText(Path.Combine(older, "kept.txt"), "older backup");
        Directory.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-2));
        string recovery = Path.Combine(f.Root, ".staged", "TiaMcp.Updater.exe");
        FileStream heldRecovery = null;
        // Removing the restored backup and the stage fail as if the process had stopped right after the commit record.
        using (File.OpenRead(Path.Combine(restored, "TiaOpenness.exe")))
        {
            try
            {
                Assert.Equal(0, Run(RollbackOptions(f), message =>
                {
                    if (message.Contains(" / DONE")) heldRecovery = File.OpenRead(recovery);
                }));
            }
            finally { heldRecovery?.Dispose(); }
            Assert.True(Directory.Exists(older));
            Assert.True(Directory.Exists(restored));
            var journal = f.Json(".staged/switch.json");
            Assert.True(journal.GetProperty("committed").GetBoolean());
            Assert.Equal("TIA_MCP_Delivery_v3.3.0_20260101", journal.GetProperty("restoredBackup").GetString());
        }
        Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
        UpdaterEngine.RecoverInterruptedSwitch(f.Root, _ => { });
        Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        Assert.Equal(new[] { "fixture-v2", "older" }, Directory.GetDirectories(previous).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Rollback_restores_empty_directories_of_the_backup()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(Path.Combine(f.Root, "runtime/v21/plugins"));
        Assert.Equal(0, f.Run());
        Assert.True(Directory.Exists(Path.Combine(f.Root, ".previous/TIA_MCP_Delivery_v3.3.0_20260101/runtime/v21/plugins")));
        Directory.Delete(Path.Combine(f.Root, "runtime/v21/plugins"));
        Assert.Equal(0, f.Run(rollback: true));
        Assert.True(Directory.Exists(Path.Combine(f.Root, "runtime/v21/plugins")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(f.Root, "runtime/v21/plugins")));
    }

    [WindowsFact]
    public void A_junction_inside_a_unit_stops_the_rollback_with_its_path_and_changes_nothing()
    {
        using var f = new Fixture();
        Assert.Equal(0, Run(SmallDelivery(f)));
        string link = Path.Combine(f.Root, "runtime", "v21", "linked");
        string target = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "updater-junction-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var mklink = new ProcessStartInfo("cmd.exe", "/d /c mklink /J \"" + link + "\" \"" + target + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var process = Process.Start(mklink))
            {
                Assert.True(process.WaitForExit(TestDeadlines.HangMilliseconds));
                Assert.Equal(0, process.ExitCode);
            }
            var before = Sorted(f.Inventory());
            var error = Assert.Throws<InvalidOperationException>(() => f.Run(rollback: true));
            Assert.Contains("symbolic link or junction", error.Message);
            Assert.Contains(link, error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, Sorted(f.Inventory()));
            Assert.False(Directory.Exists(Path.Combine(f.Root, ".staged")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(target);
        }
    }

    [Fact]
    public void A_user_file_changed_after_the_update_is_preserved_and_reported_by_rollback()
    {
        using var f = new Fixture();
        Assert.Equal(0, f.Run());
        Assert.Equal("user-runtime", f.Text("runtime/v21/user.dll"));
        f.Write("runtime/v21/user.dll", "changed after the update");
        var messages = new List<string>();
        Assert.Equal(0, UpdaterEngine.Run(RollbackOptions(f), messages.Add, _ => Array.Empty<string>()));
        Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Equal("changed after the update", f.Text("runtime/v21/user.dll"));
        Assert.Contains(messages, message => message.Contains("preserving modified file: runtime/v21/user.dll"));
    }

    [Fact]
    public void Backup_excludes_staging_and_exports_and_rollback_keeps_their_newer_content()
    {
        using var f = new Fixture();
        f.Write("staging/session/A.scl", "original staged content");
        f.Write("exports/A.scl", "original output");
        Assert.Equal(0, f.Run());
        string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
        Assert.False(Directory.Exists(Path.Combine(backup, "staging")));
        Assert.False(Directory.Exists(Path.Combine(backup, "exports")));
        Assert.Equal("old-launcher", File.ReadAllText(Path.Combine(backup, "TiaOpenness.exe")));

        f.Write("staging/session/A.scl", "new staged content");
        f.Write("exports/A.scl", "new output");
        f.Write("TiaOpenness.exe", "new owned content");
        Assert.Equal(0, UpdaterEngine.Run(RollbackOptions(f), _ => { }, _ => Array.Empty<string>()));
        Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
        Assert.Equal("new staged content", f.Text("staging/session/A.scl"));
        Assert.Equal("new output", f.Text("exports/A.scl"));
        Assert.Equal("old-launcher", f.Text("TiaOpenness.exe"));
    }

    [Fact]
    public void A_crash_while_a_same_named_backup_is_set_aside_keeps_it_for_the_next_rollback()
    {
        using var f = new Fixture();
        Assert.Equal(0, Run(SmallDelivery(f)));
        f.Write("TiaOpenness.exe", "first install");
        var reinstall = SmallDelivery(f);
        reinstall.Force = true;
        Assert.Equal(0, Run(reinstall));
        var reinstalled = Sorted(f.CurrentInventory());
        string previous = Path.Combine(f.Root, ".previous");

        var options = RollbackOptions(f);
        options.SimulateSwitchCrashForTest = true;
        options.BeforeSwitchStep = step => { if (step == "in:runtime") throw new SwitchInterruption(); };
        Assert.Throws<SwitchInterruption>(() => Run(options));
        string aside = Assert.Single(Directory.GetDirectories(previous, "fixture-v2.rollback-*"));
        Assert.True(File.Exists(aside + ".update-receipt.json"));
        Assert.Equal(aside.Substring(previous.Length + 1), f.Json(".staged/switch.json").GetProperty("restoredBackup").GetString());

        UpdaterEngine.RecoverInterruptedSwitch(f.Root, _ => { });
        Assert.Equal(reinstalled, Sorted(f.CurrentInventory()));
        Assert.False(Directory.Exists(Path.Combine(previous, "fixture-v2")));
        Assert.Equal("first install", File.ReadAllText(Path.Combine(aside, "TiaOpenness.exe")));

        options.SimulateSwitchCrashForTest = false;
        options.BeforeSwitchStep = null;
        Assert.Equal(0, Run(options));
        Assert.Equal("first install", f.Text("TiaOpenness.exe"));
        Assert.False(Directory.Exists(aside));
        Assert.False(File.Exists(aside + ".update-receipt.json"));
        Assert.Equal(new[] { "TIA_MCP_Delivery_v3.3.0_20260101", "fixture-v2" },
            Directory.GetDirectories(previous).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void A_backup_made_without_a_changed_files_record_accepts_changed_files_with_a_warning_but_not_missing_ones()
    {
        // A 4.0-4.4 updater wrote no changed-files record next to its backup.
        using (var f = new Fixture())
        {
            f.Write("scripts/operations/Update-Engine.ps1", "user edit");
            Assert.Equal(0, f.Run());
            string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
            File.Delete(backup + ".changed-files.json");
            File.WriteAllText(Path.Combine(backup, "runtime/v20/TiaMcp.Engine.V20.exe"), "changed in the backup");
            var messages = new List<string>();
            Assert.Equal(0, UpdaterEngine.Run(RollbackOptions(f), messages.Add, _ => Array.Empty<string>()));
            Assert.Equal("3.3.0", f.Json("manifest/delivery.json").GetProperty("release").GetString());
            Assert.Equal("user edit", f.Text("scripts/operations/Update-Engine.ps1"));
            Assert.Equal("changed in the backup", f.Text("runtime/v20/TiaMcp.Engine.V20.exe"));
            foreach (string path in new[] { "scripts/operations/Update-Engine.ps1", "runtime/v20/TiaMcp.Engine.V20.exe" })
                Assert.Contains(messages, message => message.Contains("differs from the release: changed by the user before the update, or damaged: " + path));
        }
        using (var f = new Fixture())
        {
            Assert.Equal(0, f.Run());
            string backup = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, ".previous")));
            File.Delete(backup + ".changed-files.json");
            File.Delete(Path.Combine(backup, "runtime/v21/TiaMcp.Engine.V21.exe"));
            var before = Sorted(f.Inventory());
            var error = Assert.Throws<InvalidDataException>(() => f.Run(rollback: true));
            Assert.Contains("runtime/v21/TiaMcp.Engine.V21.exe (missing)", error.Message);
            Assert.Equal(before, Sorted(f.Inventory()));
        }
    }

    private static void ExpectDownload(Dictionary<string, string> expected, UpdaterOptions options, Fixture f, int attempt = 0)
    {
        const string asset = "TIA_MCP_Delivery_v4.0.0_20261006";
        string folder = ".update";
        if (attempt > 0)
        {
            var retry = Assert.Single(Directory.GetDirectories(Path.Combine(f.Root, folder)));
            Assert.StartsWith("tia-mcp-update-", Path.GetFileName(retry));
            folder += "/" + Path.GetFileName(retry);
        }
        foreach (var pair in new[] { (".zip", "/bundle"), (".sha256", "/hash") })
        {
            byte[] bytes = options.ReadBytesForTest(pair.Item2, 1);
            expected.Add(folder + "/" + asset + pair.Item1, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
    }

    private static bool Extracted(string message, out string package)
    {
        const string marker = "extracted package to: ";
        int index = message.IndexOf(marker, StringComparison.Ordinal);
        package = index < 0 ? "" : message.Substring(index + marker.Length);
        return index >= 0;
    }

    private static int Run(UpdaterOptions options, Action<string> observe = null) =>
        UpdaterEngine.Run(options, observe ?? (_ => { }), _ => Array.Empty<string>());

    // Use the real release and rules formats with a small ZIP for exhaustive failure injection.
    private static UpdaterOptions SmallDelivery(Fixture f, string release = "4.0.0", bool missing = false, bool badInventory = false,
        bool oneSidedUnits = false)
    {
        var files = new Dictionary<string, string> {
            ["TiaOpenness.exe"] = "new", ["runtime/v21/engine.dll"] = "new-engine", ["runtime/tools/TiaMcp.Updater.exe"] = "new-updater",
            ["manifest/delivery.json"] = JsonSerializer.Serialize(new { release, package = "fixture-v2" }) };
        if (badInventory)
            files["manifest/release-file-hashes.json"] = JsonSerializer.Serialize(new { files = new Dictionary<string, string>
                { ["TiaOpenness.exe"] = new string('0', 64) } });
        const string rules = "scripts/operations/delivery-files.json";
        if (oneSidedUnits) files.Add("new.txt", "new unit");
        var required = files.Keys.Append(rules).ToArray();
        files["runtime/v21/optional.dll"] = "optional";
        files[rules] = JsonSerializer.Serialize(new { schemaVersion = 1, requiredFiles = required,
            include = new { files = required, prefixes = new[] { "runtime/v21/" } }, exclude = new { },
            legacyCleanup = new { files = oneSidedUnits ? new[] { "retired.exe" } : Array.Empty<string>() } });
        if (missing) files.Remove("TiaOpenness.exe");
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var pair in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(pair.Key).Open(), new UTF8Encoding(false));
                writer.Write(pair.Value);
            }
        var zip = memory.ToArray();
        var hash = Encoding.UTF8.GetBytes(Convert.ToHexString(SHA256.HashData(zip)) + "  fixture.zip");
        var options = f.Options();
        options.ReadBytesForTest = (url, _) => url.EndsWith("/bundle", StringComparison.Ordinal) ? zip : hash;
        return options;
    }
}
