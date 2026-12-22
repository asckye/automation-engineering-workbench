using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

// Two facts about the access to TIA Portal: whether the last test connection worked, and whether TIA Portal remembers the permission (its
// AllowList entry). After "Yes" instead of "Yes to all", or when the entry could not be written, the first is true without the second. On the
// one V20 installation observed (issue #52) TIA Portal then did not ask again, so more connections brought no entry. When it asks again is
// not documented; a restart or an update of the Workbench are likely occasions.
public sealed partial class SetupWizardViewModel
{
    // Release and worker file of each connection that worked and was released without an entry.
    private readonly Dictionary<string, string> _connected = [];
    // What this window changed there and has not stored yet; null removes. Another window may have changed the file meanwhile.
    private readonly Dictionary<string, string?> _connectionEdits = [];
    // The release that connected last, until a check tells its worker file and whether TIA Portal remembers it.
    private string? _justConnected;

    private EnvironmentFinding? Access => Finding("openness-allowlist");
    private bool Connected(string release) => Access?.ReleaseWorkers.GetValueOrDefault(release) is { } worker
        && _connected.GetValueOrDefault(release) == worker;
    private static bool Remembered(string? state) => state == "match";

    /// <summary>The selected release: its worker, as it is now, connected to TIA Portal, and TIA Portal did not remember the permission.</summary>
    internal bool ConnectedWithoutEntry => Known("openness-allowlist") != null && ReleaseState("openness-allowlist") is { } state
        && !Remembered(state) && Connected(_page.Host.Release);
    /// <summary>The selected release connected in this window, but whether TIA Portal remembers it cannot be read.</summary>
    internal bool ConnectedUnread => !Checking && _justConnected == _page.Host.Release && Access != null && ReleaseState("openness-allowlist") == null;
    /// <summary>The AllowList check covers every installed release, so it needs to know whether all of them connected.</summary>
    internal AccessConnections AccessEvidence => Access is { ReleaseStates.Count: > 0 } access
        && access.ReleaseStates.All(release => Remembered(release.Value) || Connected(release.Key)) ? AccessConnections.All
        : ConnectedWithoutEntry ? AccessConnections.Selected : AccessConnections.None;

    /// <summary>An administrator can import the entry of the selected release. V16 has none to import.</summary>
    public bool CanImportAccess => ConnectedWithoutEntry
        && RegText.Contains("\\" + EnvironmentBundleFiles.WorkerExecutable(_page.Host.Release) + "\\Entry]", System.StringComparison.OrdinalIgnoreCase);
    /// <summary>That the last test connection worked, that TIA Portal may ask again and what to do then; empty when there is nothing to say.</summary>
    internal string AccessNote => !ConnectedWithoutEntry ? "" : Loc.Current.T("Env.WizardAccessNotRemembered", ReleaseName)
        + (CanImportAccess ? "\n" + Loc.Current["Env.WizardAccessImport"] : "");
    /// <summary>The same in two sentences, for the pages of the one-button setup; the step and the check row say the rest.</summary>
    internal string AccessSummary => ConnectedWithoutEntry ? Loc.Current.T("Env.OneClickAccessNote", ReleaseName) : "";
    public string AccessHelpTitle => Loc.Current[ConnectedWithoutEntry ? "Env.WizardAsksAgain" : "Env.WizardCannotConnect"];

    // A refusal or a TIA Portal that stays in use ends what an earlier connection proved.
    private void NoteConnection(string release, FirstAttachResult result)
    {
        if (result is { Outcome: FirstAttachOutcome.Connected, Released: true }) { _justConnected = release; return; }
        if (result.Outcome is not (FirstAttachOutcome.Connected or FirstAttachOutcome.AccessDenied or FirstAttachOutcome.Failed)) return;
        if (_justConnected == release) _justConnected = null;
        // Also without a mark here: another window may have stored one, and saving would bring it in.
        EditConnection(release, null);
        Save();
    }

    /// <summary>New results of the checks: a connection that just worked is stored with its worker file, unless TIA Portal remembers it. An
    /// entry that is there, wherever it came from, ends an older mark.</summary>
    internal void RememberConnection()
    {
        if (Checking || Access is not { } access) return;
        string[] remembered = _connected.Keys.Where(release => Remembered(access.ReleaseStates.GetValueOrDefault(release))).ToArray();
        foreach (string release in remembered) EditConnection(release, null);
        bool changed = remembered.Length > 0;
        if (_justConnected is { } connected && access.ReleaseWorkers.GetValueOrDefault(connected) is { } worker)
        {
            _justConnected = null;
            if (!Remembered(access.ReleaseStates.GetValueOrDefault(connected)) && !Connected(connected)) { EditConnection(connected, worker); changed = true; }
        }
        if (changed) Save();
    }

    private void EditConnection(string release, string? worker)
    {
        _connectionEdits[release] = worker;
        if (worker == null) _connected.Remove(release); else _connected[release] = worker;
    }

    private void ReadConnections(SetupConnections? stored)
    {
        _connected.Clear();
        if (stored == null || stored.User.Length == 0 || stored.User != OneClick.UserId
            || stored.Computer.Length == 0 || stored.Computer != OneClick.ComputerId()) return;
        foreach (var (release, worker) in stored.Workers) _connected[release] = worker;
    }

    // The file as another window left it, with only this window's own changes on top.
    private void MergeConnections()
    {
        if (OneClick.UserId.Length == 0 || OneClick.ComputerId().Length == 0 || Store.Load() is not { } state) return;
        ReadConnections(state.Connected);
        foreach (var (release, worker) in _connectionEdits.ToArray()) EditConnection(release, worker);
    }

    private SetupConnections? StoredConnections => _connected.Count == 0 ? null
        : new(OneClick.UserId, OneClick.ComputerId(), new Dictionary<string, string>(_connected));
}
