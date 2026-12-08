using System;
using System.ComponentModel;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>
/// Composes the Collaboration, Audit and Check page view models over one <see cref="FeaturePageHost"/> and runs the
/// operations that span pages (visibility, lifetime). It holds no state of its own: every field is a page view model.
/// Members below the page operations only forward to a page; property changes of every page are raised here too.
/// </summary>
public sealed partial class FeaturePagesViewModel : ObservableObject, IDisposable
{
    public FeaturePagesViewModel(IApprovalService approvals, ICallJournalService journal, IAuditLogService audit,
        IEnvironmentCheckService environment, IDiagnosticBundleService diagnostics, Func<DateTimeOffset>? now = null)
    {
        var host = new FeaturePageHost(approvals, journal, audit, environment, diagnostics, now);
        CollaborationPage = new CollaborationViewModel(host);
        AuditPage = new AuditViewModel(host);
        CheckPage = new CheckViewModel(host);
        CollaborationPage.PropertyChanged += OnPageChanged;
        AuditPage.PropertyChanged += OnPageChanged;
        CheckPage.PropertyChanged += OnPageChanged;
        host.Start();
        CheckPage.LoadEnvironment();
        CollaborationPage.RefreshCalls(); CollaborationPage.RefreshRequests(); AuditPage.RefreshAudit();
        CollaborationPage.RefreshConnection(); CollaborationPage.UpdateTimer();
    }

    public CollaborationViewModel CollaborationPage { get; }
    public AuditViewModel AuditPage { get; }
    public CheckViewModel CheckPage { get; }
    private FeaturePageHost Host => CollaborationPage.Host;

    public IApprovalService Approvals => Host.Approvals;
    public ICallJournalService Journal => Host.Journal;
    public IAuditLogService Audit => Host.Audit;
    public IEnvironmentCheckService Environment => Host.Environment;
    public IDiagnosticBundleService Diagnostics => Host.Diagnostics;
    public event EventHandler<string>? DrawerRequested { add => Host.DrawerRequested += value; remove => Host.DrawerRequested -= value; }
    public event EventHandler<FeatureFeedback>? Feedback { add => Host.Feedback += value; remove => Host.Feedback -= value; }
    internal event Action<CallRecord>? CallCompleted
    {
        add => CollaborationPage.CallCompleted += value;
        remove => CollaborationPage.CallCompleted -= value;
    }
    /// <summary>Coalesced refreshes so far (one per dispatcher turn with service changes).</summary>
    public long RefreshCount => Host.RefreshCount;

    /// <summary>Tells the pages which of them are on screen; hidden pages stop reading and projecting their services.</summary>
    public void SetVisibility(bool calls, bool audit, bool drawer, bool detail = false)
    {
        Host.SetVisibility(calls, audit, drawer, detail);
        CollaborationPage.ShowPages();
        AuditPage.ShowPage();
        CollaborationPage.ShowRequests();
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e) => Raise(e.PropertyName);

    public void Dispose() => Host.Dispose();
}
