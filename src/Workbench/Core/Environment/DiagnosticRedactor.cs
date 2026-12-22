using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Security;

namespace TiaOpenness.Core.Environment
{
    public sealed class DiagnosticRedaction
    {
        public string Text { get; }
        public IReadOnlyDictionary<string, int> Rules { get; }
        internal DiagnosticRedaction(string text, Dictionary<string, int> rules) { Text = text; Rules = rules; }
    }

    // Used for logs, configurations, check evidence and manifest paths. Never record secret values.
    public sealed class DiagnosticRedactor
    {
        public const string Mask = SensitiveNames.Bracketed;
        private readonly HashSet<string> knownSecrets = new HashSet<string>(StringComparer.Ordinal);
        private readonly string profileDirectory;
        private readonly string accountName;
        public DiagnosticRedactor() : this(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), System.Environment.UserName) { }
        internal DiagnosticRedactor(string profile, string account) { profileDirectory = profile; accountName = account; }
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
        private const string FieldName = @"(?<name>[\w.-]+)";
        private static readonly Regex QueryPrefix = new Regex(@"[?&]" + FieldName + @"=", RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex TextPrefix = new Regex(
            @"(?<![\w.-])(?:--" + FieldName + @"\s+|(?:""(?<name>[^""\r\n:=]+)""|'(?<name>[^'\r\n:=]+)'|" + FieldName + @")\s*[:=]\s*)",
            RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex QueryValue = new Regex(@"\G[^&\s""'<>]+", RegexOptions.CultureInvariant, RegexTimeout);
        // Quoted values may contain escaped quotes. Hide unquoted values to the end of the line.
        private static readonly Regex TextValue = new Regex(@"\G(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|[^\r\n]+)",
            RegexOptions.CultureInvariant, RegexTimeout);

        // JSON, XML and free-form text share the four public identifier suffixes. Every credential name of the journal
        // (including the bare "sk") stays a secret; the suffixes only keep broader matches readable.
        public static bool SecretField(string name)
        {
            if (SensitiveNames.IsCredentialName(name)) return true;
            string normalized = SensitiveNames.LettersAndDigitsLower(name);
            if (SensitiveNames.DiagnosticExclusionSuffixes.Any(suffix => normalized.EndsWith(suffix, StringComparison.Ordinal)))
                return false;
            return SensitiveNames.DiagnosticContains.Any(term => normalized.Contains(term));
        }

        // A key beside a value names the setting. A bare credential stored in that label is caught only if its value was remembered.
        private static bool IsSettingLabel(string field) => field.Equals("key", StringComparison.OrdinalIgnoreCase)
            || field.Equals("name", StringComparison.OrdinalIgnoreCase);
        private static bool IsSettingValue(string field) => field.Equals("value", StringComparison.OrdinalIgnoreCase);
        private static bool IsAccountField(string field, bool hasPath = false)
        {
            string name = field.ToLowerInvariant();
            return SensitiveNames.DiagnosticAccountFields.Contains(name) || name == SensitiveNames.DiagnosticAccountPathField && hasPath;
        }

        private static string RedactNamedValues(string text, Regex prefixes, Regex values, string mask, Action count)
        {
            var result = new StringBuilder();
            int copied = 0;
            for (Match prefix = prefixes.Match(text); prefix.Success;)
            {
                int start = prefix.Index + prefix.Length;
                if (SecretField(prefix.Groups["name"].Value))
                {
                    Match value = values.Match(text, start);
                    if (value.Success)
                    {
                        result.Append(text, copied, start - copied).Append(mask);
                        count();
                        start += value.Length;
                        copied = start;
                    }
                }
                prefix = prefixes.Match(text, start);
            }
            return copied == 0 ? text : result.Append(text, copied, text.Length - copied).ToString();
        }

        public DiagnosticRedaction Redact(string text, string format = "text")
        {
            var rules = new Dictionary<string, int>(StringComparer.Ordinal);
            void Count(string rule) { rules[rule] = rules.TryGetValue(rule, out var count) ? count + 1 : 1; }
            void Remember(string value) { if (!string.IsNullOrWhiteSpace(value) && value.Length >= 4 && value != Mask) knownSecrets.Add(value); }
            string Replace(string value, string pattern, string rule, Func<Match, string> replacement)
            {
                return Regex.Replace(value, pattern, match => { Count(rule); return replacement(match); },
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            void MaskJsonFields(JsonNode? node, HashSet<JsonNode?> labels, bool insideSecret = false)
            {
                if (node is JsonObject obj)
                {
                    bool secretSetting = false;
                    if (obj.Any(p => IsSettingValue(p.Key)))
                        foreach (var pair in obj)
                            if (IsSettingLabel(pair.Key) && pair.Value is JsonValue label && label.TryGetValue<string>(out var name))
                            {
                                labels.Add(label);
                                secretSetting |= SecretField(name);
                            }
                    foreach (var pair in obj.ToArray())
                    {
                        if (labels.Contains(pair.Value)) continue;
                        bool secret = SecretField(pair.Key) || (secretSetting && IsSettingValue(pair.Key));
                        MaskJsonFields(pair.Value, labels, insideSecret || secret);
                        if (secret && !insideSecret)
                        {
                            obj[pair.Key] = Mask; Count("secret-field");
                        }
                    }
                }
                else if (node is JsonArray array)
                    foreach (var child in array) MaskJsonFields(child, labels, insideSecret);
                else if (insideSecret && node is JsonValue value && value.TryGetValue<string>(out var textValue)) Remember(textValue);
            }
            JsonNode? ScrubContent(JsonNode? node, bool accountField = false)
            {
                if (node is JsonValue scalar)
                {
                    if (scalar.TryGetValue<string>(out var content))
                        return JsonValue.Create(Plain(content, accountField));
                    if (format == "text")
                    {
                        string raw = scalar.ToJsonString(), safe = Plain(raw);
                        if (raw != safe) return JsonValue.Create(safe);
                    }
                }
                else if (node is JsonObject obj)
                    foreach (var pair in obj.ToArray())
                    {
                        var content = ScrubContent(pair.Value, IsAccountField(pair.Key, obj["path"] != null));
                        if (content != pair.Value) obj[pair.Key] = content;
                        string safeKey = format == "text" ? Plain(pair.Key) : Profile(pair.Key);
                        if (safeKey != pair.Key)
                        {
                            var child = obj[pair.Key];
                            obj.Remove(pair.Key);
                            string unique = safeKey;
                            for (int i = 2; obj.ContainsKey(unique); i++) unique = safeKey + "-" + i;
                            obj[unique] = child;
                        }
                    }
                else if (node is JsonArray array)
                    for (int i = 0; i < array.Count; i++)
                    {
                        var content = ScrubContent(array[i]);
                        if (content != array[i]) array[i] = content;
                    }
                return node;
            }
            JsonNode? Scrub(JsonNode? node)
            {
                MaskJsonFields(node, new HashSet<JsonNode?>());
                return ScrubContent(node);
            }
            string MaskAccount() { Count("user-name"); return "[USER]"; }
            string Profile(string value)
            {
                // The SID of a local, domain or Microsoft Entra account; well-known SIDs such as S-1-5-18 name nobody.
                value = Replace(value, @"\bS-1-(?:5-21|12-1)(?:-\d+)+(?!\d)", "user-sid", _ => "[SID]");
                if (!string.IsNullOrWhiteSpace(profileDirectory))
                    value = Replace(value, Regex.Escape(profileDirectory).Replace(@"\\", @"[\\/]+") + @"(?=[\\/\s""']|$)",
                        "user-profile", _ => "%USERPROFILE%");
                value = Replace(value, @"[a-z]:[\\/]+Users[\\/]+[^\\/:""'<>\r\n]+", "user-profile", _ => "%USERPROFILE%");
                value = Replace(value, @"[\\/]{2}[^\\/\s]+[\\/]+(?:[a-z]\$[\\/]+)?(?:Users|Profiles|Homes?)\$?[\\/]+[^\\/:""'<>\r\n]+",
                    "user-profile", _ => "%USERPROFILE%");
                if (accountName.Length > 0)
                {
                    string name = Regex.Escape(accountName);
                    value = Replace(value, @"[\\/]{2}[^\\/\s]+[\\/]+" + name + @"\$(?=[\\/\s""']|$)",
                        "user-profile", _ => "%USERPROFILE%");
                    value = Replace(value, @"(?<![\w.\\/])(?:[\w.-]+\\+" + name + @"(?![\w.-])|" + name + @"@[\w-]+(?:\.[\w-]+)*)",
                        "user-name", _ => "[USER]");
                    if (accountName.Length > 5)
                        value = Replace(value, @"(?<![\w])" + name + @"(?![\w])", "user-name", _ => "[USER]");
                    else
                    {
                        value = Replace(value, @"(?<![\w])" + name + @"(?=\s+%USERPROFILE%)", "user-name", _ => "[USER]");
                        value = Replace(value, @"(?<prefix>\b(?:user(?:name)?|account)\s*[:=]\s*[""']?|[\\/]+)" + name + @"(?=[\\/\s""']|$)",
                            "user-name", m => m.Groups["prefix"].Value + "[USER]");
                    }
                }
                return value;
            }
            string Plain(string value, bool accountField = false)
            {
                if (accountField && accountName.Length != 0 && string.Equals(value, accountName, StringComparison.OrdinalIgnoreCase))
                    return MaskAccount();
                value = Replace(value, @"-----BEGIN [^-]*PRIVATE KEY-----[\s\S]*?(?:-----END [^-]*PRIVATE KEY-----|\z)", "private-key", _ => Mask);
                value =
                    Replace(value, @"\b(?:Bearer|Basic)\s+[^\s""'<>\\,;]+", "auth-scheme", m =>
                        (m.Value.StartsWith("Basic", StringComparison.OrdinalIgnoreCase) ? "Basic " : "Bearer ") + Mask);
                value = Replace(value, @"(?<prefix>https?://)[^\s/@]+:[^\s/@]+@", "url-userinfo", m => m.Groups["prefix"].Value + Mask + "@");
                value = RedactNamedValues(value, QueryPrefix, QueryValue, Mask, () => Count("query-secret"));
                value = RedactNamedValues(value, TextPrefix, TextValue, "\"" + Mask + "\"", () => Count("text-secret"));
                foreach (string secret in knownSecrets.OrderByDescending(s => s.Length))
                    if (value.Contains(secret)) { value = value.Replace(secret, Mask); Count("known-secret"); }
                return Profile(value);
            }
            XName ScrubXmlName(XName name)
            {
                string local = Plain(name.LocalName);
                var ns = name.Namespace;
                if (ns != XNamespace.None && ns != XNamespace.Xml && ns != XNamespace.Xmlns)
                    ns = Plain(name.NamespaceName);
                return ns + (local == name.LocalName ? local : XmlConvert.EncodeLocalName(local));
            }
            try
            {
                if (format == "json")
                {
                    var node = Scrub(JsonNode.Parse(text));
                    return new DiagnosticRedaction(node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null", rules);
                }
                if (format == "xml")
                {
                    var xml = SafeXml.ParseDocument(text);
                    var labels = new HashSet<XAttribute>();
                    foreach (var element in xml.Descendants())
                    {
                        if (!element.HasElements && SecretField(element.Name.LocalName))
                        { Remember(element.Value); element.Value = Mask; Count("xml-secret"); }
                        bool secretSetting = false;
                        if (element.Attributes().Any(a => IsSettingValue(a.Name.LocalName)))
                            foreach (var label in element.Attributes().Where(a => IsSettingLabel(a.Name.LocalName)))
                            {
                                labels.Add(label);
                                secretSetting |= SecretField(label.Value);
                            }
                        foreach (var attribute in element.Attributes())
                            if (!labels.Contains(attribute)
                                && (SecretField(attribute.Name.LocalName) || (secretSetting && IsSettingValue(attribute.Name.LocalName))))
                            { Remember(attribute.Value); attribute.Value = Mask; Count("xml-secret"); }
                    }
                    if (labels.Count == 0) return new DiagnosticRedaction(Plain(xml.ToString()), rules);
                    foreach (var element in xml.Descendants())
                    {
                        element.Name = ScrubXmlName(element.Name);
                        foreach (var attribute in element.Attributes().ToArray())
                        {
                            attribute.Value = Plain(attribute.Value, IsAccountField(attribute.Name.LocalName));
                            var name = ScrubXmlName(attribute.Name);
                            if (name == attribute.Name) continue;
                            var unique = name;
                            for (int i = 2; element.Attribute(unique) != null; i++) unique = name.Namespace + (name.LocalName + "-" + i);
                            attribute.Remove();
                            element.Add(new XAttribute(unique, attribute.Value));
                        }
                    }
                    foreach (var node in xml.DescendantNodes())
                        if (node is XText content) content.Value = Plain(content.Value);
                        else if (node is XComment comment) comment.Value = Plain(comment.Value);
                        else if (node is XProcessingInstruction instruction) instruction.Data = Plain(instruction.Data);
                    return new DiagnosticRedaction(xml.ToString(), rules);
                }
                // JSONL logs retain readable fields when complete; malformed fragments use the conservative text rules.
                text = Replace(text, @"-----BEGIN [^-]*PRIVATE KEY-----[\s\S]*?(?:-----END [^-]*PRIVATE KEY-----|\z)", "private-key", _ => Mask);
                text =
                    Replace(text, @"\b(?:Bearer|Basic)\s+[^\s""'<>\\,;]+", "auth-scheme", m =>
                        (m.Value.StartsWith("Basic", StringComparison.OrdinalIgnoreCase) ? "Basic " : "Bearer ") + Mask);
                var lines = text.Split('\n').Select(line =>
                {
                    if (!line.TrimStart().StartsWith("{", StringComparison.Ordinal)) return Plain(line);
                    try { return Scrub(JsonNode.Parse(line))?.ToJsonString() ?? "null"; }
                    catch (JsonException) /* swallow(privacy): malformed JSON log lines are hidden entirely instead of exposing partial credentials */ { Count("unparseable-hidden"); return Mask; }
                });
                return new DiagnosticRedaction(string.Join("\n", lines), rules);
            }
            catch (Exception ex) when (ex is JsonException || ex is System.Xml.XmlException || ex is RegexMatchTimeoutException)
            {
                Count("unparseable-hidden");
                return new DiagnosticRedaction(Mask, rules);
            }
        }
    }
}
