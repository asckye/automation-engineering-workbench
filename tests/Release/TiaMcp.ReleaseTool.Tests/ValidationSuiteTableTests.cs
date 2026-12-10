using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class ValidationSuiteTableTests
{
    private const string Header = "| 套件 | 最低通过数 | 最大跳过数（Windows） |\n|---|---:|---:|\n";

    // docs/manuals/validation.md mirrors tests/test-suites.json row for row; any registry change updates the table in the same commit.
    [Fact]
    public void ValidationTableEqualsTheRegistry()
    {
        string root = StaticCheckVectorTests.Root;
        var registry = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "tests/test-suites.json")))!.AsObject();
        string text = File.ReadAllText(Path.Combine(root, "docs/manuals/validation.md")).Replace("\r\n", "\n");
        int start = text.IndexOf(Header, StringComparison.Ordinal);
        Assert.True(start >= 0, "validation.md has no registered suite table");
        start += Header.Length;
        int end = text.IndexOf("\n\n", start, StringComparison.Ordinal);
        var rows = text[start..end].Split('\n');
        var expected = registry.Select(pair => string.Format(CultureInfo.InvariantCulture, "| `{0}` | {1:N0} | {2} |",
            pair.Key, (int)pair.Value!["minimumPassed"]!, (int)pair.Value!["maximumSkipped"]!)).ToArray();
        Assert.Equal(expected, rows);
        Assert.Contains("共 " + registry.Count.ToString(CultureInfo.InvariantCulture) + " 个套件", text);
    }
}
