using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static readonly string[] AilmentDoubleChanceInputs = ["per_ailment_pct", "ailment_count"];

    const uint PhysicalVsIgnited = Stat.PhysicalDamagePlusPctVsIgnitedEnemies;
    public const uint DamageVsLowLifePerFrenzy = Stat.DamagePlusPctVsEnemiesOnLowLifePerFrenzyCharge;
    public const uint TinctureDamageVsLowLife = Stat.TincturedWeaponDamagePlusPctVsEnemiesThatAreOnLowLife;
    public static bool EnemyOnLowLife(SpawnedMonster target) => target.Hostile && MonsterOnLowLife(target);

    static HitRollModifiers WithAilmentDoubleDamage(HitRollModifiers rolls, uint source, SpawnedMonster target,
        double at, IReadOnlyDictionary<uint, int> stats)
    {
        int perAilment = stats.GetValueOrDefault(Stat.AilmentTypesApplyEnemyChanceToDealDoubleDamagePctAgainstSelf);
        if (perAilment == 0 || rolls.DoubleDamageChance >= 100) return rolls;
        int inflicted = AilmentTypesInflicted(target, source, at);
        long bonus = (long)perAilment * inflicted;
        if (Quantities.HasOverrides)
            bonus = (long)Math.Clamp(Quantities.Of("ailment_types_double_damage_chance", bonus, AilmentDoubleChanceInputs,
                [perAilment, inflicted]), -uint.MaxValue, uint.MaxValue);
        return rolls with { DoubleDamageChance = ActorScale.Saturate((long)rolls.DoubleDamageChance + bonus) };
    }

    // Use the target's life before this contact for both damage and the shared critical roll.
    readonly record struct DualStrikeBonuses(int DamagePct, int CriticalPct)
    {
        internal static DualStrikeBonuses From(IReadOnlyDictionary<uint, int> skill) =>
            new(skill.GetValueOrDefault(Stat.DualStrikeDamagePlusPctFinalAgainstEnemiesOnFullLife),
                skill.GetValueOrDefault(Stat.DualStrikeCriticalStrikeChancePlusPctFinalAgainstEnemiesOnFullLife));

        internal DualStrikeBonuses Against(SpawnedMonster target) =>
            target.MaxLife > 0 && target.Life >= target.MaxLife ? this : default;

        internal double DamageMore => DamageFactor(DamagePct);

        internal int CriticalChance(int chance) => CriticalPct == 0 ? chance
            : (int)Math.Clamp(chance * (100L + CriticalPct) / 100, 0, 10_000);
    }

    const uint FireVsBleeding = Stat.FireDamagePlusPctVsBleedingEnemies;
    const uint FireVsBlinded = Stat.FireDamagePlusPctToBlindedEnemies;
    const string ShockedUnshockedEnemy = "shocked_unshocked_enemy";

    static bool HasStormfireFlatDamage(Func<uint, int> get) =>
        get(Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies) != 0
        || get(Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies) != 0;

    static DamageRange StormfireFlatDamage(Func<uint, int> get) => new(
        get(Stat.GlobalMinimumAddedLightningDamageVsIgnitedEnemies),
        get(Stat.GlobalMaximumAddedLightningDamageVsIgnitedEnemies));

    static bool HasTypedTargetDamage(Func<uint, int> get) => get(PhysicalVsIgnited) != 0 || get(FireVsBleeding) != 0 || get(FireVsBlinded) != 0
        || get(DamageVsLowLifePerFrenzy) != 0
        || get(Stat.TinctureApplied) != 0 && get(TinctureDamageVsLowLife) != 0;

    internal static bool ProjectileTargetChangesDamage(SpiderDamageSource source, bool blinded, int webs, bool ignited,
        bool bleeding, bool lowLife, bool maimed, TargetContact contact, TargetStateEffects targetEffects = default)
    {
        if (contact != default || targetEffects.HasDamageModifiers || source.Conversion.HasRandomElementGain) return true;
        if (!source.HasTargetConditions) return false;
        int Get(uint key) => source.Stats.GetValueOrDefault(key);
        bool attack = source.Attack && !source.Secondary;
        return blinded && (Get(PlayerHitDamage.VsBlindedDamageStat) != 0 || Get(FireVsBlinded) != 0)
            || webs > 0 && HasSpiderDamage(Get)
            || ignited && (Get(PhysicalVsIgnited) != 0 || !source.Secondary && HasStormfireFlatDamage(Get))
            || bleeding && Get(FireVsBleeding) != 0
            || lowLife && (HasLowLifeDamage(Get) || Get(DamageVsLowLifePerFrenzy) != 0
                || attack && Get(Stat.TinctureApplied) != 0 && Get(TinctureDamageVsLowLife) != 0)
            || maimed && attack && Get(Stat.AttackDamagePlusPctVsMaimedEnemies) != 0;
    }

    static bool HasLowLifeDamage(Func<uint, int> get) => get(Stat.DamageVsEnemiesOnLowLifePlusPct) != 0
        || get(Stat.DamageVsEnemiesOnLowLifePlusPctFinal) != 0
        || get(Stat.ClawDamageAgainstEnemiesOnLowLifePlusPct) != 0
        || get(Stat.AxeMasteryHitAndAilmentDamagePlusPctFinalVsEnemiesOnLowLife) != 0
        || get(Stat.GladiatorDamagePlusPctFinalAgainstEnemiesOnLowLifeWhileWieldingAxe) != 0;

    static bool HasConditionalHitDamage(SupportedHitInputs inputs) => HasLowLifeDamage(inputs.Get)
        || inputs.Melee && (inputs.Get(Stat.MeleeDamagePlusPctAtCloseRange) != 0
            || inputs.Get(Stat.CloseCombatDamageToCloseRangePlusPct) != 0)
        || inputs.Attack && !inputs.Secondary && inputs.Get(Stat.AttackDamagePlusPctVsMaimedEnemies) != 0
        || HasContactDamage(inputs.Get)
        || TargetStateModifiers.HasAnyHitModifier(inputs.Get, inputs.WeaponStats);

    internal static TargetStateSnapshot TargetStateSnapshotLocked(Player player, uint targetId, SpawnedMonster target,
        double at, bool blinded, bool nearby = false) =>
        TargetStateSnapshot.From(target, at, player.Id, blinded: blinded,
            burning: BurningTarget(player, target, at),
            nearby: nearby,
            onConsecratedGround: EnemyOnConsecratedGround(player, targetId), attacker: player) with
        {
            League = LeagueFor(player),
            AttackerHasLowerLifePercentage = player.PlayerLife > 0 && player.PlayerMaxLife > 0 && target.MaxLife > 0
                && (ulong)player.PlayerLife * target.MaxLife < (ulong)target.Life * player.PlayerMaxLife,
        };

    static bool InCloseRange(Player player, SpawnedMonster target, double at) =>
        TargetAccuracy.InCloseRange(Dist(player.Walk.Position(at), target.Walk.Position(at)));

    static bool HasLocalTargetDamage(IReadOnlyDictionary<uint, int>? local) => local is not null
        && (local.GetValueOrDefault(Stat.LocalHitDamagePlusPctVsIgnitedEnemies) != 0
            || local.GetValueOrDefault(Stat.LocalHitDamagePlusPctVsFrozenEnemies) != 0
            || local.GetValueOrDefault(Stat.LocalHitDamagePlusPctVsShockedEnemies) != 0);

    static bool HasContactDamage(Func<uint, int> get) => HasAilmentTargetFlatDamage(get)
        || get(Stat.ColdDamagePctToAddAsFirePer1PctChillEffectOnEnemy) != 0
        || get(Stat.ColdDamagePctToAddAsFireVsFrozenEnemies) != 0
        || ShieldedEnemyChaosMore(get) != 0
        || get(Stat.DamagePlusPctToRareAndUniqueEnemies) != 0 || get(Stat.DamageDealtPlusPctToBeasts) != 0
        || get(Stat.DamagePlusPctVsRareMonsters) != 0 || get(Stat.DamagePlusPctVsMagicMonsters) != 0
        || get(Stat.DamagePlusPctVsIgnitedEnemies) != 0 || get(Stat.DamagePlusPctVsFrozenEnemies) != 0
        || get(Stat.DamageVsShockedEnemiesPlusPct) != 0 || get(Stat.DamagePlusPctVsHinderedEnemies) != 0
        || get(Stat.HitAndAilmentDamagePlusPctVsBleedingEnemies) != 0 || get(Stat.HitAndAilmentDamagePlusPctVsCursedEnemies) != 0
        || get(Stat.DamagePlusPctFinalIfThereIsAtMost1RareOrUniqueEnemyNearby) != 0
        || get(Stat.DamagePlusPctVsChilledEnemies) != 0 || get(Stat.HitDamagePlusPctVsIgnitedEnemies) != 0
        || get(Stat.HitAndAilmentDamagePlusPctVsEnemiesAffectedByAilments) != 0
        || get(Stat.ColdHitDamagePlusPctVsShockedEnemies) != 0 || get(Stat.LightningHitDamagePlusPctVsChilledEnemies) != 0
        || get(Stat.DamagePlusPctAgainstEnemiesMarkedByYou) != 0
        || get(Stat.LeechMasteryHitDamagePlusPctFinalVsLeechImmune) != 0
        || get(Stat.PassiveMasteryHitAilmentDamagePlusPctFinalVsEnemiesWith5PlusPoisons) != 0
        || get(Stat.ViperStrikeAttackDamagePerPoisonOnEnemyPlusPct) != 0
        || get(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy) > 0;


    static int ShieldedEnemyChaosMore(Func<uint, int> get) =>
        get(Stat.PassiveMasteryChaosDamagePlusPctFinalAgainstEnemiesWithEnergyShield) is int mastery and not 0
            ? mastery : get(Stat.ChaosDamagePlusPctFinalAgainstEnemiesWithEnergyShieldFromPassiveMastery);

    internal readonly record struct TargetContact(long HitIncrease, long AilmentIncrease, int ColdHitIncrease,
        int LightningHitIncrease, int OpportunisticMore, int PoisonMore, int LeechImmuneMore)
    {
        internal long PoisonOnlyIncrease { get; init; }
        internal int ChaosMore { get; init; }
        internal int ColdAsFire { get; init; }
        internal double ChaosFactor => DamageFactor(ChaosMore);

        internal DamagePacket ApplyTypedMore(DamagePacket hit)
        {
            if (ChaosMore == 0) return hit;
            double factor = ChaosFactor;
            return hit.Select((type, range) => type == DamageType.Chaos ? range.Scale(factor) : range);
        }
        internal DamagePacket? AilmentTargetFlatDamage { get; init; }
        internal DamageRange AddedPhysical { get; init; }
        internal DamageRange AddedFire { get; init; }
        internal double AilmentMore => DamageFactor(OpportunisticMore) * DamageFactor(PoisonMore);
        internal double HitMore => AilmentMore * DamageFactor(LeechImmuneMore);
    }

    // A release keeps the source stats. Each contact reads the target before the hit can inflict anything.
    internal static TargetContact ContactDamage(Player player, SpawnedMonster target, double at,
        IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int>? local = null, bool viperStrike = false,
        SpawnedMonster? ally = null)
    {
        int Get(uint name) => GolemStat(stats, name);
        int Local(uint name) => local?.GetValueOrDefault(name) ?? 0;
        long hit = target.Rarity switch
        {
            MonsterRarity.Rare => (long)Get(Stat.DamagePlusPctToRareAndUniqueEnemies) + Get(Stat.DamagePlusPctVsRareMonsters),
            MonsterRarity.Unique => Get(Stat.DamagePlusPctToRareAndUniqueEnemies),
            MonsterRarity.Magic => Get(Stat.DamagePlusPctVsMagicMonsters),
            _ => 0,
        };
        int chillHit = Get(Stat.DamagePlusPctVsChilledEnemies);
        int lightningHit = Get(Stat.LightningHitDamagePlusPctVsChilledEnemies);
        bool chilled = (chillHit != 0 || lightningHit != 0) && AilmentOn(target, AilmentType.Chill, at);
        if (chilled) hit += chillHit;
        else lightningHit = 0;
        int coldHit = Get(Stat.ColdHitDamagePlusPctVsShockedEnemies);
        long shockHit = (long)Get(Stat.DamageVsShockedEnemiesPlusPct) + Local(Stat.LocalHitDamagePlusPctVsShockedEnemies);
        bool shocked = (coldHit != 0 || shockHit != 0) && AilmentOn(target, AilmentType.Shock, at);
        if (shocked) hit += shockHit;
        else coldHit = 0;
        long frozenHit = (long)Get(Stat.DamagePlusPctVsFrozenEnemies) + Local(Stat.LocalHitDamagePlusPctVsFrozenEnemies);
        if (frozenHit != 0 && AilmentOn(target, AilmentType.Freeze, at)) hit += frozenHit;

        long igniteHit = (long)Get(Stat.HitDamagePlusPctVsIgnitedEnemies) + Local(Stat.LocalHitDamagePlusPctVsIgnitedEnemies);
        int ignited = Get(Stat.DamagePlusPctVsIgnitedEnemies);
        bool isIgnited = (igniteHit != 0 || ignited != 0) && AilmentOn(target, AilmentType.Ignite, at);
        if (isIgnited) hit += igniteHit;

        long ailment = Get(Stat.HitAndAilmentDamagePlusPctVsEnemiesAffectedByAilments);
        if (ailment != 0 && !chilled && !HasDamageAilment(target, at)) ailment = 0;
        if (isIgnited) ailment += ignited;
        if (Get(Stat.DamageDealtPlusPctToBeasts) is int vsBeasts and not 0 && target.Variety is { } beast
            && MonsterModRolls.HasVarietyTag(beast.Row, "beast")) ailment += vsBeasts;
        int hindered = Get(Stat.DamagePlusPctVsHinderedEnemies);
        if (hindered != 0 && (target.HinderedUntil > at || target.TotemHinderedUntil > at || target.AbyssalHinderedUntil > at
            || target.Effects[Stat.IsHindered] != 0 || SpiderHinder(target, at) > 0 || StormbindHinder(player.Area, target, at) > 0
            || WitherHinder(target, at) > 0 || BlightHinder(target, at).Slow > 0
            || VoidSphereHinder(player.Area, target, at) > 0 || TornadoHinder(player.Area, target, at) > 0))
            ailment += hindered;
        int bleeding = Get(Stat.HitAndAilmentDamagePlusPctVsBleedingEnemies);
        if (bleeding != 0 && AilmentOn(target, AilmentType.Bleed, at)) ailment += bleeding;
        int cursed = Get(Stat.HitAndAilmentDamagePlusPctVsCursedEnemies);
        if (cursed != 0 && target.HasCurses && target.Curses.HasActive(at)) ailment += cursed;
        int marked = Get(Stat.DamagePlusPctAgainstEnemiesMarkedByYou);
        if (marked != 0 && target.HasCurses && target.Curses.HasMark(ally?.ObjectId ?? player.Id, at)) ailment += marked;
        int opportunistic = Get(Stat.DamagePlusPctFinalIfThereIsAtMost1RareOrUniqueEnemyNearby);
        if (opportunistic != 0 && !AtMostOneRareEnemy(player, at, ally)) opportunistic = 0;
        int poison = Get(Stat.PassiveMasteryHitAilmentDamagePlusPctFinalVsEnemiesWith5PlusPoisons);
        if (poison != 0 && target.Poisons.Stacks(at) < 5) poison = 0;
        int leechImmune = Get(Stat.LeechMasteryHitDamagePlusPctFinalVsLeechImmune);
        if (leechImmune != 0 && target.Effects[Stat.CannotHaveLifeLeechedFrom] == 0) leechImmune = 0;
        long viper = viperStrike && Get(Stat.ViperStrikeAttackDamagePerPoisonOnEnemyPlusPct) is int perPoison and not 0
            ? (long)perPoison * target.Poisons.Stacks(at) : 0;
        int chaosMore = ShieldedEnemyChaosMore(Get);
        if (chaosMore != 0 && !HasMonsterEnergyShield(target)) chaosMore = 0;
        int chillGain = Get(Stat.ColdDamagePctToAddAsFirePer1PctChillEffectOnEnemy);
        int frozenGain = Get(Stat.ColdDamagePctToAddAsFireVsFrozenEnemies);
        int coldAsFire = ActorScale.Saturate((chillGain == 0 ? 0L : (long)Math.Floor(target.Ailments.Magnitude(
            MonsterElementalAilments.Kind.Chill, at)) * chillGain)
            + (frozenGain != 0 && AilmentOn(target, AilmentType.Freeze, at) ? frozenGain : 0));
        return new(hit + ailment + viper, ailment, coldHit, lightningHit, opportunistic, poison, leechImmune)
        {
            PoisonOnlyIncrease = viper,
            AilmentTargetFlatDamage = AilmentTargetFlatDamage(Get, target, at),
            ChaosMore = chaosMore, ColdAsFire = coldAsFire,
        };
    }

    public readonly record struct AllyContact(long HitIncrease, long AilmentIncrease, double HitMore, double AilmentMore,
        int Physical, int Fire, int ColdHit, int LightningHit, int ChaosMore, int ColdAsFire, DamagePacket? Flat);

    // Keep rarity, status and low-life bonuses on the same rules as player contacts.
    // The ally has its own mark, origin, charge count and attacking weapon.
    public static AllyContact AllyContactDamage(Player player, SpawnedMonster ally, SpawnedMonster target, double now,
        IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int>? local, Func<uint, int> get,
        bool attack, bool melee, bool claw, string? effect)
    {
        var contact = HasContactDamage(get) || HasLocalTargetDamage(local)
            ? ContactDamage(player, target, now, stats, local, attack && IsViperStrikeEffect(effect), ally) : default;
        bool low = EnemyOnLowLife(target);
        bool close = melee && TargetAccuracy.InCloseRange(Dist(ally.Walk.Position(now), target.Walk.Position(now)));
        var modifiers = TargetModifiers(get, low, attack && target.MaimedUntil > now, close, claw, contact);
        int physical = 0, fire = 0, general = 0;
        if (HasTypedTargetDamage(get))
        {
            bool blinded = get(FireVsBlinded) != 0 && Blinded(player, target.ObjectId, now);
            int Delta(uint key)
            {
                int Source(uint id) => id == Stat.CurrentFrenzyCharges && MonsterEffectiveCharges(ally, ChargeType.Frenzy) is > 0 and var frenzy
                    ? frenzy : get(id);
                return ActorScale.Saturate((long)TypedTargetDamageStat(Source, key, target.Ignites.IgnitedAt(now),
                    target.Bleeds.IgnitedAt(now), low, attack, blinded) - get(key));
            }
            physical = Delta(Stat.PhysicalDamagePlusPct);
            fire = Delta(Stat.FireDamagePlusPct);
            general = Delta(Stat.DamagePlusPct);
        }
        return new(modifiers.HitIncrease + general, modifiers.AilmentIncrease + general,
            modifiers.HitMore, modifiers.AilmentMore, physical, fire, contact.ColdHitIncrease, contact.LightningHitIncrease,
            contact.ChaosMore, contact.ColdAsFire, contact.AilmentTargetFlatDamage);
    }

    static readonly (DamageType Type, uint ConditionalMin, uint ConditionalMax, uint GlobalMin, uint GlobalMax)[] AilmentTargetDamageStats =
    [
        (DamageType.Fire, Stat.GlobalMinimumAddedFireDamageVsIgnitedEnemies, Stat.GlobalMaximumAddedFireDamageVsIgnitedEnemies,
            Stat.GlobalMinimumAddedFireDamage, Stat.GlobalMaximumAddedFireDamage),
        (DamageType.Cold, Stat.GlobalMinimumAddedColdDamageVsChilledOrFrozenEnemies, Stat.GlobalMaximumAddedColdDamageVsChilledOrFrozenEnemies,
            Stat.GlobalMinimumAddedColdDamage, Stat.GlobalMaximumAddedColdDamage),
        (DamageType.Lightning, Stat.GlobalMinimumAddedLightningDamageVsShockedEnemies, Stat.GlobalMaximumAddedLightningDamageVsShockedEnemies,
            Stat.GlobalMinimumAddedLightningDamage, Stat.GlobalMaximumAddedLightningDamage),
        (DamageType.Chaos, Stat.MinimumAddedChaosDamagePerCurseOnEnemy, Stat.MaximumAddedChaosDamagePerCurseOnEnemy,
            Stat.GlobalMinimumAddedChaosDamage, Stat.GlobalMaximumAddedChaosDamage),
    ];

    static bool HasAilmentTargetFlatDamage(Func<uint, int> get)
    {
        foreach (var (_, minimum, maximum, _, _) in AilmentTargetDamageStats)
            if (get(minimum) != 0 || get(maximum) != 0) return true;
        return false;
    }

    static DamagePacket? AilmentTargetFlatDamage(Func<uint, int> get, SpawnedMonster target, double now)
    {
        DamagePacket? flat = null;
        foreach (var (type, min, max, _, _) in AilmentTargetDamageStats)
        {
            var range = new DamageRange(get(min), get(max));
            if (range.IsZero) continue;
            int count = type switch
            {
                DamageType.Fire when AilmentOn(target, AilmentType.Ignite, now) => 1,
                DamageType.Cold when AilmentOn(target, AilmentType.Chill, now) || AilmentOn(target, AilmentType.Freeze, now) => 1,
                DamageType.Lightning when AilmentOn(target, AilmentType.Shock, now) => 1,
                DamageType.Chaos when target.HasCurses => target.Curses.CountActive(now),
                _ => 0,
            };
            if (count > 0) flat = (flat ?? DamagePacket.Empty).Add(type, range.Scale(count));
        }
        return flat is { } packet ? RetypeTargetAdded(packet, get) : null;
    }

    static IReadOnlyDictionary<uint, int> WithAilmentTargetAddedStats(IReadOnlyDictionary<uint, int> stats, TargetContact contact)
    {
        if (contact.AilmentTargetFlatDamage is not { } flat) return stats;
        var result = new Dictionary<uint, int>(stats);
        foreach (var (type, _, _, min, max) in AilmentTargetDamageStats)
        {
            var range = flat[type];
            if (range.IsZero) continue;
            result[min] = ActorScale.Saturate((long)result.GetValueOrDefault(min) + (long)range.Min);
            result[max] = ActorScale.Saturate((long)result.GetValueOrDefault(max) + (long)range.Max);
        }
        return result;
    }

    static bool HasDamageAilment(SpawnedMonster target, double at)
    {
        for (var type = AilmentType.Ignite; type <= AilmentType.Sap; type++)
            if (AilmentOn(target, type, at)) return true;
        return false;
    }

    static bool AtMostOneRareEnemy(Player player, double at, SpawnedMonster? ally = null)
    {
        const int radius = 60;
        var here = (ally?.Walk ?? player.Walk).Position(at);
        int count = 0;
        foreach (var (_, m) in player.Area.MonstersNear(here, radius))
            if (m.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique) && m.Hostile && !m.Dead && m.Life > 0 && !m.WorldHidden
                && Dist(here, m.Walk.Position(at)) <= radius && ++count == 2) return false;
        return true;
    }

    static double DamageFactor(int percent) => percent == 0 ? 1 : Math.Max(0, 1 + percent / 100d);

    readonly record struct TargetDamageModifiers(long HitIncrease, long AilmentIncrease, double HitMore, double AilmentMore);

    static TargetDamageModifiers TargetModifiers(Func<uint, int> get, bool lowLife, bool maimed = false,
        bool close = false, bool claw = false, TargetContact contact = default)
    {
        long hitIncrease = contact.HitIncrease
            + (close ? (long)get(Stat.MeleeDamagePlusPctAtCloseRange) + get(Stat.CloseCombatDamageToCloseRangePlusPct) : 0)
            + (maimed ? get(Stat.AttackDamagePlusPctVsMaimedEnemies) : 0);
        if (!lowLife) return new(hitIncrease, contact.AilmentIncrease, contact.HitMore, contact.AilmentMore);
        int clawIncrease = claw ? get(Stat.ClawDamageAgainstEnemiesOnLowLifePlusPct) : 0;
        hitIncrease += (long)get(Stat.DamageVsEnemiesOnLowLifePlusPct) + clawIncrease;
        double more = DamageFactor(get(Stat.DamageVsEnemiesOnLowLifePlusPctFinal))
            * DamageFactor(get(Stat.AxeMasteryHitAndAilmentDamagePlusPctFinalVsEnemiesOnLowLife));
        more *= GladiatorLowLifeAxeHitFactor(get);
        return new(hitIncrease, contact.AilmentIncrease + clawIncrease, more * contact.HitMore, more * contact.AilmentMore);
    }

    static double GladiatorLowLifeAxeHitFactor(Func<uint, int> get)
    {
        int more = get(Stat.GladiatorDamagePlusPctFinalAgainstEnemiesOnLowLifeWhileWieldingAxe);
        return more != 0 && (WeaponTypeDamage.FamilyOf(get(Stat.MainHandWeaponType)) == "axe"
                || WeaponTypeDamage.FamilyOf(get(Stat.OffHandWeaponType)) == "axe"
                || get(WeaponIdentity.MainAllOneHandMelee) != 0 || get(WeaponIdentity.OffAllOneHandMelee) != 0)
            ? DamageFactor(more) : 1;
    }

    static int TargetHitStat(uint key, int value, TargetContact contact) => key switch
    {
        Stat.ColdDamagePlusPct when contact.ColdHitIncrease != 0 => ActorScale.Saturate((long)value + contact.ColdHitIncrease),
        Stat.LightningDamagePlusPct when contact.LightningHitIncrease != 0 => ActorScale.Saturate((long)value + contact.LightningHitIncrease),
        _ => value,
    };

    static IReadOnlyDictionary<uint, int> TargetHitStats(IReadOnlyDictionary<uint, int> stats, TargetContact contact)
    {
        if (contact.ColdHitIncrease == 0 && contact.LightningHitIncrease == 0) return stats;
        var hit = new Dictionary<uint, int>(stats);
        if (contact.ColdHitIncrease != 0)
            hit[Stat.ColdDamagePlusPct] = TargetHitStat(Stat.ColdDamagePlusPct, GolemStat(stats, Stat.ColdDamagePlusPct), contact);
        if (contact.LightningHitIncrease != 0)
            hit[Stat.LightningDamagePlusPct] = TargetHitStat(Stat.LightningDamagePlusPct, GolemStat(stats, Stat.LightningDamagePlusPct), contact);
        return hit;
    }

    // Project into the original type's increased bucket before conversion. The converted part inherits that
    // bucket once, and the damaging ailments use the same pre-contact target state independently of the hit.
    static int TypedTargetDamageStat(Func<uint, int> get, uint name, bool ignited, bool bleeding, bool lowLife = false,
        bool attack = true, bool blinded = false) =>
        ActorScale.Saturate((long)get(name) + (name == Stat.PhysicalDamagePlusPct && ignited ? get(PhysicalVsIgnited) : 0)
            + (name == Stat.FireDamagePlusPct && bleeding ? get(FireVsBleeding) : 0)
            + (name == Stat.FireDamagePlusPct && blinded ? get(FireVsBlinded) : 0)
            + (name == Stat.DamagePlusPct && lowLife
                ? (long)Math.Max(0, get(Stat.CurrentFrenzyCharges)) * get(DamageVsLowLifePerFrenzy)
                    + (attack && get(Stat.TinctureApplied) != 0 ? get(TinctureDamageVsLowLife) : 0)
                : 0));

    static IReadOnlyDictionary<uint, int> TypedTargetDamageStats(IReadOnlyDictionary<uint, int> stats,
        bool ignited, bool bleeding, bool lowLife = false, bool attack = true, bool blinded = false)
    {
        int Get(uint name) => GolemStat(stats, name);
        if (!HasTypedTargetDamage(Get) || !ignited && !bleeding && !lowLife && !blinded) return stats;
        var result = new Dictionary<uint, int>(stats);
        foreach (uint name in new[] { Stat.PhysicalDamagePlusPct, Stat.FireDamagePlusPct, Stat.DamagePlusPct })
            result[name] = TypedTargetDamageStat(Get, name, ignited, bleeding, lowLife, attack, blinded);
        return result;
    }
}
