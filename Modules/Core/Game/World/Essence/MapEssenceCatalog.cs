using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Imprisoned-monster essences, separate from the essences' equipment crafting recipes.</summary>
public static class MapEssenceCatalog
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        Data = LoadData();
        Desolation = Data.FirstOrDefault(e => e.Item == DesolationItem);
        PendingBehaviours = LoadPendingBehaviours();
        Groups = LoadGroups();
    }

    public sealed record Essence(int Row, uint Hash, string Item, int Type, int Tier, bool Corrupted,
        IReadOnlyList<int> DropLevels, IReadOnlyList<int> MonsterMods, int DisplayMod);
    static IReadOnlyList<Essence> Data = default!;
    static IReadOnlyList<Essence> LoadData() => Load();
    public static IReadOnlyList<Essence> All => Data;
    public static Essence? Find(int row) => All.FirstOrDefault(e => e.Row == row);

    // These rows require encounter behaviours beyond ordinary monster stats. Report the actual released modifiers,
    // including old/forced inputs, rather than assuming that a visible modifier has a server-side skill consumer.
    static IReadOnlyDictionary<int, string> PendingBehaviours = new Dictionary<int, string>();
    static IReadOnlyDictionary<int, string> LoadPendingBehaviours()
    {
        var result = new Dictionary<int, string>();
        if (!ClientTables.Has("Mods")) return result;
        var mods = ClientTables.Table("Mods");
        foreach (int row in All.SelectMany(e => e.MonsterMods).Distinct())
        {
            if (Program.Items.Mods.Row(row) is not { } mod || mod.Id is Game.EssenceLifeDegen or Game.RemnantAuraMod
                or Game.EssenceKaruiSummonMod or Game.EssenceInsectDeathMod or MapEssences.AnguishMeteorMod
                or MapEssences.EssenceHorrorChargesMod or "SpiritMinionEssenceMonster1"
                || MonsterModCatalog.SupportOf(mod) == MonsterModCatalog.Support.Full) continue;
            string daemon = mods[row].TextOrNull("MonsterMetadata") ?? "";
            if (daemon.Length > 0 || mod.GrantedEffects > 0 || mod.MonsterOnDeath.Length > 0
                || mod.BuffTemplate is not null || mod.Stats.Any(s => s.Id == Stat.EssenceDeliriumSpawnMonsterOnDeathVariation))
                result[row] = mod.Id;
        }
        return result;
    }

    public static IReadOnlyList<string> PendingEffects(IEnumerable<int> essences) => [.. essences.Select(Find)
        .OfType<Essence>().SelectMany(e => e.MonsterMods).Distinct()
        .Where(PendingBehaviours.ContainsKey).Select(row => PendingBehaviours[row])];

    /// <summary>Legacy item id retained for mods. The 3.29 encounter no longer rolls it.</summary>
    public const string RemnantItem = "Metadata/Items/Currency/CurrencyCorruptMonolith";

    public const string DesolationItem = "Metadata/Items/Currency/CurrencyEssenceFaridun1";
    static Essence? Desolation;

    static IReadOnlyList<Essence> Load()
    {
        if (!ClientTables.Has("Essences") || !ClientTables.Has("EssenceType")) return [];
        var types = ClientTables.Table("EssenceType");
        var result = new List<Essence>();
        int index = 0;
        foreach (var row in ClientTables.Table("Essences"))
        {
            int key = row.Int("EssenceTypeKey"), tier = row.Int("Level"), at = index++;
            if (key < 0 || key >= types.Count || Program.Items.Row(row.Int("BaseItemTypesKey")) is not { Supported: true } item) continue;
            // A tier-0 row is an untiered special essence, not a bad row: the Remnant of Corruption (drop level 32; nothing
            // in 3.29 rolls it: Vaal Orbs replaced it in 3.27 and its Atlas nodes are off the tree) and Desolation (CurrencyEssenceFaridun1, drop level 68, its own Faridun daemon) both
            // carry a drop level. Keep those; the ordinary pool still excludes every tier 0 (Pool), so they arrive only
            // through their own source or the dev spawn.
            if (tier <= 0 && row.Ints("DropLevel").Length == 0) continue;
            result.Add(new(at, row.UInt("HASH32"), item.Id, key, tier, types[key].Bool("IsCorruptedEssence"),
                row.Ints("DropLevel"), row.Ints("Monster_ModsKeys"), row.IntOrNull("Display_Monster_ModsKey") ?? -1));
        }
        return result;
    }

    // Retail essence tier retirement: Whispering (T1) retires after L31, Muttering (T2) after L47,
    // Weeping (T3) after L67; Wailing (T4, 48+), Screaming (T5, 68+), and Shrieking (T6, 73+) remain active.
    static bool TierActiveAt(int tier, int level) => tier switch
    {
        1 => level <= 31,
        2 => level <= 47,
        3 => level <= 67,
        _ => true,
    };

    public static IReadOnlyList<Essence> Pool(int level) => [.. All.Where(e => !e.Corrupted && e.Tier > 0
        && TierActiveAt(e.Tier, level) && e.DropLevels.Any(l => l <= level))];

    public static Essence Higher(Essence essence) => essence.Tier <= 0 ? essence : All.FirstOrDefault(e => e.Type == essence.Type
        && e.Tier == essence.Tier + 1) ?? essence;

    static IReadOnlyDictionary<int, int> Groups = new Dictionary<int, int>();
    static IReadOnlyDictionary<int, int> LoadGroups() =>
        ClientTables.Has("EssenceType")
            ? ClientTables.Table("EssenceType").ToDictionary(r => r.Index, r => r.Int("EssenceType"))
            : new Dictionary<int, int>();

    /// <summary>The next colour group, keeping the tier or raising it to that group's minimum tier. The ladder is the tiered
    /// essences only: Desolation sits in the corrupted group at tier 0 (and the Remnant in group 0), and counting either
    /// would drop the group's minimum tier to 0 and leave the transform with no candidate.</summary>
    public static Essence Transform(Essence essence, Random random)
    {
        if (essence.Tier <= 0) return essence;
        int next = Groups.GetValueOrDefault(essence.Type) + 1;
        var group = All.Where(e => e.Tier > 0 && Groups.GetValueOrDefault(e.Type) == next).ToArray();
        if (group.Length == 0) return essence;
        int tier = Math.Max(essence.Tier, group.Min(e => e.Tier));
        var choices = group.Where(e => e.Tier == tier).ToArray();
        return choices.Length == 0 ? essence : choices[random.Next(choices.Length)];
    }

    public static Essence? Additional(int level, IReadOnlyList<int> current, MapMods mods, Random random)
    {
        var types = current.Select(Find).OfType<Essence>().Select(e => e.Type).ToHashSet();
        var pool = Pool(level).Where(e => !types.Contains(e.Type)).ToArray();
        if (pool.Length == 0) return null;
        var pick = pool[random.Next(pool.Length)];
        return mods.Get(Stat.MapEssenceMonstersHigherTier) > 0
            || random.Next(100) < mods.Get(Stat.MapEssencesAre1TierHigherChancePct) ? Higher(pick) : pick;
    }

    public static IReadOnlyList<int> Roll(int level, MapMods mods, Random random)
    {
        var pool = Pool(level);
        if (pool.Count == 0) return [];
        // As with ordinary pack density, the official server's base multiplicity/weights are unavailable.
        // Keep this replica distribution explicit rather than treating DropLevel entries as spawn weights.
        int count = random.Next(1, 4) + Math.Max(0, mods.Get(Stat.MapEssenceMonstersHaveAdditionalEssences));
        if (random.Next(100) < mods.Get(Stat.MapEssenceMonstersHaveAnAdditionalEssencePctChance)) count++;
        if (random.Next(100) < mods.Get(Stat.MapEssenceMonstersChanceFor3AdditionalEssencesPct)) count += 3;
        var chosen = new List<Essence>();
        for (int i = 0; i < count; i++)
        {
            var available = pool.Where(e => !chosen.Any(c => c.Type == e.Type)).ToArray();
            if (available.Length == 0) break;
            var pick = available[random.Next(available.Length)];
            if (mods.Get(Stat.MapEssenceMonstersHigherTier) > 0
                || random.Next(100) < mods.Get(Stat.MapEssencesAre1TierHigherChancePct)) pick = Higher(pick);
            chosen.Add(pick);
        }
        // Amplified Energies (atlas_essence_2_4, map_essence_X_essences_at_highest_tier): X of the essences sit at the
        // highest tier their type reaches in this area's pool.
        for (int i = 0; i < mods.Get(Stat.MapEssenceXEssencesAtHighestTier) && i < chosen.Count; i++)
            chosen[i] = pool.Where(e => e.Type == chosen[i].Type).OrderByDescending(e => e.Tier).First();
        // Roll Remnant of Corruption after all normal essence draws/upgrades so 0%/100% never perturb normal essence RNG.
        int corruptChance = mods.Get(Stat.MapEssenceMonolithContainsEssenceOfCorruptionPct);
        if (corruptChance > 0 && All.FirstOrDefault(e => e.Item == RemnantItem) is { } remnant
            && !chosen.Any(e => e.Row == remnant.Row)
            && (corruptChance >= 100 || random.Next(100) < corruptChance))
            chosen.Add(remnant);
        // Mirage (3.28): essence monsters could carry an Essence of Desolation, drop-disabled since 3.28.0l. No mod or passive
        // in the client tables gives this stat. It is a tier-0 row, so the pool never holds it.
        int desolationChance = mods.Get(Stat.MapEssencePctChanceToHaveAdditionalFaridunEssence);
        if (desolationChance > 0 && Desolation is { } desolation && !chosen.Any(e => e.Row == desolation.Row)
            && (desolationChance >= 100 || random.Next(100) < desolationChance))
            chosen.Add(desolation);
        return [.. chosen.Select(e => e.Row)];
    }

    public static MonsterModSet Mods(Player player, MonsterCatalog.Variety variety, byte level, IReadOnlyList<int> essences) =>
        Mods(player, variety, level, essences, null);

    public static MonsterModSet Mods(Player player, MonsterCatalog.Variety variety, byte level, IReadOnlyList<int> essences, string? forcedMod = null)
    {
        var basis = forcedMod is not null && Game.MonsterModRolls.Mods.ById(forcedMod) is { } touch
            ? Game.RollRareWithForced(player, variety, level, Game.AreaRng(player), touch, "essence_monster")
            : Game.MonsterModsFor(player, variety, level, MonsterRarity.Rare, null, false, 0, 0, "essence_monster");
        var list = essences.Select(Find).OfType<Essence>().ToArray();
        var seen = new HashSet<int>();
        bool enhanced = Game.MapModsOf(player)?.Get(Stat.MapEssenceImprisonedMonstersEnhancedForEachEssence) > 0;
        var extra = new List<ItemMod>();
        foreach (var mod in list.SelectMany(e => e.MonsterMods).Select(Program.Items.Mods.Row).OfType<ModCatalog.Mod>())
        {
            bool common = mod.Id.StartsWith("EssenceDaemonModLifeAndDamage", StringComparison.Ordinal)
                || mod.Id.StartsWith("EssenceDaemonModRarityAndQuantity", StringComparison.Ordinal);
            // Each essence owns its common stats, including duplicate essences from Crystal Resonance. Its aura or
            // daemon remains a single behaviour. Adaptation adds one further common roll per essence as local balance:
            // the client exposes the switch and tier rows, but no separate enhancement coefficient.
            if (!common && !seen.Add(mod.Row)) continue;
            extra.Add(mod.Roll(ModSection.Implicit, Game.AreaRng(player)));
            if (enhanced && common) extra.Add(mod.Roll(ModSection.Implicit, Game.AreaRng(player)));
        }
        // The essence-named display mod (Display_Monster_ModsKey) carries no stats but is what shows the essence on the
        // monster's hover panel; the stat mods above have empty names and would leave the essences invisible.
        var display = list.Select(e => e.DisplayMod).Where(r => r >= 0).Distinct()
            .Select(Program.Items.Mods.Row).OfType<ModCatalog.Mod>()
            .Select(m => m.Roll(ModSection.Explicit, Game.AreaRng(player)));
        return Game.MonsterModRolls.Create([.. basis.Mods, .. extra, .. display], basis.NameWords, MonsterRarity.Rare, level);
    }
}
