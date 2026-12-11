using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace TiaMcp.Logic.V4
{
    // Process-level read-only cache for values derived only from embedded data and their key (ARCH-5C).
    // Each key is built once, even under concurrent first access; a failed build is not kept and fails again on the next read.
    // Callers store only immutable values or hand out copies, so no state is shared between sessions.
    public sealed class ProcessCache<TKey, TValue> where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, Lazy<TValue>> entries;
        private readonly Func<TKey, TValue> build;

        public ProcessCache(Func<TKey, TValue> build, IEqualityComparer<TKey>? comparer = null)
        {
            this.build = build;
            entries = new ConcurrentDictionary<TKey, Lazy<TValue>>(comparer ?? EqualityComparer<TKey>.Default);
        }

        internal int Count => entries.Count;

        public TValue Get(TKey key)
        {
            var entry = entries.GetOrAdd(key, k => new Lazy<TValue>(() => build(k), LazyThreadSafetyMode.ExecutionAndPublication));
            try { return entry.Value; }
            catch
            {
                ((ICollection<KeyValuePair<TKey, Lazy<TValue>>>)entries).Remove(new KeyValuePair<TKey, Lazy<TValue>>(key, entry));
                throw;
            }
        }
    }
}
