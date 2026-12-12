using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static CurrencyEffects;

namespace GameServer.Modules.Heist;

static partial class HeistTrinket
{
    const string Regret = "Metadata/Items/Currency/CurrencyPassiveRefund";
    static readonly ConditionalWeakTable<Item, Dictionary<uint, int>> Bonuses = new();

    static Dictionary<uint, int>? Stats(Player p)
    {
        if (!Unlocked(p) || ItemsOf(p).Items(HeistTables.TrinketRow).FirstOrDefault()?.Item is not { } item) return null;
        if (Bonuses.TryGetValue(item, out var stats)) return stats;
        var catalog = ItemsFor(p);
        if (catalog.ByHash(item.TypeHash)?.Class != "Trinket") return null;
        return Bonuses.GetValue(item, trinket => ItemModStats.Sum([trinket], catalog.Mods));
    }

    internal static int Bonus(Player p, uint stat) => Stats(p)?.GetValueOrDefault(stat) ?? 0;

    static bool Roll(IReadOnlyDictionary<uint, int> stats, uint stat, Random rng) =>
        stats.TryGetValue(stat, out int chance) && chance > 0 && rng.Next(100) < chance;

    public static void Register(string id)
    {
        // The two Marker modifiers apply outside missions too. A trinket does
        // not otherwise change the world's drops, vendor sales or curio cases.
        GameEvents.ChestDrops.Add(id, (p, kind, _, drops) =>
        {
            if (kind != "heist_cache" || Stats(p) is not { } bonus
                || !Roll(bonus, Stat.HeistCoinsFromWorldChestsDoublePct, AreaRng(p))) return;
            int n = drops.Count;
            for (int i = 0; i < n; i++)
                if (drops[i].Type.Id == HeistTables.HeistCoinPath) drops.Add(drops[i]);
        });
        GameEvents.Drops.Add(id, roll =>
        {
            var p = roll.Player;
            if (Stats(p) is not { } stats) return;
            var plan = HeistTrip.WingAt(p);
            if (plan is null && stats.GetValueOrDefault(Stat.HeistCoinsDroppedByMonstersDoublePct) <= 0) return;
            if (plan is not null)
            {
                roll.Quantity *= 1 + stats.GetValueOrDefault(Stat.HeistItemQuantityPlusPct) / 100d;
                roll.Rarity *= 1 + stats.GetValueOrDefault(Stat.HeistItemRarityPlusPct) / 100d;
            }
            roll.Changes.Add((drop, random) => Change(p, drop, stats, plan?.AreaLevel, false, random));
        });
    }

    internal static IEnumerable<Item> Chest(Player p, Item item, Random rng)
    {
        if (Stats(p) is not { } stats || ItemsFor(p).ByHash(item.TypeHash) is not { } type
            || HeistTrip.WingAt(p) is not { } plan)
        {
            yield return item;
            yield break;
        }
        foreach (var drop in Change(p, new(item, type), stats, plan.AreaLevel, true, rng)) yield return drop.Item;
    }

    static readonly (uint StatId, string Kind)[] Extra =
    [
        (Stat.HeistAdditionalArmourRewardsFromRewardChestsPct, "Armour"),
        (Stat.HeistAdditionalWeaponsRewardsFromRewardChestsPct, "Weapon"),
        (Stat.HeistAdditionalJewelleryRewardsFromRewardChestsPct, "Jewellery"),
        (Stat.HeistAdditionalGemsRewardsFromRewardChestsPct, "Gems"),
        (Stat.HeistAdditionalEssencesRewardsFromRewardChestsPct, "Essences"),
        (Stat.HeistAdditionalDivinationRewardsFromRewardChestsPct, "DivinationCards"),
        (Stat.HeistAdditionalUniquesRewardsFromRewardChestsPct, "Uniques"),
        (Stat.HeistAdditionalDeliriumRewardsFromRewardChestsPct, "Delirium"),
        (Stat.HeistAdditionalBlightRewardsFromRewardChestsPct, "Blight"),
        (Stat.HeistAdditionalDelveRewardsFromRewardChestsPct, "Delve"),
        (Stat.HeistAdditionalGoldRewardsFromRewardChestsPct, "Gold"),
    ];

    internal static IEnumerable<string> ExtraRewards(Player p, Random rng)
    {
        if (Stats(p) is not { } stats) yield break;
        foreach (var (stat, kind) in Extra)
            if (Roll(stats, stat, rng)) yield return kind;
    }

    // Roll against the original drop only. For example, Transmutation -> Chaos
    // must not then be eligible for Chaos -> Divine on the same drop.
    static readonly Dictionary<string, (uint StatId, string Target)[]> CurrencyChanges = new()
    {
        [OrbOfTransmutation] = [(Stat.HeistCurrencyTransmutationDropsAsAlchemyPct, OrbOfAlchemy),
            (Stat.HeistCurrencyTransmutationDropsAsChaosPct, ChaosOrb), (Stat.HeistCurrencyTransmutationDropsAsRegalPct, RegalOrb)],
        [OrbOfAlteration] = [(Stat.HeistCurrencyAlterationDropsAsAlchemyPct, OrbOfAlchemy),
            (Stat.HeistCurrencyAlterationDropsAsChaosPct, ChaosOrb), (Stat.HeistCurrencyAlterationDropsAsRegalPct, RegalOrb)],
        [OrbOfAugmentation] = [(Stat.HeistCurrencyAugmentationDropsAsAlchemyPct, OrbOfAlchemy),
            (Stat.HeistCurrencyAugmentationDropsAsChaosPct, ChaosOrb), (Stat.HeistCurrencyAugmentationDropsAsRegalPct, RegalOrb)],
        [ChaosOrb] = [(Stat.HeistCurrencyChaosDropsAsDivinePct, DivineOrb), (Stat.HeistCurrencyChaosDropsAsExaltedPct, ExaltedOrb),
            (Stat.HeistCurrencyChaosDropsAsAncientPct, AncientOrb)],
        [RegalOrb] = [(Stat.HeistCurrencyRegalDropsAsDivinePct, DivineOrb), (Stat.HeistCurrencyRegalDropsAsExaltedPct, ExaltedOrb),
            (Stat.HeistCurrencyRegalDropsAsAncientPct, AncientOrb)],
        [OrbOfScouring] = [(Stat.HeistCurrencyScouringDropsAsRegretPct, Regret),
            (Stat.HeistCurrencyScouringDropsAsAnnulmentPct, OrbOfAnnulment)],
        [Regret] = [(Stat.HeistCurrencyRegretDropsAsAnnulmentPct, OrbOfAnnulment)],
        [ChromaticOrb] = [(Stat.HeistCurrencyChromaticDropsAsJewellersPct, JewellersOrb),
            (Stat.HeistCurrencyChromaticDropsAsFusingPct, OrbOfFusing)],
        [JewellersOrb] = [(Stat.HeistCurrencyJewellersDropsAsFusingPct, OrbOfFusing),
            (Stat.HeistCurrencyJewellersDropsAsChromaticPct, ChromaticOrb)],
        [OrbOfFusing] = [(Stat.HeistCurrencyFusingDropsAsChromaticPct, ChromaticOrb)],
    };

    // The ordinary chisel is in drop_currency_weights but has only the
    // quality_currency tag, shared with the Maven-exclusive chisels.
    internal static bool BasicCurrency(ItemCatalog.BaseType type) =>
        type.Class == "StackableCurrency" && type.Id.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal)
        && (type.Id == CartographersChisel || type.Tags.Contains("very_low_tier_currency") || type.Tags.Contains("low_tier_currency")
            || type.Tags.Contains("mid_tier_currency") || type.Tags.Contains("high_tier_currency")
            || type.Tags.Contains("extreme_tier_currency"));

    internal static IEnumerable<ItemDrops.Drop> Change(Player p, ItemDrops.Drop drop, IReadOnlyDictionary<uint, int> stats,
        byte? level, bool chest, Random rng)
    {
        var (item, type) = drop;
        if (type.Id == HeistTables.HeistCoinPath)
        {
            yield return drop;
            if (!chest && Roll(stats, Stat.HeistCoinsDroppedByMonstersDoublePct, rng)) yield return drop;
            yield break;
        }
        if (level is null)
        {
            yield return drop;
            yield break;
        }
        if (BasicCurrency(type))
        {
            int count = item.StackSize;
            if (CurrencyChanges.TryGetValue(type.Id, out var changes))
            {
                int? roll = null;
                foreach (var (stat, target) in changes)
                {
                    if (!stats.TryGetValue(stat, out int chance) || chance <= 0
                        || ItemsFor(p).Find(target) is not { Supported: true } to || to.DropLevel > level) continue;
                    roll ??= rng.Next(100);
                    if ((roll -= chance) >= 0) continue;
                    type = to;
                    item = ItemCatalog.Create(to);
                    break;
                }
            }
            // ChestLoot rolls the chest stat once across both trinket and rogue equipment.
            if (!chest && Roll(stats, Stat.HeistDropsDoubleCurrencyPct, rng)) count *= 2;
            while (count > 0)
            {
                ushort amount = (ushort)Math.Clamp(count, 1, Math.Max(1, (int)type.MaxStack));
                yield return new(item with { StackSize = amount }, type);
                count -= amount;
            }
            yield break;
        }
        if (!type.CanBeMirrored || item.Mirrored || item.Vestigial || item.Corrupted)
        {
            yield return drop;
            yield break;
        }

        var rolls = RollsFor(p);
        if (item.Rarity is ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare
            && item.Influences == ItemInfluence.None && !item.Synthesised && item.FracturedCount == 0 && !rolls.HasEldritchImplicit(item))
        {
            var influence = Roll(stats, Stat.HeistItemsHaveShaperInfluencePct, rng) ? ItemInfluence.Shaper
                : Roll(stats, Stat.HeistItemsHaveElderInfluencePct, rng) ? ItemInfluence.Elder : ItemInfluence.None;
            if (influence != ItemInfluence.None && rolls.TagsWith(type, influence).Count > type.Tags.Count)
            {
                item = item with { Influences = influence };
                if (item.Rarity == ItemRarity.Rare)
                    item = InfluencedItems.WithInfluencedAffix(rolls, type, item, rng);
            }
        }
        if (item.Sockets.All(s => s.Colour is not (SocketColour.Abyss or SocketColour.Delve)))
        {
            if (Roll(stats, Stat.HeistItemsHaveOneAdditionalSocketPct, rng) && item.Sockets.Count < MaximumSockets(item, type)
                && ItemModStats.LocalValue(item, ItemsFor(p).Mods, Stat.LocalSocketsCannotBeWhite) == 0)
            {
                item = item with
                {
                    Sockets = [.. item.Sockets, new(SocketColour.White)],
                    Links = [.. item.Links ?? Enumerable.Repeat((byte)1, item.Sockets.Count), 1],
                };
            }
            if (item.Sockets.Count > 1 && (Roll(stats, Stat.HeistItemsAreFullyLinkedPct, rng)
                || ItemModStats.LocalValue(item, ItemsFor(p).Mods, Stat.LocalAllSocketsLinked) != 0))
                item = item with { Links = [(byte)item.Sockets.Count] };
        }
        if (Roll(stats, Stat.HeistItemsDropIdentifiedPct, rng)) item = item with { Identified = true };
        if (Roll(stats, Stat.HeistItemsDropCorruptedPct, rng)) item = item with { Corrupted = true };
        yield return new(item, type);
    }
}
