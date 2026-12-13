using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Delirium;

/// <summary>The five Delirium scarabs use the instance's composed map stats, including Atlas and Idol sources.</summary>
public static class DeliriumScarabs
{
    public const string Content = "DeliriumMirror", Delusions = "Delirium.Delusions";
    const string Orb = "Metadata/Items/Currency/CurrencyAfflictionOrb";
    static readonly IReadOnlyDictionary<string, int> OrbRewards = new Dictionary<string, int>
    {
        [Orb + "Currency"] = 0, [Orb + "Uniques"] = 1, [Orb + "Gems"] = 2,
        [Orb + "Maps"] = 3, [Orb + "Trinkets"] = 4, [Orb + "Armour"] = 5,
        [Orb + "Weapons"] = 6, [Orb + "Abyss"] = 7, [Orb + "Perandus"] = 8,
        [Orb + "Harbinger"] = 9, [Orb + "Breach"] = 10, [Orb + "Essences"] = 11,
        [Orb + "Fragments"] = 13, [Orb + "Scarabs"] = 14, [Orb + "Fossils"] = 15,
        [Orb + "Prophecies"] = 16, [Orb + "DivinationCards"] = 17, [Orb + "Generic"] = 18,
        [Orb + "Talismans"] = 19, [Orb + "Labyrinth"] = 20, [Orb + "Incubators"] = 22,
        [Orb + "Blight"] = 23, [Orb + "Metamorphosis"] = 24,
    };
    const int MaximumLayers = 5;

    static ModCatalog.Mod? stacks;
    static ModCatalog.Mod[] rewards = [];

    public static void Load()
    {
        stacks = Program.Items.Mods.All.FirstOrDefault(m => m.Id == "AfflictionMapDeliriumStacks");
        rewards = [.. ClientTables.TableOrEmpty("AfflictionRewardMapMods")
            .Select(r => Program.Items.Mods.Row(r.Int("ModsKey"))).OfType<ModCatalog.Mod>()];
    }

    public static bool Eligible(ushort area, IReadOnlyDictionary<uint, int> stats)
    {
        int S(uint stat) => stats.GetValueOrDefault(stat);
        return MapDevices.IsRandomLeagueMapArea(area)
            && S(Stat.MapRarity) != (int)ItemRarity.Unique
            && S(Stat.MapNukeEverything) == 0 && S(Stat.IsBlightedMap) == 0
            && S(Stat.GoAwayOtherLeagues) == 0 && S(Stat.AtlasKeystoneNoExtraContent) == 0
            && (S(Stat.MapDisableLeagues) & (1 << LeagueChances.Delirium)) == 0;
    }

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening || !opening.Area.UsesAtlas
            || !MapDevices.IsRandomLeagueMapArea(opening.Area.Hash16)) return;
        if (AfflictionRuleset.EncounterRow is not null && AfflictionRuleset.TerrainPlugin is not null
            && opening.Mods.Get(Stat.MapAreaUnderlevelled) == 0 && opening.Mods.MapRarity != ItemRarity.Unique
            && Eligible(opening.Area.Hash16, opening.Mods.Stats))
            request.HandledContent.Add(Content);
        if (stacks is not null && rewards.Length >= 5) request.HandledContent.Add(Delusions);
    }

    static readonly string[] DeliriumMonsterDepthInputs = ["depth", "inc_pct"];

    public static int MonsterDepth(int depth, int increase)
    {
        int code = (int)Math.Clamp(Math.Max(0L, depth) * Math.Max(0L, 100L + increase) / 100, 0, 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("delirium_monster_depth_pct", code, DeliriumMonsterDepthInputs, [depth, increase]), 0, 100);
    }

    public static Item Prepare(Player player, Item item)
    {
        if (!MapDevices.IsMapArea(player.Layout.Hash) || MapModsOf(player) is not { } mods) return item;
        return Enchant(item, ItemsFor(player), mods.Get(Stat.MapMapsDropWithAfflictionEnchantmentsChancePct), AreaRng(player));
    }

    public static Item Enchant(Item item, ItemCatalog catalog, int chance, Random rng)
    {
        var layer = stacks;
        if (chance <= 0 || layer is null || rewards.Length < 5 || item.Rarity == ItemRarity.Unique
            || catalog.ByHash(item.TypeHash) is not { Class: "Map" or "MapKey" } type
            || !CurrencyEffects.IsMap(item, type) || global::Game.MapDevices?.Atlas?.IsSpecialKey(type.Hash) == true
            || item.Mods.Any(mod => mod.Hash == layer.Hash) || IsBlighted(item, catalog)
            || !RandomRolls.Chance(chance, 100, rng)) return item;
        // The client gives the 20% layer and nine reward slots, but not the distribution of found layers/types.
        // Uniform 1..5 layers and reward types are estimates until an official drop capture supplies the weights.
        int count = rng.Next(1, MaximumLayers + 1);
        var mods = item.Mods.ToList();
        var pool = DeliriumMirrorEncounter.MirrorRewardPool;
        for (int i = 0; i < count; i++) mods.Add(RewardSlot(rewards[i], pool[rng.Next(pool.Length)]));
        return WithLayers(item, mods, layer, count);
    }

    public static bool IsDeliriumOrb(ItemCatalog catalog, ItemCatalog.BaseType type) =>
        OrbRewards.ContainsKey(type.Id) && catalog.CurrencyAction(type) == "apply_affliction_reward";

    /// <summary>The Unmodifiable special key that still takes Delirium Orbs (poewiki, Nightmare Map: Chaos, Vaal and
    /// Delirium Orbs and chisels only).</summary>
    const string NightmareMapId = "Metadata/Items/Maps/MapKeyNightmareBoss";

    public static Item? ApplyOrb(Item item, ItemCatalog catalog, ItemCatalog.BaseType orb)
    {
        if (!OrbRewards.TryGetValue(orb.Id, out int reward) || stacks is not { } layer
            || rewards.Length < MaximumLayers || item.Corrupted || item.Mirrored || item.Rarity == ItemRarity.Unique
            || catalog.ByHash(item.TypeHash) is not { Class: "Map" or "MapKey" } type
            || type.Unmodifiable && type.Id != NightmareMapId
            || !CurrencyEffects.IsMap(item, type) || IsBlighted(item, catalog)) return null;
        ModCatalog.Mod? freeSlot = null;
        int count = 0;
        foreach (var slot in rewards.Take(MaximumLayers))
            if (item.Mods.Any(mod => mod.Hash == slot.Hash)) count++;
            else freeSlot ??= slot;
        if (freeSlot is null) return null;
        var mods = item.Mods.ToList();
        mods.Add(RewardSlot(freeSlot, reward));
        return WithLayers(item, mods, layer, count + 1);
    }

    static bool IsBlighted(Item item, ItemCatalog catalog) => item.Mods.Any(mod =>
        catalog.Mods.ByHash(mod.Hash)?.Stats.Any(stat => stat.Id == Stat.IsBlightedMap) == true);

    static ItemMod RewardSlot(ModCatalog.Mod slot, int reward) => new(ModSection.Enchant, slot.Hash, [reward + 1]);

    static Item WithLayers(Item item, List<ItemMod> mods, ModCatalog.Mod layer, int count)
    {
        var stacksMod = new ItemMod(ModSection.Enchant, layer.Hash, [20 * count]);
        int index = mods.FindIndex(mod => mod.Hash == layer.Hash);
        if (index < 0) mods.Insert(item.Mods.Count, stacksMod);
        else mods[index] = stacksMod;
        return item with { Mods = mods };
    }
}
