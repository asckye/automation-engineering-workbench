using TiaMcp.Engine.Tests.Shared;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class WorkbenchApprovalConfirmationTests(WpfContext wpf)
{
    [Fact]
    public void Occupied_channel_has_read_only_controls_and_status_chip()
    {
        wpf.Run(() =>
        {
            string name = "Approval.Gui.Tests." + System.Guid.NewGuid().ToString("N");
            string settings = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name + ".settings");
            using var owner = new Services.ApprovalService(settings, name);
            using var other = new Services.ApprovalService(settings, name);
            var window = new MainWindow(new MainViewModel(new FakeProjectClient(), new FakeDialogService()), false, approvals: other);
            try
            {
                window.Navigate("Approvals");
                Assert.True(owner.ChannelAvailable);
                Assert.False(other.ChannelAvailable);
                Assert.False(window.ApprovalStatusButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.ApprovalsContent.DecisionArea.Visibility);
                Assert.False(window.SettingsContent.AiPanel.IsEnabled);
                Assert.Equal(Loc.Current["Shell.ApprovalUnavailable"], window.ApprovalStatusText.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Status_chip_allows_local_click_and_space_and_refuses_the_control_guard()
    {
        wpf.Run(() =>
        {
            var now = WorkbenchControlTests.TestNow;
            var guard = new ControlChannel.ControlInputGuard(() => now, () => false);
            var (window, _, _) = WorkbenchControlTests.Window(input: guard);
            try
            {
                var chip = window.ApprovalStatusButton;
                Assert.Equal(TiaMcp.Core.Protocol.WorkbenchControlStatus.Done, window.ApplyControl(WorkbenchControlTests.Request()).Status);
                Assert.True(guard.ShouldBlock(chip));
                UnifiedDesktopTests.ClickControl(chip);
                Assert.True(window.Approvals.Enabled);
                now += System.TimeSpan.FromSeconds(1);
                void Toggle(System.Action press, bool manual, string tone)
                {
                    var saved = new System.Threading.Tasks.TaskCompletionSource();
                    void OnEnabled(object sender, DependencyPropertyChangedEventArgs e)
                    {
                        if (chip.IsEnabled && window.Approvals.Enabled == manual) saved.TrySetResult();
                    }
                    chip.IsEnabledChanged += OnEnabled;
                    try { press(); WpfContext.Complete(saved.Task.WaitAsync(TestDeadlines.Hang)); }
                    finally { chip.IsEnabledChanged -= OnEnabled; }
                    Assert.Equal(manual, window.Approvals.Enabled);
                    Assert.Same(window.FindResource(tone), window.ToastDot.Fill);
                    Assert.Equal("Log", window.CurrentPage);
                }
                Toggle(() => UnifiedDesktopTests.ClickControl(chip), false, "Primer.warn");
                chip.Focus();
                Toggle(() => WpfContext.PressSpace(chip), true, "Primer.ok");
                Assert.Same(chip, System.Windows.Input.Keyboard.FocusedElement);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void Write_approval_toggles_directly_and_updates_status_indicators(AppLanguage language)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var window = CreateWindow();
            try
            {
                window.OpenSettings();
                var settings = (Views.SettingsView)window.FindName("SettingsContent");
                settings.ShowSection("AI");
                Assert.True(window.Approvals.Enabled);

                var disabled = new System.Threading.Tasks.TaskCompletionSource();
                window.Approvals.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(IApprovalService.Enabled) && !window.Approvals.Enabled) disabled.TrySetResult();
                };
                UnifiedDesktopTests.ClickControl((RadioButton)settings.FindName("ApprovalOff"));
                WpfContext.Complete(disabled.Task.WaitAsync(TestDeadlines.Hang));
                WpfContext.Drain();
                Assert.False(window.Approvals.Enabled);
                Assert.Null(window.FindName("ApprovalOffPill"));
                Assert.Equal(Loc.Current["Shell.ApprovalOffStatus"], ((TextBlock)window.FindName("ApprovalStatusText")).Text);

                var enabled = new System.Threading.Tasks.TaskCompletionSource();
                window.Approvals.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(IApprovalService.Enabled) && window.Approvals.Enabled) enabled.TrySetResult();
                };
                UnifiedDesktopTests.ClickControl((RadioButton)settings.FindName("ApprovalOn"));
                WpfContext.Complete(enabled.Task.WaitAsync(TestDeadlines.Hang));
                WpfContext.Drain();
                Assert.True(window.Approvals.Enabled);
                Assert.Equal(Loc.Current["Shell.ApprovalOnStatus"], window.ApprovalStatusText.Text);
                Assert.Equal(Loc.Current["Shell.ApprovalOnStatus"], ((TextBlock)window.FindName("ApprovalStatusText")).Text);
            }
            finally { window.Close(); }
        });
    }

    [Theory, InlineData(AppLanguage.English), InlineData(AppLanguage.Chinese)]
    public void Remembered_password_is_available_only_on_its_own_target(AppLanguage language)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var window = CreateWindow();
            try
            {
                WpfContext.ShowWindow(window);
                window.Navigate("Approvals");
                var service = (ApprovalServiceStub)window.Approvals;
                var row = FeaturePageFixtures.Request() with { CredentialReferences = ["admin"], CredentialTargetId = "first",
                    Deadline = System.DateTimeOffset.UtcNow.AddMinutes(2), CredentialPrecheckMessage = "Fixture login failed." };
                service.Credentials.Remember("admin", System.Guid.NewGuid().ToString("N"), row.CredentialTarget, row.CredentialTargetId);
                service.Receive(row with { CredentialTargetId = "second", CredentialTransportFlags = ["ignoreCertificateErrors"] });
                WpfContext.Drain();
                var drawer = window.ApprovalsContent;
                Assert.False(drawer.ApproveRequest.IsEnabled);
                Assert.True(drawer.CredentialTransportWarning.IsVisible);
                Assert.Equal(Loc.Current.T("Approval.CredentialTransportWarning", "ignoreCertificateErrors"), drawer.CredentialTransportWarning.Text);
                Assert.Empty(Assert.Single(DesktopCapture.Descendants<PasswordBox>(drawer)).Password);
                string expected = language == AppLanguage.Chinese ? $"已记住的密码属于另一个目标（{row.CredentialTarget}），请重新输入"
                    : $"The remembered password belongs to another target ({row.CredentialTarget}). Enter it again.";
                Assert.Contains(DesktopCapture.Descendants<TextBlock>(drawer), item => item.IsVisible && item.Text == expected);
                Assert.Contains(DesktopCapture.Descendants<TextBlock>(drawer), item => item.IsVisible && item.Text.Contains("Fixture login failed."));
                Assert.Null(service.Credentials.ForDecision(row with { CredentialTargetId = "second" }, null));
                Assert.True(service.Credentials.ForDecision(row, null)?.ContainsKey("admin"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Credential_card_requires_every_password_before_approve_and_clears_the_inputs()
    {
        wpf.Run(() =>
        {
            var window = CreateWindow();
            try
            {
                WpfContext.ShowWindow(window);
                window.Navigate("Approvals");
                var service = (ApprovalServiceStub)window.Approvals;
                service.Receive(FeaturePageFixtures.Request() with { Deadline = System.DateTimeOffset.UtcNow.AddMinutes(2),
                    CredentialReferences = ["first", "second"] });
                WpfContext.Drain();
                var drawer = window.ApprovalsContent;
                Assert.False(drawer.ApproveRequest.IsEnabled);
                Assert.False(drawer.RememberCredentials.IsChecked);
                Assert.True(drawer.DenyRequest.IsEnabled);
                var boxes = System.Linq.Enumerable.ToArray(DesktopCapture.Descendants<PasswordBox>(drawer));
                Assert.Equal(2, boxes.Length);
                boxes[0].Password = System.Guid.NewGuid().ToString("N");
                Assert.False(drawer.ApproveRequest.IsEnabled);
                boxes[1].Password = System.Guid.NewGuid().ToString("N");
                Assert.True(drawer.ApproveRequest.IsEnabled);
                WpfContext.WaitForDecisionGuard(drawer);
                UnifiedDesktopTests.ClickControl(drawer.ApproveRequest);
                WpfContext.Drain();
                Assert.Equal(Services.ApprovalState.Approved, Assert.Single(service.Requests).State);
                Assert.All(boxes, box => Assert.True(box.Password.Length == 0));
                Assert.Empty(service.Credentials.Names);

                const string target = "GetPlcWebVars · 127.0.0.1";
                service.Credentials.Remember("first", System.Guid.NewGuid().ToString("N"), target);
                service.Credentials.Remember("second", System.Guid.NewGuid().ToString("N"));
                window.Navigate("Settings");
                var settings = window.SettingsContent;
                settings.ShowSection("AI");
                WpfContext.Complete(settings.LoadSafetyAsync());
                WpfContext.Drain();
                Assert.Equal(new[] { "first", "second" }, System.Linq.Enumerable.Cast<string>(settings.RememberedCredentials.Items));
                string label = Loc.Current.T("Settings.CredentialTarget") + " " + target;
                var hint = Assert.Single(DesktopCapture.Descendants<TextBlock>(settings.RememberedCredentials), block => block.Text == label);
                Assert.Equal(label, System.Windows.Automation.AutomationProperties.GetName(hint));
                var remove = Assert.Single(DesktopCapture.Descendants<Button>(settings.RememberedCredentials), button => Equals(button.DataContext, "first"));
                Assert.Contains("first", System.Windows.Automation.AutomationProperties.GetName(remove));
                WpfContext.Complete(System.Threading.Tasks.Task.Run(() => service.Credentials.Remember("third", "fixture-value")));
                WpfContext.Drain();
                Assert.Equal(new[] { "first", "second", "third" }, System.Linq.Enumerable.Cast<string>(settings.RememberedCredentials.Items));
                service.Credentials.Remove("third");
                WpfContext.Drain();
                remove = Assert.Single(DesktopCapture.Descendants<Button>(settings.RememberedCredentials), button => Equals(button.DataContext, "first"));
                UnifiedDesktopTests.ClickControl(remove);
                Assert.Equal(new[] { "second" }, service.Credentials.Names);
                UnifiedDesktopTests.ClickControl(settings.ClearCredentials);
                Assert.Empty(settings.RememberedCredentials.Items);
                Assert.Empty(service.Credentials.Names);
            }
            finally { window.Close(); }
        });
    }

    private static MainWindow CreateWindow() => new(new MainViewModel(new FakeProjectClient(), new FakeDialogService()),
        false, approvals: new ApprovalServiceStub());
}
