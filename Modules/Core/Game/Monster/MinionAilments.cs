using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record MinionHitProfile(MonsterIgnites.Settings Ignite, MonsterIgnites.Settings Bleed,
        MonsterPoisons.Settings Poison, int PoisonChance, int AdditionalPoisons, Penetration.PerType Penetration,
        LeechSources? Recovery = null, GolemState.Ability? AgainstIgnited = null)
    {
        public WeaponProfile Hand { get; init; }
        public GolemState.Ability? ContactArea { get; init; }
        public IReadOnlyDictionary<DamageType, (GolemState.Ability Strike, GolemState.Ability FollowUp)>? WildStrike { get; init; }
        public GolemState.Ability? AgainstPierced { get; init; }
        public GolemState.Ability? AgainstBlinded { get; init; }
        public TargetStateContext TargetContext { get; init; }
        public bool AreaSkill { get; init; }
        public bool ElementalSkill { get; init; }
        public bool CheckTarget { get; init; }
        public bool CheckContact { get; init; }
        public Func<TargetStateEffects, AllyContact, MinionHitProfile>? AilmentsAtContact { get; init; }
        public GolemState.Ability? AgainstAbyssal { get; init; }
        public Func<DamageRange, DamageRange, DamageRange, TargetStateEffects, AllyContact, DamagePacket>? HitWithAddedDamage { get; init; }
    }
    static readonly RuleTable<GolemState.Ability, MinionHitProfile> MinionHitProfiles = new();

    static DamagePacket MinionHitAgainst(GolemState.Ability ability, MinionHitProfile? profile,
        SpawnedMonster target, double now, DamageRange addedFire = default, DamageRange addedPhysical = default,
        DamageRange addedLightning = default, TargetStateEffects against = default, AllyContact contact = default)
    {
        if (profile?.HitWithAddedDamage is not { } resolve) return ability.Attack.Damage;
        var added = PoachersAddedPhysical(target, now).Add(addedPhysical);
        if (added.IsZero && addedFire.IsZero && addedLightning.IsZero && !against.HasDamageModifiers
            && contact.HitIncrease == 0 && contact.Flat is null && contact.Physical == 0 && contact.Fire == 0
            && contact.ColdHit == 0 && contact.LightningHit == 0) return ability.Attack.Damage;
        var hit = resolve(added, addedFire, addedLightning, against, contact);
        return MinionDamageScalings.TryGetValue(ability, out var scaling) && scaling.HitMore != 1
            ? hit.Scale(scaling.HitMore) : hit;
    }

    static Penetration.PerType MinionCursedEnemyPenetration(Penetration.PerType penetration, SpawnedMonster target,
        double now, int extra) => extra != 0 && target.HasCurses && target.Curses.HasActive(now)
        ? new(penetration.Fire + extra, penetration.Cold + extra, penetration.Lightning + extra,
            penetration.Chaos, penetration.ColdVsChilled) : penetration;

    static void MinionExposureOnHitLocked(IReadOnlyDictionary<uint, int> skillStats, SpawnedMonster target,
        DamagePacket mitigated, double now, Random random)
    {
        int chance = GolemStat(skillStats, Stat.Of("minions_inflict_exposure_on_hit_%_chance"));
        if (chance <= 0) return;
        var effects = target.Effects;
        if (effects[Stat.Of("immune_to_exposure")] != 0) return;
        int element = -1;
        double highest = 0;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            var type = ExposureTypes[i];
            double amount = mitigated[type].Min * (100 + ElementalHitTakenPercent(effects, target, type, now));
            if (amount <= highest) continue;
            element = i;
            highest = amount;
        }
        if (element >= 0 && RandomRolls.Chance(chance, 100, random))
            Expose(target, element, DefaultExposure, now, recordPlayerEvent: false);
    }

    static int RecentMinionSkillIgnites(GolemState.Golem minion, int effect, double now)
    {
        if (minion.RecentSkillIgnites?.GetValueOrDefault(effect) is not { } ignites) return 0;
        while (ignites.TryPeek(out double at) && at <= now - RecentEvents.WindowSeconds) ignites.Dequeue();
        return ignites.Count;
    }

    // Read conditions before the same hit can curse, taunt or ignite the target.
    readonly record struct MinionAilmentHit(int ElementalChance, int FreezeDuration,
        int BleedChance, int PoisonChance, bool AlwaysPoison)
    {
        public bool WasFullLife { get; init; }
        public int WitherChance { get; init; }
        public int ShockChance { get; init; }
        public int CriticalEffect { get; init; }
        public int ColdEffect { get; init; }
        public int LightningEffect { get; init; }
        public int ShockEffect { get; init; }
        public bool AlwaysShock { get; init; }
        public bool AlwaysFreeze { get; init; }
        public bool AllDamageCanChill { get; init; }
        public bool ChaosAilments { get; init; }
        public int MinimumChill { get; init; }
        public IReadOnlyDictionary<uint, int>? Weapon { get; init; }

        public int Adjust(uint stat, int value)
        {
            if (stat is Stat.ChanceToShockPct or Stat.ChanceToFreezePct)
            {
                int chance = ActorScale.Saturate((long)value + ElementalChance + (stat == Stat.ChanceToShockPct ? ShockChance : 0));
                bool guaranteed = stat == Stat.ChanceToFreezePct ? AlwaysFreeze : AlwaysShock;
                return guaranteed || Weapon?.GetValueOrDefault(Stat.LocalHitsAlwaysInflictElementalAilments) > 0
                    ? Math.Max(100, chance) : chance;
            }
            return stat switch
            {
                Stat.LocalHitsWithThisWeaponShockAsThoughDamagePlusPctFinal or Stat.LocalHitsWithThisWeaponFreezeAsThoughDamagePlusPctFinal
                    => Weapon?.GetValueOrDefault(stat) ?? 0,
                // Both the wither roll and its stack insertion check current life after damage.
                Stat.CanOnlyInflictWitherAgainstFullLifeEnemies when WasFullLife => 0,
                Stat.WitheredOnHitFor2SecondsPctChance => ActorScale.Saturate((long)value + WitherChance),
                Stat.VirtualFreezeDurationPlusPct => ActorScale.Saturate((long)value + FreezeDuration),
                Stat.VirtualShockEffectPlusPct => ActorScale.Saturate((long)value + CriticalEffect + ShockEffect + LightningEffect),
                Stat.VirtualSapEffectPlusPct => ActorScale.Saturate((long)value + CriticalEffect + LightningEffect),
                Stat.VirtualChillEffectPlusPct or Stat.VirtualFrostburnEffectPlusPct => ActorScale.Saturate((long)value + CriticalEffect + ColdEffect),
                Stat.VirtualScorchEffectPlusPct => ActorScale.Saturate((long)value + CriticalEffect),
                Stat.ChillMinimumSlowPct => Math.Max(value, MinimumChill),
                Stat.AlwaysShock when AlwaysShock => 1,
                Stat.AllDamageCanChill when AllDamageCanChill => 1,
                Stat.ChaosDamageCanChill or Stat.ChaosDamageCanShock when ChaosAilments => 1,
                _ => value,
            };
        }
    }

    static MinionAilmentHit MinionAilmentConditions(Player player, SpawnedMonster target, double now, bool attack,
        bool spell, bool critical, bool wasFullLife, int chaosDamage, Func<uint, int> get, IReadOnlyDictionary<uint, int>? local = null)
    {
        bool cursed = target.HasCurses && target.Curses.HasActive(now);
        int chance = cursed ? get(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) : 0;
        int freeze = cursed ? get(Stat.FreezeDurationAgainstCursedEnemiesPlusPct) : 0;
        int Against(uint key, MonsterElementalAilments.Kind kind) =>
            get(key) is int amount and not 0 && target.Ailments.Magnitude(kind, now) > 0 ? amount : 0;
        long bleed = 0;
        if (attack)
        {
            if (cursed) bleed = get(Stat.AttacksCauseBleedingVsCursedEnemies) != 0
                ? 100 : 25L * get(Stat.AttacksChanceToBleed25PctVsCursedEnemies);
            int taunted = get(Stat.AttacksChanceToBleedOnHitPctVsTauntedEnemies);
            if (taunted != 0 && TauntedForHit(player, target, now)) bleed += taunted;
            bleed += IgnitedBleedChance(target, now, local);
        }
        long poison = chance;
        if (cursed) poison += get(Stat.ChanceToPoisonPctVsCursedEnemies);
        if (chaosDamage > 0) poison += get(Stat.ChaosDamageChanceToPoisonPct);
        int elemental = ActorScale.Saturate((long)chance + target.Effects[Stat.ChanceToBeFrozenShockedIgnitedPct]);
        bool guaranteed = get(Stat.AlwaysCauseElementalStatusAilment) != 0;
        return new(elemental, freeze, ActorScale.Saturate(bleed), ActorScale.Saturate(poison),
            cursed && get(Stat.PoisonCursedEnemiesOnHit) != 0 || chaosDamage > 0 && get(Stat.ChaosDamagePoisons) != 0)
        {
            WasFullLife = wasFullLife,
            WitherChance = ActorScale.Saturate((cursed ? (long)get(Stat.WitheredOnHitChancePctVsCursedEnemies) : 0)
                + (local?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0)),
            ShockChance = spell ? Against(Stat.SpellChanceToShockFrozenEnemiesPct, MonsterElementalAilments.Kind.Freeze) : 0,
            CriticalEffect = critical && get(Stat.KeystoneElementalOverload) == 0 ? get(Stat.NonDamagingAilmentEffectPlusPctWithCriticalStrikes) : 0,
            ColdEffect = Against(Stat.ColdAilmentEffectPlusPctAgainstShockedEnemies, MonsterElementalAilments.Kind.Shock),
            LightningEffect = Against(Stat.LightningAilmentEffectPlusPctAgainstChilledEnemies, MonsterElementalAilments.Kind.Chill),
            ShockEffect = cursed ? get(Stat.ShockEffectAgainstCursedEnemiesPlusPct) : 0,
            AlwaysShock = guaranteed || get(Stat.AlwaysShockLowLifeEnemies) != 0 && MonsterOnLowLife(target),
            AlwaysFreeze = guaranteed || get(Stat.AlwaysFreeze) != 0,
            AllDamageCanChill = target.Effects[Stat.AllDamageTakenCanChill] != 0,
            ChaosAilments = get(Stat.ChaosDamageCanIgniteChillAndShock) != 0,
            MinimumChill = get(Stat.ChillMinimumSlowPctFromMastery),
            Weapon = local,
        };
    }

    static void MinionAilmentsLocked(Player player, GolemState.Golem minion, GolemState.Ability ability,
        IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster target, bool critical, double now, double factor,
        bool controlledBlaze, int recentIgnites, MinionAilmentHit conditions, TargetStateEffects against = default, AllyContact? contact = null)
    {
        if (!MinionHitProfiles.TryGetValue(ability, out var profile)) return;
        if (contact is { } ally) factor *= ally.AilmentMore;
        if (profile.AilmentsAtContact is { } resolve && (against.AilmentIncreased != 0 || against.ElementalIncreased != 0
            || against.HasAddedBase || against.HasConversionGain || against.BleedIncreased != 0 || against.BleedMorePct != 0
            || against.BleedDotMultiplierPlus != 0 || against.IgniteIncreased != 0
            || contact is { } changes && (changes.AilmentIncrease != 0 || changes.Physical != 0 || changes.Fire != 0 || changes.Flat is not null)))
        {
            profile = resolve(against, contact.GetValueOrDefault());
            // The replacement was built from the original skill. Preserve any repeat or echo scaling.
            if (MinionDamageScalings.TryGetValue(ability, out var scaling)) factor *= scaling.AilmentMore;
        }
        ApplyMinionAilmentsLocked(player, minion, ability.Effect, own, id, target, critical, now, profile, factor,
            controlledBlaze, recentIgnites, attackHit: !ability.Attack.Spell && !ability.Attack.Secondary, conditions: conditions);
    }

    static void ApplyMinionAilmentsLocked(Player player, GolemState.Golem minion, int effect,
        IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster target, bool critical, double now,
        MinionHitProfile profile, double factor = 1, bool controlledBlaze = false, int recentIgnites = 0,
        bool attackHit = false, MinionAilmentHit? conditions = null)
    {
        var bonuses = conditions.GetValueOrDefault();
        // Snapshot the target before this hit can bleed it.
        var poison = profile.Poison;
        if (poison.TargetConditions is not null)
            poison = poison.ForTarget(target.Poisons.Stacks(now) == 0, target.Bleeds.IgnitedAt(now));
        if (factor != 1)
        {
            MonsterIgnites.Settings Scale(MonsterIgnites.Settings s) => s with
            { Min = s.Min * factor, Max = s.Max * factor, CriticalMin = s.CriticalMin * factor, CriticalMax = s.CriticalMax * factor };
            profile = profile with { Ignite = Scale(profile.Ignite), Bleed = Scale(profile.Bleed) };
            poison = poison.ScaleDamage(factor);
        }
        var packets = new List<byte[]>();
        var loot = KillLootSupport.Read(own);
        double igniteMore = controlledBlaze ? ControlledBlazeIgniteFactor(
            GolemStat(own, Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinal),
            GolemStat(own, Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinalMaximum), recentIgnites) : 1;
        bool alwaysIgnites = minion.Monster.Effects[Stat.AlwaysIgniteWhileBurning] != 0
            && BurningTarget(player, minion.Monster, now);
        var ignite = profile.Ignite with
        {
            // The summoner gets the kill, but neither this ailment nor its spread was inflicted by the player.
            KillCreditOnly = true,
            Loot = loot,
            Chance = alwaysIgnites && minion.Monster.Effects[Stat.NeverIgnite] == 0
                ? 100 : ActorScale.Saturate((long)profile.Ignite.Chance + bonuses.ElementalChance + target.Effects[Stat.ChanceToBeIgnitedPct]),
            CriticalNeedsIgniteChance = profile.Ignite.CriticalNeedsIgniteChance
                || target.Effects[Stat.CriticalStrikesOnYouDoNotAlwaysInflictElementalAilments] != 0,
            Seconds = profile.Ignite.Seconds * MonsterIgnites.SelfDuration(n => target.Effects[n]),
            Min = profile.Ignite.Min * igniteMore, Max = profile.Ignite.Max * igniteMore,
            CriticalMin = profile.Ignite.CriticalMin * igniteMore, CriticalMax = profile.Ignite.CriticalMax * igniteMore,
        };
        if (target.Ignites.TryApply(ignite, critical, now,
            AvoidIgnitePct(target.Effects, critical && !ignite.NeverFromCrit), CannotBeIgnited(target.Effects), AreaRng(player),
            damageTakenPct: 0, out _, spreadOwner: player))
        {
            if (target.Hostile && WatchesItemEvent(minion, GearCondition.IgnitedEnemy))
                MinionItemEvents.GetOrCreateValue(minion).Record(StatConditions.IgnitedEnemy, now);
            if (controlledBlaze)
            {
                var skills = minion.RecentSkillIgnites ??= [];
                if (!skills.TryGetValue(effect, out var ignites)) skills.Add(effect, ignites = new());
                ignites.Enqueue(now);
            }
            var activeBeast = IsBeastCompanionKind(minion.Definition.Kind)
                && player.Beasts.Active is { } beast && beast.Id == minion.Id
                && ReferenceEquals(beast.Monster, minion.Monster) ? beast : null;
            if (attackHit && minion.Monster.Effects[Stat.GainFrenzyChargeIfAttackIgnites] != 0)
            {
                if (activeBeast is not null) GrantBeastChargeLocked(player, activeBeast, ChargeType.Frenzy, 1, now);
                else GrantMinionChargeLocked(player, minion, ChargeType.Frenzy, 1, now);
            }
            int recoverPct = minion.Monster.Effects[Stat.RecoverPctMaximumLifeOnEnemyIgnited];
            if (recoverPct > 0)
            {
                long amount = (long)minion.Monster.MaxLife * recoverPct / 100;
                if (activeBeast is not null)
                {
                    if (!LifeRecovery.NonLeechBlocked(key => minion.Monster.Effects[key]) && HasSourceValidBeastMinion(player))
                        RecoverBeastLifeLocked(player, activeBeast, amount);
                }
                else RecoverMinionLifeLocked(player, minion, amount);
            }
            player.Area.ActiveIgniteMonsters.Add(id);
            player.Area.RecentlyIgnitedMonsters.Add(id);
            ApplyIgniteFirePenaltyLocked(target, ignite, now);
            ShowDotBuffLocked(player, id, target.Ignites, IgnitedBuffRow, now);
        }
        var bleed = profile.Bleed with
        {
            // The summoner gets the kill in shared areas, without marking this as a player-inflicted bleed.
            KillCreditOnly = true,
            Loot = loot,
            Chance = ActorScale.Saturate((long)profile.Bleed.Chance + bonuses.BleedChance),
            CriticalChance = ActorScale.Saturate((long)profile.Bleed.CriticalChance + bonuses.BleedChance),
        };
        if (BleedOnHitLocked(player, id, target, bleed, critical, now,
            reflect: false, playerOwned: false, attackHit: attackHit, spreadOwner: player)
            is { } bleeding) packets.AddRange(bleeding);
        var source = minion.Monster.Effects;
        bool poisonCrit = critical && !poison.NeverFromCrit;
        long poisonChance = (long)profile.PoisonChance + bonuses.PoisonChance;
        if (attackHit && poisonCrit) poisonChance += poison.WeaponCriticalChance;
        if (attackHit && profile.TargetContext.Melee)
        {
            poisonChance += (long)source[Stat.ChanceToPoisonOnMeleeHitPct] + GolemStat(own, Stat.ChanceToPoisonOnMeleeHitPct);
            if (poisonCrit) poisonChance += (long)source[Stat.PoisonOnMeleeCriticalStrikePct] + GolemStat(own, Stat.PoisonOnMeleeCriticalStrikePct);
        }
        if (conditions is null && target.HasCurses && target.Curses.HasActive(now))
            poisonChance += source[Stat.ChanceToPoisonPctVsCursedEnemies];
        if (bonuses.AlwaysPoison || source[Stat.GlobalPoisonOnHit] != 0 || attackHit && source[Stat.BaseAttacksPoison] != 0)
            poisonChance = Math.Max(100, poisonChance);
        int limit = source[Stat.CannotPoisonEnemiesWithXPoisons];
        if (poison.Seconds > 0 && (!poison.OnlyFromCrit || poisonCrit)
            && (source[Stat.CannotPoisonPoisonedEnemies] == 0 || target.Poisons.Stacks(now) == 0)
            && (limit <= 0 || target.Poisons.Stacks(now) < limit)
            && poisonChance > 0 && RandomRolls.Chance(ActorScale.Saturate(poisonChance), 100, AreaRng(player))
            && !CannotBePoisoned(target.Effects) && !RandomRolls.Chance(AvoidPoisonPct(target.Effects, poisonCrit), 100, AreaRng(player)))
        {
            double min = poisonCrit ? poison.CriticalMin : poison.Min, max = poisonCrit ? poison.CriticalMax : poison.Max;
            var random = AreaRng(player);
            double dps = min + (Math.Max(min, max) - min) * random.NextDouble();
            bool additional = source[Stat.CannotInflictAdditionalPoisons] == 0;
            int extra = additional && attackHit ? poison.AdditionalWithWeapon : 0;
            if (additional && RandomRolls.Chance(source[Stat.AdditionalPoisonChancePctWhenInflictingPoison], 100, random))
                extra = ActorScale.Saturate((long)extra + 1);
            var skill = new SkillPoisonStats(false, attackHit ? poison.WeaponDoubleDamageChance : 0)
            {
                StackLimit = limit,
                QuadrupleChance = attackHit ? poison.WeaponQuadrupleDamageChance : 0,
            };
            if (ApplyHitPoisonsLocked(target.Poisons, now, dps, poison.Seconds * MonsterPoisons.SelfDuration(n => target.Effects[n]),
                additional ? profile.AdditionalPoisons : 0, out _, out _, random: random, additionalAlways: extra,
                poisonSkill: skill, loot: loot, owner: player, preventsLifeRegeneration: source[Stat.EnemiesPoisonedByYouCannotRegenLife] != 0))
                player.Area.ActivePoisonMonsters.Add(id);
        }
        foreach (var packet in packets) player.Minions.OutputQueue.Add(new(packet, null));
    }
}
