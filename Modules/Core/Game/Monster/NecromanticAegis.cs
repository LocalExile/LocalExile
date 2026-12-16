using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record NecromanticShieldBonuses(ItemCatalog Catalog, IReadOnlyDictionary<uint, int> Stats);
    static readonly RuleTable<Item, NecromanticShieldBonuses> NecromanticShieldCache = new();

    static (Item Item, ItemCatalog.BaseType Type)? NecromanticShield(Player player, IReadOnlyDictionary<uint, int> owner)
        => GolemStat(owner, Stat.MinionsGetShieldStatsInsteadOfYou) != 0
            && ActiveOffHand(player) is { Type: { Class: "Shield" } type } shield ? (shield.Item, type) : null;

    static uint ProjectShieldStatKey(uint key) => key switch
    {
        Stat.CombinedBaseBlockPct or Stat.AdditionalBlockPct or Stat.AttackBlockPct or Stat.ShieldBlockPct
            => Stat.MonsterBaseBlockPct,
        Stat.AdditionalSpellBlockPct => Stat.BaseSpellBlockPct,
        _ => key,
    };

    static void AddNecromanticShieldStats(Player player, GolemState.Golem minion,
        IReadOnlyDictionary<uint, int> owner, Dictionary<uint, int> recipient, double now)
    {
        if (NecromanticShieldStats(player, owner) is not { } projected) return;
        foreach (var (key, value) in projected) AddProjectedShieldStat(recipient, key, value);
        if (minion.Monster is not null && GearConditions(projected) is { Effects.Length: > 0 } conditions)
        {
            var state = conditions.Read(player, minion, now);
            foreach (var effect in conditions.Effects)
                if (((state & effect.When) != 0) != effect.Absent)
                    AddProjectedShieldStat(recipient, effect.Target, projected[effect.Source]);
        }
        // The shield is shared. Ahn's Heritage and Malachai's Loop depend on the recipient's
        // charges, including when it has no charge state yet. Never cache those totals on the item.
        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        int Held(ChargeType type) => MinionHeldCharges(minion, owner, recipient, type);
        int Maximum(ChargeType type) => MinionChargeMaximum(minion, owner, recipient, type);
        bool CountsAsMax(ChargeType type) => ChargeScaling.CountsAsMaximum(type, key => recipient.GetValueOrDefault(key));
        int Effective(ChargeType type) => MinionEffectiveCharges(minion, owner, recipient, type);
        ApplyMaximumChargeGear(projected, recipient, Held, Maximum, guardian: false, CountsAsMax, ProjectShieldStatKey);
        if (ChargeEffects.HasAny(projected, ChargeScaling.RuleStats))
            foreach (var (key, value) in ChargeEffects.Expand(key => projected.GetValueOrDefault(key),
                Held, static _ => false, ChargeScaling.Rules, maximum: Maximum,
                includePhysicalReduction: false, countsAsMax: CountsAsMax))
                AddProjectedShieldStat(recipient, ProjectShieldStatKey(key), value);
        if (HasItemChargeEffects(projected))
        {
            foreach (var (key, value) in ItemChargeDefences.Expand(key => projected.GetValueOrDefault(key), Effective, static _ => false))
                AddProjectedShieldStat(recipient, ProjectShieldStatKey(key), value);
            foreach (var (key, value) in ItemChargeDamage.Expand(key => projected.GetValueOrDefault(key), Effective, static _ => false))
                AddProjectedShieldStat(recipient, ProjectShieldStatKey(key), value);
        }
    }

    static IReadOnlyDictionary<uint, int>? NecromanticShieldStats(Player player, IReadOnlyDictionary<uint, int> owner)
    {
        if (NecromanticShield(player, owner) is not { } equipped) return null;
        var (shield, type) = equipped;
        var catalog = ItemsFor(player);
        if (!NecromanticShieldCache.TryGetValue(shield, out var bonuses) || !ReferenceEquals(bonuses.Catalog, catalog))
        {
            using var leagueScope = new GameEvents.ItemLeagueScope(player);
            var stats = ItemModStats.Global([shield], catalog.Mods, Stats);
            ItemStatAliases.Apply(stats);
            var projected = new Dictionary<uint, int>(stats.Count + 4);
            foreach (var (key, value) in stats)
                AddProjectedShieldStat(projected, ProjectShieldStatKey(key), value);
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
