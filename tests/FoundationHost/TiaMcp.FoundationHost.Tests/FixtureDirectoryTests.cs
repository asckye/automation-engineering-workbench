using Xunit;

namespace TiaMcp.FoundationHost.Tests;

public sealed class FixtureDirectoryTests
{
    [Fact]
    public void Deletes_a_tree_containing_a_read_only_file_and_directories()
    {
        var root = Directory.CreateTempSubdirectory("fixture-cleanup-");
        var child = root.CreateSubdirectory("nested");
        string file = Path.Combine(child.FullName, "result.txt");
        File.WriteAllText(file, "fixture");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        child.Attributes |= FileAttributes.ReadOnly;
        root.Attributes |= FileAttributes.ReadOnly;

        FixtureDirectory.Delete(root.FullName);

        Assert.False(Directory.Exists(root.FullName));
    }
}
