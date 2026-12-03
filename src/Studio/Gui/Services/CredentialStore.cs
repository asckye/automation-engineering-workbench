using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaOpenness.Gui.Services;

public sealed class CredentialStore : IDisposable
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    internal IReadOnlyList<string> Names { get { lock (values) return values.Keys.Order(StringComparer.Ordinal).ToArray(); } }
    internal bool Contains(string name) { lock (values) return values.ContainsKey(name); }
    internal bool TryGet(string name, out string value) { lock (values) return values.TryGetValue(name, out value!); }
    internal event Action? NamesChanged;
    internal void Remember(string name, string value)
    {
        bool added;
        lock (values)
        {
            added = !values.ContainsKey(name);
            values[name] = value;
        }
        if (added) NamesChanged?.Invoke();
    }
    internal void Remove(string name)
    {
        lock (values) if (!values.Remove(name)) return;
        NamesChanged?.Invoke();
    }
    internal void Clear()
    {
        lock (values)
        {
            if (values.Count == 0) return;
            values.Clear();
        }
        NamesChanged?.Invoke();
    }
    public void Dispose() => Clear();

    internal Dictionary<string, string>? ForDecision(IReadOnlyList<string> names, IReadOnlyDictionary<string, string>? typed)
    {
        lock (values)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (typed?.TryGetValue(name, out var value) != true && !values.TryGetValue(name, out value)) return null;
                if (value is not { Length: >= 1 and <= 1024 }) return null;
                result.Add(name, value);
            }
            return result;
        }
    }
}
