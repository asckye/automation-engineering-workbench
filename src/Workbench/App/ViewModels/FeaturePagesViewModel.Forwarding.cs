using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

// Forwarders kept for callers (mostly the workbench GUI tests) that still address the pages through the composition.
// Each member only forwards to one page view model; the pages' property changes are raised on the composition as well.
public sealed partial class FeaturePagesViewModel
{
    // Collaboration page: calls, call detail, approvals.
    public string Release { get => CollaborationPage.Release; set => CollaborationPage.Release = value; }
    public IReadOnlyList<CallRow> Calls => CollaborationPage.Calls;
    public bool CallsEmpty => CollaborationPage.CallsEmpty;
    public string CallsCount => CollaborationPage.CallsCount;
    public string CallsTabLabel => CollaborationPage.CallsTabLabel;
    public string ApprovalsTabLabel => CollaborationPage.ApprovalsTabLabel;
    public int CallStatTotal => CollaborationPage.CallStatTotal;
    public int CallStatFailed => CollaborationPage.CallStatFailed;
    public int SuccessCount => CollaborationPage.SuccessCount;
    public int LimitedCount => CollaborationPage.LimitedCount;
    public int PartialCount => CollaborationPage.PartialCount;
    public int FailedCount => CollaborationPage.FailedCount;
    public int UnknownCount => CollaborationPage.UnknownCount;
    public bool AllCalls => CollaborationPage.AllCalls;
    public bool WriteOnly { get => CollaborationPage.WriteOnly; set => CollaborationPage.WriteOnly = value; }
    public CallResult? ResultFilter { get => CollaborationPage.ResultFilter; set => CollaborationPage.ResultFilter = value; }
    public bool FailOnly { get => CollaborationPage.FailOnly; set => CollaborationPage.FailOnly = value; }
    public bool ReleaseOnly { get => CollaborationPage.ReleaseOnly; set => CollaborationPage.ReleaseOnly = value; }
    public bool HumanOnly { get => CollaborationPage.HumanOnly; set => CollaborationPage.HumanOnly = value; }
    public bool AiOnly { get => CollaborationPage.AiOnly; set => CollaborationPage.AiOnly = value; }
    public string Search { get => CollaborationPage.Search; set => CollaborationPage.Search = value; }
    public void ClearCallFilters() => CollaborationPage.ClearCallFilters();
    public bool FollowLatest => CollaborationPage.FollowLatest;
    public void ToggleFollow() => CollaborationPage.ToggleFollow();
    public CallRow? SelectedCall => CollaborationPage.SelectedCall;
    public void OpenCall(CallRow row) => CollaborationPage.OpenCall(row);
    public string ConnectionJson => CollaborationPage.ConnectionJson;
    public IReadOnlyList<ApprovalRow> Requests => CollaborationPage.Requests;
    public IReadOnlyList<ApprovalRow> VisibleRequests => CollaborationPage.VisibleRequests;
    public ApprovalRow? SelectedRequest { get => CollaborationPage.SelectedRequest; set => CollaborationPage.SelectedRequest = value; }
    public bool HandledRequests { get => CollaborationPage.HandledRequests; set => CollaborationPage.HandledRequests = value; }
    public bool HistoryDetailOpen { get => CollaborationPage.HistoryDetailOpen; set => CollaborationPage.HistoryDetailOpen = value; }
    public bool HistoryPageSelected => CollaborationPage.HistoryPageSelected;
    public bool ShowHistoryTable => CollaborationPage.ShowHistoryTable;
    public bool RequestsEmpty => CollaborationPage.RequestsEmpty;
    public string PendingSummary => CollaborationPage.PendingSummary;
    public void OpenApprovals() => CollaborationPage.OpenApprovals();
    public void Decide(ApprovalRow row, bool approve, IReadOnlyDictionary<string, string>? values = null, bool remember = false)
        => CollaborationPage.Decide(row, approve, values, remember);
    internal void RefreshApprovalCountdowns() => CollaborationPage.RefreshApprovalCountdowns();

    // Audit page: records, verification, retention.
    public IReadOnlyList<AuditRow> AuditRows => AuditPage.AuditRows;
    public string AuditSearch { get => AuditPage.AuditSearch; set => AuditPage.AuditSearch = value; }
    public AuditRow? SelectedAudit { get => AuditPage.SelectedAudit; set => AuditPage.SelectedAudit = value; }
    public bool AuditEmpty => AuditPage.AuditEmpty;
    public string AuditEmptyText => AuditPage.AuditEmptyText;
    public bool CanVerify => AuditPage.CanVerify;
    public string ChainLabel => AuditPage.ChainLabel;
    public bool Verifying => AuditPage.Verifying;
    public bool VerificationCancelling => AuditPage.VerificationCancelling;
    public bool VerificationCancelled => AuditPage.VerificationCancelled;
    public bool ShowVerification => AuditPage.ShowVerification;
    public bool HasVerification => AuditPage.HasVerification;
    public bool VerificationBroken => AuditPage.VerificationBroken;
    public FeatureTone VerificationTone => AuditPage.VerificationTone;
    public string VerificationText => AuditPage.VerificationText;
    public long? BreakIndex => AuditPage.BreakIndex;
    public bool CanJumpToBreak => AuditPage.CanJumpToBreak;
    public string Coverage => AuditPage.Coverage;
    public void Verify() => AuditPage.Verify();
    public Task VerifyAsync() => AuditPage.VerifyAsync();
    public AuditRow? JumpToBreak() => AuditPage.JumpToBreak();
    internal Task SetRetentionAsync(int value, bool size) => AuditPage.SetRetentionAsync(value, size);

    // Check page: environment checks, diagnostics bundle.
    public IReadOnlyList<EnvironmentRow> EnvironmentRows => CheckPage.EnvironmentRows;
    public IReadOnlyList<EnvironmentRow> FailedChecks => CheckPage.FailedChecks;
    public IReadOnlyList<EnvironmentRow> AttentionChecks => CheckPage.AttentionChecks;
    public IReadOnlyList<EnvironmentRow> PassedChecks => CheckPage.PassedChecks;
    public EnvironmentRow? SelectedEnvironment { get => CheckPage.SelectedEnvironment; set => CheckPage.SelectedEnvironment = value; }
    public string EnvironmentSummary => CheckPage.EnvironmentSummary;
    public FeatureTone EnvironmentTone => CheckPage.EnvironmentTone;
    public bool EnvironmentNeedsAction => CheckPage.EnvironmentNeedsAction;
    public int EnvironmentAttentionCount => CheckPage.EnvironmentAttentionCount;
    public string EnvironmentAttention => CheckPage.EnvironmentAttention;
    public string LastEnvironmentCheck => CheckPage.LastEnvironmentCheck;
    public IReadOnlyList<KeyValuePair<string, string>> EnvironmentSnapshot => CheckPage.EnvironmentSnapshot;
    public void CopyEnvironmentSummary() => CheckPage.CopyEnvironmentSummary();
    public bool DiagnosticCanStart => CheckPage.DiagnosticCanStart;
    public bool DiagnosticIdle => CheckPage.DiagnosticIdle;
    public bool DiagnosticRunning => CheckPage.DiagnosticRunning;
    public bool DiagnosticDone => CheckPage.DiagnosticDone;
    public int DiagnosticPercent => CheckPage.DiagnosticPercent;
    public string DiagnosticPath => CheckPage.DiagnosticPath;
    public void Export() => CheckPage.Export();

    // Shared by every page (one clipboard seam, one feedback channel).
    internal Action<string> CopyText { get => CheckPage.CopyText; set => CheckPage.CopyText = value; }
    public void Copy(string text) => CheckPage.Copy(text);
    public void Run(Func<LocalizedText> action, [CallerMemberName] string source = "", ToastKind kind = ToastKind.Success)
        => CheckPage.Run(action, source, kind);
}
