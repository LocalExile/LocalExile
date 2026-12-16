using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record ItemLocalTable(
        object Rows,
        StatCatalog? Stats,
        bool Any,
        Dictionary<uint, (uint Output, double Scale)[]> AnyByStat,
        Dictionary<uint, (uint Output, double Scale)[]> LeftRingByStat,
        Dictionary<uint, (uint Output, double Scale)[]> RightRingByStat)
    {
        public bool HasAny => AnyByStat.Count > 0;
        public bool HasLeftRing => LeftRingByStat.Count > 0;
        public bool HasRightRing => RightRingByStat.Count > 0;
    }

    static readonly ItemLocalTable EmptyItemLocal = new(new object(), null, false, [], [], []);
    static ItemLocalTable _itemLocalTable = EmptyItemLocal;
    static readonly RuleTable<LeagueRuntime, ItemLocalTable> _leagueItemLocal = new();

    static bool IsHandledByRingSlotStats(byte slotRow, uint input)
    {
        foreach (var (row, scoped, _) in ItemStatAliases.RingSlotStats)
            if (row == slotRow && scoped == input) return true;
        return false;
    }

    static ItemLocalTable ItemLocalFromTable(LeagueRuntime? league)
    {
        var rows = GameData.FxItemLocalFor(league);
        var stats = Program.Stats;
        if (rows.Count == 0 || stats is null || stats.Names.Count == 0) return EmptyItemLocal;
        bool perLeague = GameData.HasFxOverlays && league is not null;
        var cached = perLeague && _leagueItemLocal.TryGetValue(league!, out var lCached) ? lCached : Volatile.Read(ref _itemLocalTable);
        if (ReferenceEquals(cached.Rows, rows) && ReferenceEquals(cached.Stats, stats)) return cached;

        var any = new Dictionary<uint, List<(uint Output, double Scale)>>();
        var left = new Dictionary<uint, List<(uint Output, double Scale)>>();
        var right = new Dictionary<uint, List<(uint Output, double Scale)>>();
        int valid = 0, unknown = 0;
        foreach (var row in rows)
        {
            var (bucket, slotRow) = row.Slot switch
            {
                "any" => (any, (byte)0),
                "left_ring" => (left, PlayerInventories.Ring1),
                "right_ring" => (right, PlayerInventories.Ring2),
                _ => ((Dictionary<uint, List<(uint Output, double Scale)>>?)null, (byte)0),
            };
            if (bucket is not null && double.IsFinite(row.Scale) && stats.Key(row.Stat) is uint input && stats.Key(row.CountsAs) is uint output)
            {
                if (slotRow != 0 && IsHandledByRingSlotStats(slotRow, input)) continue;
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

        var built = new ItemLocalTable(rows, stats, valid > 0, Freeze(any), Freeze(left), Freeze(right));
        if (perLeague) _leagueItemLocal.AddOrUpdate(league!, built);
        else Volatile.Write(ref _itemLocalTable, built);
        return built;
    }

    public static void ApplyRingSlotStats(IReadOnlyList<(byte Row, InventoryItem Item)> equipment, ISet<uint> inactive,
        IReadOnlyCollection<Item>? active, ItemCatalog catalog, StatConditions.Subject conditionSubject, Dictionary<uint, int> sources)
    {
        // Ring-slot stats apply only from the ring in their slot. Stats.dat marks some global (their unqualified sum
        // reached the sources) and the others local (they never did): replace both with the valid slot's values.
        bool globalRingSlotStats = false;
        foreach (var (_, scoped, _) in ItemStatAliases.RingSlotStats) globalRingSlotStats |= sources.Remove(scoped);
        foreach (var (row, equipped) in equipment)
        {
            if (row is not (PlayerInventories.Ring1 or PlayerInventories.Ring2)
                || inactive.Contains(equipped.Id) || active is not null && !active.Contains(equipped.Item)) continue;
            var source = equipped.Item;
            if (ReflectsOtherRing(source, catalog.Mods))
            {
                // Kalandra's Touch: this slot's stats of the ring it reflects, as HitDebuffs.PolaricRingDebuffSeconds.
                byte otherRow = row == PlayerInventories.Ring1 ? PlayerInventories.Ring2 : PlayerInventories.Ring1;
                if (equipment.FirstOrDefault(e => e.Row == otherRow).Item is not { } other || inactive.Contains(other.Id)
                    || active is not null && !active.Contains(other.Item) || ReflectsOtherRing(other.Item, catalog.Mods)) continue;
                source = other.Item;
            }
            Dictionary<uint, long>? global = null;
            if (globalRingSlotStats)
            {
                global = [];
                foreach (var (id, value) in ItemModStats.Values(source, catalog.Mods, subject: conditionSubject, statExists: Stats.Has))
                    global[id] = global.GetValueOrDefault(id) + value;
            }
            foreach (var (slot, scoped, output) in ItemStatAliases.RingSlotStats)
                if (slot == row && ItemModStats.LocalValue(source, catalog.Mods, scoped)
                        + (global?.GetValueOrDefault(scoped) ?? 0) is var value and not 0)
                    sources[output] = ActorScale.Saturate((long)sources.GetValueOrDefault(output) + value);
        }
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
            var source = worn.Item;
            if (row is PlayerInventories.Ring1 or PlayerInventories.Ring2 && ReflectsOtherRing(source, mods))
            {
                // Kalandra's Touch: this slot's stats of the active opposite ring, matching Progression.cs.
                byte otherRow = row == PlayerInventories.Ring1 ? PlayerInventories.Ring2 : PlayerInventories.Ring1;
                if (equipment.FirstOrDefault(x => x.Row == otherRow).Item is not { } other
                    || inactive.Contains(other.Id)
                    || (active is not null && !ContainsByReference(active, other.Item))
                    || ReflectsOtherRing(other.Item, mods)) continue;
                source = other.Item;
            }
            var local = ItemModStats.LocalReadOnly(source, mods);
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
