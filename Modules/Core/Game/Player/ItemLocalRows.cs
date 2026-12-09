using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record ItemLocalTable(
        object Rows,
        bool Any,
        Dictionary<uint, (uint Output, double Scale)[]> AnyByStat,
        Dictionary<uint, (uint Output, double Scale)[]> LeftRingByStat,
        Dictionary<uint, (uint Output, double Scale)[]> RightRingByStat)
    {
        public bool HasAny => AnyByStat.Count > 0;
        public bool HasLeftRing => LeftRingByStat.Count > 0;
        public bool HasRightRing => RightRingByStat.Count > 0;
    }

    static readonly ItemLocalTable EmptyItemLocal = new(new object(), false, [], [], []);
    static ItemLocalTable _itemLocalTable = EmptyItemLocal;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LeagueRuntime, ItemLocalTable> _leagueItemLocal = new();

    static ItemLocalTable ItemLocalFromTable(LeagueRuntime? league)
    {
        var rows = GameData.FxItemLocalFor(league);
        if (rows.Count == 0) return EmptyItemLocal;
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && _leagueItemLocal.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref _itemLocalTable);
        if (ReferenceEquals(cached.Rows, rows)) return cached;

        var any = new Dictionary<uint, List<(uint Output, double Scale)>>();
        var left = new Dictionary<uint, List<(uint Output, double Scale)>>();
        var right = new Dictionary<uint, List<(uint Output, double Scale)>>();
        int valid = 0, unknown = 0;
        foreach (var row in rows)
        {
            var bucket = row.Slot switch
            {
                "any" => any,
                "left_ring" => left,
                "right_ring" => right,
                _ => null,
            };
            if (bucket is not null && double.IsFinite(row.Scale) && Program.Stats.Key(row.Stat) is uint input && Program.Stats.Key(row.CountsAs) is uint output)
            {
                if (!bucket.TryGetValue(input, out var list)) bucket[input] = list = [];
                list.Add((output, row.Scale));
                valid++;
            }
            else unknown++;
        }
        if (!perLeague && rows.Count > 0)
            Console.WriteLine($"[rules] {valid} item-local line(s) from the fx tables" +
                (unknown > 0 ? $"; {unknown} left out (a stat or slot this build does not have)" : ""));

        static Dictionary<uint, (uint Output, double Scale)[]> Freeze(Dictionary<uint, List<(uint Output, double Scale)>> map) =>
            map.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());

        var built = new ItemLocalTable(rows, valid > 0, Freeze(any), Freeze(left), Freeze(right));
        if (perLeague) _leagueItemLocal.AddOrUpdate(league!, built);
        else Volatile.Write(ref _itemLocalTable, built);
        return built;
    }

    /// <summary>Projects <c>fx_item_local</c> stats from active worn items in matching slots onto the character's source sum.</summary>
    public static void ApplyItemLocalRows(IReadOnlyList<(byte Row, InventoryItem Item)> equipment, ISet<uint> inactive,
        ModCatalog mods, Dictionary<uint, int> stats) =>
        ApplyItemLocalRows(equipment, inactive, null, mods, stats, GameData.CurrentLeague());

    static bool ContainsByReference(IReadOnlyCollection<Item> active, Item target)
    {
        if (active is IList<Item> list)
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], target)) return true;
            return false;
        }
        foreach (var item in active)
            if (ReferenceEquals(item, target)) return true;
        return false;
    }

    internal static void ApplyItemLocalRows(IReadOnlyList<(byte Row, InventoryItem Item)> equipment, ISet<uint> inactive,
        IReadOnlyCollection<Item>? active, ModCatalog mods, Dictionary<uint, int> stats, LeagueRuntime? league)
    {
        var table = ItemLocalFromTable(league);
        if (!table.Any) return;
        for (int e = 0; e < equipment.Count; e++)
        {
            var (row, worn) = equipment[e];
            if (inactive.Contains(worn.Id) || (active is not null && !ContainsByReference(active, worn.Item))) continue;
            var slotMap = row switch
            {
                PlayerInventories.Ring1 => table.HasLeftRing ? table.LeftRingByStat : null,
                PlayerInventories.Ring2 => table.HasRightRing ? table.RightRingByStat : null,
                _ => null,
            };
            if (!table.HasAny && slotMap is null) continue;
            var local = ItemModStats.LocalReadOnly(worn.Item, mods);
            if (local.Count == 0) continue;
            foreach (var (id, value) in local)
            {
                if (value == 0) continue;
                if (slotMap is not null && slotMap.TryGetValue(id, out var slotTargets))
                    foreach (var (output, scale) in slotTargets)
                        GolemAdd(stats, output, scale == 1 ? value : ActorScale.Saturate((long)Math.Round(value * scale, MidpointRounding.AwayFromZero)));
                if (table.HasAny && table.AnyByStat.TryGetValue(id, out var anyTargets))
                    foreach (var (output, scale) in anyTargets)
                        GolemAdd(stats, output, scale == 1 ? value : ActorScale.Saturate((long)Math.Round(value * scale, MidpointRounding.AwayFromZero)));
            }
        }
    }
}
