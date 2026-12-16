using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record NecromanticShieldBonuses(ItemCatalog Catalog, IReadOnlyDictionary<uint, int> Stats);
    static readonly RuleTable<Item, NecromanticShieldBonuses> NecromanticShieldCache = new();

    static (Item Item, ItemCatalog.BaseType Type)? NecromanticShield(Player player, IReadOnlyDictionary<uint, int> owner)
        => GolemStat(owner, Stat.MinionsGetShieldStatsInsteadOfYou) != 0
            && ActiveOffHand(player) is { Type: { Class: "Shield" } type } shield ? (shield.Item, type) : null;

    static void AddNecromanticShieldStats(Player player, GolemState.Golem minion,
        IReadOnlyDictionary<uint, int> owner, Dictionary<uint, int> recipient)
    {
        if (NecromanticShieldStats(player, owner) is not { } projected) return;
        foreach (var (key, value) in projected) AddProjectedShieldStat(recipient, key, value);
        // The shield is shared. Ahn's Heritage and Malachai's Loop depend on the recipient's
        // charges, including when it has no charge state yet. Never cache those totals on the item.
        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        if (ChargeEffects.HasAny(projected, ChargeScaling.RuleStats))
            foreach (var (key, value) in ChargeEffects.Expand(key => projected.GetValueOrDefault(key),
                type => minion.CombatCharges?.Held(type) ?? 0, static _ => false,
                ChargeScaling.Rules, includePhysicalReduction: false))
                AddProjectedShieldStat(recipient, key, value);
    }

    static IReadOnlyDictionary<uint, int>? NecromanticShieldStats(Player player, IReadOnlyDictionary<uint, int> owner)
    {
        if (NecromanticShield(player, owner) is not { } equipped) return null;
        var (shield, type) = equipped;
        var catalog = ItemsFor(player);
        if (!NecromanticShieldCache.TryGetValue(shield, out var bonuses) || !ReferenceEquals(bonuses.Catalog, catalog))
        {
            var stats = ItemModStats.Global([shield], catalog.Mods, Stats);
            var projected = new Dictionary<uint, int>(stats.Count + 4);
            foreach (var (key, value) in stats)
                AddProjectedShieldStat(projected, key switch
                {
                    Stat.CombinedBaseBlockPct or Stat.AdditionalBlockPct or Stat.AttackBlockPct or Stat.ShieldBlockPct
                        => Stat.MonsterBaseBlockPct,
                    Stat.AdditionalSpellBlockPct => Stat.BaseSpellBlockPct,
                    _ => key,
                }, value);
            AddProjectedShieldStat(projected, Stat.MonsterBaseBlockPct, ItemModStats.ShieldBlock(catalog, shield, type));
            if (catalog.Defences(type) is { } defences)
            {
                var (armour, evasion, shieldPool) = ItemDefences.Calculate(shield, defences, catalog.Mods);
                AddProjectedShieldStat(projected, Stat.BasePhysicalDamageReductionRating, armour);
                AddProjectedShieldStat(projected, Stat.BaseEvasionRating, evasion);
                AddProjectedShieldStat(projected, Stat.BaseMaximumEnergyShield, shieldPool);
            }
            bonuses = new(catalog, projected);
            NecromanticShieldCache.AddOrUpdate(shield, bonuses);
        }
        return bonuses.Stats;
    }

    static void AddProjectedShieldStat(Dictionary<uint, int> to, uint key, int value)
    {
        if (value != 0) to[key] = ActorScale.Add(key, to.GetValueOrDefault(key), value);
    }
}
