using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Farrul's Bloodline, the three choices of Farrul's Will: the passive's stat, and the Mods.dat row of the Presence.
    static readonly (uint Passive, string Mod)[] FarrulWills =
    [
        (Stat.RaisedBeastSpectresHaveFarrulsFarricPresence, "FarrulsFarricPresence"),
        (Stat.RaisedBeastSpectresHaveFarrulsFertilePresence, "FarrulsFertilePresence"),
        (Stat.RaisedBeastSpectresHaveFarrulsWildPresence, "FarrulsWildPresence"),
    ];

    static (uint Passive, PlayerMinions.Aura[] Aura)[] FarrulPresences = [];

    // An area keeps the modifiers it gave: a Beast raised again there, or brought back through a portal, has the same ones.
    static readonly Store<InstanceState, Dictionary<(string Character, int Variety), MonsterModSet>> FarrulAreaMods = new();

    static void LoadFarrulBeastsData()
    {
        var found = new List<(uint, PlayerMinions.Aura[])>();
        foreach (var (passive, id) in FarrulWills)
            if (MonsterModRolls.Mods.ById(id) is { BuffTemplate: int row } mod
                && ClientTables.TableOrNull("BuffTemplates")?.Row(row) is { } template
                && template.IntOrNull("BuffDefinitionsKey") is int buff && template.Int("AuraRadius") is > 0 and var radius)
                found.Add((passive, [NativeMinionAura(id, checked((ushort)buff), radius, [.. mod.Stats.Select(s => (s.Id, s.Min))])]));
        FarrulPresences = [.. found];
    }

    static bool IsRaisedBeast(string family, MonsterCatalog.Variety? variety) =>
        family == "Spectre" && variety is not null && MonsterModRolls.HasVarietyTag(variety.Row, "beast");

    static PlayerMinions.Aura[] FarrulPresence(GolemState.Golem fighter)
    {
        if (IsRaisedBeast(fighter.Definition.Kind, fighter.Monster.Variety))
            foreach (var (passive, aura) in FarrulPresences)
                if (GolemStat(fighter.Player, passive) != 0) return aura;
        return [];
    }

    /// <summary>The modifiers a raised Beast has in this area ("3 additional modifiers randomly chosen in each Area"),
    /// added to <paramref name="own"/>. The body stays Normal: no rarity life, damage or name. Only modifiers that act
    /// through the body's stats are drawn; the server runs the others (auras, trails, beacons) for hostile monsters alone.</summary>
    static MonsterModSet? WithFarrulMods(Player player, string family, MonsterCatalog.Variety variety, byte level,
        IReadOnlyDictionary<uint, int> playerStats, MonsterModSet? own)
    {
        int count = GolemStat(playerStats, Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea);
        if (count <= 0 || !IsRaisedBeast(family, variety)) return own;
        var area = FarrulAreaMods.GetValue(player.Instance, _ => []);
        var key = (CharacterName(player), variety.Row);
        MonsterModSet? rolled;
        lock (area)
            if (!area.TryGetValue(key, out rolled))
                area[key] = rolled = MonsterModRolls.Roll(variety, level, MonsterRarity.Rare, AreaRng(player), alone: true,
                    count: count, forced: null, allowed: MonsterModCatalog.ActsThroughStats);
        return MonsterModRolls.Create([.. own?.Mods ?? [], .. rolled.Affixes], [], MonsterRarity.Normal, level);
    }
}
