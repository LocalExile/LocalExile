using System.Runtime.CompilerServices;

/// <summary>
/// Dense O(1) extension-component slot array owned by every <see cref="Entity"/>, <see cref="World"/>,
/// <see cref="Player"/>, and <see cref="SpawnedMonster"/>.
/// Reads are lock-free single array loads (no hashing, no <c>ConditionalWeakTable</c> ephemeron pressure).
/// Slot indices are monotonically allocated per loaded module instance so hot-reloaded modules never collide with
/// previous generations' slots.
/// </summary>
public sealed class Components
{
    static int nextSlot;
    object?[] values = [];

    public static int NewSlot() => Interlocked.Increment(ref nextSlot) - 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public object? Get(int slot)
    {
        var all = Volatile.Read(ref values);
        return (uint)slot < (uint)all.Length ? all[slot] : null;
    }

    public void Set(int slot, object? value)
    {
        var all = Volatile.Read(ref values);
        if ((uint)slot < (uint)all.Length)
        {
            Volatile.Write(ref all[slot], value);
            return;
        }
        if (value is null) return;
        lock (this)
        {
            if (slot >= values.Length)
            {
                int newLen = Math.Max(slot + 1, Math.Max(8, values.Length * 2));
                var grown = new object?[newLen];
                values.CopyTo(grown, 0);
                Volatile.Write(ref values, grown);
            }
            Volatile.Write(ref values[slot], value);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T GetOrAdd<T>(int slot, Func<T> create) where T : class?
    {
        if (Get(slot) is T found) return found;
        return GetOrAddSlow(slot, create);
    }

    T GetOrAddSlow<T>(int slot, Func<T> create) where T : class?
    {
        lock (this)
        {
            if (Get(slot) is T raced) return raced;
            var made = create();
            Set(slot, made);
            return made;
        }
    }
}

/// <summary>An engine object that owns an O(1) extension-component slot table (<see cref="Entity"/>, <see cref="World"/>,
/// <see cref="Player"/>, <see cref="SpawnedMonster"/>).</summary>
public interface IHasComponents
{
    Components Components { get; }
}
