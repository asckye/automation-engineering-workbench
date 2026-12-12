using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using TiaMcp.Engine.Tests.Shared;
using Xunit;
using Xunit.Sdk;

[XunitTestCaseDiscoverer("TiaMcp.Engine.Tests.Shared.CheckTheoryDiscoverer", "TiaOpenness.Configuration.Tests")]
public sealed class CheckTheoryAttribute : TheoryAttribute { }

public sealed class ConfigurationPageChecks
{
    [CheckTheory]
    [MemberData(nameof(Rows), DisableDiscoveryEnumeration = true)]
    public void Check(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(BundleRows), DisableDiscoveryEnumeration = true)]
    public void Bundle(CheckRow row) => row.Verify();

    public static IEnumerable<object[]> Rows() => CheckSuite.Run("configuration page",
        (check, skip) => OnSta(() => TiaOpenness.Gui.Configuration.Tests.Run(check, skip,
            // A fresh folder per run, so "both modes render" sees only this run's captures.
            Path.Combine(Output("test-output"), "run-" + Guid.NewGuid().ToString("N")))));

    public static IEnumerable<object[]> BundleRows() => CheckSuite.Run("bundle configuration",
        check => OnSta(() => TiaOpenness.Gui.Configuration.Tests.RunBundle(check,
            // A fresh folder per run: the bundle checks create runtime stubs that a reused folder would already contain.
            Path.Combine(Output("bundle-test-output"), "run-" + Guid.NewGuid().ToString("N")))));

    private static string Output(string name) => Path.Combine(AppContext.BaseDirectory, name);

    // One dedicated STA thread per sequence, as the console's [STAThread] Main and tests/Workbench/TiaOpenness.Gui.Tests/WpfContext.cs
    // provide; its dispatcher shuts down before the thread ends so no window procedure outlives the run.
    private static void OnSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            // Same culture on developer machines (often zh-CN) and the English CI runners; the checks switch
            // Loc.Current explicitly wherever a language matters.
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = new CultureInfo("en-US");
            try { body(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { Name = "configuration-page-sta" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
