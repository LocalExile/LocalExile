using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int SpectreDischarge = 762;

    static int RemovableSpectreCharge(GolemState.Golem spectre, ChargeType type, double now)
    {
        if (spectre.ChargesFollowOwner || spectre.CombatCharges is not { } charges || charges.ExpiresAt(type) <= now) return 0;
        int held = charges.Held(type);
        return Math.Max(0, held - Charges.LimitsOf(type, key => spectre.Monster.Effects[key], held).Minimum);
    }

    static void ReleaseSpectreDischargeLocked(Player player, GolemState.Golem spectre, double now)
    {
        ExpireMinionChargesLocked(player, spectre, now);
        RefreshGolemLocked(player, spectre, spectre.Player, now);
        if (spectre.Abilities.FirstOrDefault(a => a.Effect == SpectreDischarge) is not { } cast
            || spectre.CombatCharges is not { } charges || !Charges.Types.Any(type => RemovableSpectreCharge(spectre, type, now) > 0)) return;
        int powerLost = 0, enduranceLost = 0;
        foreach (var type in Charges.Types)
        {
            int count = RemovableSpectreCharge(spectre, type, now);
            if (count == 0) continue;
            var limits = Charges.LimitsOf(type, key => spectre.Monster.Effects[key], charges.Held(type),
                MinionChargeMaximum(spectre, spectre.Player, spectre.Monster.Effects.Stats, type));
            var (before, after) = charges.Lose(type, count, limits);
            PublishMinionChargeLocked(player, spectre, type, after, charges.ExpiresAt(type), now);
            if (type == ChargeType.Power) powerLost = before - after;
            if (type == ChargeType.Endurance) enduranceLost = before - after;
        }
        // Resolve new charges only after all the charges consumed by this discharge are gone.
        MinionChargeLossLocked(player, spectre, ChargeType.Endurance, enduranceLost, now);
        MinionChargeLossLocked(player, spectre, ChargeType.Power, powerLost, now);
        var at = spectre.Monster.Walk.Position(now);
        foreach (var (id, target) in player.Area.MonstersNear(at, cast.Radius + 8).ToArray())
            if (Dist(target.Walk.Position(now), at) <= cast.Radius + LivingCollision.Size(target))
                ResolveGolemHitLocked(player, spectre, cast, id, target, now, 1, false, false, out _, committedCast: true);
    }

    static ChargeType? SpectreChargeRoar(GolemState.Golem minion, int effect) =>
        minion.Definition.Kind != "Spectre" ? null : effect switch
        {
            273 => ChargeType.Endurance,
            1598 or 1602 => ChargeType.Frenzy,
            1607 => ChargeType.Power,
            _ => null
        };

    static void ReleaseSpectreChargeRoarLocked(Player player, GolemState.Golem source, (int X, int Y) at, ChargeType type,
        GolemState.Ability ability, double now)
    {
        int amount = type switch
        {
            ChargeType.Endurance => GolemStat(ability.Stats, Stat.EnduringCryGrantsXAdditionalEnduranceCharges),
            ChargeType.Frenzy => Math.Max(1, GolemStat(ability.Stats, Stat.NumberOfFrenzyChargesToGain)),
            _ => 1,
        };
        if (amount <= 0) return;
        bool sharesWithMinions = type != ChargeType.Endurance || source.Monster.Variety?.Row is not (10283 or 10284);
        GrantMinionChargeLocked(player, source, type, amount, now);
        GrantNearbyChargesLocked(player, at, now, ability.Radius, new(type, amount, ability.Id),
            includeOwner: true, exceptFighter: source.Id, includeMinions: sharesWithMinions);
    }

    public static void GrantNearbyChargesLocked(Player player, (int X, int Y) at, double now, double radius,
        ChargeEvent.Grant grant, bool includeOwner, uint exceptFighter = 0, bool includeMinions = true)
    {
        void Grant(Player recipient, (int X, int Y) playerAt, double recipientTime)
        {
            if ((includeOwner || !ReferenceEquals(player, recipient)) && recipient.PlayerLife > 0 && Dist(at, playerAt) <= radius)
                ChargesOf(recipient).Enqueue(grant);
            if (!includeMinions) return;
            foreach (var fighter in UtilityFighters(recipient))
                if (fighter.Id != exceptFighter && GolemCurrent(recipient, fighter)
                    && Dist(at, fighter.Monster.Walk.Position(recipientTime)) <= radius)
                    GrantMinionChargeLocked(recipient, fighter, grant.Type, grant.Count, recipientTime);
            if (recipient.Beasts.Active is { } beast && beast.Id != exceptFighter
                && Dist(at, beast.Monster.Walk.Position(recipientTime)) <= radius)
                GrantBeastChargeLocked(recipient, beast, grant.Type, grant.Count, recipientTime);
        }

        Grant(player, player.Walk.Position(now), now);
        foreach (var recipient in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (!recipient.Closed && !recipient.LeavingArea
                && !ReferenceEquals(player, recipient) && ReferenceEquals(player.Instance, recipient.Instance))
                Grant(recipient, recipient.Walk.Position(AreaTime(recipient)), AreaTime(recipient));
    }

    // The native on-hit/on-kill modifier rows describe allies within four metres.
    const int NearbyChargeRadius = 40;
    const int MinionPowerChargeCritIncrease = 50;

    static bool HasLivingFighter(Dictionary<uint, GolemState.Golem> fighters)
    {
        foreach (var fighter in fighters.Values)
            if (!fighter.Monster.Dead && fighter.Monster.Life > 0) return true;
        return false;
    }

    static bool HasNearbyChargeRecipients(Player player) =>
        HasLivingFighter(player.Golems.All) || HasLivingFighter(player.Summons.Fighters)
        || HasLivingFighter(player.Reservations.Fighters) || HasSourceValidBeastMinion(player)
        || player.Instance?.PlayersExcept(player.Id) is { Length: > 0 };

    static void PlayerGrantsNearbyChargesLocked(Player player, bool kill, double now)
    {
        var stats = CurrentFrameStatSources(player);
        if (stats is null)
        {
            if (!HasNearbyChargeRecipients(player)) return;
            stats = CharacterStatSources(player).Stats;
        }
        uint first = kill ? Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct : Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnHitPct;
        uint second = kill ? Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnKillPct : Stat.ChanceToGrantEnduranceChargeToNearbyAlliesOnHitPct;
        int firstChance = GolemStat(stats, first);
        int secondChance = GolemStat(stats, second);
        if (firstChance <= 0 && secondChance <= 0) return;
        void TryGrant(int chance, ChargeType type)
        {
            if (GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player)))
                GrantNearbyChargesLocked(player, player.Walk.Position(now), now, NearbyChargeRadius,
                    new(type, 1, "nearby allies"), includeOwner: false);
        }
        TryGrant(firstChance, kill ? ChargeType.Power : ChargeType.Frenzy);
        TryGrant(secondChance, kill ? ChargeType.Frenzy : ChargeType.Endurance);
    }

    static void MinionGrantsNearbyChargesOnHitLocked(Player player, GolemState.Golem fighter,
        (int X, int Y) at, double now, Random random)
    {
        AllyGrantsNearbyChargesLocked(player, fighter.Id, fighter.Monster.Effects, at, now, random, kill: false);
    }

    static void MinionGrantsNearbyChargesOnKillLocked(Player player, GolemState.Golem fighter, double now)
    {
        var body = fighter.Monster;
        AllyGrantsNearbyChargesLocked(player, fighter.Id, body.Effects, body.Walk.Position(now), now, AreaRng(player), kill: true);
    }

    static void AllyGrantsNearbyChargesLocked(Player player, uint id, MonsterModEffects effects,
        (int X, int Y) at, double now, Random random, bool kill, bool mercenary = false)
    {
        void Grant(uint key, ChargeType type)
        {
            if (!GameServer.Core.World.RandomRolls.Chance(effects[key], 100, random)) return;
            string reason = mercenary ? (kill ? "mercenary kill" : "mercenary hit") : (kill ? "minion kill" : "minion hit");
            GrantNearbyChargesLocked(player, at, now, NearbyChargeRadius, new(type, 1, reason),
                includeOwner: true, exceptFighter: id);
        }

        if (kill)
        {
            Grant(Stat.ChanceToGrantPowerChargeToNearbyAlliesOnKillPct, ChargeType.Power);
            Grant(Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnKillPct, ChargeType.Frenzy);
        }
        else
        {
            Grant(Stat.ChanceToGrantFrenzyChargeToNearbyAlliesOnHitPct, ChargeType.Frenzy);
            Grant(Stat.ChanceToGrantEnduranceChargeToNearbyAlliesOnHitPct, ChargeType.Endurance);
        }
    }

    static void GrantMinionChargeLocked(Player owner, GolemState.Golem fighter, ChargeType type, int amount, double now,
        bool toMaximum = false, bool shared = false)
    {
        if (amount <= 0 || fighter.Monster is null || fighter.Monster.Dead || fighter.Monster.Life == 0
            || PlayerStat(owner, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0) return;
        ExpireMinionChargesLocked(owner, fighter, now);
        var monster = fighter.Monster;
        int Get(uint key) => monster.Effects[key];
        if (ActorCannotGainCharge(type, Get)) return;
        var charges = fighter.CombatCharges ??= new();
        int maximum = PlayerStat(owner, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
            ? ChargeMaxima.Of(type, key => PlayerStat(owner, key)) : ChargeMaxima.Of(type, Get);
        var limits = Charges.LimitsOf(type, Get, charges.Held(type), maximum);
        if (limits.Maximum <= 0) return;
        if (!toMaximum && Get(ChargeGains.ToMaximumStat(type)) is > 0 and var chance)
            toMaximum = ChargeGains.Rolls(chance, AreaRng(owner));
        // Duration per Frenzy Charge uses the count left by this gain, including a roll to maximum.
        if (type == ChargeType.Frenzy && Get(Stat.FrenzyChargeDurationPlusPctPerFrenzyCharge) != 0)
        {
            int after = toMaximum ? limits.Maximum
                : (int)Math.Min(limits.Maximum, (long)charges.Effective(type, limits) + amount);
            limits = Charges.LimitsOf(type, Get, after, limits.Maximum);
        }
        if (limits.DurationMs <= 0) return;
        var (before, count) = charges.Gain(type, Math.Min(amount, limits.Maximum), now, limits, toMaximum);
        // A successful gain refreshes the recent window even at cap. Inherited counts
        // and minimum charges do not enter this path.
        if (type is ChargeType.Power or ChargeType.Frenzy && Get(Charges.ConversionFlag(type)) == 0
            && WatchesItemEvent(fighter, type == ChargeType.Power ? GearCondition.PowerGain : GearCondition.FrenzyGain))
            MinionItemEvents.GetOrCreateValue(fighter).Record(type == ChargeType.Power
                ? StatConditions.GainedPowerCharge : StatConditions.GainedFrenzyCharge, now);
        if (!shared)
            ShareNearbyActorCharge(owner.Area, monster.Walk.Position(now), type, Math.Max(1, count - before), now);
        int gained = count;
        bool reached = before < limits.Maximum && count == limits.Maximum;
        if (reached && (type == ChargeType.Power && Get(Stat.LoseAllPowerChargesOnReachingMaximumPowerCharges) != 0
            || type == ChargeType.Endurance && Get(Stat.LoseAllEnduranceChargesWhenReachingMaximum) != 0))
            (_, count) = charges.Lose(type, int.MaxValue, limits);
        PublishMinionChargeLocked(owner, fighter, type, count, charges.ExpiresAt(type), now);
        MinionChargeLossLocked(owner, fighter, type, gained - count, now);
        if (!reached || type != ChargeType.Power) return;
        if (Get(Stat.ShockedFor4SecondsOnReachingMaximumPowerCharges) != 0)
            monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now, static _ => 0, Get);
        if (Get(Stat.GainFrenzyChargeOnReachingMaximumPowerCharges) != 0)
            GrantMinionChargeLocked(owner, fighter, ChargeType.Frenzy, 1, now);
    }

    static void SyncInheritedMinionChargesLocked(Player player, GolemState.Golem fighter,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        bool follows = player.PlayerLife > 0 && GolemStat(stats, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0;
        if (!follows && !fighter.ChargesFollowOwner) return;
        fighter.ChargesFollowOwner = follows;
        var local = fighter.CombatCharges ??= new();
        var source = player.PlayerChargeState;
        int Get(uint key) => GolemStat(stats, key);
        foreach (var type in Charges.Types)
        {
            int count = 0;
            double until = double.NegativeInfinity;
            if (follows)
            {
                var limits = ChargeMaxima.LimitsOf(type, Get);
                double end = source.ExpiresAt(type);
                int gained = end > now ? Math.Min(source.Held(type), limits.Maximum) : 0;
                count = Math.Max(gained, limits.Minimum);
                if (count > 0) until = count > limits.Minimum ? end : double.PositiveInfinity;
            }
            if (local.Held(type) == count && local.ExpiresAt(type) == until) continue;
            if (count == 0) local.Set(type, 0, now, default);
            else local.Restore([new(type, count, (until - now) * local.ExpiryRate)], now);
            PublishMinionChargeLocked(player, fighter, type, count, until, now);
        }
        if (!follows) fighter.CombatCharges = null;
    }

    static void MinionChargeLossLocked(Player player, GolemState.Golem fighter, ChargeType type, int count, double now)
    {
        if (count <= 0 || fighter.ChargesFollowOwner || fighter.Monster.Dead || fighter.Monster.Life == 0) return;
        if (type == ChargeType.Power && fighter.Monster.Effects[Stat.GainPowerChargePerSecondIfHaveNotLostPowerChargeRecently] != 0)
            MinionChargeClocks.GetOrCreateValue(fighter).PowerLostAt = now;
        foreach (var trigger in ChargeTriggers.OnLoss(type, count, key => fighter.Monster.Effects[key]))
        {
            if (trigger.Life > 0) RecoverMinionLifeLocked(player, fighter, trigger.Life);
            if (trigger.Gain is { } gain)
                GrantMinionChargeLocked(player, fighter, gain.Type, gain.Count, now, gain.ToMaximum);
        }
    }

    static bool ExpireMinionChargesLocked(Player owner, GolemState.Golem fighter, double now)
    {
        if (fighter.CombatCharges is not { } charges) return false;
        bool Due(ChargeType type) => charges.Held(type) > 0 && now >= charges.ExpiresAt(type);
        if (!Due(ChargeType.Endurance) && !Due(ChargeType.Frenzy) && !Due(ChargeType.Power)) return false;
        int Lost(ChargeType type)
        {
            if (!Due(type) || fighter.ChargesFollowOwner) return 0;
            int held = charges.Held(type);
            var limits = Charges.LimitsOf(type, key => fighter.Monster.Effects[key], held,
                MinionChargeMaximum(fighter, fighter.Player, fighter.Monster.Effects.Stats, type));
            return charges.Effective(type, limits) - limits.Minimum;
        }
        int endurance = Lost(ChargeType.Endurance), power = Lost(ChargeType.Power);
        bool anyExpired = false;
        foreach (var expired in charges.Expire(now))
        {
            anyExpired = true;
            PublishMinionChargeLocked(owner, fighter, expired, 0, 0, now);
        }
        MinionChargeLossLocked(owner, fighter, ChargeType.Endurance, endurance, now);
        MinionChargeLossLocked(owner, fighter, ChargeType.Power, power, now);
        if (charges.Held(ChargeType.Endurance) == 0 && charges.Held(ChargeType.Frenzy) == 0 && charges.Held(ChargeType.Power) == 0)
            fighter.CombatCharges = null;
        return anyExpired;
    }

    static void PublishMinionChargeLocked(Player player, GolemState.Golem fighter, ChargeType type,
        int count, double until, double now)
    {
        var shown = fighter.CombatCharges!.Presented;
        if (shown[(int)type].Buff is ushort old and not 0)
            QueueGolemDotPacket(player, fighter, InstanceEntities.RemoveBuff(fighter.Id, old));
        if (count == 0)
        {
            shown[(int)type] = default;
            return;
        }
        ushort buff = player.NextBuff++;
        shown[(int)type] = new(count, until, buff);
        QueueGolemDotPacket(player, fighter, InstanceEntities.AddBuff(fighter.Id, buff, ChargeBuffs.Row(type), fighter.Id,
            u68: double.IsPositiveInfinity(until) ? 0 : Buff.Seconds(Math.Max(0, until - now)),
            stacks: (ushort)Math.Clamp(count, 0, ushort.MaxValue)));
    }
}
