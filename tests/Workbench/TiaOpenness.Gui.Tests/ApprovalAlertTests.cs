using System;
using System.Linq;
using System.Windows;
using TiaOpenness.Gui.Services.Stubs;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The approval notification outside the workbench: shown when none of its windows is active, and what a click restores.</summary>
[Collection(WpfCollection.Name)]
public sealed class ApprovalAlertTests(WpfContext wpf)
{
    [Fact]
    public void Request_notifies_once_while_the_open_window_is_not_active() => Run(active: false, (window, approvals, notification) =>
    {
        approvals.Receive(FeaturePageFixtures.Request()); WpfContext.Drain();
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.Equal(1, notification.Count);
        Assert.NotNull(notification.Balloon);
    });

    [Fact]
    public void Request_notifies_by_default_when_no_window_is_active() => Run(active: null, (window, approvals, notification) =>
    {
        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.DoesNotContain(Application.Current.Windows.OfType<Window>(), open => open.IsActive);
        approvals.Receive(FeaturePageFixtures.Request()); WpfContext.Drain();
        Assert.Equal(1, notification.Count);
    });

    [Fact]
    public void Clicking_the_notification_keeps_a_maximized_window_maximized() => Run(active: false, (window, approvals, notification) =>
    {
        window.WindowState = WindowState.Maximized; WpfContext.Drain();
        approvals.Receive(FeaturePageFixtures.Request()); WpfContext.Drain();
        Assert.NotNull(notification.Balloon);
        notification.ClickBalloon(); WpfContext.Drain();
        Assert.Equal(WindowState.Maximized, window.WindowState);
        AssertRequestOpen(window);
    });

    [Fact]
    public void Clicking_the_notification_restores_a_minimized_window_to_maximized() => Run(active: false, (window, approvals, notification) =>
    {
        window.WindowState = WindowState.Maximized; WpfContext.Drain();
        window.WindowState = WindowState.Minimized; WpfContext.Drain();
        approvals.Receive(FeaturePageFixtures.Request()); WpfContext.Drain();
        Assert.NotNull(notification.Balloon);
        notification.ClickBalloon(); WpfContext.Drain();
        Assert.Equal(WindowState.Maximized, window.WindowState);
        AssertRequestOpen(window);
    });

    [Fact]
    public void Request_only_shows_the_badge_while_the_workbench_is_active() => Run(active: true, (window, approvals, notification) =>
    {
        approvals.Receive(FeaturePageFixtures.Request()); WpfContext.Drain();
        Assert.Equal(Visibility.Visible, window.PendingBadge.Visibility);
        Assert.Equal(0, notification.Count);
    });

    [Fact]
    public void Notification_is_removed_when_no_request_is_pending() => Run(active: false, (window, approvals, notification) =>
    {
        approvals.Receive(FeaturePageFixtures.Request("first"));
        approvals.Receive(FeaturePageFixtures.Request("second")); WpfContext.Drain();
        Assert.True(approvals.Deny("first")); WpfContext.Drain();
        Assert.NotNull(notification.Balloon);
        Assert.True(approvals.Deny("second")); WpfContext.Drain();
        Assert.Null(notification.Balloon);
    });

    // active: whether the workbench counts as active; null keeps the default check of the product.
    private void Run(bool? active, Action<MainWindow, ApprovalServiceStub, FeaturePageFixtures.Notification> check) => wpf.Run(() =>
    {
        var approvals = FeaturePageFixtures.Approvals(false);
        var notification = new FeaturePageFixtures.Notification();
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, approvals);
        if (active is { } value) window.HasActiveWindow = () => value;
        window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment(),
            notification, () => FeaturePageFixtures.Now);
        try
        {
            WpfContext.ShowWindow(window);
            check(window, approvals, notification);
        }
        finally { window.Close(); }
    });

    private static void AssertRequestOpen(MainWindow window)
    {
        Assert.Equal("Approvals", window.CurrentPage);
        Assert.Equal("req-f379", window.Features.CollaborationPage.SelectedRequest?.Request.Id);
    }
}
