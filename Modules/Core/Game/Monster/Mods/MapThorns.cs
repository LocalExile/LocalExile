using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const double MapThornsDuration = 5, MapThornsCooldown = 10, MapThornsHitInterval = .1;

    sealed class MapThornsWindow
    {
        public double PhysicalAt = double.NegativeInfinity, ElementalAt = double.NegativeInfinity;
    }

    static readonly RuleTable<SpawnedMonster, MapThornsWindow> MapThornsActivated = new();
    static readonly RuleTable<SpawnedMonster, MapThornsWindow> MapThornsReceived = new();

    static DamageType? MapThornsElement(DamagePacket hit)
    {
        DamageType? strongest = null;
        double highest = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (!DamageTypes.IsElemental(type) || hit[type].Min <= highest) continue;
            strongest = type;
            highest = hit[type].Min;
        }
        return strongest;
    }

    static bool MapThornsActiveLocked(Player player, uint enemy, SpawnedMonster monster, ushort row,
        double now, ref double activatedAt, double receivedAt)
    {
        if (now >= activatedAt + MapThornsCooldown && !monster.Dead)
        {
            activatedAt = now;
            ArmMapThorns(player.Area, enemy, monster, row);
        }
        return now < activatedAt + MapThornsDuration && now >= receivedAt + MapThornsHitInterval;
    }

    static void ArmMapThorns(GameArea area, uint enemy, SpawnedMonster monster, ushort row)
    {
        area.Buffs.Set(enemy, new(row, enemy, U68: Buff.Seconds(MapThornsDuration)));
        long frames = (long)Math.Ceiling(MapThornsDuration / FrameSeconds);
        area.Timers.After(area.Frame, frames, _ =>
        {
            if (ReferenceEquals(area.Monsters.GetValueOrDefault(enemy), monster)) area.Buffs.Clear(enemy, row, enemy);
        }, source: CombatLifetime);
    }

    static readonly RuleTable<TotemState.Totem, MapThornsWindow> TotemMapThornsReceived = new();

    static void TotemElementalMapThornsOnHitLocked(Player player, TotemState.Totem totem, uint enemy,
        SpawnedMonster monster, DamagePacket hit, Func<uint, int> stats, bool critical, double now)
    {
        int basis = monster.Effects[Stat.ElementalThornsBaseDamage];
        if (monster.Rarity != MonsterRarity.Rare || basis <= 0 || MapThornsElement(hit) is not { } type) return;
        var activated = MapThornsActivated.GetOrCreateValue(monster);
        var received = TotemMapThornsReceived.GetOrCreateValue(totem);
        if (!MapThornsActiveLocked(player, enemy, monster, 2760, now, ref activated.ElementalAt, received.ElementalAt)
            || !totem.Alive(now) || stats(Stat.DamageCannotBeReflected) != 0 || stats(Stat.ElementalDamageCannotBeReflected) != 0
            || critical && stats(Stat.CriticalStrikeDamageCannotBeReflected) != 0) return;
        var snapshot = player.Instance?.PlayersSnapshot;
        var defences = HasAnyDefensiveSharedAura(player, snapshot)
            ? TotemDefensiveAuras(player, totem.At, now, snapshot) : default;
        var ownerStats = CharacterPlayerStats(player);
        int eleResBonus = ActorScale.Saturate((long)TotemElementalResistanceBonus(ownerStats) + totem.SkillElementalResistancePct);
        int resistance = TotemUncappedResistance(Monsters.Find(totem.VarietyId), totem.Level, type, eleResBonus);
        var (added, maximum) = type switch
        {
            DamageType.Fire => (defences.FireResistance, defences.FireMaxResistance),
            DamageType.Cold => (defences.ColdResistance, defences.ColdMaxResistance),
            DamageType.Lightning => (defences.LightningResistance, defences.LightningMaxResistance),
            _ => (0, 0),
        };
        int damage = (int)Math.Round(basis * .2 * (1 - DamageModel.Capped(resistance + added, DamageModel.DefaultMaxResistance + maximum) / 100d));
        if (damage <= 0) return;
        received.ElementalAt = now;
        int lifeDamage = damage;
        if (defences.MaxEnergyShield > 0 || TotemVitality.TryGetValue(totem, out _))
        {
            var vitality = TotemVitality.GetOrCreateValue(totem);
            SyncTotemShieldMaximum(vitality, defences.MaxEnergyShield, refill: false);
            if (vitality.Shield.Maximum > 0)
                lifeDamage = vitality.Shield.Damage(damage, bypass: false, now);
        }
        totem.Life = (uint)Math.Max(0, (long)totem.Life - lifeDamage);
        if (totem.Life != 0) return;
        TotemVitality.Remove(totem);
        totem.DiedAt = now;
        TotemsDiedLocked(player, now, ownerStats);
    }

    static bool AllyReflectImmune(MonsterModEffects effects, bool physical, bool critical) =>
        effects[Stat.ImmuneToReflectedDamage] != 0 || effects[Stat.DamageCannotBeReflected] != 0
        || effects[Stat.VirtualDamageCannotBeReflected] != 0
        || critical && effects[Stat.CriticalStrikeDamageCannotBeReflected] != 0
        || effects[physical ? Stat.CannotTakeReflectedPhysicalDamage : Stat.CannotTakeReflectedElementalDamage] != 0
        || effects[physical ? Stat.VirtualCannotTakeReflectedPhysicalDamage : Stat.VirtualCannotTakeReflectedElementalDamage] != 0
        || !physical && effects[Stat.ElementalDamageCannotBeReflected] != 0;

    static long SharedReflectPrevention(IReadOnlyDictionary<uint, int> stats, bool physical) =>
        (long)stats.GetValueOrDefault(Stat.PctOfYourAndYourMinionsDamageCannotBeReflected)
        + stats.GetValueOrDefault(physical ? Stat.PctOfYourAndYourMinionsPhysicalDamageCannotBeReflected
            : Stat.PctOfYourAndYourMinionsElementalDamageCannotBeReflected)
        - stats.GetValueOrDefault(physical ? Stat.MinusPctOfYourAndYourMinionsPhysicalDamageCannotBeReflected
            : Stat.MinusPctOfYourAndYourMinionsElementalDamageCannotBeReflected);

    static double AllyReflectableFactor(MonsterModEffects effects, bool physical, long extraPrevention = 0)
    {
        long prevented = extraPrevention + SharedReflectPrevention(effects.Stats, physical)
            + effects[Stat.PctOfYourDamageCannotBeReflected] - effects[Stat.MinusPctOfYourDamageCannotBeReflected]
            + effects[physical ? Stat.PctOfYourPhysicalDamageCannotBeReflected : Stat.PctOfYourElementalDamageCannotBeReflected]
            + effects[physical ? Stat.VirtualPctOfYourPhysicalDamageCannotBeReflected : Stat.VirtualPctOfYourElementalDamageCannotBeReflected];
        return 1 - Math.Clamp(prevented, 0, 100) / 100d;
    }

    // Reflection is a hit. Add its increased damage taken to the other increases before applying final factors.
    static double AllyThornsDamage(SpawnedMonster body, DamageType type, double mitigated, bool fullShield,
        double now, GolemState.Golem? minion = null)
    {
        var effects = body.Effects;
        bool physical = type == DamageType.Physical;
        double increased = (double)effects[Stat.ReflectDamageTakenPlusPct]
            + effects[physical ? Stat.PhysicalReflectDamageTakenPlusPct : Stat.ElementalReflectDamageTakenPlusPct]
            + effects[Stat.ReflectDamageTakenAndMinionReflectDamageTakenPlusPct]
            + effects[physical ? Stat.PhysicalReflectDamageTakenAndMinionPhysicalReflectDamageTakenPlusPct
                : Stat.ElementalReflectDamageTakenAndMinionElementalReflectDamageTakenPlusPct]
            + effects[Stat.DamageTakenPlusPctFromHits] + effects[PlayerDamageTaken.TypedIncreased(type)]
            + body.Ailments.ChillDamageTakenPct(now) + body.Ailments.FrozenDamageTakenPct(now)
            + AllyHitDebuffIncrease(body, type, now);
        if (effects[Stat.UnaffectedByShock] == 0 && !(minion is not null
            && effects[Stat.UnaffectedByShockWhileEsLeeching] != 0 && MinionShieldLeeching(minion, now)))
            increased += body.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        if (MonsterOnFullLife(body)) increased += effects[Stat.DamageTakenPlusPctOnFullLife];
        if (MonsterOnLowLife(body)) increased += effects[Stat.DamageTakenPlusPctOnLowLife];
        if (fullShield) increased += effects[Stat.DamageTakenPlusPctWhileEsFull];
        if (!physical)
        {
            increased += (double)effects[Stat.ElementalDamageTakenPlusPct] + effects[Stat.BaseElementalDamageTakenWhenHitPlusPct];
            if (!body.Walk.Moving(now)) increased += effects[Stat.ElementalDamageTakenPlusPctWhileStationary];
        }
        if (minion is not null)
        {
            int Owner(uint key) => GolemStat(minion.Player, key);
            increased += (double)Owner(Stat.MinionsReflectedDamageTakenPlusPct)
                + Owner(Stat.ReflectDamageTakenAndMinionReflectDamageTakenPlusPct)
                + Owner(physical ? Stat.PhysicalReflectDamageTakenAndMinionPhysicalReflectDamageTakenPlusPct
                    : Stat.ElementalReflectDamageTakenAndMinionElementalReflectDamageTakenPlusPct)
                + HitDebuffTaken(body, false, now);
        }
        return Math.Max(0, mitigated + effects[PlayerDamageTaken.TypedFlat(type)])
            * effects.DamageTaken(false, increased) * AllyFinalHitFactor(body, type, now);
    }

    static void CompanionMapThornsOnHitLocked(Player player, ActiveCompanion companion, uint enemy,
        SpawnedMonster monster, DamagePacket hit, bool critical, double now)
    {
        if (monster.Rarity != MonsterRarity.Rare) return;
        int physical = monster.Effects[Stat.PhysicalThornsBaseDamage];
        int elemental = monster.Effects[Stat.ElementalThornsBaseDamage];
        if (physical <= 0 && elemental <= 0) return;
        var activated = MapThornsActivated.GetOrCreateValue(monster);
        var received = MapThornsReceived.GetOrCreateValue(companion.Monster);
        if (physical > 0 && hit[DamageType.Physical].Min > 0)
            Reflect(DamageType.Physical, physical, 2759, ref activated.PhysicalAt, ref received.PhysicalAt);
        if (elemental > 0 && MapThornsElement(hit) is { } type)
            Reflect(type, elemental, 2760, ref activated.ElementalAt, ref received.ElementalAt);

        void Reflect(DamageType type, int basis, ushort row, ref double at, ref double receivedAt)
        {
            if (!MapThornsActiveLocked(player, enemy, monster, row, now, ref at, receivedAt)
                || !CompanionAliveInArea(player, companion)) return;
            var body = companion.Monster;
            var effects = body.Effects;
            bool phys = type == DamageType.Physical;
            if (body.Invulnerable || effects.IsImmuneTo(type) || effects[Stat.BaseCannotBeDamaged] != 0
                || AllyReflectImmune(effects, phys, critical)) return;
            int reacted;
            bool recentBlock = MinionBlockRecent(companion.AttackBlockedAt, now) || MinionBlockRecent(companion.SpellBlockedAt, now);
            int share = phys ? PlayerHitMitigation.ArmourPercent(type, key => effects[key], false)
                : MinionArmourShare(effects, type, recentBlock);
            int armour = share == 0 ? 0 : (int)Math.Clamp(Math.Round(CompanionHitArmour(companion,
                CompanionArmourAt(companion, now), false, now, player.IncomingHitRandom)), 0, int.MaxValue);
            if (phys)
            {
                int physReduction = effects[Stat.NoPhysicalDamageReduction] != 0 ? 0
                    : effects.PhysicalReduction
                        + (body.Walk.Moving(now) ? 0 : effects[Stat.PhysicalDamageReductionRatingPctWhileNotMoving])
                        - CrushReduction(body, now);
                reacted = PlayerHitMitigation.AfterResistance(type, basis, physReduction, 0, armour, share,
                    effects[Stat.KeystoneSacredBastion] != 0, overwhelm: 0);
            }
            else
            {
                var resistance = CompanionHitResistance(body, type, now);
                bool ignoreResistance = type == DamageType.Lightning
                    && effects[Stat.LightningResistanceDoesNotApplyToLightingDamage] != 0;
                reacted = (int)Math.Round(ignoreResistance ? basis
                    : basis * (100d - DamageModel.Capped(resistance.Value, resistance.Maximum)) / 100d);
                reacted = PlayerHitMitigation.AfterResistance(type, reacted, 0, CompanionElementalReduction(body, now),
                    armour, share, effects[Stat.KeystoneSacredBastion] != 0, overwhelm: 0);
            }
            double taken = AllyThornsDamage(body, type, reacted, companion.EnergyShieldFull?.Invoke() == true, now);
            int damage = (int)Math.Clamp(Math.Round(taken * AllyReflectableFactor(effects, phys)
                * CompanionFortificationHitFactorLocked(player, body, now)), 0, int.MaxValue);
            if (damage == 0 || companion.ApplyDamageLocked is not { } apply) return;
            receivedAt = now;
            apply(player, companion.Ward.Damage(damage, now, key => effects[key]), now);
        }
    }

    static void MinionMapThornsOnHitLocked(Player player, GolemState.Golem minion, GolemState.Ability action,
        uint enemy, SpawnedMonster monster, DamagePacket hit, bool critical, double now)
    {
        if (monster.Rarity != MonsterRarity.Rare) return;
        int physical = monster.Effects[Stat.PhysicalThornsBaseDamage];
        int elemental = monster.Effects[Stat.ElementalThornsBaseDamage];
        if (physical <= 0 && elemental <= 0) return;
        var activation = MapThornsActivated.GetOrCreateValue(monster);
        var received = MapThornsReceived.GetOrCreateValue(minion.Monster);
        if (physical > 0 && hit[DamageType.Physical].Min > 0)
            Reflect(DamageType.Physical, physical, 2759, ref activation.PhysicalAt, ref received.PhysicalAt);
        if (elemental > 0 && MapThornsElement(hit) is { } type)
            Reflect(type, elemental, 2760, ref activation.ElementalAt, ref received.ElementalAt);

        void Reflect(DamageType type, int basis, ushort row, ref double at, ref double receivedAt)
        {
            if (!MapThornsActiveLocked(player, enemy, monster, row, now, ref at, receivedAt)
                || !GolemCurrent(player, minion) || minion.Monster.Dead || minion.Monster.Life == 0) return;
            var body = minion.Monster;
            var effects = body.Effects;
            int Skill(uint key) => GolemStat(action.Stats, key);
            int Owner(uint key) => GolemStat(minion.Player, key);
            bool phys = type == DamageType.Physical;
            if (GolemIgnoresDots(minion) || MinionRecentlySummonedImmune(minion, now) || effects[Stat.BaseCannotBeDamaged] != 0
                || effects.IsImmuneTo(type)
                || AllyReflectImmune(effects, phys, critical) || Skill(Stat.DamageCannotBeReflected) != 0
                || Owner(Stat.MinionsDamageCannotBeReflected) != 0
                || critical && Skill(Stat.CriticalStrikeDamageCannotBeReflected) != 0
                || DamageTypes.IsElemental(type) && (GolemElementalImmune(minion) || Skill(Stat.ElementalDamageCannotBeReflected) != 0))
                return;
            double reflectable = AllyReflectableFactor(effects, phys, SharedReflectPrevention(minion.Player, phys)
                - Owner(Stat.MinionsHaveMinusPctOfThierDamageCannotBeReflected)
                - Skill(Stat.MinusPctOfYourDamageCannotBeReflected));
            bool recentBlock = MinionBlockRecent(minion.BlockedAt, now);
            int share = phys ? PlayerHitMitigation.ArmourPercent(type, key => effects[key], false)
                : MinionArmourShare(effects, type, recentBlock);
            int postResistance = basis;
            if (!phys)
            {
                var resistance = MonsterHitResistance(body, type, default, now);
                postResistance = (int)Math.Clamp(Math.Round(DamageModel.Mitigate(
                    DamagePacket.Of(type, basis, basis), _ => resistance)[type].Min), 0, int.MaxValue);
            }
            int armour = share == 0 ? 0 : (int)Math.Min(int.MaxValue, GolemHitArmour(minion, now, minion.Shield,
                false, false, true, recentBlock, MinionBlockRecent(minion.SuppressedAt, now), player.IncomingHitRandom));
            int physicalReduction = !phys || effects[Stat.NoPhysicalDamageReduction] != 0 ? 0
                : effects.PhysicalReduction - CrushReduction(body, now) + (body.Walk.Moving(now)
                    ? effects[Stat.AdditionalPhysicalDamageReductionPctWhileMoving]
                    : effects[Stat.PhysicalDamageReductionRatingPctWhileNotMoving]);
            int mitigated = PlayerHitMitigation.AfterResistance(type, postResistance, physicalReduction,
                phys ? 0 : CompanionElementalReduction(body, now), armour, share, effects[Stat.KeystoneSacredBastion] != 0, overwhelm: 0);
            double taken = AllyThornsDamage(body, type, mitigated, minion.MaximumShield > 0 && minion.ShieldPool.Full, now, minion);
            int damage = (int)Math.Min(int.MaxValue, Math.Round(taken * reflectable
                * MinionFortificationHitFactor(player, minion, now)
                * GolemMeatShieldDamageFactor(minion) * MinionSoulEaterDamageTaken(minion, now)
                * DamageFactor(GolemStat(minion.Own, Stat.VaalUpgradeMinionDamageTakenPlusPctFinal))
                * MinionLinkDamageTaken(player, minion, now) * CompanionshipDamageTaken(player, minion, now)
                * LoyalFewDamageTaken(player, minion.Player, now)));
            if (damage <= 0) return;
            receivedAt = now;
            int life = minion.ShieldPool.Damage(damage, bypass: false, now);
            PublishEnergyShieldLocked(player, minion);
            if (life <= 0) return;
            body.Life = (uint)Math.Max(0, (long)body.Life - life);
            MinionHeldAtOneLife(player, minion, now);
            player.Minions.OutputQueue.Add(new([], "map thorns", minion.Id, body, PlayerMinions.OutputKind.Life));
            if (body.Life == 0) GolemDieLocked(player, minion, now);
            else MinionInstabilityLocked(player, minion, now);
        }
    }
}
