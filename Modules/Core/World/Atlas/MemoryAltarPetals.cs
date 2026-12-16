using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Memory Altar lines that spend Rose Petals when a Rare monster dies
/// (<c>map_consume_X_petals_on_rare_monster_death_…</c>): the monster stands up once more, its modifiers go to the killer for
/// 30 seconds, its items become one type, it drops nothing that can have a rarity, or its non-unique equipment becomes Gold.
/// The killer pays; a line its petals do not cover does nothing. The effects are those of the memory skills these lines
/// replaced in 3.28 (poewiki, "List of memory petal skills": Panic, Mocking, Familiarity, Disbelief, Impulsiveness).
/// ESTIMATED: a kill's own petals count before it pays; with several lines the revival is paid first, then the modifiers, then
/// the items; the one type is that of an item drawn from the kill's drops, and every other item is rolled anew as that type
/// at the monster's level; an item's Gold is that of the Deepwater charts' equipment. Maps, fragments, Gold and
/// quest items are no item of the lines about types and Gold.
/// </summary>
internal static class MemoryAltarPetals
{
    const double StolenModSeconds = 30;

    static bool Counts(Player player, MonsterRarity rarity) =>
        rarity == MonsterRarity.Rare && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea;

    /// <summary>A Rare monster's death (GameEvents.Kill, after <see cref="OriginatorPetals.OnKill"/>): the revival and the modifiers.</summary>
    internal static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (!Counts(player, m.Rarity) || !m.Hostile || m.TemporarilyAllied || global::Game.MonsterGivesNoRewards(m)
            || global::Game.MapModsOf(player) is not { } mods) return;
        if (mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathReviveOnce) is > 0 and var revival)
            global::Game.ReviveOnce(kill, () => OriginatorPetals.TrySpend(player, revival));
        var catalog = ItemsFor(player).Mods;
        if (mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathStealMods) is > 0 and var steal
            && StolenMods.EligibleAffixes(m.Mods, catalog).Any() && OriginatorPetals.TrySpend(player, steal))
            player.StolenMods.Steal(m.Mods, catalog, global::Game.AreaTime(player), StolenModSeconds);
    }

    /// <summary>A Rare monster's drops (GameEvents.Drops). A preview of them spends nothing: the petals go with the award.</summary>
    internal static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        if (!Counts(player, roll.Monster.Rarity) || global::Game.MapModsOf(player) is not { } mods) return;
        int noRarity = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathDropNoItemsWithMods);
        int sameType = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathAllNaturalDropsSameClass);
        int toGold = mods.Get(Stat.MapConsumeXPetalsOnRareMonsterDeathConvertNonUniquesToGold);
        if (noRarity <= 0 && sameType <= 0 && toGold <= 0) return;
        int cost = 0;
        roll.AddTransform(drops =>
        {
            cost = 0;
            int held = OriginatorPetals.Of(player);
            var rng = global::Game.AreaRng(player);
            if (Pays(noRarity)) drops.RemoveAll(drop => CanHaveRarity(drop.Type));
            if (Pays(sameType)) MakeOneType(player, drops, roll.Monster, rng);
            if (Pays(toGold)) EquipmentToGold(player, drops, roll.Monster, rng);

            bool Pays(int petals)
            {
                if (petals <= 0 || held - cost < petals) return false;
                cost += petals;
                return true;
            }
        });
        roll.OnAward(() => { if (cost > 0) OriginatorPetals.TrySpend(player, cost); });
    }

    static bool IsFlask(string itemClass) =>
        itemClass is "LifeFlask" or "ManaFlask" or "HybridFlask" or "UtilityFlask" or "UtilityFlaskCritical" or "Tincture";

    static bool IsEquipment(string itemClass) =>
        ItemDrops.EquipmentClasses.Contains(itemClass) || itemClass == "AbyssJewel" || IsFlask(itemClass);

    internal static bool CanHaveRarity(ItemCatalog.BaseType type) => IsEquipment(type.Class) || type.Class == "Map";

    static bool IsGem(string itemClass) => itemClass is "Active Skill Gem" or "Support Skill Gem";

    static bool HasType(ItemDrops.Drop drop) =>
        IsEquipment(drop.Type.Class) || IsGem(drop.Type.Class) || drop.Type.Class is "StackableCurrency" or "DivinationCard";

    static void MakeOneType(Player player, List<ItemDrops.Drop> drops, MonsterInfo monster, Random rng)
    {
        int[] natural = [.. Enumerable.Range(0, drops.Count).Where(i => HasType(drops[i]))];
        if (natural.Length < 2) return;
        string type = drops[natural[rng.Next(natural.Length)]].Type.Class;
        foreach (int i in natural)
            if (drops[i].Type.Class != type && !(IsGem(type) && IsGem(drops[i].Type.Class)) && OfClass(player, type, monster, rng) is { } other)
                drops[i] = other;
    }

    static ItemDrops.Drop? OfClass(Player player, string itemClass, MonsterInfo monster, Random rng)
    {
        var from = DropsFor(player);
        if (itemClass == "StackableCurrency") return from.CurrencyDrop(monster.Level, rng);
        if (itemClass == "DivinationCard")
            return from.Card(rng, monster.Level, player.Layout.Id, global::Game.MapRunOf(player)?.Area.Tier ?? 0);
        if (IsGem(itemClass)) return from.GemDrop(monster.Level, rng);
        var bases = ItemsFor(player).All.Where(type => type.Class == itemClass && type.DropLevel <= monster.Level && ItemDrops.Droppable(type)).ToList();
        return bases.Count == 0 ? null
            : from.RollBase(ItemDrops.PickLevelWeighted(bases, monster.Level, rng), monster.Level, monster.Rarity, rng);
    }

    static void EquipmentToGold(Player player, List<ItemDrops.Drop> drops, MonsterInfo monster, Random rng)
    {
        for (int i = 0; i < drops.Count; i++)
            if (drops[i].Item.Rarity != ItemRarity.Unique && IsEquipment(drops[i].Type.Class)
                && ItemsFor(player).Find(ItemDrops.GoldId) is { Supported: true } gold)
                drops[i] = global::Game.EquipmentGold(gold, drops[i], monster.Level, rng);
    }
}
