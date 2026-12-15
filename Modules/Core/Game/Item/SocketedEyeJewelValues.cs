using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

/// <summary>Local modifiers that count the Eye Jewels of one kind in the item's own Abyssal Sockets (Spinesnatch: "25% increased Physical
/// Damage per socketed Murderous Eye Jewel" and its Searching and Hypnotic siblings). Each becomes its plain local stat here, once per jewel.</summary>
static class SocketedEyeJewelValues
{
    // (per-jewel stat, the jewel's type, target stat)
    static readonly (uint Source, uint Jewel, uint Target)[] Rules =
    [
        (Stat.LocalPhysicalDamagePlusPctPerSocketedMurderousJewel, Type("Melee"), Stat.LocalPhysicalDamagePlusPct),
        (Stat.LocalAttackSpeedPlusPctPerSocketedSearchingJewel, Type("Ranged"), Stat.LocalAttackSpeedPlusPct),
        (Stat.LocalCriticalStrikeChancePlusPctPerSocketedHypnoticJewel, Type("Caster"), Stat.LocalCriticalStrikeChancePlusPct),
    ];

    static uint Type(string kind) => InstanceEntities.ObjectTypeHash("Metadata/Items/Jewels/JewelAbyss" + kind);

    public static ItemModStats.DerivedValue[]? AddTo(ItemModStats.DerivedValue[]? known, Item item, ModCatalog mods)
    {
        List<ItemModStats.DerivedValue>? found = null;
        foreach (var rule in Rules)
        {
            int jewels = 0;
            foreach (var socket in item.Sockets)
                if (socket is { Colour: SocketColour.Abyss, Gem: { } jewel } && jewel.TypeHash == rule.Jewel) jewels++;
            if (jewels == 0) continue;
            foreach (var mod in ItemModStats.AllMods(item))
                if (mods.ByHash(mod.Hash) is { } row)
                    for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                        if (row.Stats[s].Id == rule.Source)
                            (found ??= [.. known ?? []]).Add(new(rule.Target, ActorScale.Saturate((long)mod.Values[s] * jewels), Local: true));
        }
        return found is null ? known : [.. found];
    }
}
