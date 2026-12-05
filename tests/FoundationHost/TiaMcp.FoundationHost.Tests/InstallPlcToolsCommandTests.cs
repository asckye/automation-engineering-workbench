extern alias foundationhost;
using System.Diagnostics;
using TiaMcp.Engine.Tests.Shared;
using InstallPlcToolsCommand = foundationhost::TiaMcpServer.Cli.InstallPlcToolsCommand;
using Xunit;

public sealed class InstallPlcToolsCommandTests
{
    [Fact]
    public async Task Timeout_terminates_the_installer_process_and_names_the_step()
    {
        string filename = OperatingSystem.IsWindows() ? "TiaMcp.FoundationHost.Tests.exe" : "TiaMcp.FoundationHost.Tests";
        string fixture = Path.Combine(AppContext.BaseDirectory, filename);
        using var process = Process.Start(new ProcessStartInfo(fixture, "--installer-wait-fixture")
            { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            Assert.Equal("ready", await process.StandardOutput.ReadLineAsync().WaitAsync(TestDeadlines.Hang));
            Assert.Equal(fixture, process.MainModule!.FileName);
            var error = Assert.Throws<TimeoutException>(() => InstallPlcToolsCommand.WaitForStep(process, "fixture install", TimeSpan.FromSeconds(1)));
            Assert.Contains("fixture install timed out after 1 s", error.Message);
            Assert.True(process.HasExited);
        }
        finally
        {
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TestDeadlines.Hang);
        }
    }
}
