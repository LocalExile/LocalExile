using GameServer.Data.Terrain.Generation;

/// <summary>The map's special shrine counts reserve rooms from the generator's existing shrine budget.</summary>
public static class MapShrines
{
    public static List<ShrinePlacement.Placed> Plan(IReadOnlyList<PlacedTileObject> rooms,
        Func<int, int, bool> walkable, uint seed, MapMods? mods)
    {
        var placed = ShrinePlacement.Plan(rooms, walkable, seed,
            greedChancePct: mods?.Get(Stat.MapShrinesChanceToBeGreedShrinePct) ?? 0);
        int evolving = Math.Clamp(mods?.Get(Stat.MapNumExtraEvolvingShrines) ?? 0, 0, placed.Count);
        int apparitions = Math.Clamp(mods?.Get(Stat.MapNumExtraApparitionShrines) ?? 0, 0, placed.Count - evolving);
        var reserved = new HashSet<int>();
        if (evolving + apparitions > 0)
        {
            var random = new Random(unchecked((int)(seed ^ 0x53485249)));
            // Reserve cells without favouring the entrance or the generator's traversal order. Never add another room.
            int[] slots = Enumerable.Range(0, placed.Count).ToArray();
            random.Shuffle(slots);
            for (int i = 0; i < evolving + apparitions; i++)
            {
                string id = i < evolving ? "UpgradeOnKill" : ShrineCatalog.ApparitionIds[random.Next(ShrineCatalog.ApparitionIds.Length)];
                if (ShrineCatalog.Find(id) is { } shrine) placed[slots[i]] = placed[slots[i]] with { Shrine = shrine };
                reserved.Add(slots[i]);
            }
        }
        // map_shrines_%_chance_to_be_faridun: each other shrine may be an Afarud Shrine (Shrines row 62 "Faridun": its
        // buff, its monster buff and its three guard packs are the row's own). Its own roll, so the others keep theirs.
        if (mods?.Get(Stat.MapShrinesPctChanceToBeFaridun) is int faridun and > 0 && ShrineCatalog.Find("Faridun") is { } afarud)
        {
            var random = new Random(unchecked((int)(seed ^ 0x46415249)));
            for (int i = 0; i < placed.Count; i++)
                if (random.Next(100) < faridun && !reserved.Contains(i)) placed[i] = placed[i] with { Shrine = afarud };
        }
        return placed;
    }
}
