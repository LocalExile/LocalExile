using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

public static partial class VaalSideAreas
{
    const string EndPortalType = "Metadata/MiscellaneousObjects/VaalSideAreaReturnPortal";
    const string Atziri = "Metadata/Monsters/Atziri/Atziri2Standalone";
    const string Nightmare = "Endless Nightmare";

    // Words 1484–1486, Mods 5392–5400. The client supplies the individual effects, but not
    // weights or the grouping of the four generic difficulty mods with the named areas.
    static Roll? Unique(ModCatalog catalog, IReadOnlyList<ItemMod> keep, string name, int level, Random rng)
    {
        string[] ids = name switch
        {
            "Grand Dreams" => ["SpawnIncursionArchitects", "VesselFracturedIncrusionItemDrop", "Damage", "Life"],
            Nightmare => ["Recursive"],
            "Bane of Chaos" => ["AtziriBoss", "VesselTrialmasterMapDrop", "PossessedMonsters", "DangerousBoss"],
            _ => [],
        };
        if (ids.Length == 0 || ClientTables.Table("Words").First("Text", name) is not { } word) return null;
        var mods = keep.ToList();
        foreach (string id in ids)
        {
            if (catalog.ById("MapCorruptedSideArea" + id + "Unique1") is not { } m) return null;
            mods.Add(m.Roll(ModSection.Explicit, rng));
        }
        // The recursive stat requests extra random mods. Use the same split as a rare entrance.
        if (name == Nightmare) mods = Add(catalog, mods, ItemRarity.Rare, rng.Next(4, 7), level, rng);
        return new(ItemRarity.Unique, false, [.. mods]) { NameWord = word.UInt("HASH32") };
    }

    static bool IsChain(AreaTransitionObject gate) => gate.Type == EndPortalType && gate.Kind == 2;

    // Keep the original exit at the start. Only the portal released by the vessel can continue
    // an Endless Nightmare. Its destination and roll belong to the instance, not each visitor.
    static async Task EndPortal(Player player, VesselState vessel)
    {
        if (player.Closed || player.LeavingArea || MapRunOf(player)?.ReturnTo is not { } origin
            || player.Layout.AreaTransitions.Any(e => e.Transition.Type == EndPortalType)) return;
        ushort destination = origin.Area;
        int chance = MapModsOf(player)?.Get(Stat.MapUniqueSideAreaReturnPortalLeadsToNewUniqueSideAreaChancePct) ?? 0;
        if (chance > 0)
        {
            var raw = player.Instance.ContentState.GetOrAdd("VaalSideArea.end", _ =>
            {
                var rng = AreaRng(player);
                if (rng.Next(100) >= chance) return origin.Area.ToString();
                var next = AreaTransitionCatalog.VaalSideAreasOf(origin.Area);
                return (next.Count > 0 ? next[rng.Next(next.Count)] : player.Layout.Hash).ToString();
            });
            if (ushort.TryParse(raw, out var area) && AreaTransitionCatalog.IsVaalSideArea(area)) destination = area;
        }
        var at = player.Layout.Near((vessel.X + 6, vessel.Y));
        var gate = new AreaTransitionObject(at.X, at.Y, destination, Type: EndPortalType)
        {
            Kind = (byte)(destination == origin.Area ? 3 : 2), TransitionState = 1,
        };
        await ShowGate(player, gate);
    }

    internal static bool IsBoss(string area, MonsterCatalog.Variety variety, MapMods mods) =>
        mods.Get(Stat.MapBossReplacedWithAtziri) > 0 ? variety.Id == Atziri : Packs.For(area)?.Bosses.Contains(variety.Row) == true;

    internal static void Populate(List<AreaPopulation.Spawn> spawns, MapMods mods, IReadOnlyList<int> bosses,
        int level, uint seed, AreaLayout layout)
    {
        if (mods.Get(Stat.MapBossReplacedWithAtziri) > 0 && Monsters.Find(Atziri) is { Supported: true } atziri)
            for (int i = 0; i < spawns.Count; i++)
                if (spawns[i].Rarity == MonsterRarity.Unique && bosses.Contains(spawns[i].Variety))
                    spawns[i] = spawns[i] with { Variety = atziri.Row };

        int count = mods.Get(Stat.MapSpawnXAdditionalIncursionArchitects);
        if (count <= 0) return;
        var rng = new Random(unchecked((int)seed ^ 0x41545a4f));
        var architects = ClientTables.Table("IncursionArchitect").Where(r => r.Int("MinLevel") <= level)
            .Select(r => Monsters.All[r.Int("MonsterVarietiesKey")]).Where(v => v.Supported).ToArray();
        rng.Shuffle(architects);
        // There may be no ordinary packs to anchor to. Only use reachable cells away from the entrance.
        var arrival = (layout.SpawnX, layout.SpawnY);
        if (layout.Walkable is not { } walk
            || AreaPopulation.Reachable(layout.GridW, layout.GridH, walk, arrival) is not { } reach) return;
        var occupied = spawns.Select(s => (s.X, s.Y)).ToHashSet();
        var places = new List<(int X, int Y)>();
        for (int y = 3; y < layout.GridH - 3; y += 7)
            for (int x = 3; x < layout.GridW - 3; x += 7)
                if (reach[y * layout.GridW + x] && !occupied.Contains((x, y))
                    && MapSulphite.Distance((x, y), arrival) >= 45 && layout.WalkableFor(x, y, 3))
                    places.Add((x, y));
        int next = spawns.Count == 0 ? 1 : spawns.Max(s => s.PackId) + 1;
        for (int i = 0; i < Math.Min(count, architects.Length) && places.Count > 0; i++)
        {
            int index = rng.Next(places.Count);
            var (x, y) = places[index];
            places.RemoveAt(index);
            spawns.Add(new(architects[i].Row, x, y, MonsterRarity.Unique, "Grand Dreams") { PackId = next++ });
        }
    }

    public static void BossDrops(DropRoll roll)
    {
        if (roll.Monster.Rarity != MonsterRarity.Unique || !AreaTransitionCatalog.IsVaalSideArea(roll.Player.Layout.Hash)
            || MapModsOf(roll.Player) is not { } mods) return;
        int count = mods.Get(Stat.MapBossDropsXFracturedIncursionItems);
        if (count <= 0 || Monsters.Find(roll.Monster.VarietyId) is not { } boss || !IsBoss(roll.Player.Layout.Id, boss, mods)) return;
        for (int i = 0; i < count; i++)
            if (TempleRare(ItemsFor(roll.Player), RollsFor(roll.Player), Math.Clamp(roll.Monster.Level + 2, 1, 100),
                AreaRng(roll.Player), fractured: true) is { } rare) roll.Made.Add(rare.Item);
    }
}
