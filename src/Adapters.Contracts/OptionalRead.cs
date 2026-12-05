using System;
using System.Collections.Generic;
using System.Reflection;

namespace TiaMcp.Adapters.Contracts;

public static class OptionalRead
{
    public static bool TryRead<T>(IDictionary<string, object?> meta, string field, Func<T> read, out T value)
    {
        try { value = read(); return true; }
        catch (Exception error)
        {
            Unavailable(meta, field, error);
            value = default!;
            return false;
        }
    }

    public static void Unavailable(IDictionary<string, object?> meta, string field, Exception error)
    {
        while (error is TargetInvocationException { InnerException: { } inner }) error = inner;
        if (error is MissingMemberException || error.GetType().Name == "EngineeringNotSupportedException") return;

        meta["dataComplete"] = false;
        if (!meta.TryGetValue("unavailableFields", out var existing) || existing is not List<string> fields)
            meta["unavailableFields"] = fields = new List<string>();
        if (fields.Count < 32 && !fields.Contains(field)) fields.Add(field);
    }
}
