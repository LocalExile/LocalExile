using System.Collections.Frozen;
using GameServer.Core;

/// <summary>
/// Whether a number on a stat or item line is unscalable according to the client's <c>Stats.IsScalable</c> and
/// <c>Mods.IsUnscalable</c> flags. Populated once at startup/reload via <see cref="LoadClientTable"/>; never loads
/// lazily on connection threads.
/// </summary>
public static class ModScaling
{
    static FrozenSet<uint> _client = FrozenSet<uint>.Empty;
    static int _version;

    /// <summary>Changes whenever the table is reloaded.</summary>
    public static int Version => Volatile.Read(ref _version);

    /// <summary>Captures the unscalable stat set from <c>client.db</c> at module load time.</summary>
    public static void LoadClientTable()
    {
        var unscalable = !ClientTables.Has("Stats") ? FrozenSet<uint>.Empty
            : ClientTables.Table("Stats").Where(r => r.BoolOrNull("IsScalable") == false)
                .Select(r => Program.Stats.Key(r.Text("Id") ?? "")).OfType<uint>().ToFrozenSet();
        Volatile.Write(ref _client, unscalable);
        Interlocked.Increment(ref _version);
    }

    /// <summary>Whether the number of this stat on this line is unscalable.</summary>
    public static bool Unscalable(ModCatalog.Mod row, int index)
    {
        var stat = row.Stats[index];
        return row.Unscalable || !stat.Scalable;
    }

    /// <summary>Whether a stat's number is unscalable where there is no line to ask.</summary>
    public static bool Unscalable(uint stat) => Volatile.Read(ref _client).Contains(stat);
}
