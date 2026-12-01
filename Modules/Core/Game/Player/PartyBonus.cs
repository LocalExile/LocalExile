using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Party scaling from client.db GameConstants (3.29.3c, verified against party panel 0x14023bbc0 &
    // ClientStrings.PartyModifierInfoHoverLootNoArgs):
    // - Monster life per additional player: +50% normal, +60% magic, +80% rare, +100% unique.
    // - Quantity per additional player: +23% Normal (PartyQuantityBonusPerAdditionalPlayer),
    //   +53% Ruthless (PartyQuantityBonusPerAdditionalPlayerHardMode), +0% Rarity.
    // - Active allied Mercenary follower counts as +0.5 additional player (MercenaryPartyScalingValue = 50).
    // - Only living party members in the same instance (and within ~2 screens = 220 cells on kills) contribute;
    //   AFK hideout party members never inflate loot or life.
    // Applies to eligible monster drops (currency, gold, gems, equipment, uniques) and non-map/non-card strongboxes;
    // NEVER scales map drops, Cartographer's/Diviner's strongboxes, or fixed league reward chests.
    const double PartyLootProximityCells = 220.0;
    const double PartyLootProximitySq = PartyLootProximityCells * PartyLootProximityCells;

    static readonly (int NormalLife, int MagicLife, int RareLife, int UniqueLife, double QtyNormal, double QtyHardMode, double MercenaryScale) PartyConstants = LoadPartyConstants();

    static (int, int, int, int, double, double, double) LoadPartyConstants()
    {
        int normal = 50, magic = 60, rare = 80, unique = 100;
        double qtyNormal = 0.23, qtyHard = 0.53, mercScale = 0.50;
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
                    case "MercenaryPartyScalingValue": mercScale = val / 100.0; break;
                }
            }
        }
        return (normal, magic, rare, unique, qtyNormal, qtyHard, mercScale);
    }

    /// <summary>Effective additional player count for party scaling: living party members present in the same instance
    /// (within proximity when <paramref name="killAt"/> is supplied, excluding AFK members in other instances/hideout)
    /// plus active living friendly mercenary companions scaled by <c>MercenaryPartyScalingValue</c> (0.5 each).</summary>
    public static double EffectiveExtraPartyPlayers(Player player, (int X, int Y)? killAt = null)
    {
        double extraHumans = 0;
        int declaredExtra = Math.Max(0, player.PartySize - 1);
        if (declaredExtra > 0)
        {
            var inst = player.Instance;
            int inInstance = 0;
            int nearby = 0;
            if (inst is not null)
            {
                double now = killAt is not null ? AreaTime(player) : 0;
                foreach (var peer in inst.PlayersExcept(player.Id))
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
                    inInstance++;
                    if (killAt is { } at)
                    {
                        var pos = peer.Walk.Position(now);
                        double dx = pos.X - at.X, dy = pos.Y - at.Y;
                        if (dx * dx + dy * dy <= PartyLootProximitySq) nearby++;
                    }
                    else
                    {
                        nearby++;
                    }
                }
            }
            if (inInstance > 0)
            {
                extraHumans = Math.Min(declaredExtra, nearby);
            }
            else
            {
                // Distinguish a real live party whose members are AFK in another instance (e.g. hideout -> 0 bonus)
                // from headless single-player tests setting player.PartySize directly without spawning peer connections.
                bool hasRemotePartyPeers = false;
                foreach (var other in Program.InGame.Keys)
                {
                    if (!ReferenceEquals(other, player) && !other.Closed && other.PartySize > 1
                        && !ReferenceEquals(other.Instance, inst))
                    {
                        hasRemotePartyPeers = true;
                        break;
                    }
                }
                extraHumans = hasRemotePartyPeers ? 0 : declaredExtra;
            }
        }

        int activeMercenaries = 0;
        if (player.Area?.Monsters is { Count: > 0 } monsters)
        {
            foreach (var m in monsters.Values)
            {
                if (!m.Dead && m.Life > 0 && !m.Hostile
                    && m.Variety is { Id: var vid }
                    && vid.Contains("/Mercenaries/", StringComparison.Ordinal))
                    activeMercenaries++;
            }
        }
        return extraHumans + activeMercenaries * Math.Max(0.0, PartyConstants.MercenaryScale);
    }

    public static int PartyMonsterLife(Player player, MonsterRarity rarity)
    {
        double extra = EffectiveExtraPartyPlayers(player);
        if (extra <= 0) return 0;
        int perPlayer = rarity switch
        {
            MonsterRarity.Magic => PartyConstants.MagicLife,
            MonsterRarity.Rare => PartyConstants.RareLife,
            MonsterRarity.Unique => PartyConstants.UniqueLife,
            _ => PartyConstants.NormalLife,
        };
        return (int)Math.Round(extra * perPlayer);
    }

    /// <summary>Multiplicative party item-quantity factor for eligible monster drops and non-map/non-diviner containers:
    /// 1 + effectiveExtraPlayers × 0.23 in Normal leagues (0.53 in HardMode/Ruthless), including active mercenary
    /// followers (+0.5 each) and excluding AFK party members outside the instance or kill proximity.</summary>
    public static double PartyQuantityFactor(Player player, (int X, int Y)? killAt = null)
    {
        double extra = EffectiveExtraPartyPlayers(player, killAt);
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
