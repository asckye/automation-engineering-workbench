using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

public sealed record EnvironmentGroupRow(EnvironmentGroup Group)
{
    public string Name => Group.Name.Resolve();
    public string Summary => CheckViewModel.CheckSummary(Group.Rows);
    public FeatureTone Tone => CheckViewModel.CheckTone(Group.Rows);
    public IReadOnlyList<EnvironmentRow> Rows => Group.Rows.Select(r => new EnvironmentRow(r) { Category = Name }).ToArray();
}

public sealed record EnvironmentRow(EnvironmentCheck Check)
{
    public string Category { get; init; } = "";
    public string Name => Check.Name.Resolve();
    public string Result => Check.Result.Resolve();
    public bool Passed => Check.Status == CheckStatus.Pass;
    public bool ShowResult => !Passed || Result != Status;
    public string Status => Loc.Current[Check.Status switch
    {
        CheckStatus.Pass => "Env.Passed", CheckStatus.Warn => "Env.StatusWarning", CheckStatus.Fail => "Env.Failed",
        CheckStatus.Checking => "Env.Checking", _ => "Env.Unchecked",
    }];
    public string Fix => Check.FixAction.Resolve();
    public string FixName => Check.Issue is { Endpoint: not null } issue ? issue.ActionName : Fix;
    public string Detail => Check.Detail.Resolve();
    public bool ShowManual => !Passed && Detail.Length > 0;
    public bool HasFix => Warning && Check.CanRepair;
    public FeatureTone ResultTone => Warning ? FeatureTone.Warning : FeatureTone.Muted;
    public bool Warning => Check.Status is CheckStatus.Warn or CheckStatus.Fail;
    public FeatureTone Tone => Check.Status switch
    {
        CheckStatus.Pass => FeatureTone.Success, CheckStatus.Checking => FeatureTone.Accent,
        CheckStatus.Unchecked => FeatureTone.Unchecked, _ => FeatureTone.Warning,
    };
}
