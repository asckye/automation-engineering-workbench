namespace TiaMcp.ReleaseTool;

internal static class GuiTestDesktop
{
    internal const string EnvironmentKey = "TIA_MCP_GUI_TEST_DESKTOP";

    // configuration-page shows the real configuration window (ConfigurationView.CapturePage calls Window.Show).
    internal static bool RequiresIsolation(string name) => name is "workbench-gui" or "configuration-page"
        || DerivedSuiteGates.Supersets.GetValueOrDefault(name) == "workbench-gui";

    internal static IDictionary<string, string?>? EnvironmentFor(string name, IDictionary<string, string?>? environment)
    {
        if (!RequiresIsolation(name)) return environment;
        var isolated = environment == null ? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string?>(environment, StringComparer.OrdinalIgnoreCase);
        isolated[EnvironmentKey] = $"TiaMcp.Gui.{System.Environment.ProcessId}.{Guid.NewGuid():N}";
        return isolated;
    }
}
