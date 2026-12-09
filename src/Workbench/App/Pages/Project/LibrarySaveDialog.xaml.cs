using System.Collections.Generic;
using System.Linq;
using System.Windows;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.Views;

/// <summary>A titled group of lines in the package review.</summary>
internal sealed record LibraryReviewSection(string Heading, IReadOnlyList<string> Lines);

/// <summary>"存入外挂库": the package identity before the preview, then the preview before publishing.</summary>
internal partial class LibrarySaveDialog : Window
{
    private LibrarySaveDialog(string title, string body, string action)
    {
        InitializeComponent();
        Title = title;
        Body.Text = body;
        ApplyAction.Content = action;
        Owner = Application.Current?.MainWindow is { IsVisible: true } main ? main : null;
    }

    internal static LibraryIdentity? AskIdentity(LibraryIdentity proposal)
    {
        var dialog = new LibrarySaveDialog(Loc.Current["Project.LibraryIdentityTitle"], Loc.Current["Project.LibraryIdentityBody"],
            Loc.Current["Project.LibraryPreview"]);
        dialog.PackageId.Text = proposal.PackageId;
        dialog.Version.Text = proposal.Version;
        dialog.ApplyAction.IsDefault = true;
        dialog.Loaded += (_, _) => { dialog.PackageId.Focus(); dialog.PackageId.SelectAll(); };
        return dialog.Confirm() ? new(dialog.PackageId.Text, dialog.Version.Text) : null;
    }

    internal static bool Review(LibrarySaveReview review) => ForReview(review).Confirm();

    /// <summary>The review dialog, not yet shown. The host refuses to publish empty cards or index errors, so Publish is disabled then.</summary>
    internal static LibrarySaveDialog ForReview(LibrarySaveReview review)
    {
        bool publishable = review.EmptyCards.Count == 0 && review.IndexErrors.Count == 0;
        var dialog = new LibrarySaveDialog(Loc.Current.T("Project.LibraryReviewTitle", review.PackageId, review.Version),
            publishable ? Loc.Current["Project.LibraryReviewBody"] : Loc.Current["Project.LibraryPublishBlocked"],
            Loc.Current["Project.LibraryPublish"]);
        dialog.IdentityFields.Visibility = Visibility.Collapsed;
        dialog.ReviewPanel.Visibility = Visibility.Visible;
        dialog.SectionList.ItemsSource = Sections(review);
        dialog.ApplyAction.IsEnabled = publishable;
        dialog.CancelAction.IsDefault = true;
        dialog.Loaded += (_, _) => dialog.CancelAction.Focus();
        return dialog;
    }

    internal static IReadOnlyList<LibraryReviewSection> Sections(LibrarySaveReview review)
    {
        var sections = new List<LibraryReviewSection>
        {
            new(Loc.Current["Project.LibraryBlocks"], review.Blocks),
            new(Loc.Current["Project.LibrarySources"], review.Sources.Select(file => file.Sha256 + "  " + file.Path).ToArray()),
            new(Loc.Current["Project.LibraryCards"], review.Cards.SelectMany(card => new[] { card.Kind + " " + card.Name }
                .Concat(card.Pins.Count == 0 ? ["    " + Loc.Current["Project.LibraryNoPins"]] : card.Pins.Select(pin => "    " + pin))).ToArray()),
        };
        if (review.EmptyCards.Count != 0) sections.Insert(0, new(Loc.Current["Project.LibraryEmptyCards"], review.EmptyCards));
        if (review.IndexErrors.Count != 0) sections.Add(new(Loc.Current["Project.LibraryIndexErrors"], review.IndexErrors));
        if (review.Warnings.Count != 0) sections.Add(new(Loc.Current["Project.LibraryWarnings"], review.Warnings));
        sections.Add(new("planHash", [review.PlanHash]));
        return sections;
    }

    private bool Confirm()
    {
        WorkbenchMessageBox.ShowModal(this);
        return DialogResult == true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
}
