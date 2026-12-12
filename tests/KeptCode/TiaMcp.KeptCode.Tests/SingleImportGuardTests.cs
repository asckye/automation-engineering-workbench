using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests
{
    // ImportXml (PlcExchangeOperations.Software.cs) runs NativeExportPolicy.SingleImportGuard between input validation and the native
    // import. The fake target stands for one existing block; its Blocked delegate reads the block dates as
    // PlcImportTargetState.Blocked does.
    public sealed class SingleImportGuardTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "single-import-guard", Guid.NewGuid().ToString("N"));
        private string blocker = "know-how-protected";
        private DateTime modified = new DateTime(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
        private bool datesThrow;
        private int dateReads, stateReads, exports, directories, imports;

        public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

        private IEnumerable<(NativeExportPolicy.RecoveryTarget, Func<TargetState>, Func<string, TargetState>)> Targets()
        {
            var backup = new NativeExportPolicy.RecoveryTarget { Object = "Program/Existing", InspectBlocker = () => blocker,
                Export = file => { exports++; File.WriteAllText(file.FullName, "<Document />"); } };
            TargetState Read() { stateReads++; return new TargetState("FC", "Existing", "Program", modified, modified, modified, "f1", "available"); }
            TargetState Blocked(string reason)
            {
                dateReads++;
                if (datesThrow) throw new InvalidOperationException("ModifiedDate getter failed.");
                return TargetState.Blocked("FC", "Existing", "Program", reason, modified, modified, modified);
            }
            yield return (backup, Read, Blocked);
        }

        private NativeExportPolicy.SingleImportGuard<TargetState> Run(bool dryRun, string expectedPlanHash, bool overwrite = true)
        {
            var guard = new NativeExportPolicy.SingleImportGuard<TargetState>();
            guard.Admit(dryRun, overwrite, expectedPlanHash, Targets,
                states => TargetStatePolicy.PlanHash("21", "C:/P.ap21", "ImportBlocks", "PLC", "", "Program", overwrite, null, null,
                    new string('1', 64), states),
                (before, after) => TargetStatePolicy.RequireSame(before, after),
                () => { directories++; return Directory.CreateDirectory(Path.Combine(root, "recovery")).FullName; }, root);
            if (!dryRun) imports++;
            return guard;
        }

        [Fact]
        public void A_blocked_target_whose_date_changed_since_preview_is_stale()
        {
            var preview = Run(true, "");
            var state = Assert.Single(preview.Admitted!);
            Assert.Null(state.Fingerprint);
            Assert.Equal("not-read-blocked", state.FingerprintStatus);
            Assert.Equal("know-how-protected", state.BlockedReason);
            Assert.Equal(modified, state.ModifiedDate);
            modified = modified.AddMinutes(1);
            var stale = Assert.Throws<AdapterPreconditionException>(() => Run(false, preview.PlanHash!));
            Assert.Equal("target-changed", stale.Condition);
            Assert.Equal("expectedPlanHash", stale.ParamName);
            Assert.Equal(0, imports);
            Assert.Equal(0, stateReads);
            Assert.Equal(0, exports);
        }

        [Fact]
        public void An_unchanged_blocked_target_proceeds_with_the_backup_warning()
        {
            var preview = Run(true, "");
            var apply = Run(false, preview.PlanHash!);
            Assert.Equal(1, imports);
            Assert.Equal("backup-skipped", apply.Recovery!.Status);
            Assert.Equal("know-how-protected", Assert.Single(apply.Recovery.Skipped)["reason"]);
            Assert.Contains("Program/Existing: know-how-protected", apply.Recovery.Warning);
            Assert.Equal(0, exports);
            Assert.Equal(0, stateReads);
            // Preview, admission, recovery inspection is not a state read, post-backup recheck.
            Assert.Equal(3, dateReads);
        }

        [Fact]
        public void A_changed_blocked_reason_is_stale_even_with_equal_dates()
        {
            var preview = Run(true, "");
            blocker = "inconsistent";
            Assert.Equal("target-changed", Assert.Throws<AdapterPreconditionException>(() => Run(false, preview.PlanHash!)).Condition);
            blocker = "";
            Assert.Equal("target-changed", Assert.Throws<AdapterPreconditionException>(() => Run(false, preview.PlanHash!)).Condition);
            Assert.Equal(0, imports);
        }

        [Fact]
        public void An_unreadable_blocked_target_issues_no_plan_and_refuses_apply_before_backup()
        {
            datesThrow = true;
            var preview = Assert.Throws<AdapterPreconditionException>(() => Run(true, ""));
            Assert.Equal("target-state-unreadable", preview.Condition);
            Assert.Equal("expectedPlanHash", preview.ParamName);
            Assert.False(preview.IsArgument);
            var apply = Assert.Throws<AdapterPreconditionException>(() => Run(false, new string('a', 64)));
            Assert.Equal("target-state-unreadable", apply.Condition);
            Assert.Equal(0, imports);
            Assert.Equal(0, directories);
            Assert.Equal(0, exports);
        }

        [Fact]
        public void Overwrite_without_a_preview_hash_is_refused_before_any_read_or_import()
        {
            blocker = "";
            var refusal = Assert.Throws<AdapterPreconditionException>(() => Run(false, ""));
            Assert.True(refusal.IsArgument);
            Assert.Equal("expectedPlanHash", refusal.ParamName);
            Assert.Contains("overwrite requires the planHash of a dryRun preview of the same call", refusal.Message);
            Assert.Equal(0, imports);
            Assert.Equal(0, stateReads + dateReads + exports + directories);
        }

        [Fact]
        public void Overwrite_with_the_preview_hash_backs_up_and_proceeds()
        {
            blocker = "";
            var preview = Run(true, "");
            Assert.Equal("available", Assert.Single(preview.Admitted!).FingerprintStatus);
            var apply = Run(false, preview.PlanHash!);
            Assert.Equal(1, imports);
            Assert.Equal(1, exports);
            Assert.Equal("backup-ready", apply.Recovery!.Status);
        }

        [Fact]
        public void Import_without_overwrite_needs_no_hash()
        {
            var apply = Run(false, "", overwrite: false);
            Assert.Equal(1, imports);
            Assert.Null(apply.Admitted);
            Assert.Null(apply.PlanHash);
            Assert.Equal(0, stateReads + dateReads + exports + directories);
        }
    }
}
