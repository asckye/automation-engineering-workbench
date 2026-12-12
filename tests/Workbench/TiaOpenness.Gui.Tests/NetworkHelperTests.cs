using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using TiaOpenness.Gui.Localization;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// The configuration page relaunches the workbench elevated with --network to reserve the HTTP prefix.
// 3.3.0 candidate 1 crashed on that path (WPF on .NET 10 rejects a null StartupUri) before it could
// report anything, so the page only said "network configuration incomplete".
public sealed class NetworkHelperTests
{
    [Fact]
    public void Network_error_shows_the_inner_COM_message_and_hresult()
    {
        var error = new TargetInvocationException(new COMException("Invalid firewall rule.", unchecked((int)0x80070057)));
        Assert.Equal("Invalid firewall rule. (0x80070057)", App.FormatNetworkError(error));
    }

    [Fact]
    public void A_rollback_failure_reports_the_first_underlying_cause_and_its_hresult()
    {
        var add = new COMException("Cannot add rule.", unchecked((int)0x80070057));
        var restore = new COMException("Cannot restore name.", unchecked((int)0x80070005));
        var errors = new AggregateException(new TargetInvocationException(add), restore);
        const string detail = "Cannot add rule. (0x80070057)";
        Assert.Equal(detail, App.FormatNetworkError(errors));
        var firewallError = new TiaOpenness.Gui.Configuration.FirewallRuleConfigurationException(errors);
        Assert.Equal(Loc.Current.T("Config.FirewallRuleFailed", detail), App.NetworkConfigurationErrorMessage(firewallError));
    }

    [Fact]
    public void Only_errors_from_the_firewall_step_use_the_firewall_message()
    {
        var cause = new COMException("Access denied.", unchecked((int)0x80070005));
        const string detail = "Access denied. (0x80070005)";
        Assert.Equal(Loc.Current.T("Config.NetworkFailed", detail), App.NetworkConfigurationErrorMessage(cause));
        var firewallError = new TiaOpenness.Gui.Configuration.FirewallRuleConfigurationException(cause);
        Assert.Equal(Loc.Current.T("Config.FirewallRuleFailed", detail), App.NetworkConfigurationErrorMessage(firewallError));
    }

    [Theory]
    [InlineData(0, "Cannot configure the network.")]
    [InlineData(unchecked((int)0x80131537), "Cannot configure the network.")]
    [InlineData(unchecked((int)0x80070005), "Cannot configure the network. (0x80070005)")]
    public void Managed_network_error_shows_only_nonzero_hresult_outside_the_CLR_facility(int hresult, string expected)
    {
        var cause = new Exception("Cannot configure the network.") { HResult = hresult };
        var error = new TargetInvocationException(new InvalidOperationException("Network setup failed.", cause));
        Assert.Equal(expected, App.FormatNetworkError(error));
    }

    [Theory]
    [InlineData(0, "External failure. (0x00000000)")]
    [InlineData(unchecked((int)0x80131537), "External failure. (0x80131537)")]
    [InlineData(unchecked((int)0x80070005), "External failure. (0x80070005)")]
    public void External_errors_always_include_the_hresult(int hresult, string expected)
    {
        Assert.Equal(expected, App.FormatNetworkError(new ExternalException("External failure.", hresult)));
    }

    [Fact]
    public async Task Network_helper_reports_bad_arguments_and_exits_without_crashing()
    {
        var app = typeof(App).Assembly.Location;
        Assert.True(File.Exists(app), app);
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add(app);
        info.ArgumentList.Add("--network");
        info.ArgumentList.Add("127.0.0.1");
        info.ArgumentList.Add("not-a-port");
        info.ArgumentList.Add("S-1-5-18");
        info.Environment["TIA_OPENNESS_NETWORK_NO_DIALOG"] = "1";
        var data = Directory.CreateTempSubdirectory("network-helper-");
        try
        {
            File.WriteAllText(Path.Combine(data.CreateSubdirectory("ui").FullName, "ui.settings"), "language=Chinese\n");
            info.Environment["TIA_MCP_DATA_DIRECTORY"] = data.FullName;
            using var process = Process.Start(info)!;
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(60_000)) { process.Kill(true); Assert.Fail("The network helper did not exit."); }
            // 1 = handled failure; an unhandled .NET exception would be 0xE0434352 (-532462766).
            Assert.Equal(1, process.ExitCode);
            var error = await stderr;
            Assert.StartsWith(string.Format(Strings.Chinese["Config.NetworkFailed"], ""), error);
            Assert.Contains("not-a-port", error);
            Assert.DoesNotContain($"(0x{new FormatException().HResult:X8})", error);
            Assert.False(string.IsNullOrWhiteSpace(stderr.Result), "The helper must report why it failed.");
            Assert.Equal(string.Empty, stdout.Result.Trim());
        }
        finally { data.Delete(true); }
    }

    [Fact]
    public void Network_helper_rejects_a_wrong_argument_count()
    {
        var previous = Environment.GetEnvironmentVariable("TIA_OPENNESS_NETWORK_NO_DIALOG");
        Environment.SetEnvironmentVariable("TIA_OPENNESS_NETWORK_NO_DIALOG", "1");
        try { Assert.Equal(1, App.RunNetworkConfiguration(new[] { "--network", "127.0.0.1" })); }
        finally { Environment.SetEnvironmentVariable("TIA_OPENNESS_NETWORK_NO_DIALOG", previous); }
    }
}
