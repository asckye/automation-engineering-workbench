using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

public enum FeatureTone { Normal, Muted, Accent, Warning, Success, Unchecked, Error }

public enum ToastKind { Success, Warning, Error, Info }
public readonly record struct FeatureFeedback(LocalizedText Message, ToastKind Kind = ToastKind.Success, string Source = "feature",
    Action? Action = null, LocalizedText ActionLabel = default, bool Sticky = false);

/// <summary>
/// The base of the Collaboration, Audit and Check page view models: the shared <see cref="FeaturePageHost"/> (services,
/// dispatcher, visibility, coalesced refresh) plus feedback, copying and list synchronisation.
/// </summary>
public abstract class FeaturePageViewModel : ObservableObject
{
    private protected FeaturePageViewModel(FeaturePageHost host)
    {
        Host = host;
        host.Add(this);
    }

    internal FeaturePageHost Host { get; }
    internal Action<string> CopyText { get => Host.CopyText; set => Host.CopyText = value; }

    public void Copy(string text) => Run(() => { CopyText(text); return LocalizedText.Key("Toast.Copied"); });
    public void Run(Func<LocalizedText> action, [CallerMemberName] string source = "", ToastKind kind = ToastKind.Success)
        => RunFeedback(() => new(action(), kind), source);

    /// <summary>Runs <paramref name="action"/>, turns an exception into an error toast, and shows a non-empty result.</summary>
    private protected void RunFeedback(Func<FeatureFeedback> action, string source, Action<FeatureFeedback>? record = null)
    {
        try { Publish(action() with { Source = source }); }
        catch (Exception ex) { Publish(new(LocalizedText.Literal(ex.Message), ToastKind.Error, source)); }

        void Publish(FeatureFeedback result)
        {
            record?.Invoke(result);
            if (result.Message.Resolve().Length > 0) RaiseFeedback(result);
        }
    }

    private protected void RaiseFeedback(FeatureFeedback feedback) => Host.Publish(this, feedback);
    private protected void RequestDrawer(string drawer) => Host.RequestDrawer(this, drawer);
    private protected void Dispatch(Action action) => Host.Dispatch(action);
    private protected void Notify(params string[] names) { foreach (string name in names) Raise(name); }

    /// <summary>Called once per coalesced refresh, while <see cref="FeaturePageHost.Changed"/> describes the service changes.</summary>
    internal abstract void Flush();
    internal abstract void OnLanguageChanged();
    internal virtual void OnReleaseChanged() { }
    internal virtual void OnDisposed() { }

    private protected static void Sync<T>(ObservableCollection<T> rows, IReadOnlyList<T> next) where T : class
    {
        var keep = next.ToHashSet();
        for (int i = rows.Count - 1; i >= 0; i--) if (!keep.Contains(rows[i])) rows.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            if (i < rows.Count && ReferenceEquals(rows[i], next[i])) continue;
            int existing = rows.IndexOf(next[i]);
            if (existing >= 0) rows.Move(existing, i); else rows.Insert(i, next[i]);
        }
    }
}

internal static class ActorDisplay
{
    internal static string Name(string? actor) => actor switch
    { "mcp" => Loc.Current["Actor.AI"], "workbench" => Loc.Current["Actor.Human"], _ => Loc.Current["Actor.Unrecorded"] };
    internal static string Client(string? actor) => actor == "workbench" ? Loc.Current["Actor.Workbench"] : Loc.Current["Actor.McpClient"];
}
