using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

// Conditions on the host item only. Two matching eyes satisfy a "with" condition once,
// whereas the three weapon modifiers count each matching socket independently.
static class AbyssSocketBonuses
{
    static readonly uint Melee = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssMelee");
    static readonly uint Ranged = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssRanged");
    static readonly uint Caster = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssCaster");
    static readonly uint Summoner = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssSummoner");

    public static ItemModStats.DerivedValue[]? Apply(Item item, ModCatalog mods, ItemModStats.DerivedValue[]? prior)
    {
        int melee = 0, ranged = 0, caster = 0, summoner = 0;
        foreach (var socket in item.Sockets)
        {
            if (socket is not { Colour: SocketColour.Abyss, Gem: { } eye }) continue;
            if (eye.TypeHash == Melee) melee++;
            else if (eye.TypeHash == Ranged) ranged++;
            else if (eye.TypeHash == Caster) caster++;
            else if (eye.TypeHash == Summoner) summoner++;
        }
        if (melee + ranged + caster + summoner == 0) return prior;
        List<ItemModStats.DerivedValue>? bonus = null;
        void Add(uint key, long amount, bool local = false)
        {
            if (amount != 0) (bonus ??= []).Add(new(key, (int)Math.Clamp(amount, int.MinValue, int.MaxValue), local));
        }
        foreach (var mod in ItemModStats.AllMods(item))
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
            {
                int value = mod.Values[i];
                if (value == 0) continue;
                switch (row.Stats[i].Id)
                {
                    case Stat.LocalPhysicalDamagePlusPctPerSocketedMurderousJewel:
                        Add(Stat.LocalPhysicalDamagePlusPct, (long)melee * value, local: true); break;
                    case Stat.LocalAttackSpeedPlusPctPerSocketedSearchingJewel:
                        Add(Stat.LocalAttackSpeedPlusPct, (long)ranged * value, local: true); break;
                    case Stat.LocalCriticalStrikeChancePlusPctPerSocketedHypnoticJewel:
                        Add(Stat.LocalCriticalStrikeChancePlusPct, (long)caster * value, local: true); break;
                    case Stat.LocalAttacksIntimidateOnHitFor4SecondsWithMeleeAbyssJewelSocketed when melee != 0:
                        Add(Stat.AttacksIntimidateOnHitPct, 100); break;
                    case Stat.LocalGainFortifyOnMeleeHitChancePctWithMeleeAbyssJewelSocketed when melee != 0:
                        Add(Stat.ChanceToFortifyOnMeleeHitPlusPct, value); break;
                    case Stat.LocalGainXRageOnAttackHitWithMeleeAbyssJewelSocketed when melee != 0:
                        Add(Stat.GainXRageOnMeleeHit, value); break;
                    case Stat.LocalAttacksGrantOnslaughtOnKillChancePctWithRangedAbyssJewelSocketed when ranged != 0:
                        Add(Stat.ChanceToGainOnslaughtOnKillWithAttacksPct, value); break;
                    case Stat.LocalAttacksMaimOnHitFor4SecondsWithRangedAbyssJewelSocketed when ranged != 0:
                        Add(Stat.LocalMaimOnHit, 1); break;
                    case Stat.LocalBlindEnemiesOnAttackHitsWithRangedAbyssJewelSocketed when ranged != 0:
                        Add(Stat.AttacksChanceToBlindOnHitPct, 100); break;
                    case Stat.LocalSpellsGainArcaneSurgeOnHitWithCasterAbyssJewelSocketed when caster != 0:
                        Add(Stat.GainArcaneSurgeOnHitPctChance, 100); break;
                    case Stat.LocalMinionsChanceToGainUnholyMightOnSpellHit4SecondsPctWithMinionAbyssJewelSocketed when summoner != 0:
                        Add(Stat.MinionsChanceToGainUnholyMightOnSpellHit4SecondsPct, value); break;
                }
            }
        }
        return bonus is null ? prior : prior is null ? [.. bonus] : [.. prior, .. bonus];
    }
}
