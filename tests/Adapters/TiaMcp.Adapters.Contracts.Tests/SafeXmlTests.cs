using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using Xunit;

public sealed class SafeXmlTests
{
    private const string PrettyXml = "<Document>\n  <Member>42</Member>\n</Document>";

    [Theory]
    [InlineData(LoadOptions.None)]
    [InlineData(LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo)]
    public void Parsing_preserves_tree_and_line_information(LoadOptions options)
    {
        var document = SafeXml.ParseDocument(PrettyXml, options);
        var element = SafeXml.ParseElement(PrettyXml, options);
        Assert.True(XNode.DeepEquals(XDocument.Parse(PrettyXml, options), document));
        Assert.True(XNode.DeepEquals(XElement.Parse(PrettyXml, options), element));
        int memberLine = options.HasFlag(LoadOptions.SetLineInfo) ? 2 : 0;
        Assert.Equal(memberLine, ((IXmlLineInfo)document.Root!.Element("Member")!).LineNumber);
        Assert.Equal(memberLine, ((IXmlLineInfo)element.Element("Member")!).LineNumber);
    }

    [Fact]
    public void File_loaders_preserve_whitespace_and_base_uri_options()
    {
        var directory = Directory.CreateTempSubdirectory("SafeXml 测试 ");
        string path = Path.Combine(directory.FullName, "document.xml");
        try
        {
            File.WriteAllText(path, PrettyXml);
            Assert.True(XNode.DeepEquals(XDocument.Load(path), SafeXml.Load(path)));
            const LoadOptions options = LoadOptions.PreserveWhitespace | LoadOptions.SetBaseUri;
            var expected = XDocument.Load(path, options);
            var actual = SafeXml.LoadDocument(path, options);
            Assert.True(XNode.DeepEquals(expected, actual));
            Assert.Equal(expected.BaseUri, actual.BaseUri);
        }
        finally { File.Delete(path); directory.Delete(); }
    }

    [Fact]
    public void Document_and_element_parsers_refuse_doctypes()
    {
        const string xml = "<!DOCTYPE Document><Document />";
        Assert.Throws<XmlException>(() => SafeXml.ParseDocument(xml));
        Assert.Throws<XmlException>(() => SafeXml.ParseElement(xml));
    }
}
