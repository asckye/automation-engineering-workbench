using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace TiaMcp.PlcWorker.Siemens.Services
{
    // YamlStream.Load hashes every mapping key with its whole subtree, which can overflow the stack or take exponential time.
    // The parser events are therefore checked first, and only scalar keys reach Load.
    internal static class UnifiedYamlLoader
    {
        internal static YamlStream Load(string text)
        {
            RequireScalarKeys(new Parser(new StringReader(text)));
            var stream = new YamlStream(); stream.Load(new StringReader(text));
            return stream;
        }
        private static void RequireScalarKeys(IParser parser)
        {
            var scalarAnchors = new Dictionary<AnchorName, bool>();
            // One entry per open collection: null for a sequence, otherwise whether the mapping expects a key.
            var expectsKey = new Stack<bool?>();
            while (parser.MoveNext())
            {
                var item = parser.Current;
                if (item is DocumentStart) scalarAnchors.Clear();
                else if (item is MappingEnd || item is SequenceEnd) expectsKey.Pop();
                else if (item is NodeEvent || item is AnchorAlias)
                {
                    // An alias that is not defined yet is not a scalar here; Load cannot hash it either.
                    bool scalar = item is Scalar || item is AnchorAlias alias && scalarAnchors.TryGetValue(alias.Value, out var known) && known;
                    if (item is NodeEvent node && !node.Anchor.IsEmpty) scalarAnchors[node.Anchor] = scalar;
                    if (expectsKey.Count > 0 && expectsKey.Peek() is bool key)
                    {
                        if (key && !scalar) throw new NotSupportedException("Native YAML has a mapping key that is not a scalar.");
                        expectsKey.Pop(); expectsKey.Push(!key);
                    }
                    if (item is MappingStart) expectsKey.Push(true);
                    else if (item is SequenceStart) expectsKey.Push(null);
                }
            }
        }
    }
}
