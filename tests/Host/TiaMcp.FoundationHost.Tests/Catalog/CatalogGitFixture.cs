using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

// A one-file PLC export working tree. Write its four loose objects directly in the fixture
// so read examples have a real HEAD and never discover the developer's enclosing repository.
internal static class CatalogGitFixture
{
    internal static void Create(string root)
    {
        string git = Path.Combine(root, ".git");
        if (File.Exists(Path.Combine(git, "HEAD"))) return;
        Directory.CreateDirectory(Path.Combine(git, "refs/heads"));
        Directory.CreateDirectory(Path.Combine(root, "PLC_1"));
        byte[] source = File.ReadAllBytes(Path.Combine(CatalogExampleFiles.Repository, "content/reference/tool-examples/languages/FC_Add.scl"));
        File.WriteAllBytes(Path.Combine(root, "PLC_1/FC_Ready.scl"), source);
        byte[] blob = Write("blob", source);
        byte[] folder = Write("tree", Encoding.UTF8.GetBytes("100644 FC_Ready.scl\0").Concat(blob).ToArray());
        byte[] tree = Write("tree", Encoding.UTF8.GetBytes("40000 PLC_1\0").Concat(folder).ToArray());
        const string who = "Catalog fixture <fixture@example.invalid> 1000000000 +0000";
        byte[] commit = Write("commit", Encoding.UTF8.GetBytes($"tree {Convert.ToHexStringLower(tree)}\nauthor {who}\ncommitter {who}\n\nInitial export\n"));
        File.WriteAllText(Path.Combine(git, "config"), "[core]\n\trepositoryformatversion = 1\n[extensions]\n\tobjectFormat = sha256\n");
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(git, "refs/heads/main"), Convert.ToHexStringLower(commit) + "\n");

        byte[] Write(string type, byte[] content)
        {
            byte[] raw = Encoding.ASCII.GetBytes($"{type} {content.Length}\0").Concat(content).ToArray();
            byte[] hash = SHA256.HashData(raw);
            string hex = Convert.ToHexStringLower(hash);
            string dir = Directory.CreateDirectory(Path.Combine(git, "objects", hex[..2])).FullName;
            using var file = File.Create(Path.Combine(dir, hex[2..]));
            using var compressed = new ZLibStream(file, CompressionLevel.Fastest);
            compressed.Write(raw);
            return hash;
        }
    }
}
