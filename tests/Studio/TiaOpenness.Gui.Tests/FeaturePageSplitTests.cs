using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The feature pages are split into one view model per page; the composition only composes and forwards.</summary>
[Collection(WpfCollection.Name)]
public sealed class FeaturePageSplitTests(WpfContext wpf)
{
    [Fact]
    public void Each_feature_page_view_is_bound_to_its_page_view_model()
    {
        wpf.Run(() =>
        {
            var window = new MainWindow(ProjectPageTestSupport.Model(), false, FeaturePageFixtures.Approvals(false), new FeaturePageFixtures.Diagnostics());
            try
            {
                window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
                var features = window.Features;
                Assert.Same(features.CollaborationPage, Assert.IsType<CollaborationViewModel>(window.CallsContent.DataContext));
                Assert.Same(features.CollaborationPage, Assert.IsType<CollaborationViewModel>(window.ApprovalsContent.DataContext));
                Assert.Same(features.CollaborationPage, Assert.IsType<CollaborationViewModel>(window.CallDetailContent.DataContext));
                Assert.Same(features.CollaborationPage,
                    Assert.IsType<CollaborationViewModel>(((FrameworkElement)window.FindName("DrawerHeading")).DataContext));
                Assert.Same(features.AuditPage, Assert.IsType<AuditViewModel>(window.AuditContent.DataContext));
                Assert.Same(features.CheckPage, Assert.IsType<CheckViewModel>(window.EnvironmentContent.DataContext));
                Assert.Same(features.CheckPage, Assert.IsType<CheckViewModel>(window.OperationsContent.Options.RunEnvironmentItem.DataContext));
                Assert.Same(features.CheckPage, Assert.IsType<CheckViewModel>(window.DiagnosticProgressCard.DataContext));
                Assert.Same(features.CheckPage, Assert.IsType<CheckViewModel>(window.SettingsContent.StorageTools.DataContext));
                Assert.Same(features.AuditPage, Assert.IsType<AuditViewModel>(window.SettingsContent.RetentionDetails.DataContext));
                Assert.Same(features.AuditPage, Assert.IsType<AuditViewModel>(window.SettingsContent.RetentionUsageBar.DataContext));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Composition_holds_no_state_of_its_own()
    {
        var fields = typeof(FeaturePagesViewModel).GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        Assert.NotEmpty(fields);
        Assert.All(fields, field =>
        {
            Assert.False(field.IsStatic, field.Name);
            Assert.True(typeof(FeaturePageViewModel).IsAssignableFrom(field.FieldType), field.Name + " : " + field.FieldType.Name);
        });
        Assert.Equal(["AuditViewModel", "CheckViewModel", "CollaborationViewModel"],
            fields.Select(field => field.FieldType.Name).Order().ToArray());
    }

    [Fact]
    public void Composition_raises_every_page_property_change_with_the_same_name()
    {
        wpf.Run(() =>
        {
            using var model = new FeaturePagesViewModel(FeaturePageFixtures.Approvals(), new FeaturePageFixtures.Journal(),
                new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment(), new FeaturePageFixtures.Diagnostics(),
                () => FeaturePageFixtures.Now);
            var pages = new List<string>();
            var composed = new List<string>();
            foreach (INotifyPropertyChanged page in new FeaturePageViewModel[] { model.CollaborationPage, model.AuditPage, model.CheckPage })
                page.PropertyChanged += (_, e) => pages.Add(e.PropertyName ?? "");
            model.PropertyChanged += (_, e) => composed.Add(e.PropertyName ?? "");
            model.SetVisibility(true, true, true);
            model.CollaborationPage.Release = model.CollaborationPage.Release == "16" ? "17" : "16";
            model.AuditPage.AuditSearch = "x";
            model.CheckPage.SelectedEnvironment = model.CheckPage.EnvironmentRows.Last();
            Assert.NotEmpty(pages);
            Assert.Equal(pages, composed);
            Assert.Contains(nameof(CheckViewModel.EnvironmentSnapshot), composed);
            Assert.Contains(nameof(CollaborationViewModel.ReleaseFilter), composed);
        });
    }
}
