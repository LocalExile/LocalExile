using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Memory Strands on drops in a Memory Influenced (Originator) map, one with <c>map_zana_influence</c>: non-unique,
/// uncorrupted equipment may drop with strands, more often by <c>map_zana_influence_equipment_item_chance_+%</c> and the
/// player's Rose Petals (<see cref="OriginatorPetals"/>), less often on a repeated memory (<c>..._chance_+%_final</c>), the
/// count rolled twice with the best kept at <c>map_zana_influence_equipment_item_lucky_chance_%</c>. Then every found
/// item with strands, these or <see cref="VoidstoneRewards"/>' ones, gets <c>map_item_zana_influence_+</c> more (the
/// Orb of Intention's enchant).
/// ESTIMATED: retail publishes neither the chance nor the count; poewiki only says Originator maps stay the best
/// source, above the 2% of every map after the Incarnation of Dread.
/// </summary>
internal static class OriginatorStrandDrops
{
    const int BaseChancePct = 10;
    const int MaxRolledStrands = 50;

    // The Atlas bonus applies to equipment dropped in all maps, including the ordinary post-Dread roll.
    internal static double ChancePct(int basePct, MapMods mods, Player player) =>
        basePct * Math.Max(0, 100L + mods.Get(Stat.MapZanaInfluenceEquipmentItemChancePlusPct)) / 100.0
        * Math.Max(0, 100L + mods.Get(Stat.MapZanaInfluenceEquipmentItemChancePlusPctFinal)) / 100.0
        * OriginatorPetals.MoreChance(player);

    internal static bool Eligible(ItemDrops.Drop drop) =>
        drop.Item.Rarity != ItemRarity.Unique && !drop.Item.Corrupted && !drop.Type.Unmodifiable
        && (drop.Type.Components.Contains("Weapon") || drop.Type.Components.Contains("Armour")
            || drop.Type.Class is "Amulet" or "Ring" or "Belt" or "Quiver");

    internal static void Equipment(DropRoll roll)
    {
        var player = roll.Player;
        if (global::Game.MapModsOf(player) is not { } mods || mods.Get(Stat.MapZanaInfluence) <= 0) return;
        double chancePct = ChancePct(BaseChancePct, mods, player);
        int luckyPct = mods.Get(Stat.MapZanaInfluenceEquipmentItemLuckyChancePct);
        int extra = mods.Get(Stat.MapItemZanaInfluencePlus);
        var previous = roll.RollStrands;
        roll.RollStrands = random =>
        {
            int strands = previous?.Invoke(random) ?? 0;
            if (strands == 0 && random.NextDouble() * 100 < chancePct)
            {
                strands = Roll(random);
                if (random.Next(100) < luckyPct) strands = Math.Max(strands, Roll(random));
            }
            return strands == 0 ? (byte)0 : (byte)Math.Clamp(strands + extra, 1, byte.MaxValue);
        };
        roll.Changes.Add((drop, random) => drop.StrandsRolled || !Eligible(drop) ? [drop] :
            [drop with { Item = drop.Item with { MemoryStrands = drop.Item.MemoryStrands > 0
                ? (byte)Math.Clamp(drop.Item.MemoryStrands + extra, 1, byte.MaxValue) : roll.RollStrands(random) }, StrandsRolled = true }]);
    }

    // 1-50, low counts likelier (mean about 17).
    static int Roll(Random random)
    {
        double u = random.NextDouble();
        return 1 + (int)(u * u * MaxRolledStrands);
    }
}
