using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The Audit page (records, chain verification) and the audit retention shown in Settings.</summary>
public sealed class AuditViewModel : FeaturePageViewModel
{
    private AuditVerification? _verification;
    private IReadOnlyList<AuditEvent>? _verifiedEvents;
    private (string Chain, long Index)? _auditBreak;
    private CancellationTokenSource? _verificationCancellation;
    private bool _verificationCancelled, _verifying;
    private Task? _verificationTask;
    private string _auditSearch = "";
    private AuditRow? _selectedAudit;
    private readonly ObservableCollection<AuditRow> _auditRows = [];

    internal AuditViewModel(FeaturePageHost host) : base(host) { }

    public IAuditLogService Audit => Host.Audit;

    public IReadOnlyList<AuditRow> AuditRows => _auditRows;
    public string AuditSearch { get => _auditSearch; set { if (Set(ref _auditSearch, value)) RefreshAudit(); } }
    public AuditRow? SelectedAudit
    {
        get => _selectedAudit;
        set { if (!ReferenceEquals(_selectedAudit, value)) { _selectedAudit = value; Raise(nameof(SelectedAudit)); } }
    }
    public bool AuditEmpty => _auditRows.Count == 0;
    public string AuditEmptyDescription => Loc.Current[Audit.Events.Count == 0 ? "Audit.EmptyHelp" : "Calls.FilterHelp"];
    public bool VerificationCancelling => Verifying && _verificationCancellation?.IsCancellationRequested == true;
    public bool CanVerify => !VerificationCancelling && (Verifying || Audit.Events.Count > 0);
    public string VerifyLabel => Loc.Current[VerificationCancelling ? "Audit.Cancelling" : Verifying ? "Audit.CancelVerify" : "Audit.Verify"];
    public string ChainLabel => VerificationCancelling ? Loc.Current["Audit.Cancelling"] : Verifying ? Loc.Current.T("Audit.Verifying", VerificationProgress)
        : _verificationCancelled ? Loc.Current["Audit.Cancelled"] : _verification?.Passed switch
        {
            true => Loc.Current.T("Audit.Intact", _verification.Count),
            false => "?",
            _ => AuditHead + " ?"
        };
    public string BreakLabel => Loc.Current.T("Audit.Jump", BreakIndex);
    public string LatestAuditLabel => Loc.Current["Audit.Latest"] + " " + Math.Min(Audit.TotalCount, AuditLogService.PageSize);
    public bool VerificationCancelled => _verificationCancelled;
    public bool ShowVerification => _verification?.Passed.HasValue == true && !Verifying;
    public string AuditEmptyText => Loc.Current[Audit.Events.Count == 0 ? "Shell.AuditEmpty" : "Audit.NoMatches"];
    public string AuditCount => Loc.Current.T("Feature.Count", Audit.TotalCount.ToString("N0"));
    public bool LatestAuditPage => Audit is not AuditLogService log || log.IsLatest;
    public bool OlderAuditPage => !LatestAuditPage;
    public bool CanPageOlder => Audit is AuditLogService { HasOlder: true };
    public string AuditHead => Audit.Events.MaxBy(record => record.Index) is { } last ? $"SHA-256 · #{last.Index}" : "SHA-256";
    public bool HasVerification => _verification != null;
    public bool VerificationBroken => _verification?.Passed == false;
    public FeatureTone VerificationTone => _verification?.Passed switch { true => FeatureTone.Success, false => FeatureTone.Warning, _ => FeatureTone.Muted };
    public string VerificationSummary => _verification?.Passed switch
    {
        true => Loc.Current.T("Audit.Pass", _verification.Count.ToString("N0")),
        false => Loc.Current.T("Audit.Break", _verification.BreakIndex),
        _ => ""
    };
    public string VerificationText => _verification?.Chains.Count > 0
        ? string.Join(" · ", _verification.Chains.Select(chain => (chain.Passed
            ? Loc.Current.T("Audit.Pass", chain.Count.ToString("N0")) : Loc.Current.T("Audit.Break", chain.BreakIndex))
            + " · " + chain.Chain + (chain.File == null ? "" : " · " + chain.File)))
        : _verification?.Passed switch
        {
            true => Loc.Current.T("Audit.Pass", _verification.Count.ToString("N0")),
            false => Loc.Current.T("Audit.Break", _verification.BreakIndex),
            _ => Loc.Current["Audit.NotVerified"],
        };
    public long? BreakIndex => _verification?.BreakIndex;
    private AuditEvent? BrokenRecord => Audit.Events.TakeLast(AuditLogService.PageSize).FirstOrDefault(entry => entry.Index == BreakIndex
        && (_verification?.Chain == null || entry.Chain == _verification.Chain));
    public bool CanJumpToBreak => VerificationBroken && BrokenRecord != null;
    private int JournalSlots => Math.Max(1, Audit.Usage?.Journals ?? 0) * RetentionCopies;
    public bool HasJournalUsage => Audit.Usage.HasValue;
    public double JournalPercent => Audit.Usage is { } usage ? Math.Min(100, usage.Bytes * 100d / (1048576d * RetentionSize * JournalSlots)) : 0;
    public string JournalUsageLabel => Audit.Usage is { } usage
        ? Loc.Current.T("Settings.JournalUsage", usage.Bytes / 1048576d, (long)RetentionSize * JournalSlots, usage.Files, JournalSlots)
        : Loc.Current["Settings.JournalUnavailable"];
    public string Coverage => Audit.Coverage.Resolve();
    public int RetentionSize => Audit.FileSizeMb;
    public int RetentionCopies => Audit.Copies;
    public bool Verifying => _verifying;
    public int VerificationProgress { get; private set; }
    public void Verify()
    {
        if (!Verifying) { _ = VerifyAsync(); return; }
        _verificationCancellation?.Cancel();
        Notify(nameof(VerificationCancelling), nameof(CanVerify), nameof(VerifyLabel), nameof(ChainLabel));
    }
    public Task VerifyAsync() => _verificationTask is { IsCompleted: false } ? _verificationTask : _verificationTask = VerifyCoreAsync();
    private async Task VerifyCoreAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _verificationCancellation = cancellation;
        _verificationCancelled = false;
        _verifying = true;
        VerificationProgress = 0;
        Notify(nameof(Verifying), nameof(VerificationProgress), nameof(CanVerify), nameof(ShowVerification), nameof(VerifyLabel), nameof(ChainLabel));
        try
        {
            var result = await Task.Run(() => Audit is AuditLogService service
                ? service.Verify(percent => Dispatch(() =>
                {
                    if (!ReferenceEquals(_verificationCancellation, cancellation) || cancellation.IsCancellationRequested) return;
                    VerificationProgress = percent;
                    Notify(nameof(VerificationProgress), nameof(ChainLabel));
                }), cancellation.Token) : Audit.Verify(), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _verification = result;
            _verifiedEvents = Audit.Events;
            var broken = BrokenRecord;
            _auditBreak = broken == null ? null : (broken.Chain, broken.Index);
            RefreshAudit(); NotifyVerification();
            RaiseFeedback(new(LocalizedText.Literal(VerificationText),
                _verification.Passed switch { true => ToastKind.Success, false => ToastKind.Error, null => ToastKind.Info }, "verify",
                CanJumpToBreak ? () => RequestDrawer("AuditBreak") : null,
                LocalizedText.Key("Audit.LocateBreak", BreakIndex), VerificationBroken));
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token && cancellation.IsCancellationRequested)
        {
            _verificationCancelled = true;
            if (_verification != null)
            {
                ClearVerification();
                if (!Host.Disposed) RefreshAudit();
            }
            if (!Host.Disposed) RaiseFeedback(new(LocalizedText.Key("Audit.Cancelled"), ToastKind.Info, "verify"));
        }
        catch (Exception ex) { RaiseFeedback(new(LocalizedText.Literal(ex.Message), ToastKind.Error, "verify")); }
        finally
        {
            _verificationCancellation = null;
            _verifying = false;
            Notify(nameof(Verifying), nameof(VerificationCancelling), nameof(CanVerify), nameof(ShowVerification), nameof(ChainLabel), nameof(VerifyLabel),
                nameof(VerificationCancelled));
        }
    }
    public AuditRow? JumpToBreak()
    {
        var broken = BrokenRecord;
        if (broken == null) return null;
        _auditBreak = (broken.Chain, broken.Index);
        if (_auditSearch.Length != 0) { _auditSearch = ""; Raise(nameof(AuditSearch)); }
        RefreshAudit();
        SelectedAudit = AuditRows.First(r => r.Selected);
        return SelectedAudit;
    }
    public void SetRetention(int value, bool size) => _ = SetRetentionAsync(value, size);
    internal async Task SetRetentionAsync(int value, bool size)
    {
        try
        {
            await Task.Run(() => { if (size) Audit.FileSizeMb = value; else Audit.Copies = value; });
            RaiseFeedback(new(LocalizedText.Key("Toast.Saved"), ToastKind.Success, "retention"));
        }
        catch (Exception ex) { RaiseFeedback(new(LocalizedText.Literal(ex.Message), ToastKind.Error, "retention")); }
    }

    /// <summary>The Audit page became visible: reload the records and the retention summary.</summary>
    internal void ShowPage()
    {
        if (!Host.AuditVisible) return;
        RefreshAudit(); Notify(nameof(Coverage), nameof(RetentionSize), nameof(RetentionCopies));
    }

    internal override void Flush()
    {
        if (!Host.IsDirty(Audit)) return;
        if (Host.AuditVisible && Host.Changed(Audit, nameof(IAuditLogService.Events)))
        {
            RefreshAudit();
        }
        if (Host.Changed(Audit, nameof(IAuditLogService.TotalCount))) Notify(nameof(AuditCount), nameof(LatestAuditLabel));
        if (Host.Changed(Audit, nameof(IAuditLogService.Coverage))) Raise(nameof(Coverage));
        if (Host.Changed(Audit, nameof(IAuditLogService.FileSizeMb), nameof(IAuditLogService.Copies))) Notify(nameof(RetentionSize), nameof(RetentionCopies));
        if (Host.Changed(Audit, nameof(IAuditLogService.Usage), nameof(IAuditLogService.FileSizeMb), nameof(IAuditLogService.Copies)))
            Notify(nameof(JournalUsageLabel), nameof(JournalPercent), nameof(HasJournalUsage));
    }

    internal override void OnLanguageChanged()
    {
        RefreshAudit(languageChanged: true);
        Notify(nameof(AuditCount), nameof(JournalUsageLabel), nameof(Coverage), nameof(VerifyLabel));
        NotifyVerification();
    }

    internal void RefreshAudit(bool languageChanged = false)
    {
        var selection = SelectedAudit?.Record;
        if (languageChanged) _auditRows.Clear();
        var events = Audit.Events;
        if (_verification != null && !ReferenceEquals(_verifiedEvents, events)) ClearVerification();
        var page = events.TakeLast(AuditLogService.PageSize).ToArray();
        // Resolve the actual predecessor before filtering. The link claimed by a record is not proof that its predecessor is loaded.
        var byIndex = page.ToDictionary(e => (e.Chain, e.Index));
        var old = _auditRows.ToDictionary(r => (r.Record.Chain, r.Record.Index));
        var query = AuditSearch.Trim();
        var next = new List<AuditRow>(page.Length);
        foreach (var entry in page.OrderByDescending(e => e.Index))
        {
            var key = (entry.Chain, entry.Index);
            var previous = byIndex.GetValueOrDefault((entry.Chain, entry.Index - 1));
            string previousHash = string.IsNullOrEmpty(previous?.Hash) ? "—" : previous.Hash;
            bool isBreak = key == _auditBreak;
            if (!old.TryGetValue(key, out var row) || row.Record != entry || row.Selected != isBreak || row.PreviousHash != previousHash)
                row = new AuditRow(entry, isBreak) { PreviousHash = previousHash };
            if (row.Matches(query)) next.Add(row);
        }
        Sync(_auditRows, next);
        SelectedAudit = next.FirstOrDefault(r => r.Record.Chain == selection?.Chain && r.Record.Index == selection?.Index) ?? next.FirstOrDefault();
        Notify(nameof(CanVerify), nameof(AuditEmpty), nameof(AuditEmptyText), nameof(AuditEmptyDescription), nameof(AuditCount), nameof(AuditHead),
            nameof(ChainLabel), nameof(VerifyLabel), nameof(LatestAuditLabel), nameof(LatestAuditPage), nameof(OlderAuditPage), nameof(CanPageOlder));
    }
    private void ClearVerification()
    {
        _verification = null;
        _verifiedEvents = null;
        _auditBreak = null;
        NotifyVerification();
    }
    private void NotifyVerification() =>
        Notify(nameof(ShowVerification), nameof(HasVerification), nameof(VerificationBroken),
            nameof(ChainLabel), nameof(BreakLabel), nameof(VerificationTone), nameof(VerificationText), nameof(VerificationSummary),
            nameof(BreakIndex), nameof(CanJumpToBreak));
    internal override void OnDisposed() => _verificationCancellation?.Cancel();
}
