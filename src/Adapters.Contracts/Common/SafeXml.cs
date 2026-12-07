using System;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace TiaMcp.Adapters.Contracts
{
#if TIA_STANDALONE_VERSION_CATALOG
    internal static class SafeXml
#else
    public static class SafeXml
#endif
    {
        public const long MaximumCharacters = 64L * 1024 * 1024;

        private static XmlReaderSettings Settings(long maximumCharacters, bool ignoreWhitespace)
        {
            if (maximumCharacters <= 0) throw new ArgumentOutOfRangeException(nameof(maximumCharacters), "A positive XML size limit is required.");
            return new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = maximumCharacters, IgnoreWhitespace = ignoreWhitespace };
        }

        public static XmlReader Open(Stream input, long maximumCharacters = MaximumCharacters)
            => XmlReader.Create(input, Settings(maximumCharacters, ignoreWhitespace: false));

        private static XmlReaderSettings Settings(LoadOptions options)
            => Settings(MaximumCharacters, (options & LoadOptions.PreserveWhitespace) == 0);

        public static XDocument Load(string path) => LoadDocument(path);

        public static XDocument LoadDocument(string path, LoadOptions options = LoadOptions.None)
        {
            using var input = File.OpenRead(path);
            string baseUri = (options & LoadOptions.SetBaseUri) != 0
                ? new XmlUrlResolver().ResolveUri(null, path).ToString() : string.Empty;
            using var reader = XmlReader.Create(input, Settings(options), baseUri);
            return XDocument.Load(reader, options);
        }

        public static XDocument ParseDocument(string xml, LoadOptions options = LoadOptions.None)
        {
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input, Settings(options));
            return XDocument.Load(reader, options);
        }

        public static XElement ParseElement(string xml, LoadOptions options = LoadOptions.None)
        {
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input, Settings(options));
            return XElement.Load(reader, options);
        }
    }
}
