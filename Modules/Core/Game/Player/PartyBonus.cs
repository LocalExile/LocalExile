using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Party scaling from client.db GameConstants (3.29.3c, verified against party panel 0x14023bbc0 &
    // ClientStrings.PartyModifierInfoHoverLootNoArgs):
    // - Monster life per additional player: +50% normal, +60% magic, +80% rare, +100% unique.
    // - Quantity per additional player: +23% Normal (PartyQuantityBonusPerAdditionalPlayer),
    //   +53% Ruthless (PartyQuantityBonusPerAdditionalPlayerHardMode), +0% Rarity.
    // Applies to eligible monster drops (currency, gold, gems, equipment, uniques) and non-map/non-card strongboxes;
    // NEVER scales map drops, Cartographer's/Diviner's strongboxes, or fixed league reward chests.
    static readonly (int NormalLife, int MagicLife, int RareLife, int UniqueLife, double QtyNormal, double QtyHardMode) PartyConstants = LoadPartyConstants();

    static (int, int, int, int, double, double) LoadPartyConstants()
    {
        int normal = 50, magic = 60, rare = 80, unique = 100;
        double qtyNormal = 0.23, qtyHard = 0.53;
        if (ClientTables.Has("GameConstants"))
        {
            foreach (var row in ClientTables.Table("GameConstants"))
            {
                string id = row.Text("Id") ?? "";
                int val = row.Int("Value");
                switch (id)
                {
                    case "PartyNormalMonsterLifePerAdditionalPlayer": normal = val; break;
                    case "PartyMagicMonsterLifePerAdditionalPlayer": magic = val; break;
                    case "PartyRareMonsterLifePerAdditionalPlayer": rare = val; break;
                    case "PartyUniqueMonsterLifePerAdditionalPlayer": unique = val; break;
                    case "PartyQuantityBonusPerAdditionalPlayer": qtyNormal = val / 100.0; break;
                    case "PartyQuantityBonusPerAdditionalPlayerHardMode": qtyHard = val / 100.0; break;
                }
            }
        }
        return (normal, magic, rare, unique, qtyNormal, qtyHard);
    }

    public static int PartyMonsterLife(Player player, MonsterRarity rarity) => Math.Max(0, player.PartySize - 1) * rarity switch
    {
        MonsterRarity.Magic => PartyConstants.MagicLife,
        MonsterRarity.Rare => PartyConstants.RareLife,
        MonsterRarity.Unique => PartyConstants.UniqueLife,
        _ => PartyConstants.NormalLife,
    };

    /// <summary>Multiplicative party item-quantity factor for eligible monster drops and non-map/non-diviner containers:
    /// 1 + (partySize - 1) × 0.23 in Normal leagues (0.53 in HardMode/Ruthless).</summary>
    public static double PartyQuantityFactor(Player player)
    {
        int extra = Math.Max(0, player.PartySize - 1);
        if (extra <= 0) return 1.0;
        double perPlayer = LeagueFor(player).HardMode ? PartyConstants.QtyHardMode : PartyConstants.QtyNormal;
        return 1.0 + extra * Math.Max(0.0, perPlayer);
    }

    // Retained helper for callers that explicitly duplicate currency drops by party bonus outside the main roll loop.
    public static IEnumerable<ItemDrops.Drop> PartyCurrency(Player player, IReadOnlyList<ItemDrops.Drop> drops, Random rng)
    {
        double more = PartyQuantityFactor(player) - 1.0;
        if (more <= 0) yield break;
        foreach (var drop in drops.Where(d => d.Type.Class == "StackableCurrency").ToList())
        {
            int times = (int)Math.Floor(more) + (rng.NextDouble() < more - Math.Floor(more) ? 1 : 0);
            for (int i = 0; i < times; i++) yield return drop with { Item = drop.Item };
        }
    }
}
