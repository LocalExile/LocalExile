using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>The owned GolemState actor for this id and exact monster lifetime, if any.</summary>
    public static bool OwnedGolemActor(Player player, uint id, SpawnedMonster monster)
    {
        GolemState.Golem? golem = player.Golems.All.GetValueOrDefault(id)
            ?? player.Reservations.Fighters.GetValueOrDefault(id)
            ?? player.Summons.Fighters.GetValueOrDefault(id);
        return golem is not null && ReferenceEquals(golem.Monster, monster);
    }

    public static bool GolemElementalImmune(GolemState.Golem golem)
    {
        int Player(uint name) => GolemStat(golem.Player, name);
        return golem.Definition.IsGolem && (Player(Stat.GolemImmunityToElementalDamage) > 0
            || golem.Definition.Kind is "Flame" or "Ice" or "Lightning"
                && Player(Stat.ElementalGolemImmunityToElementalDamage) > 0);
    }

    /// <summary>Undamageable owned actors reject enemy hits and damaging ailments.</summary>
    public static bool GolemIgnoresDots(GolemState.Golem golem) => golem.Monster.Invulnerable || GolemUndamageableKind(golem);

    static bool GolemUndamageableKind(GolemState.Golem golem) =>
        !golem.Definition.IsGolem && golem.Definition.Kind is "Agony" or "SkitterCold" or "SkitterLightning" or "SkitterFire";

    static bool GolemHasDots(GolemState.Golem golem) =>
        !golem.Monster.Ignites.Idle || !golem.Monster.Bleeds.Idle || !golem.Monster.Poisons.Idle
        || golem.DeathsOathDps > 0 || MinionPestilentDots.TryGetValue(golem.Monster, out _);

    static void ApplyGuardianDeathsOathLocked(Player player, GolemState.Golem guardian, double now)
    {
        var effects = guardian.Monster.Effects;
        int perMinute = effects[Stat.DeathsOathDebuffOnKillBaseChaosDamageToDealPerMinute];
        double duration = effects[Stat.DeathsOathDebuffOnKillDurationMs] / 1000d;
        if (perMinute <= 0 || duration <= 0 || guardian.Monster.Dead || !GolemCurrent(player, guardian)) return;
        if (guardian.DeathsOathDps <= 0 || guardian.DeathsOathUntil < now)
        {
            guardian.DeathsOathFrom = now;
            guardian.DeathsOathCarry = 0;
        }
        guardian.DeathsOathDps = perMinute / 60d;
        guardian.DeathsOathUntil = now + duration;
        player.Area.Buffs.Set(guardian.Id, new(DeathsOathDebuffRow, guardian.Id, U68: Buff.Seconds(duration)));
    }

    static void ClearMinionPestilentLocked(Player player, GolemState.Golem minion)
    {
        if (MinionPestilentDots.TryGetValue(minion.Monster, out var dot) && MinionPestilentDots.Remove(minion.Monster))
            EndDot(player, minion.Id, ref dot.Buff, dot.BuffSource);
    }

    static void ClearGuardianDeathsOathLocked(Player player, GolemState.Golem guardian)
    {
        if (guardian.DeathsOathDps <= 0) return;
        guardian.DeathsOathDps = guardian.DeathsOathCarry = 0;
        player.Area.Buffs.Clear(guardian.Id, DeathsOathDebuffRow, guardian.Id);
    }

    internal static bool GolemChaosBypassesEnergyShield(GolemState.Golem golem)
    {
        var m = golem.Monster;
        var effects = m.Effects;
        return GolemStat(golem.Player, Stat.MinionChaosDamageDoesNotBypassEnergyShield) == 0
            && effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0
            && effects[Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
            && !(effects[Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowLife] != 0 && !MonsterOnLowLife(m));
    }

    static double GolemMeatShieldDamageFactor(GolemState.Golem golem) =>
        Math.Max(0, 1 + GolemStat(golem.Own, Stat.SupportMinionDefensiveStanceMinionDamageTakenPlusPctFinal) / 100d);

    internal static double GolemSupportDamageTaken(Player player, GolemState.Golem golem, double now) =>
        GolemMeatShieldDamageFactor(golem) * CompanionshipDamageTaken(player, golem, now)
        * LoyalFewDamageTaken(player, golem.Player, now);

    static double MonsterElementalReductionFactor(SpawnedMonster m, double now) =>
        (100 - Math.Clamp(CompanionElementalReduction(m, now), 0, DamageModel.DamageReductionCap)) / 100d;

    static double MonsterElementalReductionFactor(SpawnedMonster m, double now, MonsterDefenseDerived derived)
    {
        int reduction = derived.ElementalReductionPct;
        if (derived.ElementalReductionChaosHalf)
        {
            var chaos = CompanionHitResistance(m, DamageType.Chaos, now);
            reduction += Math.Max(0, DamageModel.Capped(chaos.Value, chaos.Maximum)) / 2;
        }
        return (100 - Math.Clamp(reduction, 0, DamageModel.DamageReductionCap)) / 100d;
    }

    internal static double MinionDotTaken(GolemState.Golem minion, DamageType type, double now) =>
        MonsterDotTaken(minion.Monster, type, now, null, minion) * MinionSoulEaterDamageTaken(minion, now)
        * Math.Max(0, 1 + GolemStat(minion.Own, Stat.VaalUpgradeMinionDamageTakenPlusPctFinal) / 100d);

    public static double MinionGroundDamageTaken(Player player, GolemState.Golem minion, DamageType type, double now)
    {
        if (GolemIgnoresDots(minion) || minion.Monster.DamageImmune || MinionRecentlySummonedImmune(minion, now)
            || DamageTypes.IsElemental(type) && GolemElementalImmune(minion)) return 0;
        return MinionDotTaken(minion, type, now) * MinionLinkDamageTaken(player, minion, now)
            * GolemSupportDamageTaken(player, minion, now);
    }

    // Campaign hazards expose a single carry per minion. Keep fractions of shifted damage
    // separate so they cannot turn into another type, bypass the shield or heal next tick.
    static readonly RuleTable<Dictionary<uint, double>, Dictionary<uint, double[]>> GroundFractions = new();

    internal static (long Life, bool Healed, bool Damaged) ApplyMinionGroundPacket(Player player, GolemState.Golem minion,
        DamagePacket raw, double seconds, double now, double[] carry)
    {
        var body = minion.Monster;
        var packet = PlayerDamageTaken.ShiftMonsterDot(body.Effects, raw);
        long life = 0;
        bool healed = false, damaged = false;
        foreach (var (type, range) in packet.Components)
        {
            double taken = MinionGroundDamageTaken(player, minion, type, now);
            if (taken <= 0) continue;
            double exact = range.Min * seconds * taken + carry[(int)type];
            double whole = Math.Floor(exact);
            carry[(int)type] = exact - whole;
            int amount = (int)Math.Min(int.MaxValue, whole);
            if (amount <= 0) continue;
            if (DamageTypes.IsElemental(type) && body.Effects[Stat.BaseElementalDamageHeals] != 0)
            {
                healed |= RecoverMinionElementalDamageAsLife(body, amount);
                continue;
            }
            damaged = true;
            life += minion.ShieldPool.Damage(amount, type == DamageType.Chaos && GolemChaosBypassesEnergyShield(minion), now);
        }
        return (life, healed, damaged);
    }

    internal static void ApplyCampaignMinionGroundLocked(Player player, double now, double seconds, DamageType type,
        Func<(int X, int Y), double> damageRateAt, Dictionary<uint, double> carry, string log, bool chill = false)
    {
        foreach (var minion in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values)
                     .Concat(player.Summons.Fighters.Values).ToArray())
        {
            var body = minion.Monster;
            if (!GolemCurrent(player, minion) || body.Dead || body.Life == 0 || GolemIgnoresDots(minion)) continue;
            double rate = damageRateAt(body.Walk.Position(now));
            if (rate <= 0) continue;
            double from = now - seconds;
            if (!minion.RestoredInArea && now >= minion.SummonedAt)
            {
                from = Math.Max(from, minion.SummonedAt);
                if (MinionRecentlySummonedImmune(minion, minion.SummonedAt))
                {
                    double protectionEnds = minion.SummonedAt + RecentEvents.WindowSeconds;
                    if (now <= protectionEnds) continue;
                    from = Math.Max(from, protectionEnds);
                    // Ground damage can run before this frame's minion update clears the expired immunity.
                    if (body.Effects[Stat.BaseCannotBeDamaged] > 0)
                        RefreshGolemLocked(player, minion, minion.Player, now);
                    if (body.Dead || body.Life == 0) continue;
                }
            }
            if (chill && MinionGroundDamageTaken(player, minion, type, now) > 0 && body.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                    .5, now, _ => 0, key => body.Effects[key], stated: 30) is not null)
                body.PresentationChanged?.Invoke();

            if (now <= from) continue;
            var fractions = GroundFractions.GetOrCreateValue(carry);
            if (!carry.TryGetValue(minion.Id, out double previous) || !fractions.TryGetValue(minion.Id, out var slots))
                fractions[minion.Id] = slots = new double[5];
            slots[(int)type] = previous;
            var (life, heals, damaged) = ApplyMinionGroundPacket(player, minion, DamagePacket.Of(type, rate, rate),
                now - from, now, slots);
            carry[minion.Id] = slots[(int)type];
            if (!heals && !damaged) continue;
            PublishEnergyShieldLocked(player, minion);
            if (heals || life > 0)
            {
                body.Life = (uint)Math.Max(0, (long)body.Life - life);
                if (life > 0) MinionHeldAtOneLife(player, minion, now);
                player.Minions.OutputQueue.Add(new([], log, minion.Id, body, PlayerMinions.OutputKind.Life,
                    DeathKind: DotDeathKind(body, body.Life)));
            }
            if (body.Life == 0)
            {
                fractions.Remove(minion.Id);
                carry.Remove(minion.Id);
                GolemDieLocked(player, minion, now);
            }
        }
    }

    internal static bool RecoverMinionElementalDamageAsLife(SpawnedMonster minion, long amount)
    {
        if (amount <= 0 || minion.Life >= minion.MaxLife || minion.Life == 0
            || LifeRecovery.NonLeechBlocked(stat => minion.Effects[stat])) return false;
        minion.Life = (uint)Math.Min((long)minion.MaxLife, minion.Life + amount);
        return true;
    }

    // The guardian has no action to toggle Unhinge and stays sane.
    static double GolemSaneDamageFactor(MonsterModEffects effects, DamageType type) =>
        type is DamageType.Physical or DamageType.Chaos ? Math.Max(0, 1 + effects[SaneDamageFinal] / 100d) : 1;

    static void QueueGolemDotPacket(Player player, GolemState.Golem golem, byte[] packet, string? log = null) =>
        player.Minions.OutputQueue.Add(new(packet, log, golem.Id, golem.Monster, WorldId: golem.Id));

    /// <summary>Advances every owned ailment set once, applies its positive whole typed damage to ES then Life, and
    /// interrupts recharge at the latest positive subinterval end.</summary>
    public static void GolemDotsLocked(Player player, GolemState.Golem golem, double from, double to)
    {
        var m = golem.Monster;
        if (!(to > from) || !GolemCurrent(player, golem) || m.Dead || m.Life == 0) return;
        bool elementalImmune = GolemElementalImmune(golem);
        bool ignoresDots = GolemIgnoresDots(golem) || m.Effects[Stat.BaseCannotBeDamaged] != 0
            || MinionRecentlySummonedImmune(golem, to);
        double companionshipReduction = CompanionshipDamageTaken(player, golem, to);
        double sharedTaken = companionshipReduction * LoyalFewDamageTaken(player, golem.Player, to);
        double supportReduction = GolemMeatShieldDamageFactor(golem) * sharedTaken;
        double linkDamageTaken = MinionLinkDamageTaken(player, golem, Math.BitDecrement(to));
        double fireFactor = elementalImmune || ignoresDots ? 0
            : MinionDotTaken(golem, DamageType.Fire, to) * linkDamageTaken;
        // Unaffected ailments still expire and count for conditions. Suppress only their
        // damage, not other sources such as Infernal Legion or Death's Oath.
        var effects = m.Effects;
        bool unaffected = effects[Stat.UnaffectedByDamagingAilments] != 0;
        bool noIgnite = unaffected || effects[Stat.UnaffectedByIgnite] != 0 || effects[Stat.VirtualUnaffectedByIgnite] != 0;
        bool noBleed = unaffected || effects[Stat.BaseUnaffectedByBleeding] != 0 || effects[Stat.VirtualUnaffectedByBleeding] != 0;
        bool noPoison = unaffected || effects[Stat.BaseUnaffectedByPoison] != 0 || effects[Stat.VirtualUnaffectedByPoison] != 0;
        int fire = m.Ignites.Advance(to, noIgnite ? 0 : fireFactor * supportReduction, 0, out double? fireAt);
        m.Ignites.TakeDamageSpreadOwner();
        int legion = InfernalLegionSelfDamage(golem, to - from, fireFactor * sharedTaken);
        int blessing = ignoresDots ? 0
            : GuardianBlessingMinionDamage(player, golem, from, to, linkDamageTaken, sharedTaken);
        double bleedFactor = ignoresDots ? 0
            : MinionDotTaken(golem, DamageType.Physical, to) * m.Ruptures.More(to) * supportReduction * linkDamageTaken
                * (m.Effects[Stat.NoExtraBleedDamageWhileMoving] == 0
                    && m.Bleeds.StackLimitAt(to) == 1 && BleedCountsAsMoving(m, to) ? MovingBleedMultiplier : 1);
        // Advance ranks aggravated bleeds before multiplying by the mitigated
        // factor. Applying resistance or a link to the extra would count it twice.
        double aggravation = ignoresDots ? 0 : AggravatedExtra(m, to);
        double bleedTakenAsFire = Math.Clamp(m.Effects[Stat.PhysicalHitAndDotDamagePctTakenAsFire], 0, 100) / 100d;
        if (bleedTakenAsFire > 0)
        {
            bool moving = m.Bleeds.StackLimitAt(to) == 1 && m.Effects[Stat.NoExtraBleedDamageWhileMoving] == 0
                && (BleedCountsAsMoving(m, to) || IsEnsnared(m, to));
            double shiftedFire = fireFactor * supportReduction * m.Ruptures.More(to);
            bleedFactor = bleedFactor * (1 - bleedTakenAsFire)
                + bleedTakenAsFire * shiftedFire * (moving ? MovingBleedMultiplier : 1);
        }
        if (noBleed) bleedFactor = aggravation = 0;
        int bleed = 0;
        double? bleedAt = null;
        double step = from;
        do
        {
            SetBleedingExpiryRate(m, step);
            double end = m.Effects[Stat.BleedingOnSelfExpireSpeedPlusPctWhileMoving] != 0
                && m.Walk.MovingChangesIn(step) is double duration && step + duration > step
                ? Math.Min(to, step + duration) : to;
            bleed = ActorScale.Saturate((long)bleed + m.Bleeds.Advance(end, bleedFactor, aggravation, out var damageAt));
            bleedAt = damageAt ?? bleedAt;
            step = end;
        } while (step < to);
        SetBleedingExpiryRate(m, to);
        double chaosFactor = ignoresDots ? 0 : MinionDotTaken(golem, DamageType.Chaos, to) * supportReduction * linkDamageTaken;
        double oathEnd = Math.Min(to, golem.DeathsOathUntil);
        int oath = 0;
        if (golem.DeathsOathDps > 0)
        {
            double seconds = Math.Max(0, oathEnd - Math.Max(from, golem.DeathsOathFrom));
            double amount = golem.DeathsOathCarry + seconds * golem.DeathsOathDps * chaosFactor;
            oath = (int)Math.Clamp(Math.Floor(amount), 0, int.MaxValue);
            golem.DeathsOathCarry = amount - Math.Floor(amount);
            if (to >= golem.DeathsOathUntil) ClearGuardianDeathsOathLocked(player, golem);
        }
        int poison, shiftedPoison = 0;
        double? poisonAt;
        if (!noPoison && !ignoresDots && !m.Poisons.Idle
            && HasOverTimeShift(DamageType.Chaos, key => m.Effects[key], out var poisonTypes))
        {
            double raw = m.Poisons.AdvanceUnrounded(to, out poisonAt);
            double chaos = raw * poisonTypes[DamageType.Chaos].Min * chaosFactor;
            double nonChaos = 0;
            foreach (var (type, portion) in poisonTypes.Components)
                if (type != DamageType.Chaos)
                    nonChaos += raw * portion.Min * MinionGroundDamageTaken(player, golem, type, to);
            poison = WholePoison(chaos, ref golem.PoisonChaosCarry);
            shiftedPoison = WholePoison(nonChaos, ref golem.PoisonNonChaosCarry);
            if (chaos <= 0 && nonChaos <= 0) poisonAt = null;
        }
        else poison = m.Poisons.Advance(to, noPoison ? 0 : chaosFactor, out poisonAt);
        if (m.Poisons.Idle) golem.PoisonChaosCarry = golem.PoisonNonChaosCarry = 0;

        static int WholePoison(double damage, ref double carry)
        {
            double whole = Math.Floor(damage + carry);
            carry = damage + carry - whole;
            return (int)Math.Min(int.MaxValue, whole);
        }
        int pestilent = 0;
        if (MinionPestilentDots.TryGetValue(m, out var dot))
        {
            pestilent = dot.Advance(to, m.DamageImmune ? 0 : chaosFactor);
            if (to >= dot.Until) ClearMinionPestilentLocked(player, golem);
        }
        int whispers = MinionWhispersDamageLocked(player, golem, from, to, chaosFactor);
        int spiritSelfDamage = RagingSpiritSelfDamage(golem, to - from, chaosFactor);
        int flaskSelfDamage = MinionUtilityFlaskChaosDamage(golem, to, m.DamageImmune ? 0 : chaosFactor);
        int affliction = AfflictionDamageLocked(player, golem, from, to, ignoresDots, supportReduction * linkDamageTaken);
        if (ignoresDots) fire = bleed = poison = 0;

        bool healed = false;
        if (m.Effects[Stat.BaseElementalDamageHeals] != 0 && (fire > 0 || legion > 0))
        {
            healed = RecoverMinionElementalDamageAsLife(m, (long)fire + legion);
            fire = legion = 0;
            fireAt = null;
        }
        double? lastDamageAt = oath > 0 ? oathEnd : null;
        foreach (double? at in new[] { fireAt, bleedAt, poisonAt })
            if (at is double value && (lastDamageAt is not double last || value > last))
                lastDamageAt = value;
        if (pestilent > 0 || legion > 0 || blessing > 0 || whispers > 0 || spiritSelfDamage > 0 || flaskSelfDamage > 0 || affliction > 0) lastDamageAt = to;
        if (lastDamageAt is double endpoint) golem.ShieldPool.Interrupt(endpoint);

        long lifeDamage = 0;
        if (fire > 0) lifeDamage += golem.ShieldPool.Damage(fire, bypass: false, lastDamageAt!.Value);
        if (legion > 0) lifeDamage += golem.ShieldPool.Damage(legion, bypass: false, to);
        if (blessing > 0) lifeDamage += golem.ShieldPool.Damage(blessing, bypass: false, to);
        if (bleed > 0) lifeDamage += golem.ShieldPool.Damage(bleed, bypass: false, lastDamageAt!.Value);
        if (shiftedPoison > 0) lifeDamage += golem.ShieldPool.Damage(shiftedPoison, bypass: false, lastDamageAt!.Value);
        if (pestilent > 0 || oath > 0 || poison > 0 || whispers > 0 || spiritSelfDamage > 0 || flaskSelfDamage > 0)
            lifeDamage += golem.ShieldPool.Damage(ActorScale.Saturate((long)oath + pestilent + poison + whispers + spiritSelfDamage + flaskSelfDamage),
                GolemChaosBypassesEnergyShield(golem), lastDamageAt!.Value);

        // Affliction crosses its living explosion threshold even if one tick could drain all remaining Life.
        if (affliction > 0 && lifeDamage < m.Life)
            lifeDamage += Math.Min(m.Life - lifeDamage - 1, golem.ShieldPool.Damage(affliction, bypass: false, to));
        if (lifeDamage > 0) m.Life = (uint)Math.Max(0, (long)m.Life - lifeDamage);
        if (lifeDamage > 0) MinionHeldAtOneLife(player, golem, to);
        if (lifeDamage > 0 || healed)
            player.Minions.OutputQueue.Add(new([], "golem life from damage over time", golem.Id, m, PlayerMinions.OutputKind.Life,
                DeathKind: DotDeathKind(m, m.Life)));
        if (m.Life == 0 || !GolemCurrent(player, golem))
        {
            if (m.Life == 0 && GolemCurrent(player, golem))
            {
                // These ailments on owned fighters come from hostile contact. Keep self-damage and expiry out.
                if (golem.Definition.Id == MistyReflectionEffect && (fire > 0 || bleed > 0 || poison > 0 || shiftedPoison > 0)
                    && legion == 0 && blessing == 0 && whispers == 0 && spiritSelfDamage == 0 && flaskSelfDamage == 0 && affliction == 0 && oath == 0)
                    MistyReflectionKilled(player, golem, lastDamageAt ?? to);
                GolemDieLocked(player, golem, to);
            }
            return;
        }
        if (MinionInstabilityLocked(player, golem, to)) return;
        if (lifeDamage > 0) ShatteringIceGolemBurstLocked(player, golem, to);
        UpdateGolemDotBuffsLocked(player, golem, to);
    }

    static int RagingSpiritSelfDamage(GolemState.Golem spirit, double seconds, double factor)
    {
        if (spirit.Definition.Kind != "RagingSpirit") return 0;
        int periodic = GolemStat(spirit.Player, Stat.MinionRagingSpiritPctOfMaximumLifeTakenPerMinuteAsChaosDamage);
        if (periodic <= 0) { spirit.RagingSpiritSelfDamageCarry = 0; return 0; }
        if (factor <= 0) return 0;
        double exact = spirit.RagingSpiritSelfDamageCarry + spirit.Monster.MaxLife * (periodic / 6000d) * seconds * factor;
        double whole = Math.Floor(exact);
        spirit.RagingSpiritSelfDamageCarry = exact - whole;
        return (int)Math.Min(int.MaxValue, whole);
    }

    static void UpdateGolemDotBuffsLocked(Player player, GolemState.Golem golem, double now) =>
        UpdateMonsterDotBuffsLocked(player, golem.Id, golem.Monster, now);

    static void UpdateMonsterDotBuffsLocked(Player player, uint id, SpawnedMonster m, double now)
    {
        if (!m.Ignites.Burning) EndDotBuffLocked(player, id, m.Ignites);
        else if (m.Ignites.TryGetStrongestActorSource(now, out uint igniteSource) && igniteSource != m.Ignites.BuffSource)
            SendDotBuffLocked(player, id, m.Ignites, IgnitedBuffRow, igniteSource, m.Ignites.BuffVisual, now);
        if (!m.Bleeds.Burning) EndDot(player, id, ref m.Bleeds.Buff, m.Bleeds.BuffSource);
        if (!m.Poisons.Poisoned) { EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource); return; }
        uint source = m.Poisons.BuffSource != 0 ? m.Poisons.BuffSource : player.Id;
        ShowDot(player, id, ref m.Poisons.Buff, ref m.Poisons.BuffSource, new(PoisonBuffRow, source,
            Stacks: (ushort)Math.Clamp(m.Poisons.Stacks(now), 1, ushort.MaxValue), U68: Buff.Seconds(m.Poisons.Until - now)));
    }

    /// <summary>Advances ignite, bleed, poison, and corrupted blood DoTs on an active allied companion using its own
    /// resistances, Soul Link damage-taken factor, and ailment-immunity flags. Returns mitigated damage totals for
    /// routing through the companion's Energy Shield pool and death lifecycle.</summary>
    public static (int NonChaos, int Chaos, bool ChaosBypassesEs, double? LastDamageAt, bool Healed, bool ActiveFireDot)
        StepCompanionDotsLocked(Player player, ActiveCompanion companion, double from, double to,
            ref double poisonChaosCarry, ref double poisonNonChaosCarry, bool fireDotImmune = false)
    {
        var m = companion.Monster;
        if (!(to > from) || !CompanionAliveInArea(player, companion)) return default;
        bool hasCorruptedBlood = MonsterCorruptedBloods.TryGetValue(m, out var cb);
        if (m.Ignites.Idle && m.Bleeds.Idle && m.Poisons.Idle && !hasCorruptedBlood) return default;

        var effects = m.Effects;
        bool ignoresDots = InGracePeriod(player) || m.Invulnerable || effects[Stat.BaseCannotBeDamaged] != 0
            || BastionProtectionStat(player.Area, m, BastionInvulnerabilityBuffRow, to) != 0;
        double atLink = Math.BitDecrement(to);
        double linkDamageTaken = ActiveCompanionLink(player, companion.EntityId, atLink) is { EffectId: "SoulLink" }
            ? CompanionLinkDefenceAt(player, companion, CharacterPlayerStats(player), atLink).DamageTakenFactor : 1;
        bool unaffected = effects[Stat.UnaffectedByDamagingAilments] != 0;
        bool noIgnite = unaffected || effects[Stat.UnaffectedByIgnite] != 0 || effects[Stat.VirtualUnaffectedByIgnite] != 0;
        bool noBleed = unaffected || effects[Stat.BaseUnaffectedByBleeding] != 0 || effects[Stat.VirtualUnaffectedByBleeding] != 0;
        bool noPoison = unaffected || effects[Stat.BaseUnaffectedByPoison] != 0 || effects[Stat.VirtualUnaffectedByPoison] != 0;

        double fireFactor = ignoresDots ? 0 : MonsterDotTaken(m, DamageType.Fire, to) * linkDamageTaken;
        double chaosFactor = ignoresDots ? 0 : MonsterDotTaken(m, DamageType.Chaos, to) * linkDamageTaken;
        bool healsElemental = effects[Stat.BaseElementalDamageHeals] != 0;
        bool activeFireDot = !ignoresDots && !noIgnite && fireFactor > 0 && !healsElemental && m.Ignites.IgnitedAt(to);

        int fire = m.Ignites.Advance(to, noIgnite || fireDotImmune ? 0 : fireFactor,
            m.Ignites.HasTakenAsChaos && !noIgnite ? chaosFactor : 0, 0, out int igniteChaos, out double? fireAt);
        m.Ignites.TakeDamageSpreadOwner();
        int fireNonChaos = Math.Max(0, fire - igniteChaos);

        double bleedFactor = ignoresDots ? 0
            : MonsterDotTaken(m, DamageType.Physical, to) * m.Ruptures.More(to) * linkDamageTaken
                * (effects[Stat.NoExtraBleedDamageWhileMoving] == 0
                    && m.Bleeds.StackLimitAt(to) == 1 && BleedCountsAsMoving(m, to) ? MovingBleedMultiplier : 1);
        double aggravation = ignoresDots ? 0 : AggravatedExtra(m, to);
        double bleedTakenAsFire = Math.Clamp(effects[Stat.PhysicalHitAndDotDamagePctTakenAsFire], 0, 100) / 100d;
        if (bleedTakenAsFire > 0)
        {
            if (!ignoresDots && !noBleed && fireFactor > 0 && !healsElemental && m.Bleeds.IgnitedAt(to))
                activeFireDot = true;
            bool moving = m.Bleeds.StackLimitAt(to) == 1 && effects[Stat.NoExtraBleedDamageWhileMoving] == 0
                && (BleedCountsAsMoving(m, to) || IsEnsnared(m, to));
            double shiftedFire = (fireDotImmune ? 0 : fireFactor) * m.Ruptures.More(to);
            bleedFactor = bleedFactor * (1 - bleedTakenAsFire)
                + bleedTakenAsFire * shiftedFire * (moving ? MovingBleedMultiplier : 1);
        }
        if (noBleed) bleedFactor = aggravation = 0;
        int bleed = 0;
        double? bleedAt = null;
        double step = from;
        do
        {
            SetBleedingExpiryRate(m, step);
            double end = effects[Stat.BleedingOnSelfExpireSpeedPlusPctWhileMoving] != 0
                && m.Walk.MovingChangesIn(step) is double duration && step + duration > step
                ? Math.Min(to, step + duration) : to;
            bleed = ActorScale.Saturate((long)bleed + m.Bleeds.Advance(end, bleedFactor, aggravation, out var damageAt));
            bleedAt = damageAt ?? bleedAt;
            step = end;
        } while (step < to);
        SetBleedingExpiryRate(m, to);

        int cbDamage = 0;
        if (hasCorruptedBlood && cb is not null)
        {
            cb.Settle(to);
            double raw = cb.Accrued;
            cb.Accrued = 0;
            if (!ignoresDots && raw > 0)
            {
                double total = cb.Carry + raw * MonsterDotTaken(m, DamageType.Physical, to) * linkDamageTaken;
                cbDamage = (int)Math.Min(int.MaxValue, Math.Floor(total));
                cb.Carry = total - cbDamage;
            }
            if (cb.Stacks.Count == 0)
            {
                if (cb.Shown)
                {
                    player.Area.Buffs.Clear(companion.EntityId, MonsterCorruptedBloodBuffRow, cb.SourceActor);
                    cb.Shown = false;
                }
                cb.Carry = 0;
                MonsterCorruptedBloods.Remove(m);
            }
        }

        int poison, shiftedPoison = 0;
        double? poisonAt;
        if (!noPoison && !ignoresDots && !m.Poisons.Idle
            && HasOverTimeShift(DamageType.Chaos, effects.Get, out var poisonTypes))
        {
            double raw = m.Poisons.AdvanceUnrounded(to, out poisonAt);
            double chaos = raw * poisonTypes[DamageType.Chaos].Min * chaosFactor;
            double nonChaos = 0;
            foreach (var (type, portion) in poisonTypes.Components)
                if (type != DamageType.Chaos)
                {
                    if (type == DamageType.Fire && fireFactor > 0 && !healsElemental) activeFireDot = true;
                    double typeFactor = type == DamageType.Fire && fireDotImmune ? 0
                        : MonsterDotTaken(m, type, to) * linkDamageTaken;
                    nonChaos += raw * portion.Min * typeFactor;
                }
            poison = WholeCarry(chaos, ref poisonChaosCarry);
            shiftedPoison = WholeCarry(nonChaos, ref poisonNonChaosCarry);
            if (chaos <= 0 && nonChaos <= 0) poisonAt = null;
        }
        else poison = m.Poisons.Advance(to, noPoison ? 0 : chaosFactor, out poisonAt);
        if (m.Poisons.Idle) poisonChaosCarry = poisonNonChaosCarry = 0;

        static int WholeCarry(double damage, ref double carry)
        {
            double whole = Math.Floor(damage + carry);
            carry = damage + carry - whole;
            return (int)Math.Min(int.MaxValue, whole);
        }

        if (ignoresDots) fireNonChaos = igniteChaos = bleed = poison = shiftedPoison = cbDamage = 0;

        bool healed = false;
        if (healsElemental && fireNonChaos > 0)
        {
            healed = RecoverMinionElementalDamageAsLife(m, fireNonChaos);
            fireNonChaos = 0;
            if (igniteChaos == 0) fireAt = null;
        }

        double? lastDamageAt = cbDamage > 0 ? to : fireAt;
        if (bleedAt.HasValue && (!lastDamageAt.HasValue || bleedAt > lastDamageAt)) lastDamageAt = bleedAt;
        if (poisonAt.HasValue && (!lastDamageAt.HasValue || poisonAt > lastDamageAt)) lastDamageAt = poisonAt;

        bool chaosBypassesEs = effects[Stat.KeystoneChaosInoculation] == 0
            && effects[Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
            && effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0
            && (effects[Stat.ChaosDamageDoesNotBypassEnergyShieldWhileNotLowLife] == 0 || MonsterOnLowLife(m));

        UpdateMonsterDotBuffsLocked(player, companion.EntityId, m, to);
        int totalNonChaos = ActorScale.Saturate((long)fireNonChaos + bleed + shiftedPoison + cbDamage);
        int totalChaos = ActorScale.Saturate((long)poison + igniteChaos);
        return (totalNonChaos, totalChaos, chaosBypassesEs, lastDamageAt, healed, activeFireDot);
    }

    /// <summary>Clears all active damaging DoTs and their buff icons on a dead or dismissed companion.</summary>
    public static void ClearCompanionDotsLocked(Player player, uint id, SpawnedMonster m)
    {
        EndDotBuffLocked(player, id, m.Ignites);
        m.Ignites.Clear();
        EndDot(player, id, ref m.Bleeds.Buff, m.Bleeds.BuffSource);
        m.Bleeds.Clear();
        EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
        m.Poisons.Clear();
        if (MonsterCorruptedBloods.TryGetValue(m, out var cb))
        {
            if (cb.Shown) player.Area.Buffs.Clear(id, MonsterCorruptedBloodBuffRow, cb.SourceActor);
            cb.Clear();
            MonsterCorruptedBloods.Remove(m);
        }
        player.Area.ActiveIgniteMonsters.Remove(id);
        player.Area.ActiveBleedMonsters.Remove(id);
        player.Area.ActivePoisonMonsters.Remove(id);
    }

    static void ShowGolemDotBuffLocked(Player player, GolemState.Golem golem, ref ushort? shown, ref uint shownSource,
        ushort row, uint source, double seconds, ushort stacks = 1) =>
        ShowDot(player, golem.Id, ref shown, ref shownSource, new(row, source, Stacks: stacks, U68: Buff.Seconds(seconds)));

    // Records the timer as SendDotBuffLocked does, so the next tick does not send the buff again.
    static void ShowGolemIgniteLocked(Player player, GolemState.Golem golem, uint source, double now)
    {
        var set = golem.Monster.Ignites;
        ShowDot(player, golem.Id, ref set.Buff, ref set.BuffSource, new Buff(IgnitedBuffRow, source,
            U68: Buff.Seconds(set.RemainingBase(now))) { ExpiryRate = set.ExpiryRate });
        (set.BuffUntil, set.BuffRate, set.BuffVisual) = (set.Until, set.ExpiryRate, null);
    }

    /// <summary>Shows the moved sets once on their new actor, using only their remaining absolute lifetimes.</summary>
    public static void PresentTransferredGolemDotBuffsLocked(Player player, GolemState.Golem golem, double now)
    {
        var m = golem.Monster;
        if (m.Ignites.TryGetStrongestActorSource(now, out uint igniteSource))
            ShowGolemIgniteLocked(player, golem, igniteSource, now);
        if (m.Bleeds.Until > now && LabyrinthTrials.BleedingBuffRow is ushort bleedRow)
            ShowGolemDotBuffLocked(player, golem, ref m.Bleeds.Buff, ref m.Bleeds.BuffSource, bleedRow,
                m.Bleeds.BuffSource, m.Bleeds.Until - now);
        int stacks = m.Poisons.Stacks(now);
        if (stacks > 0)
        {
            uint source = m.Poisons.BuffSource != 0 ? m.Poisons.BuffSource : player.Id;
            ShowGolemDotBuffLocked(player, golem, ref m.Poisons.Buff, ref m.Poisons.BuffSource, PoisonBuffRow, source,
                m.Poisons.Until - now, (ushort)Math.Clamp(stacks, 1, ushort.MaxValue));
        }
    }

    const int LoyaltyMinionRadius = 40;

    static bool TryRedirectIgniteToMinionLocked(Player player, uint attacker, double now, int chance,
        double damagePerSecond, double seconds)
    {
        if (!player.Area.Monsters.TryGetValue(attacker, out var source) || !source.Hostile) return false;
        var here = player.Walk.Position(now);
        var minion = player.Golems.All.Values.Concat(player.Reservations.Fighters.Values)
            .Concat(player.Summons.Fighters.Values)
            .Where(golem => GolemCurrent(player, golem) && golem.Monster is { Dead: false, Life: > 0 }
                && !GolemIgnoresDots(golem) && !GolemElementalImmune(golem)
                && !MinionRecentlySummonedImmune(golem, now) && CanIgniteMinion(golem.Monster.Effects)
                && golem.Monster.Effects[Stat.BaseCannotBeDamaged] == 0
                && golem.Monster.Effects[Stat.ImmuneToElementalAilments] == 0
                && golem.Monster.Effects[Stat.CannotReceiveElementalAilments] == 0)
            .Select(golem => (Golem: golem, Distance: Dist(here, golem.Monster.Walk.Position(now))))
            .Where(candidate => candidate.Distance <= LoyaltyMinionRadius)
            .OrderBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Golem.Id)
            .Select(candidate => candidate.Golem).FirstOrDefault();
        if (minion is null || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return false;

        var effects = minion.Monster.Effects;
        if (!RandomRolls.Chance(AvoidIgnitePct(effects), 100, player.IncomingHitRandom))
            AddGolemIgniteLocked(player, minion, attacker, now, damagePerSecond, seconds);
        return true;
    }

    static long MinionShockAvoidance(MonsterModEffects effects) =>
        effects[Stat.HasAvoidShockAsAvoidAllElementalAilments] == 0 ? 0
            : Math.Max(0, (long)effects[Stat.BaseAvoidShockPct] + effects[Stat.AvoidShockPct]);

    static long MinionSuppressionChance(MonsterModEffects effects, bool suppressedRecently) =>
        (long)effects[Stat.BaseSpellSuppressionChancePct]
        + (long)effects[Stat.BaseSpellSuppressionChance150PctOfValue] * 3 / 2
        + (suppressedRecently ? effects[Stat.SpellSuppressionChancePctIfSuppressedSpellRecently] : 0);

    static long MinionSuppressionAvoidance(MonsterModEffects effects, bool suppressedRecently) =>
        Math.Max(0L, MinionSuppressionChance(effects, suppressedRecently))
            * Math.Max(0, effects[Stat.SpellSuppressionChanceModifiersApplyToAvoidAllElementalAilmentsAtPctValue]) / 100;

    static bool CanIgniteMinion(MonsterModEffects target) =>
        !CannotBeIgnited(target);

    static void AddGolemIgniteLocked(Player player, GolemState.Golem golem, uint attacker, double now,
        double damagePerSecond, double seconds)
    {
        var ignites = golem.Monster.Ignites;
        if (!ignites.Add(now, damagePerSecond, seconds)) return;
        ignites.SetLastActorSource(attacker);
        if (WatchesItemEvent(golem, GearCondition.BeenIgnited))
            MinionItemEvents.GetOrCreateValue(golem).Record(StatConditions.BeenIgnited, now);
        uint source = ignites.TryGetStrongestActorSource(now, out uint strongestSource) ? strongestSource : attacker;
        ShowGolemIgniteLocked(player, golem, source, now);
    }

    // The Mercenary's damage over time tick (StepCompanionDotsLocked) burns it and takes the buff off.
    static void AddCompanionIgniteLocked(Player player, uint id, SpawnedMonster companion, uint attacker, double now,
        double damagePerSecond, double seconds)
    {
        var ignites = companion.Ignites;
        if (!ignites.Add(now, damagePerSecond, seconds)) return;
        ignites.SetLastActorSource(attacker);
        // The buff names the source of the ignite that deals the damage.
        uint source = ignites.TryGetStrongestActorSource(now, out uint strongestSource) ? strongestSource : attacker;
        SendDotBuffLocked(player, id, ignites, IgnitedBuffRow, source, null, now);
        if (CompanionEvents.TryGetValue(companion, out var events)) events.Record(StatConditions.BeenIgnited, now);
    }

    /// <summary>Applies damaging ailments from an accepted hostile contact to the golem.</summary>
    public static void GolemHostileAilmentsLocked(Player player, GolemState.Golem golem, uint attacker,
        SpawnedMonster source, DamagePacket rolled, bool critical, bool attack, double now, double damagingAilmentFactor = 1,
        double hitCriticalMultiplier = 1.3) => AllyHostileAilmentsLocked(player, golem, golem.Monster, attacker, source, rolled,
            critical, attack, now, MergeMonsterModAilments(default, source), damagingAilmentFactor, hitCriticalMultiplier,
            suppressedRecently: MinionBlockRecent(golem.SuppressedAt, now));

    // A Mercenary (no golem) takes only the ignite: its hits have no damaging ailments of their own.
    static void AllyHostileAilmentsLocked(Player player, GolemState.Golem? golem, SpawnedMonster target, uint attacker,
        SpawnedMonster source, DamagePacket rolled, bool critical, bool attack, double now,
        PlayerElementalAilments.HitSettings ailments, double damagingAilmentFactor, double hitCriticalMultiplier,
        bool spellHit = false, MonsterAttack? skill = null, bool melee = false, bool suppressedRecently = false,
        bool igniteOnly = false)
    {
        var effects = source.Effects;
        int Skill(uint stat) => ailments.SourceStats?.Invoke(stat) ?? 0;
        int Get(uint stat) => ailments.SourceStat(stat);
        if (Get(Stat.NeverAnyAilment) != 0 || Get(Stat.NeverDamagingAilments) != 0) return;
        bool hasInnatePenalties = HasAppliedSource(source.Mods.AppliedSources, MonsterModEffects.HostileAilmentPenaltiesSource);
        var victim = target.Effects;
        var random = player.IncomingHitRandom;
        // The hit roll carries the monster's 1.3 critical multiplier; Monster.ot gives +30% critical DoT multiplier for
        // damaging ailments, so remove only the hit multiplier before deriving ailment bases.
        var baseHit = critical ? rolled.Scale(1 / hitCriticalMultiplier) : rolled;
        if (damagingAilmentFactor != 1) baseHit = baseHit.Scale(damagingAilmentFactor);
        if (Get(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && Get(Stat.KeystoneAilmentCrit) != 0) return;
        double physical = baseHit[DamageType.Physical].Min;
        bool elementalImmune = golem is not null && GolemElementalImmune(golem);

        // The hit already carries the source's generic and hit-type damage.
        // Add only ailment modifiers, with critical bonuses in the DoT multiplier.
        bool isSpell = spellHit && !attack;
        double increased = (double)Get(Stat.DamageOverTimePlusPct) + Get(Stat.BaseAilmentDamagePlusPct)
            + (attack ? Get(Stat.AttackAilmentDamagePlusPct)
                : isSpell ? Get(Stat.DamageOverTimePlusPctWithSpells) : 0);
        long multiplier = (long)Get(Stat.DotMultiplierPlus) + Get(Stat.AilmentDotMultiplierPlus)
            + (attack ? Get(Stat.DamageOverTimeMultiplierPlusWithAttacks)
                : isSpell ? Get(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0);
        double DotFactor(uint typed, uint ailment, uint crit, int conditional) =>
            Math.Max(0, 1 + (multiplier + Get(typed) + Get(ailment) + conditional
                + (critical ? 30L + Get(Stat.CriticalAilmentDotMultiplierPlus) + Get(crit) : 0)) / 100d);
        double More(uint stat) => Math.Max(0, 1 + Get(stat) / 100d);

        double durationMultiplier = MonsterIgnites.DurationMultiplier(Get) * More(Stat.ActiveSkillAilmentDurationPlusPctFinal);
        double damageMultiplier = More(Stat.ActiveSkillAilmentDamagePlusPctFinal);
        double skillSeconds = Math.Max(0, Get(Stat.BaseSkillEffectDuration)) / 1000d;

        // A bleed inflicted by this same contact cannot qualify the hit for a poison bonus.
        bool bleeding = target.Bleeds.BurningAt(now);
        int stacks = target.Poisons.Stacks(now);
        bool cursed = target.HasCurses && target.Curses.HasActive(now);
        int cursedChance = cursed ? Get(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) : 0;
        if (!elementalImmune && !(victim[Stat.CannotBeShockedOrIgnitedWhileMoving] != 0 && target.Walk.Moving(now))
            && !(victim[Stat.CannotBeIgnitedWithStrengthHigherThanDex] != 0 && victim[Stat.Strength] > victim[Stat.Dexterity]))
        {
            bool all = ailments.AllDamageCanIgnite || victim[Stat.AllDamageTakenCanIgnite] != 0;
            double fire = MonsterIgnites.FireIgniteAllowed(Get) ? baseHit[DamageType.Fire].Min : 0;
            if (all || MonsterIgnites.ColdIgniteAllowed(Get)) fire += baseHit[DamageType.Cold].Min;
            if (all || MonsterIgnites.LightningIgniteAllowed(Get)) fire += baseHit[DamageType.Lightning].Min;
            if (all || Get(Stat.BasePhysicalDamageCanIgnite) != 0) fire += physical;
            if (all || Get(Stat.BaseChaosDamageCanIgnite) != 0 || Get(Stat.ChaosDamageCanIgniteChillAndShock) != 0)
                fire += baseHit[DamageType.Chaos].Min;
            int IgniteStat(uint n) => n switch
            {
                Stat.BaseChanceToIgnitePct => ActorScale.Saturate((long)ailments.IgniteChance + cursedChance + victim[Stat.ChanceToBeFrozenShockedIgnitedPct]),
                Stat.DotMultiplierPlus => ActorScale.Saturate(multiplier),
                Stat.IgniteDurationPlusPct => PanelStats.Of(Stat.VirtualIgniteDurationPlusPct,
                    key => key == Stat.IgniteDurationPlusPct ? ActorScale.Saturate(
                        (long)ailments.IgniteDurationPlusPct + Skill(key)) : Get(key)),
                Stat.FasterBurnPct when attack => ActorScale.Saturate((long)Get(n) + Get(Stat.FasterBurnFromAttacksPct)),
                Stat.IgniteDamagePlusPct => ActorScale.Saturate((long)increased + Get(Stat.FireDamageOverTimePlusPct)
                    + ailments.IgniteDamageIncreasedPct + Skill(Stat.BurnDamagePlusPct) + Skill(Stat.IgniteDamagePlusPct)),
                Stat.AlwaysIgnite or Stat.ChanceToIgnitePct or Stat.ChanceToFreezeShockIgnitePct => 0, // Already included.
                Stat.CriticalAilmentDotMultiplierPlus => ActorScale.Saturate(30L + Get(n)),
                _ => IgniteIncreases.Contains(n) ? 0 : Get(n),
            };
            double igniteFactor = Math.Max(0, 1 + ailments.IgniteDamageFinalPct / 100d)
                * Math.Max(0, 1 + ((ailments.MonsterIgniteDamageFinalPct ?? 0) + Skill(Stat.MonsterIgniteDamagePlusPctFinal)) / 100d)
                // IncomingAilmentSettings already carries the skill's ignite final.
                * Math.Max(0, 1 + effects[Stat.ActiveSkillIgniteDamagePlusPctFinal] / 100d) * damageMultiplier;
            if (!ailments.NeverIgnite && fire > 0 && CanIgniteMinion(victim)
                && now - target.Ignites.LastApplied >= victim[Stat.IgnitePreventionMsWhenIgnited] / 1000d
                && IgniteFromHit(fire, critical, IgniteStat, igniteFactor, target, random) is { } ignite
                && !RandomRolls.Chance(ActorScale.Saturate((long)AvoidIgnitePct(victim, critical)
                    + MinionShockAvoidance(victim) + MinionSuppressionAvoidance(victim, suppressedRecently)
                    + (MonsterOnLowLife(target) ? victim[Stat.AvoidIgnitePctWhenOnLowLife] : 0)), 100, random))
            {
                double seconds = ignite.RemainingSeconds * durationMultiplier
                    * More(Stat.ActiveSkillIgniteDurationPlusPctFinal);
                if (seconds > 0)
                {
                    bool doubled = RandomRolls.Chance(Get(Stat.IgniteDamagePlus100PctFinalChance), 100, random);
                    double damagePerSecond = ignite.DamagePerSecond * (doubled ? 2 : 1);
                    if (golem is not null) AddGolemIgniteLocked(player, golem, attacker, now, damagePerSecond, seconds);
                    else if (player.Companion is { } companion && ReferenceEquals(companion.Monster, target))
                        AddCompanionIgniteLocked(player, companion.EntityId, target, attacker, now, damagePerSecond, seconds);
                }
            }
        }
        if (igniteOnly || golem is null) return;

        int bleedChance = Math.Max(skill?.AlwaysBleedsOnHit == true || Get(Stat.GlobalBleedOnHit) != 0 ? 100 : 0,
            attack ? Get(Stat.BleedOnHitWithAttacksPct) : 0);
        if (attack)
        {
            if (cursed && Get(Stat.AttacksCauseBleedingVsCursedEnemies) != 0) bleedChance = Math.Max(100, bleedChance);
            bleedChance = ActorScale.Saturate((long)bleedChance + victim[Stat.ReceiveBleedingChancePctWhenHitByAttack]
                + (melee ? Get(Stat.BleedOnMeleeAttackChancePct) : 0)
                + (critical ? Get(Stat.BleedOnCritPctWithAttacks) : 0)
                + (cursed ? 25L * Get(Stat.AttacksChanceToBleed25PctVsCursedEnemies) : 0));
        }
        int bleedFinal = Get(Stat.MonsterBleedingDamagePlusPctFinal)
            + (source.Hostile && !hasInnatePenalties ? MonsterModEffects.InnateBleedingDamageFinalPct : 0);
        double bleedSpeed = Math.Max(0, 1 + ((double)Get(Stat.FasterBleedPct) + Get(Stat.DamagingAilmentsDealDamagePlusPctFaster)) / 100);
        double bleedDamage = physical * .70 * bleedSpeed * damageMultiplier
            * Math.Max(0, 1 + (increased + Get(Stat.PhysicalDamageOverTimePlusPct) + Get(Stat.BleedingDamagePlusPct)
                + (stacks > 0 ? Get(Stat.BleedingDamagePlusPctVsPoisonedEnemies) : 0)) / 100)
            * DotFactor(Stat.PhysicalDotMultiplierPlus, Stat.BleedingDotMultiplierPlus, Stat.CriticalBleedingDotMultiplierPlus,
                stacks > 0 ? Get(Stat.BleedingDotMultiplierPlusVsPoisonedEnemies) : 0)
            * Math.Max(0, 1 + bleedFinal / 100.0) * More(Stat.ActiveSkillBleedingDamagePlusPctFinal)
            * More(Stat.PunctureBleedingDamagePlusPctFinal) * More(Stat.VampiricIconBleedingDamagePlusPctFinal);
        double bleedDuration = (double)Get(Stat.BaseBleedDurationPlusPct) + Get(Stat.BleedDurationPlusPct)
            + Get(Stat.BaseAllAilmentDurationPlusPct);
        double bleedBase = Get(Stat.BleedDurationIsSkillDuration) != 0 && skillSeconds > 0 ? skillSeconds : Ailments.BleedDurationSeconds;
        double bleedSeconds = bleedSpeed <= 0 ? 0 : bleedBase
            * Math.Max(0, 1 + bleedDuration / 100) * durationMultiplier / bleedSpeed
            * IncomingDamagingAilments.SelfDuration(name => victim[name], bleed: true);
        if (bleedChance > 0 && bleedDamage > 0 && Get(Stat.CannotCauseBleeding) == 0
            && Get(Stat.DealNoBleedDamageOverTime) == 0
            && !DamageStats.ProhibitedOverTime(DamageType.Physical, Get, attack))
        {
            var settings = new MonsterIgnites.Settings(bleedChance, bleedDamage, bleedDamage,
                bleedDamage, bleedDamage, bleedSeconds) { DoubleDamageChance = Get(Stat.BleedingDamagePlus100PctFinalChance) };
            bool immune = CannotGainBleeding(victim)
                || victim[Stat.CannotBeBledByBleedingEnemies] != 0 && source.Hostile && source.Bleeds.BurningAt(now);
            if (!immune && RandomRolls.Chance(settings.Chance, 100, random)
                && target.Bleeds.TryApply(settings with { Chance = 100 }, critical, now,
                    ActorScale.Saturate(CriticalAilmentAvoidance(victim, critical) + victim[Stat.AvoidBleedPct]
                        + victim[Stat.BaseAvoidBleedPct]), immune, random)
                && LabyrinthTrials.BleedingBuffRow is ushort row)
            {
                target.Bleeds.BuffSource = attacker;
                ShowGolemDotBuffLocked(player, golem, ref target.Bleeds.Buff, ref target.Bleeds.BuffSource, row, attacker,
                    target.Bleeds.Until - now);
            }
        }

        if (MonsterPoisons.Prohibited(Get) || stacks > 0 && Get(Stat.CannotPoisonPoisonedEnemies) != 0
            || Get(Stat.CannotPoisonEnemiesWithXPoisons) is > 0 and var limit && stacks >= limit
            || victim[Stat.CannotBePoisonedIfXPoisonsOnYou] is > 0 and var cap && stacks >= cap) return;
        var limits = MonsterPoisons.SourceLimits.Read(Get);
        double chaos = limits.ChaosBlocked ? 0 : baseHit[DamageType.Chaos].Min;
        // Boss attacks may carry both the decoded skill chance and its original stats.
        long PoisonChance(Func<uint, int> read) => (long)read(Stat.BaseChanceToPoisonOnHitPct)
            + (attack ? read(Stat.ChanceToPoisonOnHitWithAttacksPct) : spellHit ? read(Stat.SpellsChanceToPoisonOnHitPct) : 0);
        long chance = PoisonChance(key => effects[key]) + Math.Max(skill?.PoisonChance ?? 0, PoisonChance(Skill))
            + (chaos > 0 ? Get(Stat.ChaosDamageChanceToPoisonPct) : 0)
            + (bleeding ? Get(Stat.ApplyPoisonOnHitVsBleedingEnemiesPct) : 0)
            + (cursed ? Get(Stat.ChanceToPoisonPctVsCursedEnemies) : 0) + cursedChance;
        if (Get(Stat.GlobalPoisonOnHit) != 0 || attack && Get(Stat.BaseAttacksPoison) != 0
            || chaos > 0 && Get(Stat.ChaosDamagePoisons) != 0 || cursed && Get(Stat.PoisonCursedEnemiesOnHit) != 0)
            chance = Math.Max(100, chance);
        chance += victim[Stat.ChanceToBePoisonedPct];
        if (spellHit) chance += victim[Stat.SpellHitsAgainstYouInflictPoisonPct];
        int poisonChance = ActorScale.Saturate(chance);
        if (poisonChance <= 0) return;
        double poisonBase = (limits.Allows(DamageType.Physical) ? physical : 0) + chaos;
        if (!elementalImmune && !limits.OnlyChaos)
        {
            bool all = Get(Stat.AllDamageCanPoison) != 0;
            if (all || Get(Stat.BaseFireDamageCanPoison) != 0) poisonBase += baseHit[DamageType.Fire].Min;
            if (all || Get(Stat.BaseColdDamageCanPoison) != 0) poisonBase += baseHit[DamageType.Cold].Min;
            if (all || Get(Stat.BaseLightningDamageCanPoison) != 0) poisonBase += baseHit[DamageType.Lightning].Min;
        }
        int poisonFinal = Get(Stat.MonsterPoisonDamagePlusPctFinal)
            + (source.Hostile && !hasInnatePenalties ? MonsterModEffects.InnatePoisonDamageFinalPct : 0);
        double poisonSpeed = MonsterPoisons.Faster(Get);
        if (poisonSpeed <= 0) return;
        double poisonDamage = poisonBase * .30 * poisonSpeed * damageMultiplier
            * Math.Max(0, 1 + (increased + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.BasePoisonDamagePlusPct)
                + (bleeding ? Get(Stat.PoisonDamagePlusPctVsBleedingEnemies) : 0)
                + (stacks == 0 ? Get(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) : 0)
                + (Get(Stat.Dexterity) >= 300 ? Get(Stat.PoisonDamagePlusPctWithOver300Dexterity) : 0)) / 100)
            * DotFactor(Stat.ChaosDotMultiplierPlus, Stat.PoisonDotMultiplierPlus, Stat.CriticalPoisonDotMultiplierPlus,
                bleeding && Get(Stat.KeystoneAilmentCrit) == 0 ? Get(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) : 0)
            * Math.Max(0, 1 + poisonFinal / 100.0) * More(Stat.ActiveSkillPoisonDamagePlusPctFinal)
            * (critical ? More(Stat.PoisonFromCriticalStrikesDamagePlusPctFinal) : 1);
        double poisonBaseSeconds = skill?.PoisonSeconds is > 0 and var specified ? specified
            : Get(Stat.PoisonDurationIsSkillDuration) != 0 && skillSeconds > 0 ? skillSeconds : Ailments.PoisonDurationSeconds;
        double poisonSeconds = MonsterPoisons.BaseSeconds(Get) * (poisonBaseSeconds / Ailments.PoisonDurationSeconds)
            * durationMultiplier / poisonSpeed
            * Math.Max(0, 1 + Get(Stat.ActiveSkillPoisonDurationPlusPctFinal) / 100d)
            * MonsterPoisons.SelfDuration(name => victim[name]);
        if (poisonDamage > 0)
        {
            var settings = new MonsterPoisons.Settings(poisonChance, poisonDamage, poisonDamage,
                poisonDamage, poisonDamage, poisonSeconds);
            bool immune = CannotBePoisoned(victim)
                || victim[Stat.CannotBePoisonedWhileBleeding] != 0 && target.Bleeds.BurningAt(now)
                || victim[Stat.Of("base_cannot_be_poisoned")] != 0;
            if (target.Poisons.TryApply(settings, critical, now,
                    AvoidPoisonPct(victim, critical), immune, random))
            {
                target.Poisons.BuffSource = attacker;
                ShowGolemDotBuffLocked(player, golem, ref target.Poisons.Buff, ref target.Poisons.BuffSource, PoisonBuffRow, attacker,
                    target.Poisons.Until - now);
            }
        }
    }
}
