using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

// Each condition checks the host item once, regardless of how many matching eyes it has.
static class AbyssSocketBonuses
{
    static readonly uint Melee = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssMelee");
    static readonly uint Ranged = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssRanged");
    static readonly uint Summoner = ItemCatalog.ComputeHash32("Metadata/Items/Jewels/JewelAbyssSummoner");

    public static ItemModStats.DerivedValue[]? Apply(Item item, ModCatalog mods, ItemModStats.DerivedValue[]? prior)
    {
        int melee = 0, ranged = 0, summoner = 0;
        foreach (var socket in item.Sockets)
        {
            if (socket is not { Colour: SocketColour.Abyss, Gem: { } eye }) continue;
            if (eye.TypeHash == Melee) melee++;
            else if (eye.TypeHash == Ranged) ranged++;
            else if (eye.TypeHash == Summoner) summoner++;
        }
        if (melee + ranged + summoner == 0) return prior;
        List<ItemModStats.DerivedValue>? bonus = null;
        void Add(uint key, int amount)
        {
            if (amount != 0) (bonus ??= []).Add(new(key, amount, Local: false));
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
                    case Stat.LocalGainFortifyOnMeleeHitChancePctWithMeleeAbyssJewelSocketed when melee != 0:
                        Add(Stat.ChanceToFortifyOnMeleeHitPlusPct, value); break;
                    case Stat.LocalGainXRageOnAttackHitWithMeleeAbyssJewelSocketed when melee != 0:
                        Add(Stat.GainXRageOnMeleeHit, value); break;
                    case Stat.LocalAttacksGrantOnslaughtOnKillChancePctWithRangedAbyssJewelSocketed when ranged != 0:
                        Add(Stat.ChanceToGainOnslaughtOnKillWithAttacksPct, value); break;
                    case Stat.LocalBlindEnemiesOnAttackHitsWithRangedAbyssJewelSocketed when ranged != 0:
                        Add(Stat.AttacksChanceToBlindOnHitPct, 100); break;
                    case Stat.LocalMinionsChanceToGainUnholyMightOnSpellHit4SecondsPctWithMinionAbyssJewelSocketed when summoner != 0:
                        Add(Stat.MinionsChanceToGainUnholyMightOnSpellHit4SecondsPct, value); break;
                }
            }
        }
        return bonus is null ? prior : prior is null ? [.. bonus] : [.. prior, .. bonus];
    }
}
