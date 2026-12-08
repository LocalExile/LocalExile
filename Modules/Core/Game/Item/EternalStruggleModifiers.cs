using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

internal static class EternalStruggleModifiers
{
    static readonly uint OnyxAmulet = ItemCatalog.ComputeHash32("Metadata/Items/Amulets/Amulet7");
    const string Cull = "KillEnemyInstantlyExarchDominantUnique__1";
    const string Madness = "MalignantMadnessCritEaterDominantUnique__1";

    public static ItemModStats.ModifierValueRule? For(Item item, ModCatalog mods)
    {
        if (item.TypeHash != OnyxAmulet || item.Rarity != ItemRarity.Unique) return null;
        int exarch = 0, eater = 0;
        foreach (var implicitMod in item.Mods)
        {
            if (implicitMod.Section != ModSection.Implicit || mods.ByHash(implicitMod.Hash) is not { } row
                || ItemRolls.EldritchTier(row.Id) is not int tier) continue;
            if (row.GenerationType == ItemRolls.ExarchImplicit) exarch = Math.Max(exarch, tier);
            if (row.GenerationType == ItemRolls.EaterImplicit) eater = Math.Max(eater, tier);
        }
        return (mod, row, stat, _) => row.Id switch
        {
            Cull => eater > 0 && exarch > eater ? mod.Values[stat] : 0,
            Madness => exarch > 0 && eater > exarch ? mod.Values[stat] : 0,
            _ => null,
        };
    }
}
