using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>
/// Audited map and monster stat mechanics wired into area projection, monster aggro/damage,
/// and kill-time drop transforms.
/// </summary>
public static partial class Game
{
    internal static void ApplyMapChargeBlocks(MapMods map, Action<uint, int> add)
    {
        if (map.Get(Stat.MapPlayersCannotGainEnduranceCharges) != 0) add(Stat.CannotGainEnduranceCharges, 1);
        if (map.Get(Stat.MapPlayersCannotGainFrenzyCharges) != 0) add(Stat.CannotGainFrenzyCharges, 1);
        if (map.Get(Stat.MapPlayersCannotGainPowerCharges) != 0) add(Stat.CannotGainPowerCharges, 1);
    }

    internal static int ResolveMonsterAggroRange(int baseAggro, MonsterModSet mods)
    {
        int pct = mods.Effects[Stat.MonsterAggroRadiusPlusPct];
        if (pct == 0 || baseAggro <= 0) return baseAggro;
        return (int)Math.Clamp(Math.Round(baseAggro * (1 + pct / 100.0)), 0, int.MaxValue);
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
        if (azmeriDust != 0)
            factor *= Math.Max(0, 1 + azmeriDust / 100.0);
        return factor;
    }

    // Roll separately for each generated item, before item level determines sockets and affix tiers.
    internal static DropContext MapDropContext(DropContext context, MapMods? map)
    {
        if (map?.Get(Stat.MapPlus1ItemLevelDropsPctChance) is not (> 0 and var chance)) return context;
        return context with { AdjustItemLevel = LevelRoll(Math.Min(100, chance)) };

        static Func<int, Random, int> LevelRoll(int pct) => (level, rng) =>
            level is > 0 and < 100 && RandomRolls.Chance(pct, 100, rng) ? level + 1 : level;
    }

    internal static void ApplyMapDropTransforms(MapMods? mapMods, Player player, List<ItemDrops.Drop> drops, Random rng)
    {
        if (mapMods is null || drops.Count == 0) return;
        bool equipIdentified = mapMods.Get(Stat.MapEquipmentDropsIdentified) != 0;
        int alchToChaosPct = Math.Clamp(mapMods.Get(Stat.MapAlchemyToChaosPct), 0, 100);
        int corruptRareMapsPct = Math.Clamp(mapMods.Get(Stat.MapRareMapsDropCorruptedChancePct), 0, 100);
        if (!equipIdentified && alchToChaosPct == 0 && corruptRareMapsPct == 0) return;

        ItemCatalog.BaseType? chaosType = alchToChaosPct > 0
            ? ItemsFor(player).ById("Metadata/Items/Currency/CurrencyRerollRare") : null;

        for (int i = 0; i < drops.Count; i++)
        {
            var drop = drops[i];
            if (chaosType is { Supported: true } && drop.Type.Id == "Metadata/Items/Currency/CurrencyUpgradeToRare"
                && RandomRolls.Chance(alchToChaosPct, 100, rng))
            {
                drop = drop with { Type = chaosType, Item = ItemCatalog.Create(chaosType, random: rng) with
                {
                    StackSize = drop.Item.StackSize,
                    ItemLevel = drop.Item.ItemLevel,
                } };
            }
            if (equipIdentified && !drop.Item.Identified && ItemDrops.EquipmentClasses.Contains(drop.Type.Class))
            {
                drop = drop with { Item = drop.Item with { Identified = true } };
            }
            if (corruptRareMapsPct > 0 && !drop.Item.Corrupted && drop.Type.Class == "Map"
                && drop.Item.Rarity == ItemRarity.Rare
                && RandomRolls.Chance(corruptRareMapsPct, 100, rng))
            {
                drop = CorruptOneDrop(ItemsFor(player), RollsFor(player), UniquesFor(player), MapDevices,
                    DropsFor(player).UniqueWeight, drop, rng);
            }
            drops[i] = drop;
        }
    }
}
