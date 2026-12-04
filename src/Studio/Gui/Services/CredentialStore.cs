using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaOpenness.Gui.Services;

public sealed class CredentialStore : IDisposable
{
    private readonly Dictionary<string, (string Value, string Target, string? Id)> values = new(StringComparer.Ordinal);
    internal IReadOnlyList<string> Names { get { lock (values) return values.Keys.Order(StringComparer.Ordinal).ToArray(); } }
    internal bool Contains(string name) { lock (values) return values.ContainsKey(name); }
    internal bool TryGet(string name, out string value)
    {
        lock (values)
        {
            bool found = values.TryGetValue(name, out var entry);
            value = entry.Value;
            return found;
        }
    }
    internal string Target(string name) { lock (values) return values.GetValueOrDefault(name).Target ?? ""; }
    internal bool Matches(string name, ApprovalRequest request)
    {
        lock (values) return values.TryGetValue(name, out var entry) && entry.Target == request.CredentialTarget && entry.Id == request.CredentialTargetId;
    }
    internal event Action? NamesChanged;
    internal void Remember(string name, string value, string target = "", string? targetId = null)
    {
        bool changed;
        lock (values)
        {
            changed = !values.TryGetValue(name, out var prior) || prior.Target != target || prior.Id != targetId;
            values[name] = (value, target, targetId);
        }
        if (changed) NamesChanged?.Invoke();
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

    internal Dictionary<string, string>? ForDecision(ApprovalRequest request, IReadOnlyDictionary<string, string>? typed)
    {
        lock (values)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in request.CredentialReferences)
            {
                if (typed?.TryGetValue(name, out var value) != true && (!Matches(name, request) || !TryGet(name, out value))) return null;
                if (value is not { Length: >= 1 and <= 1024 }) return null;
                result.Add(name, value);
            }
            return result;
        }
    }
}
