using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

public partial class ApprovalsDrawer : UserControl
{
    private readonly Dictionary<string, PasswordBox> entries = new(StringComparer.Ordinal);
    private ApprovalRow? _row, _confirming;
    private ModalPane? _confirmationFocus;
    private Window? _owner;
    internal ControlChannel.ControlInputGuard DecisionGuard { get; set; } = new();
    private long decisionVersion;
    private long? mouseVersion, releaseVersion, spaceVersion;

    public ApprovalsDrawer()
    {
        InitializeComponent(); DataContext = null;
        CommandBindings.Add(new CommandBinding(_openHistory, (_, _) => Model.HandledRequests = true));
        DataContextChanged += OnModelChanged;
        Unloaded += OnUnloaded;
        Loaded += OnLoaded;
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { DecisionChanged(); ShowCredentialFields(); }
            else { CloseConfirmation(); ClearCredentialFields(); }
        };
        foreach (var button in new[] { ApproveRequest, DenyRequest, ConfirmDestructive })
        {
            button.PreviewMouseLeftButtonDown += (_, _) => mouseVersion = PressVersion;
            button.PreviewMouseLeftButtonUp += (_, _) => releaseVersion = mouseVersion;
            // Button releases capture before raising Click on a normal mouse-up.
            button.LostMouseCapture += (_, _) => mouseVersion = null;
            button.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space && !e.IsRepeat) spaceVersion = PressVersion; };
            // The Button class handler raises Click before these release handlers clear the matching press.
            button.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, e) =>
            { if (e.ChangedButton == MouseButton.Left) releaseVersion = mouseVersion = null; }), true);
            button.AddHandler(Keyboard.KeyUpEvent, new KeyEventHandler((_, e) =>
            { if (e.Key == Key.Space) spaceVersion = null; }), true);
            button.LostKeyboardFocus += (_, _) => spaceVersion = null;
        }
    }
    private readonly RoutedCommand _openHistory = new();
    internal RadioButton PendingTab => (RadioButton)AgentTabs.ContentTemplate.FindName(nameof(PendingTab), AgentTabs);
    internal RadioButton HistoryTab => (RadioButton)AgentTabs.ContentTemplate.FindName(nameof(HistoryTab), AgentTabs);
    private void OnHistoryTab(object sender, RoutedEventArgs e)
    {
        Model.HandledRequests = true;
        Model.HistoryDetailOpen = false;
    }
    private void OnHistorySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HistoryList.View is not GridView grid || grid.Columns.Count != 6) return;
        double flexible = Math.Max(0, e.NewSize.Width - 92 - 86 - 6 - SystemParameters.VerticalScrollBarWidth);
        grid.Columns[0].Width = 92;
        grid.Columns[1].Width = flexible * .32;
        grid.Columns[2].Width = flexible * .22;
        grid.Columns[3].Width = flexible * .22;
        grid.Columns[4].Width = 86;
        grid.Columns[5].Width = flexible * .24;
    }
    private void OnHistoryReview(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is ApprovalRow { Pending: false } row) FocusRequest(row.Request.Id);
    }
    private void OnHistoryAudit(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (button.DataContext is not ApprovalRow { AuditDecision: { } record }) return;
        WorkbenchCommands.Navigate.Execute(button.CommandParameter, button);
        if (Window.GetWindow(this) is not MainWindow { CurrentPage: "Audit" } window) return;
        var audit = (AuditViewModel)window.AuditContent.DataContext;
        audit.AuditSearch = "";
        if (audit.AuditRows.FirstOrDefault(row => row.Record == record) is not { } found) return;
        audit.SelectedAudit = found;
        window.AuditContent.DetailsToggle.IsChecked = true;
        window.AuditContent.AuditList.ScrollIntoView(found);
    }
    private CollaborationViewModel Model => (CollaborationViewModel)DataContext;
    private void DecisionChanged() { decisionVersion++; DecisionGuard.UiChanged(); }
    private long PressVersion => GuardedByTime ? -1 : decisionVersion;
    private bool Guarded => GuardedByTime || (releaseVersion ?? mouseVersion ?? decisionVersion) != decisionVersion
        || (spaceVersion ?? decisionVersion) != decisionVersion;
    private bool GuardedByTime => DecisionGuard.ClickGuardActive || (Window.GetWindow(this) as MainWindow)?.ControlGuard.ClickGuardActive == true;
    private void OnApprove(object sender, RoutedEventArgs e)
    {
        if (Guarded || !CredentialGate.IsEnabled || _row is not { CanDecide: true } row) return;
        if (!row.Destructive) { Approve(row); return; }
        _confirming = row;
        ConfirmationSheet.Visibility = Visibility.Visible;
        _confirmationFocus = new ModalPane(ConfirmationSheet, CancelDestructive, CloseConfirmation);
    }
    private void OnDeny(object sender, RoutedEventArgs e) { if (!Guarded && _row is { CanDecide: true } row) Model.Decide(row, false); }
    private void OnConfirmDestructive(object sender, RoutedEventArgs e)
    {
        if (Guarded) return;
        var row = _confirming;
        CloseConfirmation();
        if (row is { CanDecide: true } && ReferenceEquals(row, _row) && CredentialGate.IsEnabled) Approve(row);
    }
    private void ClearCredentialFields()
    {
        foreach (var box in entries.Values) box.Clear();
        entries.Clear();
        CredentialFields.Children.Clear();
        CredentialSection.Visibility = Visibility.Collapsed;
        RememberCredentials.IsChecked = false;
    }

    private void ShowCredentialFields()
    {
        ClearCredentialFields();
        if (_row is { Pending: true } row && IsVisible && row.Request.CredentialReferences.Count > 0)
        {
            var flags = row.Request.CredentialTransportFlags;
            CredentialTransportWarning.Text = flags.Count == 0 ? "" : Loc.Current.T("Approval.CredentialTransportWarning", string.Join(", ", flags));
            CredentialTransportWarning.Visibility = flags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            CredentialPrecheck.Text = row.Request.CredentialPrecheckMessage is string message ? Loc.Current.T("Approval.CredentialPrecheck", message) : "";
            CredentialPrecheck.Visibility = CredentialPrecheck.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var template = (DataTemplate)FindResource("CredentialField");
            foreach (string name in row.Request.CredentialReferences)
            {
                var field = (FrameworkElement)template.LoadContent();
                field.DataContext = name;
                var box = (PasswordBox)field.FindName("Entry");
                var saved = (TextBlock)field.FindName("Saved");
                if (Model.Approvals.Credentials.Contains(name) && !Model.Approvals.Credentials.Matches(name, row.Request))
                    saved.Text = Loc.Current.T("Approval.CredentialOtherTarget", Model.Approvals.Credentials.Target(name));
                saved.Visibility = Model.Approvals.Credentials.Contains(name) ? Visibility.Visible : Visibility.Collapsed;
                entries.Add(name, box);
                CredentialFields.Children.Add(field);
            }
            CredentialSection.Visibility = Visibility.Visible;
        }
        UpdateCredentialGate();
    }

    private void UpdateCredentialGate()
    {
        CredentialGate.IsEnabled = _row == null || _row.Request.CredentialReferences.All(name =>
            entries.TryGetValue(name, out var box) && (HasPassword(box) || Model.Approvals.Credentials.Matches(name, _row.Request)));
    }

    private static bool HasPassword(PasswordBox box)
    {
        using var value = box.SecurePassword;
        return value.Length > 0;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => UpdateCredentialGate();

    private void Approve(ApprovalRow row)
    {
        if (entries.Count == 0) { Model.Decide(row, true); return; }
        var typed = entries.Where(entry => HasPassword(entry.Value)).ToDictionary(entry => entry.Key, entry => entry.Value.Password);
        try { Model.Decide(row, true, typed, RememberCredentials.IsChecked == true); }
        finally { typed.Clear(); ShowCredentialFields(); }
    }

    private void OnCancelDestructive(object sender, RoutedEventArgs e) => CloseConfirmation();
    private void CloseConfirmation()
    {
        ConfirmationSheet.Visibility = Visibility.Collapsed;
        _confirmationFocus?.Dispose(); _confirmationFocus = null; _confirming = null;
    }
    private void OnDecisionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { OnEscape(sender, e); return; }
        if (e.Key != Key.Enter && !(e.Key == Key.System && e.SystemKey == Key.Enter)) return;
        // Enter always takes the safe path, even with focus on either approval button.
        if (_confirming != null) { e.Handled = true; CloseConfirmation(); }
        else if (!Model.HandledRequests && _row is { Pending: true })
        { e.Handled = true; if ((_row.Destructive || DenyRequest.IsKeyboardFocusWithin) && !Guarded) Model.Decide(_row, false); }
    }
    private void OnModelChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is CollaborationViewModel previous) previous.PropertyChanged -= OnModelPropertyChanged;
        if (e.NewValue is CollaborationViewModel model) model.PropertyChanged += OnModelPropertyChanged;
        EmptyRequests.ActionCommand = e.NewValue is CollaborationViewModel { HandledRequests: false } ? _openHistory : null;
        SelectRow();
    }
    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollaborationViewModel.Requests) && IsVisible) DecisionChanged();
        if (e.PropertyName == nameof(CollaborationViewModel.SelectedRequest)) SelectRow();
        if (e.PropertyName == nameof(CollaborationViewModel.HandledRequests))
            EmptyRequests.ActionCommand = Model.HandledRequests ? null : _openHistory;
    }
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RequestList.SelectedItem is ApprovalRow row && DataContext is CollaborationViewModel model && row != model.SelectedRequest)
        {
            model.HandledRequests = !row.Pending;
            model.SelectedRequest = row;
            model.HistoryDetailOpen = !row.Pending;
        }
    }
    private void OnRequestPressed(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject target
            && ItemsControl.ContainerFromElement(RequestList, target) is ListBoxItem { DataContext: ApprovalRow row })
            Model.ClearDecisionForSelection(row);
    }

    private void SelectRow()
    {
        var next = (DataContext as CollaborationViewModel)?.SelectedRequest;
        if (ReferenceEquals(next, _row)) return;
        DecisionChanged();
        CloseConfirmation();
        if (_row != null) { _row.CountdownThreshold -= OnCountdownThreshold; _row.PropertyChanged -= OnRowChanged; }
        _row = next;
        ShowCredentialFields();
        CountdownCaption.ClearValue(System.Windows.Automation.AutomationProperties.NameProperty);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(CountdownCaption, System.Windows.Automation.AutomationLiveSetting.Off);
        if (_row != null) { _row.CountdownThreshold += OnCountdownThreshold; _row.PropertyChanged += OnRowChanged; }
        DetailScroll?.ScrollToTop();
    }
    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ApprovalRow.Request) && _row?.Pending != true) ClearCredentialFields();
        if (e.PropertyName == nameof(ApprovalRow.CanDecide) && _confirming is { CanDecide: false }) CloseConfirmation();
    }
    private void OnCountdownThreshold(object? sender, int seconds)
    {
        if (!IsVisible || _row?.Pending != true) return;
        System.Windows.Automation.AutomationProperties.SetName(CountdownCaption, Loc.Current.T("Approval.CountdownAnnouncement", seconds));
        AccessibleStatus.Announce(CountdownCaption);
    }
    internal void FocusRequest(string id)
    {
        var request = System.Linq.Enumerable.FirstOrDefault(Model.Requests, r => r.Request.Id == id);
        if (request == null) return;
        if (!request.Pending && !request.MatchesHistory(Model.HistorySearch.Trim())) Model.HistorySearch = "";
        Model.HandledRequests = !request.Pending;
        Model.SelectedRequest = request;
        Model.HistoryDetailOpen = !request.Pending;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (IsVisible && _row?.Request.Id == id) RequestTitle.Focus(); }));
    }
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SelectRow();
        _owner = Window.GetWindow(this);
        if (_owner != null) _owner.KeyDown += OnEscape;
    }
    private void OnEscape(object sender, KeyEventArgs e)
    {
        // The shell heading can retain focus. Bubble unhandled Escape after other controls have had their turn.
        if (e.Key != Key.Escape || !IsVisible || !IsEnabled || _confirming != null || _row is not { Destructive: true, CanDecide: true } row) return;
        e.Handled = true;
        if (!Guarded) Model.Decide(row, false);
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_owner != null) _owner.KeyDown -= OnEscape;
        _owner = null;
        ClearCredentialFields();
        CloseConfirmation();
        if (_row != null) { _row.CountdownThreshold -= OnCountdownThreshold; _row.PropertyChanged -= OnRowChanged; _row = null; }
    }
    private void OnPlan(object sender, RoutedEventArgs e)
    {
        var row = (ApprovalRow)((Button)sender).DataContext;
        row.PlanOpen = !row.PlanOpen;
    }
}
