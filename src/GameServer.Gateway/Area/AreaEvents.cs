/// <summary>
/// An area's events: a system raises one (a kill, a buff added, a condition that flipped) and every handler of its type
/// runs, in their order, the same frame. Events wait in a queue and are delivered after the system that raised them
/// (AreaSystems.Run drains it after each system and phase), in the order they were raised; a handler may raise more,
/// delivered in the same drain, up to <see cref="MaxPerDrain"/> (the rest go on in the next drain, logged).
/// </summary>
public sealed class AreaEvents
{
    sealed record Handler(int Order, long Seq, Delegate Run, object? Source)
    {
        public bool Removed;
    }

    readonly Dictionary<Type, List<Handler>> handlers = [];
    readonly Queue<(Type Type, Action Deliver)> pending = new();
    bool draining;
    long seq;

    public int MaxPerDrain { get; set; } = 100_000;
    public int Pending => pending.Count;

    /// <summary>Handles every <typeparamref name="T"/> raised; lower <paramref name="order"/> first, then registration order.</summary>
    public void On<T>(Action<T> handler, object? source = null, int order = 0)
    {
        if (!handlers.TryGetValue(typeof(T), out var list)) handlers[typeof(T)] = list = [];
        list.Add(new(order, seq++, handler, source));
        list.Sort(static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Seq.CompareTo(b.Seq));
    }

    public void Raise<T>(T e)
    {
        if (!handlers.TryGetValue(typeof(T), out var list) || list.Count == 0) return;
        long cutoff = seq;
        pending.Enqueue((typeof(T), () =>
        {
            foreach (var h in list.ToArray())
                if (!h.Removed && h.Seq < cutoff) ((Action<T>)h.Run)(e);
        }));
    }

    /// <summary>Delivers the queued events. Returns how many.</summary>
    public int Drain()
    {
        // A nested drain would jump ahead of the remaining handlers and reset the per-drain limit.
        if (draining) return 0;
        int n = 0;
        draining = true;
        try
        {
            while (n < MaxPerDrain && pending.TryDequeue(out var item)) { item.Deliver(); n++; }
        }
        finally { draining = false; }
        if (pending.Count > 0) Console.WriteLine($"[area] {pending.Count} events left for the next drain (over {MaxPerDrain} in one)");
        return n;
    }

    /// <summary>Removes every handler <paramref name="source"/> registered (a module unloading).</summary>
    public void Drop(object source)
    {
        foreach (var (type, list) in handlers.ToArray())
        {
            foreach (var h in list)
                if (ReferenceEquals(h.Source, source)) h.Removed = true;
            list.RemoveAll(static h => h.Removed);
            if (list.Count == 0) handlers.Remove(type);
        }
        // Release queued payloads of unloaded event types, preserving the order of the others.
        for (int i = pending.Count; i > 0; i--)
        {
            var item = pending.Dequeue();
            if (handlers.ContainsKey(item.Type)) pending.Enqueue(item);
        }
    }
}
