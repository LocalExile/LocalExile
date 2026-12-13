using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>
/// Audited map and monster stat mechanics wired into area projection, monster aggro/damage,
/// kill-time drop transforms, and difficulty-gated monster drop bonuses.
/// </summary>
public static partial class Game
{
    internal static void ApplyMapChargeBlocks(MapMods map, Action<uint, int> add)
    {
        if (map.Get(Stat.MapPlayersCannotGainEnduranceCharges) != 0) add(Stat.CannotGainEnduranceCharges, 1);
        if (map.Get(Stat.MapPlayersCannotGainFrenzyCharges) != 0) add(Stat.CannotGainFrenzyCharges, 1);
        if (map.Get(Stat.MapPlayersCannotGainPowerCharges) != 0) add(Stat.CannotGainPowerCharges, 1);
    }

    internal static void ApplyMapMonsterConversionAndMaxRes(MapMods mods, Dictionary<uint, int> extra)
    {
        AddScaled(Stat.MapMonstersPctPhysicalDamageToConvertToFire, Stat.BasePhysicalDamagePctToConvertToFire);
        AddScaled(Stat.MapMonstersPctPhysicalDamageToConvertToCold, Stat.BasePhysicalDamagePctToConvertToCold);
        AddScaled(Stat.MapMonstersPctPhysicalDamageToConvertToLightning, Stat.BasePhysicalDamagePctToConvertToLightning);
        AddScaled(Stat.MapMonstersAdditionalMaximumAllElementalResistancesPct, Stat.AdditionalMaximumAllElementalResistancesPct);

        void AddScaled(uint mapStat, uint monsterStat)
        {
            if (mods.Get(mapStat) is int v and not 0)
                extra[monsterStat] = ActorScale.Saturate((long)extra.GetValueOrDefault(monsterStat) + v);
        }
    }

    internal static int ResolveMonsterAggroRange(int baseAggro, MonsterModSet mods)
    {
        int pct = mods.Effects[Stat.MonsterAggroRadiusPlusPct];
        if (pct == 0 || baseAggro <= 0) return baseAggro;
        return Math.Max(1, (int)Math.Round(baseAggro * Math.Max(0, 1 + pct / 100.0)));
    }

    internal static double MonsterOutgoingDamageMoreFactor(Player player, SpawnedMonster m)
    {
        double factor = 1.0;
        int perMate = m.Mods.Effects[Stat.MonsterDamagePlusPctFinalPerAlivePackmate];
        if (perMate != 0 && m.PackId != 0)
        {
            int alive = 0;
            foreach (var other in player.Area.Monsters.Values)
                if (!ReferenceEquals(other, m) && !other.Dead && other.Life > 0 && other.PackId == m.PackId)
                    alive++;
            if (alive > 0) factor *= Math.Max(0, 1 + (double)perMate * alive / 100.0);
        }
        int azmeriDust = m.Mods.Effects[Stat.MonsterDamagePlusPctFinalFromAzmeriDust];
        if (azmeriDust != 0 && m.Mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0)
            factor *= Math.Max(0, 1 + azmeriDust / 100.0);
        return factor;
    }

    internal static (int QuantityPct, int RarityPct) MonsterAreaDifficultyDropBonus(SpawnedMonster m, int areaLevel)
    {
        int qty = 0, rar = 0;
        if (areaLevel >= 35)
        {
            qty += m.Effects[Stat.MonsterAdditionalQuantityOfDroppedItemsInCruelPlusPct];
            rar += m.Effects[Stat.MonsterAdditionalRarityOfDroppedItemsInCruelPlusPct];
        }
        if (areaLevel >= 55)
        {
            qty += m.Effects[Stat.MonsterAdditionalQuantityOfDroppedItemsInMercilessPlusPct];
            rar += m.Effects[Stat.MonsterAdditionalRarityOfDroppedItemsInMercilessPlusPct];
        }
        return (qty, rar);
    }

    internal static void ApplyMapDropTransforms(MapMods? mapMods, ItemCatalog catalog, List<ItemDrops.Drop> drops, Random rng)
    {
        if (mapMods is null || drops.Count == 0) return;
        bool equipIdentified = mapMods.Get(Stat.MapEquipmentDropsIdentified) != 0;
        int plusOneIlvlPct = Math.Clamp(mapMods.Get(Stat.MapPlus1ItemLevelDropsPctChance), 0, 100);
        int alchToChaosPct = Math.Clamp(mapMods.Get(Stat.MapAlchemyToChaosPct), 0, 100);
        int corruptRareMapsPct = Math.Clamp(mapMods.Get(Stat.MapRareMapsDropCorruptedChancePct), 0, 100);
        if (!equipIdentified && plusOneIlvlPct == 0 && alchToChaosPct == 0 && corruptRareMapsPct == 0) return;

        ItemCatalog.BaseType? chaosType = alchToChaosPct > 0
            ? catalog.Find("Metadata/Items/Currency/CurrencyRerollRare") : null;

        for (int i = 0; i < drops.Count; i++)
        {
            var drop = drops[i];
            if (chaosType is { Supported: true } && drop.Type.Id == "Metadata/Items/Currency/CurrencyUpgradeToRare"
                && RandomRolls.Chance(alchToChaosPct, 100, rng))
            {
                drop = new(ItemCatalog.Create(chaosType) with
                {
                    StackSize = drop.Item.StackSize,
                    ItemLevel = drop.Item.ItemLevel,
                }, chaosType);
            }
            if (equipIdentified && !drop.Item.Identified && !drop.Type.Stackable
                && drop.Type.Class is not ("Map" or "MapKey")
                && drop.Item.Rarity is ItemRarity.Magic or ItemRarity.Rare)
            {
                drop = drop with { Item = drop.Item with { Identified = true } };
            }
            if (plusOneIlvlPct > 0 && drop.Item.ItemLevel > 0 && drop.Item.ItemLevel < 100
                && !drop.Type.Stackable && drop.Type.Class != ItemDrops.GoldClass
                && RandomRolls.Chance(plusOneIlvlPct, 100, rng))
            {
                drop = drop with { Item = drop.Item with { ItemLevel = (byte)(drop.Item.ItemLevel + 1) } };
            }
            if (corruptRareMapsPct > 0 && !drop.Item.Corrupted && drop.Type.Class == "Map"
                && drop.Item.Rarity == ItemRarity.Rare
                && RandomRolls.Chance(corruptRareMapsPct, 100, rng))
            {
                drop = drop with { Item = drop.Item with { Corrupted = true } };
            }
            drops[i] = drop;
        }
    }
}
