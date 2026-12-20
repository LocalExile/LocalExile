using GameServer.Core.World;

public static partial class Game
{
    /// <summary>
    /// The Offence tab's secondary-damage rows (issue #75) for a selected skill that is neither an attack nor a spell
    /// but deals secondary damage (<c>display_skill_deals_secondary_damage</c>: Bear Trap, Herald of Ice's shatter):
    /// its own <c>secondary_*_base_*_damage</c> hit through conversion with the generic, area and projectile buckets
    /// only (<see cref="PlayerHitDamage"/>, no added attack or spell damage), the twelve <c>secondary_*_damage</c>
    /// ranges, the critical chance (the skill's base with generic, weapon-conditional global, Herald added base, and
    /// skill-type crit increases) and multiplier, the critical-weighted
    /// Damage per Use (these skills ask for the average, not DPS) and the secondary ailment rows. Display rows only:
    /// a placed trap's actual hit uses the same secondary damage inputs.
    /// </summary>
    public static List<(uint Stat, int Value)> SecondaryPanelRows(Player player, Func<uint, int> get,
        IReadOnlyDictionary<uint, int> playerStats, SupportedGem supported, DamagePacket secondaryBase) =>
        SecondaryPanelRows(player, get, playerStats, supported, secondaryBase, 0);

    public static List<(uint Stat, int Value)> SecondaryPanelRows(Player player, Func<uint, int> get,
        IReadOnlyDictionary<uint, int> playerStats, SupportedGem supported, DamagePacket secondaryBase, ushort skillId)
    {
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int Own(uint key) => supported.Stats.GetValueOrDefault(key);
        var types = Supports.Of(supported.Effect)?.Types.ToHashSet() ?? [];
        var ownCostStats = WithResourcePoolCosts(player, supported, WithBlessingCost(player, supported), ManaCostPool(player, supported),
            AdditionalLifeCostPercent(SkillCostScopeFor(SkillsFor(player), supported), playerStats, supported.Stats));
        var merged = new SkillStatMap(playerStats, BuildScopeOf(player)?.CurrentTracker);
        MergeSkillStatsInto(merged.GetValueOrDefault, merged.Set, ownCostStats, SkillsFor(player).IsChannelled(supported.Effect),
            SkillCostMore(player, supported.Stats), SkillCostScopeFor(SkillsFor(player), supported));
        int lifeCostChaos = PayableLifeCostDamage(player, supported.Effect, ownCostStats, merged, Stat.AddedChaosDamagePctLifeCostIfPayable);
        Func<uint, int> rawGet = lifeCostChaos <= 0 ? get : stat =>
            stat is Stat.GlobalMinimumAddedChaosDamage or Stat.GlobalMaximumAddedChaosDamage
                ? ActorScale.Add(stat, get(stat), lifeCostChaos)
                : get(stat);
        var conversion = DamageStats.Conversion(merged, Stats, attack: null);
        var modifiers = supported.Supports.SelectMany(s => s.Stats).Select(s => (s.Key, s.Value)).ToList();
        bool area = get(Stat.IsAreaDamage) != 0, projectile = get(Stat.BaseIsProjectile) != 0;
        bool isHerald = false;
        long herald = 0;
        double heraldHitMore = 1, heraldDotMore = 1;
        if (SkillsFor(player).EffectId(supported.Effect) is { } effectId && IsHeraldAura(effectId))
        {
            isHerald = true;
            herald = get(Stat.DamagePlusPctWithHeraldSkills);
            var heraldAura = skillId != 0 && player.Auras.TryGetValue(skillId, out var active) ? active
                : player.Auras.Values.FirstOrDefault(a => a.IsHerald
                    && (a.Effect == supported.Effect || AuraCatalog.Family(a.EffectId) == AuraCatalog.Family(effectId)));
            if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.AuraSummary, AuraSummaryToken(player));
            double farewellMore = HeraldLifeReservationDamageMore(player, heraldAura, playerStats);
            heraldHitMore = farewellMore * LoneMessengerHeraldHitMore(get);
            heraldDotMore = farewellMore * LoneMessengerHeraldDotMore(get);
        }
        var raw = SecondaryRawHit(player, supported, secondaryBase, rawGet);
        var hitRaw = heraldHitMore == 1 ? raw : raw.Scale(heraldHitMore);
        var ailmentRaw = heraldDotMore == 1 ? raw : raw.Scale(heraldDotMore);
        var hit = PlayerHitDamage.Resolve(hitRaw, get, conversion, spell: false, area: area, projectile: projectile,
            supportModifiers: modifiers, skillTypes: types, secondary: true, additionalIncreased: herald);
        var weapons = WeaponProfileFor(player, activeSet: true);
        long skillCritIncrease = SkillTypeCriticalIncrease(player, supported, Player, Own);
        int chance = SecondaryCriticalChance(SkillsFor(player).SpellCritChance(supported.Effect, supported.Level),
            weapons, Player, Own, herald: isHerald, extraIncrease: skillCritIncrease);
        int multiplier = SupportedCriticalMultiplier(player, supported, hitWeapon: null, playerStats,
            weapons: weapons, forceSecondary: true);
        chance = CriticalProhibitedBy(playerStats, attack: false, supported.Stats) ? 0 : DisplayedCriticalChance(player, chance, Player);
        double factor = CriticalStrikePolicy.DamageFactor(playerStats, chance, multiplier,
            CriticalExtraRollsFor(player, playerStats, supported.Stats));
        var rows = new List<(uint, int)> { (Stat.DisplaySkillDealsSecondaryDamage, 1) };
        // The skill inherits the default attack's hand rows with the player's stats: clear them, as a spell does.
        foreach (string hand in new[] { "main_hand", "off_hand" })
            rows.AddRange(PanelStats.DamageRows(hand).Concat(AilmentPanelStats.Rows(hand)).Select(n => (n, 0)));
        var ranges = PanelStats.HandDamage(hit, "secondary").ToDictionary(r => r.Stat, r => r.Value);
        rows.AddRange(PanelStats.DamageRows("secondary").Select(stat => (stat, ranges.GetValueOrDefault(stat))));
        rows.Add((Stat.SecondaryCriticalStrikeChance, chance));
        rows.Add((Stat.SecondaryCriticalStrikeMultiplier, multiplier));
        rows.Add((Stat.DisplayHundredTimesDamagePerSkillUse, SpellDamage.Display((hit.MinTotal, hit.MaxTotal), 0, factor).PerUse));
        rows.Add((Stat.HundredTimesDamagePerSecond, 0));
        rows.AddRange(AilmentPanelStats.Compute(new("secondary", Spell: false),
            ailmentRaw, conversion, get, herald));
        return rows;
    }

    internal static long AuraSummaryToken(Player player)
    {
        long hash = 1469598103934665603L;
        foreach (var aura in player.Auras.Values)
        {
            if (!aura.IsHerald) continue;
            hash = (hash ^ (long)aura.SkillId) * 1099511628211L;
            hash = (hash ^ (long)aura.Effect) * 1099511628211L;
            hash = (hash ^ (long)StringComparer.Ordinal.GetHashCode(aura.EffectId)) * 1099511628211L;
            hash = (hash ^ (long)aura.ManaFlat) * 1099511628211L;
            hash = (hash ^ (long)aura.ManaPercent) * 1099511628211L;
            hash = (hash ^ (long)aura.LifeFlat) * 1099511628211L;
            hash = (hash ^ (long)aura.LifePercent) * 1099511628211L;
            hash = (hash ^ (long)aura.ReservationEfficiencyPct) * 1099511628211L;
            hash = (hash ^ (aura.ReservesLife ? 1L : 0L)) * 1099511628211L;
            hash = (hash ^ (aura.FixedLifeReservation ? 1L : 0L)) * 1099511628211L;
            hash = (hash ^ (aura.FixedManaReservation ? 1L : 0L)) * 1099511628211L;
            hash = (hash ^ (aura.AffectsSelf ? 1L : 0L)) * 1099511628211L;
        }
        return hash;
    }

    static DamagePacket SecondaryRawHit(Player player, SupportedGem gem, DamagePacket basis, Func<uint, int> get) =>
        DamageStats.RawAdded(basis, name => Stats.Name(name).StartsWith("spell_", StringComparison.Ordinal)
            && Stats.Name(name).Contains("_added_", StringComparison.Ordinal) ? 0 : get(name), spell: true,
            AddedEffectiveness(player, gem.Effect, gem.Level));
}
