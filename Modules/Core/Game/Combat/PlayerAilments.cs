using System.Net.Sockets;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Lethe Shade: "100% more Duration of Ailments on you" (a multiplicative doubling). Reflected ailments are
    /// excluded by the callers, which skip the factor for a reflection (poewiki /wiki/Lethe_Shade).</summary>
    public static double LetheShadeAilmentDuration(Func<uint, int> get) =>
        get(Stat.KeystoneLetheShade) != 0 ? 2 : 1;

    static int IncomingChance(Func<uint, int> get, uint always, uint basis, uint chance) =>
        get(Stat.AlwaysCauseElementalStatusAilment) != 0 || get(always) != 0 ? 100
            : ActorScale.Saturate((long)get(basis) + get(chance) + get(Stat.ChanceToFreezeShockIgnitePct));

    public static PlayerElementalAilments.HitSettings IncomingAilmentSettings(Func<uint, int> get) => new(
        IncomingChance(get, Stat.AlwaysIgnite, Stat.BaseChanceToIgnitePct, Stat.ChanceToIgnitePct),
        IncomingChance(get, Stat.AlwaysFreeze, Stat.BaseChanceToFreezePct, Stat.ChanceToFreezePct),
        get(Stat.AlwaysCauseElementalStatusAilment) != 0 || get(Stat.AlwaysShock) != 0 ? 100
            : ActorScale.Saturate((long)get(Stat.BaseChanceToShockPct) + get(Stat.ChanceToShockPct)
                + get(Stat.ChanceToFreezeShockIgnitePct) + get(Stat.BaseChanceToShockPctFromSkill)),
        get(Stat.ActiveSkillChillEffectPlusPctFinal), get(Stat.ActiveSkillShockDurationPlusPctFinal),
        get(Stat.ActiveSkillIgniteDamagePlusPctFinal))
    {
        NeverIgnite = MonsterElementalAilments.CannotInflict("ignite", get),
        NeverChill = MonsterElementalAilments.CannotInflict("chill", get),
        NeverFreeze = MonsterElementalAilments.CannotInflict("freeze", get),
        NeverShock = MonsterElementalAilments.CannotInflict("shock", get),
        MinimumChill = Math.Max(get(Stat.ChillMinimumSlowPct), get(Stat.ChillMinimumSlowPctFromSkill)),
        MinimumShock = get(Stat.ShockMinimumDamageTakenIncreasePct),
        AllDamageCanChill = get(Stat.AllDamageCanChill) != 0,
        PhysicalDamageCanChill = get(Stat.PhysicalDamageCanChill) != 0,
        AllDamageCanIgnite = get(Stat.AllDamageCanIgnite) != 0 || get(Stat.AllDamageCanIgniteFreezeShock) != 0,
        AllDamageCanFreeze = get(Stat.AllDamageCanFreeze) != 0 || get(Stat.AllDamageCanIgniteFreezeShock) != 0,
        AllDamageCanShock = get(Stat.AllDamageCanShock) != 0 || get(Stat.AllDamageCanIgniteFreezeShock) != 0,
        // Scorch and Brittle (AlternateAilmentsOnPlayerLocked) read the boss skills' chance_to_scorch_% and the like.
        SourceStats = get,
    };

    public static void ApplyPlayerAilmentsLocked(Player player, DamagePacket baseHit, DamagePacket taken,
        bool critical, bool blocked, double now, IReadOnlyDictionary<uint, int> stats, uint? source = null)
    {
        // Without a source this is a world spell's hit (a shrine's, a strongbox's, an encounter's).
        if (source is null && !blocked && player.PlayerLife > 0 && !player.Immune && !InGracePeriod(player)
            && AilmentBearerLocked(player, player.Id, player.Walk.Position(now)) is { } bearer)
            RedirectHitAilmentsLocked(player, bearer, null, null, null, baseHit, baseHit, critical);
        else
            ApplyPlayerAilmentsLocked(player, baseHit, taken, critical, blocked, now, stats, default, source);
    }

    internal static bool BlockedByCursedEnemyAilmentImmunity(SpawnedMonster attacker,
        IReadOnlyDictionary<uint, int> playerStats, double now) =>
        playerStats.GetValueOrDefault(Stat.CannotReceiveElementalAilmentsFromCursedEnemies) != 0
        && attacker.HasCurses && attacker.Curses.HasActive(now);

    // The regular ailment panel rows already contain generic avoidance. Transfer only the shock-specific
    // part to the other ailments. Alternate ailments read the generic row directly.
    static void ApplyElementalAilmentAvoidanceTransfers(Player player, StatMap stats, double now)
    {
        int stormshroud = stats.GetValueOrDefault(Stat.HasAvoidShockAsAvoidAllElementalAilments) == 0 ? 0
            : Math.Max(0, stats.GetValueOrDefault(Stat.AvoidShockPct) - stats.GetValueOrDefault(Stat.AvoidAllElementalStatusPct));
        int pct = stats.GetValueOrDefault(Stat.SpellSuppressionChanceModifiersApplyToAvoidAllElementalAilmentsAtPctValue);
        long vision = 0;
        if (pct > 0)
        {
            long suppression = CharacterStats.UncappedSuppressionChance(player.Pools,
                CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats), player.Walk.Moving(now),
                now - player.LastEnemyHitAt <= RecentlySeconds, player.PlayerLife > 0 && player.EnergyShield.Full);
            vision = Math.Clamp(suppression, 0, int.MaxValue) * pct / 100;
        }
        long all = vision + stormshroud;
        long shield = WeaponProfileFor(player, activeSet: true).Shield
            ? stats.GetValueOrDefault(Stat.AvoidAilmentsPctWhileHoldingShield) : 0;
        if (all == 0 && shield == 0) return;
        AddTo(stats, Stat.AvoidAllElementalStatusPct, all + shield);
        AddTo(stats, Stat.AvoidIgnitePct, all + shield);
        AddTo(stats, Stat.AvoidChillPct, all + shield);
        AddTo(stats, Stat.AvoidFreezePct, all + shield);
        AddTo(stats, Stat.AvoidShockPct, vision + shield);
    }

    // The shield transfer alone, for ailment rolls that read the raw stat sources (no hit path ran). Returns a copy:
    // the sources dictionary is cached.
    static IReadOnlyDictionary<uint, int> WithShieldAilmentAvoidanceLocked(Player player, IReadOnlyDictionary<uint, int> sources)
    {
        int shield = sources.GetValueOrDefault(Stat.AvoidAilmentsPctWhileHoldingShield);
        if (shield == 0 || !WeaponProfileFor(player, activeSet: true).Shield) return sources;
        var stats = new Dictionary<uint, int>(sources);
        foreach (uint key in new[] { Stat.AvoidAllElementalStatusPct, Stat.AvoidIgnitePct, Stat.AvoidChillPct,
            Stat.AvoidFreezePct, Stat.AvoidShockPct })
            stats[key] = stats.GetValueOrDefault(key) + shield;
        return stats;
    }

    public static void ApplyPlayerAilmentsLocked(Player player, DamagePacket baseHit, DamagePacket taken,
        bool critical, bool blocked, double now, IReadOnlyDictionary<uint, int> stats,
        PlayerElementalAilments.HitSettings settings, uint? source = null) =>
        ApplyPlayerAilmentsLocked(player, baseHit, taken, critical, blocked, now, stats, settings, source, redirected: false);

    // Redirected: taken for an ally (RedirectHitAilmentsLocked), so it is not passed on to a minion again.
    static void ApplyPlayerAilmentsLocked(Player player, DamagePacket baseHit, DamagePacket taken,
        bool critical, bool blocked, double now, IReadOnlyDictionary<uint, int> stats,
        PlayerElementalAilments.HitSettings settings, uint? source, bool redirected)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int vsCurse = settings.SourceStat(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);
        int freezeDuration = settings.SourceStat(Stat.FreezeDurationAgainstCursedEnemiesPlusPct);
        int shockEffect = settings.SourceStat(Stat.ShockEffectAgainstCursedEnemiesPlusPct);
        bool cursed = (vsCurse != 0 || freezeDuration != 0 || shockEffect != 0)
            && PlayerIsCursed(player, stats, now, Get(Stat.CursedByVulnerability) != 0);
        long extraChance = (long)Get(Stat.ChanceToBeFrozenShockedIgnitedPct) + (cursed ? vsCurse : 0);
        int shieldPct = Get(Stat.ChillAndFreezeDurationBasedOnPctEnergyShield);
        if (shieldPct > 0)
            settings = settings with
            {
                ColdThreshold = Math.Max(1, player.EnergyShield.Maximum * (double)shieldPct / 100),
                ColdThresholdMaxEs = player.EnergyShield.Maximum,
                ColdThresholdEsPct = shieldPct,
            };
        settings = settings with
        {
            IgniteChance = ActorScale.Saturate((long)settings.IgniteChance + extraChance + Get(Stat.ChanceToBeIgnitedPct)),
            FreezeChance = ActorScale.Saturate((long)settings.FreezeChance + extraChance + Get(Stat.ChanceToBeFrozenPct)),
            ShockChance = ActorScale.Saturate((long)settings.ShockChance + extraChance + Get(Stat.ChanceToBeShockedPct)),
            FreezeDurationPlusPct = ActorScale.Saturate((long)settings.FreezeDurationPlusPct + (cursed ? freezeDuration : 0)),
            ShockEffectPlusPct = ActorScale.Saturate((long)settings.ShockEffectPlusPct + (cursed ? shockEffect : 0)),
            AllDamageCanIgnite = settings.AllDamageCanIgnite || Get(Stat.AllDamageTakenCanIgnite) != 0,
        };
        // Changing Seasons lets any hit chill (all_damage_taken_can_chill), so a physical one is not skipped, and so does
        // physical damage taken as an element (PlayerDamageTaken.Shift).
        if (blocked || player.Immune || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player)
            || (source is uint monsterId && player.Area.Monsters.TryGetValue(monsterId, out var attacker)
                && (BlockedByCursedEnemyAilmentImmunity(attacker, stats, now) || IsMonsterExtinguished(attacker, now)
                    || MonsterSuppressedByLinkBeamLocked(player, attacker, stats, now)))
            || !baseHit.Components.Concat(taken.Components).Any(c => DamageTypes.IsElemental(c.Type))
                && !settings.CanAilNonElementalHit(critical) && Get(Stat.AllDamageTakenCanChill) == 0) return;
        // Ailment damage is a separate ordinary roll from the pre-hit range. Hit luck and the hit's critical
        // multiplier cannot alter its distribution; non-damaging ailments still use the actual mitigated hit.
        bool blocksIgniteFromSource = Get(Stat.CannotBeIgnitedByIgnitedEnemies) != 0
            && source is uint igniteSource && player.Area.Monsters.TryGetValue(igniteSource, out var ignitedEnemy)
            && ignitedEnemy.Ignites.IgnitedAt(now);
        if (blocksIgniteFromSource) settings = settings with { NeverIgnite = true };
        var ailmentBase = DamagePacket.Empty;
        if (!settings.NeverIgnite && (critical || settings.IgniteChance > 0))
        {
            // Roll only eligible components so unrelated damage does not consume random draws.
            ailmentBase = baseHit.Select((type, range) =>
            {
                if (range.IsZero || !settings.CanIgniteWith(type)) return default;
                int roll = range.Roll(player.IncomingHitRandom);
                return new(roll, roll);
            });
        }
        double durationFactor = LetheShadeAilmentDuration(Get);
        var defences = PlayerElementalDefencesAt(player, now, Get);
        int reflectChance = Get(Stat.ReflectNonDamagingAilmentsPctChance);
        long chillBefore = reflectChance > 0 ? player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Chill) : 0;
        long freezeBefore = reflectChance > 0 ? player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Freeze) : 0;
        long shockBefore = reflectChance > 0 ? player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock) : 0;
        int redirectChance = Get(Stat.ChancePctElementalAilmentsRedirectedToNearbyMinion);
        Func<double, double, bool>? redirectIgnite = !redirected && redirectChance > 0 && source is uint attackerId
            ? (damagePerSecond, seconds) => TryRedirectIgniteToMinionLocked(player, attackerId, now, redirectChance,
                damagePerSecond, seconds)
            : null;
        bool marked = source is not null && Get(Stat.AlchemistsMarkIgniterCreatesBurningGroundPctIgniteDamage) > 0;
        long igniteBefore = marked ? player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Ignite) : 0;
        ApplyPlayerAilmentsLocked(player, now, ailments =>
            ailments.Apply(ailmentBase, taken, critical, player.Pools.LifeBasedHitThreshold, now, defences, player.IncomingHitRandom, settings, source,
                durationFactor, canInflict: null, redirectIgnite: redirectIgnite), stats);
        if (marked && source is uint igniter && player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Ignite) > igniteBefore)
            MercenaryAlchemistGroundOnAilmentLocked(player, igniter, DamageType.Fire, now, stats);
        if (reflectChance > 0 && source is uint reflectSourceId
            && player.Area.Monsters.TryGetValue(reflectSourceId, out var reflectTarget)
            && reflectTarget is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false })
        {
            var rng = player.IncomingHitRandom;
            if (player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Chill) > chillBefore
                && RandomRolls.Chance(reflectChance, 100, rng))
            {
                int mag = (int)Math.Round(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now));
                InflictedLocked(player, reflectTarget, reflectTarget.Ailments.WithoutDamage(
                    MonsterElementalAilments.Kind.Chill, 2, now, Get, k => reflectTarget.Effects[k], stated: Math.Max(5, mag)));
            }
            if (player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Freeze) > freezeBefore
                && RandomRolls.Chance(reflectChance, 100, rng))
            {
                InflictedLocked(player, reflectTarget, reflectTarget.Ailments.Freeze(
                    1, now, Get, k => reflectTarget.Effects[k]));
            }
            if (player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock) > shockBefore
                && RandomRolls.Chance(reflectChance, 100, rng))
            {
                int mag = (int)Math.Round(player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, now));
                if (reflectTarget.Ailments.WithoutDamage(
                    MonsterElementalAilments.Kind.Shock, 2, now, Get, k => reflectTarget.Effects[k], stated: Math.Max(5, mag)) is { } reflectedShock)
                {
                    InflictedLocked(player, reflectTarget, reflectedShock);
                    player.ProjectileRuntime?.GalvanicOnShock(reflectTarget, now);
                }
            }
        }
    }

    /// <summary>Apply one source's ailments under the combat lock. Hit, ground and reflected sources retain their
    /// own admission, magnitude and duration rules; accepted changes share flask events, recent freeze and movement.</summary>
    public static void ApplyPlayerAilmentsLocked(Player player, double now, Action<PlayerElementalAilments> apply) =>
        ApplyPlayerAilmentsLocked(player, now, apply, null);

    static void ApplyPlayerAilmentsLocked(Player player, double now, Action<PlayerElementalAilments> apply,
        IReadOnlyDictionary<uint, int>? sources, bool reflect = true)
    {
        if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0) return;
        var previousAilments = player.ElementalAilments.Snapshot(now);
        double previousFreeze = player.ElementalAilments.FreezeStatusUntil(now);
        double previousAction = player.ElementalAilments.ActionFactor(now);
        long previousIgnite = player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Ignite);
        long previousShock = player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock);
        sources ??= PlayerStatValues(player);
        bool capDamaging = sources.GetValueOrDefault(Stat.CannotHaveMoreThan1DamagingAilment) != 0;
        bool capNonDamaging = sources.GetValueOrDefault(Stat.CannotHaveMoreThan1NonDamagingAilment) != 0;
        if (capDamaging || capNonDamaging)
            ApplyCappedPlayerAilments(player, now, capDamaging, capNonDamaging, apply);
        else
            apply(player.ElementalAilments);
        if (player.ElementalAilments.FreezeStatusUntil(now) > previousFreeze)
            player.RecentEvents.Record(StatConditions.BeenFrozen, now);
        if (player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Ignite) > previousIgnite)
            player.RecentEvents.Record(StatConditions.BeenIgnited, now);
        if (player.ElementalAilments.AddedCount(PlayerElementalAilments.Kind.Shock) > previousShock)
        {
            player.RecentEvents.Record(StatConditions.BeenShocked, now);
            if (reflect) ReflectShockLocked(player, now, key => sources.GetValueOrDefault(key));
        }
        QueueFlaskAilmentChanges(player, previousAilments, player.ElementalAilments.Snapshot(now));
        PlayerAilmentsChangedLocked(player, previousAction, now);
    }

    /// <summary>The shock the player just got, reflected with the magnitude and duration it landed with: to the enemies
    /// around them (reflect_shocks_to_enemies_in_radius, Esh's Visage) and to the monster that applied it
    /// (reflect_shocks, "Shock Reflection"). The enemy's own modifiers apply to it and the player's do not, as for an
    /// ailment a Mirrored monster reflects. Under the Monsters lock.</summary>
    internal static void ReflectShockLocked(Player player, double now, Func<uint, int> get)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || InTown(player)) return;
        int radius = get(Stat.ReflectShocksToEnemiesInRadius);
        bool toAttacker = get(Stat.ReflectShocks) != 0;
        if (radius <= 0 && !toAttacker) return;
        var (magnitude, duration, source) = player.ElementalAilments.LatestShock;
        if (duration <= 0) return;
        HashSet<SpawnedMonster> enemies = radius > 0
            ? [.. BlockAilmentTargets(player, now, radius).Where(enemy => !enemy.WorldHidden)] : [];
        if (toAttacker && source is uint id && player.Area.Monsters.TryGetValue(id, out var attacker)
            && attacker is { Hostile: true, Life: > 0, Dead: false, WorldHidden: false, EntranceGrace: false, Invulnerable: false })
            enemies.Add(attacker);
        foreach (var enemy in enemies)
            if (enemy.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, duration, now, _ => 0,
                key => enemy.Effects[key], stated: (int)Math.Round(magnitude)) is { } shock)
            {
                InflictedLocked(player, enemy, shock);
                player.ProjectileRuntime?.GalvanicOnShock(enemy, now);
            }
    }

    static void ApplyCappedPlayerAilments(Player player, double now, bool capDamaging, bool capNonDamaging,
        Action<PlayerElementalAilments> apply)
    {
        var ailments = player.ElementalAilments;
        var previousGate = ailments.AdmissionGate;
        ailments.AdmissionGate = kind => (previousGate is null || previousGate(kind))
            && (kind == PlayerElementalAilments.Kind.Ignite
                ? !capDamaging || !MasteryMechanics.HasActiveDamagingAilment(player, now)
                : !capNonDamaging || !MasteryMechanics.HasActiveNonDamagingAilment(player, now));
        try { apply(ailments); }
        finally { ailments.AdmissionGate = previousGate; }
    }

    // A new freeze, or one that outlasts the last, cancels the player's action and channel and holds its walk (ShowFreeze
    // stops the client's too); any change of action speed re-times the walk.
    public static void PlayerAilmentsChangedLocked(Player player, double previousAction, double now)
    {
        double frozenUntil = player.ElementalAilments.ActionHeldUntil(now);
        if (player.ElementalAilments.ActionFactor(now) == 0 && (previousAction != 0 || frozenUntil > player.FreezeHeldUntil))
        {
            player.FreezeGeneration++;
            player.FreezeHeldUntil = frozenUntil;
            CancelMeleeRepeats(player, now);
            ClearLeapRecovery(player, now);
            BumpPlayerAction(player);
            SetChannelSkill(player, 0, now);
            // A held channel starts again when the freeze ends, as after a stun.
            if (player.Connection.LockstepClient) player.LockstepSkill.Interrupt();
            // A lockstep client's walk ends with the freeze's 0x1d1 instead (ShowFreeze), as with a hit's recovery.
            if (!player.Connection.LockstepClient) player.Walk.Pause(now, frozenUntil - now);
        }
        if (previousAction != player.ElementalAilments.ActionFactor(now)) player.ApplyMovementSpeed();
    }

    static bool PaidChannelSuppressesShock(Player player) => player.PaidChannel is { } paid && !player.Paused
        && PlayerStat(player, Stat.UnaffectedByShockWhileChannelling) != 0
        && ReferenceEquals(paid.Rules, CombatLifetime) && paid.Rules.IsActive
        && ChannelCurrent(player, paid.Skill, paid.Action, paid.Generation);

    public static double PlayerAilmentDamageTakenFactor(Player player, double now, int increasedPct = 0) =>
        player.ElementalAilments.DamageTakenFactor(now, increasedPct, PaidChannelSuppressesShock(player))
        * VaalBladeFlurryTakenFactor(player, now);

    /// <param name="lifeRecoveryCover">Life recovery of the same step left unspent at the life ceiling: the whole
    /// points of damage over time it covers do not lower Life and are taken from it, so recovery that outpaces the
    /// damage keeps the player on Full Life.</param>
    public static int AdvancePlayerAilmentsLocked(Player player, double from, double until,
        IReadOnlyDictionary<uint, int> stats, System.Runtime.CompilerServices.StrongBox<double>? lifeRecoveryCover = null)
    {
        if (player.PlayerLife > 0) ClearMercenaryPestilentMark(player, until);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            DissolutionOfTheFlesh.Reset(player);
            if (player.PlayerLife == 0 && !player.Closed && !player.LeavingArea)
                ResolveMercenaryPestilentPlayerDeath(player, until);
            player.ElementalAilments.Clear();
            player.ElementalAilments.ReleaseActionStops();
            player.RuleAilments.Clear();
            player.IncomingAilments.Clear();
            ClearFlaskMovementImmunity(player);
            ClearPlayerDecay(player);
            ClearCorruptedBlood(player);
            ClearEssenceAuraExposure(player);
            ClearRemnantAuraExposure(player);
            // The essence pulses' debuffs and Misery stacks end with the player too, or they would outlive a death in
            // the same area.
            MapEssences.ClearEffects(player);
            return 0;
        }
        double previousAction = player.ElementalAilments.ActionFactor(from);
        int Get(uint key) => stats.GetValueOrDefault(key);
        // Lethe Shade: "Take 50% less Damage over Time if you've started taking Damage over Time in the past second".
        var immunities = PlayerImmunities(player, stats);
        bool chaosShifted = HasOverTimeShift(DamageType.Chaos, Get, out var chaosUnitShift);
        var chaosProfile = chaosShifted ? OverTimeShiftProfile(player, chaosUnitShift, Get, immunities, until) : default;
        bool chaosHasUnimmuneTarget = chaosShifted
            ? chaosUnitShift.Components.Any(c => c.Range.Min > 0 && !immunities.Contains(c.Type))
            : !immunities.Contains(DamageType.Chaos);
        bool chaosDotCanDamage = chaosShifted
            ? chaosHasUnimmuneTarget && (chaosProfile.Factor > 0 || player.Walk.Moving(until))
            : !immunities.Contains(DamageType.Chaos);
        double ailmentStart = player.IncomingAilments.LatestDamageStart(chaosDotCanDamage);
        double dotStart = Math.Max(Math.Max(ailmentStart, player.ElementalAilments.LatestIgniteStart), PlayerDecayStarted(player));
        if (Blood.TryGetValue(player, out var blood)) dotStart = Math.Max(dotStart, blood.Started);
        int auraDamage = AdvanceEssenceAuraLocked(player, from, until, stats, immunities.Contains(DamageType.Chaos), dotStart);
        dotStart = Math.Max(dotStart, PlayerEssenceAuraStarted(player));
        auraDamage = (int)Math.Min(int.MaxValue, (long)auraDamage + AdvanceRemnantAuraLocked(player, from, until, stats, immunities.Contains(DamageType.Physical), dotStart));
        dotStart = Math.Max(dotStart, PlayerRemnantAuraStarted(player));
        double letheFactor = Get(Stat.KeystoneLetheShade) != 0 && until - dotStart < 1 ? .5 : 1;
        int damage = 0, lifeDamage = auraDamage;
        bool cannotBeDamaged = player.Immune || Get(Stat.BaseCannotBeDamaged) > 0;
        int fromBlinded = Get(FromBlindedDamageTakenStat);
        int BlindTaken(uint id, double at) =>
            fromBlinded != 0 && player.Area.Monsters.TryGetValue(id, out var source)
                && BlindedAtDamageTime(player, source, at) ? fromBlinded : 0;
        int focalPoint = Get(Stat.DamageTakenPlusPctFinalFromEnemiesNearMarkedEnemy);
        var markPeriods = focalPoint != 0 && (player.ElementalAilments.HasIgnites || !player.IncomingAilments.Idle)
            ? FocalPointMarkPeriods(player, from, until) : null;
        var markBoundaries = markPeriods?.SelectMany(mark => new[] { mark.From, mark.Until })
            .Where(at => from < at && at < until).Distinct().ToArray();
        double FocalPointForSource(uint source, double at) =>
            markPeriods is { Count: > 0 } && player.Area.Monsters.TryGetValue(source, out var attacker)
                && markPeriods.Any(mark => mark.From <= at && at < mark.Until && !ReferenceEquals(mark.Target, attacker)
                    && Dist(attacker.Walk.Position(at), mark.Target.Walk.Position(at)) <= Slayer.NearbyRadius)
                ? DamageFactor(focalPoint) : 1;
        // Capture before ignite settlement prunes expired effects. Movement already covered by an ailment counts once.
        Func<double, double, double> movingSeconds = player.Walk.MovingSeconds;
        if (!player.IncomingAilments.Idle && Get(Stat.EnemiesInPresenceAndYouCountAsMovingWhenAffectedByElementalAilments) != 0)
        {
            var periods = new List<(double From, double Until)>();
            player.ElementalAilments.CollectPeriods(from, until, periods);
            player.RuleAilments.CollectPeriods(from, until, periods, IsAlternateElementalAilment);
            periods.Sort();
            movingSeconds = (start, end) =>
            {
                double moved = 0;
                foreach (var period in periods)
                {
                    if (period.Until <= start) continue;
                    if (period.From >= end) break;
                    if (period.From > start) moved += player.Walk.MovingSeconds(start, period.From);
                    moved += Math.Min(end, period.Until) - Math.Max(start, period.From);
                    start = period.Until;
                    if (start >= end) return moved;
                }
                return moved + player.Walk.MovingSeconds(start, end);
            };
        }
        if (player.ElementalAilments.HasEffects)
        {
            IEnumerable<double>? igniteBoundaries = markBoundaries;
            if (fromBlinded != 0 && player.ElementalAilments.HasIgnites)
                igniteBoundaries = player.ElementalAilments.IgniteSources()
                    .SelectMany(id => BlindDamageBoundaries(player, id, from, until)).Concat(markBoundaries ?? []);
            Func<uint, double, double>? focalSourceFactor = markPeriods is { Count: > 0 } ? FocalPointForSource : null;
            if (HasOverTimeShift(DamageType.Fire, Get, out _))
            {
                double rawIgnite = player.ElementalAilments.AdvanceRaw(from, until, Get,
                    source => DamageTakenFromMonster(player.Area.Monsters.GetValueOrDefault(source), stats),
                    letheFactor, PaidChannelSuppressesShock(player), focalSourceFactor, igniteBoundaries, BlindTaken);
                if (cannotBeDamaged) rawIgnite = 0;
                int shiftedLife = ApplyShiftedOverTimeDamageLocked(player, DamageType.Fire, rawIgnite, from, until,
                    stats, immunities, out damage, out _);
                lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + shiftedLife);
            }
            else
            {
                damage = player.ElementalAilments.Advance(from, until, Get, Resistance(player, DamageType.Fire),
                    MaxResistance(player, DamageType.Fire), immunities.Contains(DamageType.Fire), GuardDamageOverTime(player, DamageType.Fire),
                    source => DamageTakenFromMonster(player.Area.Monsters.GetValueOrDefault(source), stats),
                    letheFactor * TypedDotFinalFactor(DamageType.Fire, Get), PaidChannelSuppressesShock(player), focalSourceFactor,
                    igniteBoundaries, BlindTaken);
                if (Get(Stat.BaseCannotBeDamaged) > 0) damage = 0;
                damage = PlayerTakenOverTime(player, damage, Get, ref player.NonChaosDotTakenCarry,
                    IncomingResourceDefences.LessTakenPct(player.Pools, Get),
                    typedIncreasedPct: TypedDotIncreasedPct(DamageType.Fire, Get),
                    reductionPct: ChargeEffects.Reduction(Get).Elemental);
                lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + (player.Immune ? 0
                    : DamagePlayerNonChaosOverTime(player, DamageType.Fire, damage, until, Get)));
            }
        }
        bool physShifted = HasOverTimeShift(DamageType.Physical, Get, out var physUnitShift);
        var physProfile = physShifted ? OverTimeShiftProfile(player, physUnitShift, Get, immunities, until) : default;
        if (player.PlayerLife > 0 && !player.IncomingAilments.Idle)
        {
            Func<uint, double, double>? sourceFactor = markPeriods is { Count: > 0 } ? FocalPointForSource : null;
            Func<uint, double, double, IEnumerable<double>>? sourceBoundaries = fromBlinded != 0
                ? (id, start, end) => BlindDamageBoundaries(player, id, start, end).Concat(markBoundaries ?? [])
                : markBoundaries is { Length: > 0 }
                ? (_, _, _) => markBoundaries : null;
            var physical = DamageType.Physical;
            var chaos = DamageType.Chaos;
            int bleedRes = Resistance(player, physical), bleedMaxRes = MaxResistance(player, physical);
            bool bleedImmune = !physShifted && immunities.Contains(physical);
            Func<uint, int> ailmentGet = Get;
            int poisonRes = Resistance(player, chaos) + Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct);
            int poisonMaxRes = MaxResistance(player, chaos);
            // Moving and blinded-source modifiers can change both the total damage and its split.
            // Only an unshifted source can decide immunity before those intervals are known.
            IncomingDamagingAilments.ShiftedDamage Shift(bool chaosSource) => new((extra, moving) =>
            {
                if (extra == 0 && (!moving || Get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) == 0))
                    return chaosSource ? chaosProfile.Weights! : physProfile.Weights!;
                return OverTimeShiftProfile(player, chaosSource ? chaosUnitShift : physUnitShift, Get,
                    immunities, until, extra, moving).Weights;
            }, type => GuardDamageOverTime(player, type));
            var shiftedChaos = chaosShifted ? Shift(true) : null;
            var shiftedPhysical = physShifted ? Shift(false) : null;
            bool poisonImmune = !chaosShifted && !chaosDotCanDamage;
            Func<int, double, int> routePoison = shiftedChaos is not null
                ? (amount, at) => RouteShiftedAilment(player, amount, at, stats, shiftedChaos.Shares, bleed: false)
                : (amount, at) => DamagePlayerChaosOverTime(player, amount, at, stats);
            if (Get(Stat.UnaffectedByDamagingAilments) != 0)
            {
                var innerGet = ailmentGet;
                ailmentGet = key => key is Stat.BaseUnaffectedByBleeding or Stat.BaseUnaffectedByPoison ? 1 : innerGet(key);
            }
            // Damage callbacks report each paid type once, including the unshifted case.
            Func<int, double, int> routeBleed = shiftedPhysical is not null
                ? (amount, at) => RouteShiftedAilment(player, amount, at, stats, shiftedPhysical.Shares, bleed: true)
                : (amount, at) => DamagePlayerNonChaosOverTime(player, physical, amount, at, ailmentGet);
            lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + player.IncomingAilments.Advance(from, until,
                player.Pools, player.EnergyShield, ailmentGet, bleedRes, bleedMaxRes,
                poisonRes, poisonMaxRes, cannotBeDamaged,
                bleedImmune, poisonImmune, movingSeconds,
                ref player.NonChaosDotBypassCarry, ref player.ChaosDotBypassCarry, GuardDamageOverTime(player, physical),
                letheFactor * PlayerLifeFlaskOverTimeTakenFactor(player, Get), routePoison, player.InCausticCloud, observeBleed: null,
                sourceFactor: sourceFactor, sourceBoundaries: sourceBoundaries,
                sourceIncreased: fromBlinded != 0 ? BlindTaken : null,
                physicalTakenFactor: player.IncomingAilments.Bleeding(until) || player.IncomingAilments.Bleeding(from)
                    ? MonsterPrideTakenFactorLocked(player, until) : 1,
                damageBleed: routeBleed,
                shiftedPhysical: shiftedPhysical, shiftedChaos: shiftedChaos,
                poisonSourceFactor: category => Math.Max(0, 1 - RavenousMagnitude(player, category) / 100d)));
        }
        lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + AdvancePlayerDecayLocked(player, until, stats,
            !chaosHasUnimmuneTarget, letheFactor, from, chaosShifted ? immunities : null));
        if (blood is not null)
        {
            bool cbImmune = physShifted
                ? !physUnitShift.Components.Any(c => c.Range.Min > 0 && !immunities.Contains(c.Type))
                : immunities.Contains(DamageType.Physical);
            lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + AdvanceCorruptedBlood(player, blood, until, stats,
                cbImmune, letheFactor, physShifted ? immunities : null));
        }
        lifeDamage = (int)Math.Min(int.MaxValue, (long)lifeDamage + SacrificialZealPhysicalDotLocked(player, from, until, stats, immunities));
        lifeDamage = PlayerDamageTaken.ApplyDissolutionLifeDamage(player, lifeDamage, until, stats);
        int covered = lifeDamage > 0 && lifeRecoveryCover is { Value: >= 1 } cover
            ? (int)Math.Min(lifeDamage, Math.Floor(cover.Value)) : 0;
        if (covered > 0) lifeRecoveryCover!.Value -= covered;
        uint lifeAfter = VaalImmortalCallLife(player, (uint)Math.Max(0, (long)player.PlayerLife - (lifeDamage - covered)), until);
        // The covered damage was still taken, as for the ground degeneration the recovery step nets.
        RecordRechargeLifeDamage(player, (long)player.PlayerLife - lifeAfter + covered, until, stats);
        player.PlayerLife = lifeAfter;
        if (player.PlayerLife == 0)
        {
            DissolutionOfTheFlesh.Reset(player);
            player.InvalidateIncomingHits();
            ClearPlayerDecay(player);
            ClearCorruptedBlood(player);
            ClearEssenceAuraExposure(player);
            ClearRemnantAuraExposure(player);
            MapEssences.ClearEffects(player);
            // Commit the mode outcome inside lethal damage, before disconnects or network writes can intervene.
            RecordHardcoreDeath(player);
        }
        RefreshIncomingAilmentChillsLocked(player, until, stats);
        if (previousAction != player.ElementalAilments.ActionFactor(until)) player.ApplyMovementSpeed();
        return damage;
    }

    static void RefreshIncomingAilmentChillsLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        bool Enabled(uint stat) => player.PlayerLife > 0 && stats.GetValueOrDefault(stat) != 0;
        double bleed = Enabled(Stat.ChilledWhileBleeding) ? player.IncomingAilments.BleedingUntil(now) : double.NegativeInfinity;
        double poison = Enabled(Stat.ChilledWhilePoisoned) ? player.IncomingAilments.PoisonUntil(now) : double.NegativeInfinity;
        bool AllowsNewChill(double until) => until <= now
            || MasteryMechanics.AllowsPlayerNonDamagingAilment(player, stats.GetValueOrDefault, now);
        player.ElementalAilments.HoldChill(Stat.ChilledWhileBleeding, 10, bleed, now, stats.GetValueOrDefault, AllowsNewChill(bleed));
        player.ElementalAilments.HoldChill(Stat.ChilledWhilePoisoned, 10, poison, now, stats.GetValueOrDefault, AllowsNewChill(poison));
    }

    /// <summary>
    /// A hostile object's accepted, unblocked contact may inflict bleeding and poison. The chances,
    /// damage and duration come from that monster's own effects and damage packet. Immunity is handled
    /// by the shared incoming owner; an evaded, blocked or damage-immune contact never reaches here.
    /// </summary>
    public static void ApplyMonsterDamagingAilmentsLocked(Player player, uint source, SpawnedMonster m,
        DamagePacket hit, bool blocked, double now, bool attack = true, IReadOnlyDictionary<uint, int>? prepared = null,
        int skillPoisonChance = 0, double skillPoisonSeconds = 0, bool critical = false) =>
        ApplyMonsterDamagingAilmentsLocked(player, source, m, hit, blocked, now, attack, prepared, skillPoisonChance,
            skillPoisonSeconds, critical, skillAlwaysBleeds: false);

    static void ApplyMonsterDamagingAilmentsLocked(Player player, uint source, SpawnedMonster m,
        DamagePacket hit, bool blocked, double now, bool attack, IReadOnlyDictionary<uint, int>? prepared,
        int skillPoisonChance, double skillPoisonSeconds, bool critical, bool skillAlwaysBleeds,
        Func<uint, int>? skillStats = null, bool spell = false, bool melee = false, int skillBleedChance = 0)
    {
        if (blocked || player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)) return;
        var effects = m.Effects;
        bool hasInnatePenalties = HasAppliedSource(m.Mods.AppliedSources, MonsterModEffects.HostileAilmentPenaltiesSource);
        var playerStats = prepared ?? CharacterPlayerStats(player);
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        int critAvoid = critical ? Math.Max(0, Player(Stat.AvoidAilmentsPctFromCrit)) : 0;
        int Skill(uint stat) => skillStats?.Invoke(stat) ?? 0;
        int Source(uint stat) => ActorScale.Saturate((long)effects[stat] + Skill(stat));
        if (Source(Stat.NeverAnyAilment) != 0 || Source(Stat.NeverDamagingAilments) != 0) return;
        // Elemental Overload changes the ailment, not the hit used for critical avoidance.
        if (Source(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && Source(Stat.KeystoneAilmentCrit) != 0) return;
        bool checkCurse = Source(Stat.ChanceToPoisonPctVsCursedEnemies) != 0
            || Source(Stat.PoisonCursedEnemiesOnHit) != 0
            || Source(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies) != 0
            || attack && (Source(Stat.AttacksCauseBleedingVsCursedEnemies) != 0
                || Source(Stat.AttacksChanceToBleed25PctVsCursedEnemies) != 0);
        bool cursed = checkCurse && PlayerIsCursed(player, playerStats, now, Player(Stat.CursedByVulnerability) != 0);
        bool alwaysBleed = skillAlwaysBleeds || Source(Stat.GlobalBleedOnHit) != 0
            || attack && cursed && Source(Stat.AttacksCauseBleedingVsCursedEnemies) != 0;
        int bleedChance = Math.Max(alwaysBleed ? 100 : 0, attack ? Source(Stat.BleedOnHitWithAttacksPct) : 0);
        if (attack) bleedChance = ActorScale.Saturate((long)bleedChance + skillBleedChance + Player(Stat.ReceiveBleedingChancePctWhenHitByAttack)
            + (melee ? Source(Stat.BleedOnMeleeAttackChancePct) : 0)
            + (critical ? Source(Stat.BleedOnCritPctWithAttacks) : 0)
            + (cursed ? 25L * Source(Stat.AttacksChanceToBleed25PctVsCursedEnemies) : 0));
        // Boss kits may also carry the same skill chance in a decoded field.
        long PoisonChance(Func<uint, int> read) => (long)read(Stat.BaseChanceToPoisonOnHitPct)
            + (attack ? read(Stat.ChanceToPoisonOnHitWithAttacksPct) : spell ? read(Stat.SpellsChanceToPoisonOnHitPct) : 0);
        long chance = PoisonChance(key => effects[key]) + Math.Max(skillPoisonChance, PoisonChance(Skill));
        if (cursed) chance += (long)Source(Stat.ChanceToPoisonPctVsCursedEnemies)
            + Source(Stat.ChanceToIgniteFreezeShockAndPoisonPlusPctVsCursedEnemies);
        bool alwaysPoison = Source(Stat.GlobalPoisonOnHit) != 0 || attack && Source(Stat.BaseAttacksPoison) != 0
            || cursed && Source(Stat.PoisonCursedEnemiesOnHit) != 0;
        int vsBleeding = Source(Stat.ApplyPoisonOnHitVsBleedingEnemiesPct);
        int received = Player(Stat.ChanceToBePoisonedPct);
        bool chaosCanTrigger = hit[DamageType.Chaos].Max > 0
            && (Source(Stat.ChaosDamagePoisons) != 0 || Source(Stat.ChaosDamageChanceToPoisonPct) > 0);
        if (bleedChance <= 0 && !alwaysPoison && chance + received <= 0 && vsBleeding <= 0 && !chaosCanTrigger) return;
        // Both ailments see the same state immediately before contact.
        bool bleeding = player.IncomingAilments.Bleeding(now);
        int stacks = player.IncomingAilments.PoisonStacks(now);
        if (bleeding) chance += vsBleeding;
        var victim = DamagingAilmentDefencesAt(player, now, Player);
        double durationMultiplier = MonsterIgnites.DurationMultiplier(Source) * More(Stat.ActiveSkillAilmentDurationPlusPctFinal);
        double damageMultiplier = More(Stat.ActiveSkillAilmentDamagePlusPctFinal);
        double skillSeconds = Math.Max(0, Source(Stat.BaseSkillEffectDuration)) / 1000d;
        // The hit already carries the source's generic and hit-type damage.
        // Add only ailment modifiers, with critical bonuses in the DoT multiplier.
        double increased = (double)Source(Stat.DamageOverTimePlusPct) + Source(Stat.BaseAilmentDamagePlusPct)
            + (attack ? Source(Stat.AttackAilmentDamagePlusPct) : 0);
        long multiplier = (long)Source(Stat.DotMultiplierPlus) + Source(Stat.AilmentDotMultiplierPlus)
            + (attack ? Source(Stat.DamageOverTimeMultiplierPlusWithAttacks) : 0);
        double DotFactor(uint typed, uint ailment, uint crit, int conditional) =>
            Math.Max(0, 1 + (multiplier + Source(typed) + Source(ailment) + conditional
                + (critical ? 30L + Source(Stat.CriticalAilmentDotMultiplierPlus) + Source(crit) : 0)) / 100d);
        double More(uint stat) => Math.Max(0, 1 + Source(stat) / 100d);

        // Damaging ailments roll their base independently of the hit's roll, before victim mitigation.
        var rolled = hit.Roll(player.IncomingHitRandom);
        double physical = rolled[DamageType.Physical].Min;
        var limits = MonsterPoisons.SourceLimits.Read(Source);
        double chaos = limits.Allows(DamageType.Chaos) ? rolled[DamageType.Chaos].Min : 0;
        if (chaos > 0)
        {
            chance += Source(Stat.ChaosDamageChanceToPoisonPct);
            alwaysPoison |= Source(Stat.ChaosDamagePoisons) != 0;
        }
        int poisonChance = ActorScale.Saturate((alwaysPoison ? Math.Max(100, chance) : chance) + received);
        double poisonBase = (limits.Allows(DamageType.Physical) ? physical : 0) + chaos;
        if (!limits.OnlyChaos)
        {
            bool all = Source(Stat.AllDamageCanPoison) != 0;
            if (all || Source(Stat.BaseFireDamageCanPoison) != 0) poisonBase += rolled[DamageType.Fire].Min;
            if (all || Source(Stat.BaseColdDamageCanPoison) != 0) poisonBase += rolled[DamageType.Cold].Min;
            if (all || Source(Stat.BaseLightningDamageCanPoison) != 0) poisonBase += rolled[DamageType.Lightning].Min;
        }
        if (bleedChance > 0 && physical > 0 && Source(Stat.CannotCauseBleeding) == 0
            && Source(Stat.DealNoBleedDamageOverTime) == 0 && !DamageStats.ProhibitedOverTime(DamageType.Physical, Source, attack)
            && Player(Stat.CannotGainBleeding) == 0
            && Player(Stat.BaseCannotGainBleeding) == 0
            && Player(Stat.VirtualImmuneToBleeding) == 0 && Player(Stat.ImmuneToBleeding) == 0
            && !(Player(Stat.CannotBeBledByBleedingEnemies) != 0 && m.Hostile && m.Bleeds.IgnitedAt(now))
            && MasteryMechanics.AllowsPlayerDamagingAilment(player, Player, now)
            && GameServer.Core.World.RandomRolls.Chance(bleedChance, 100, player.IncomingHitRandom)
            && !GameServer.Core.World.RandomRolls.Chance(Player(Stat.AvoidBleedPct) + critAvoid, 100, player.IncomingHitRandom))
        {
            double more = Math.Max(0, 1 + (increased + Source(Stat.PhysicalDamageOverTimePlusPct) + Source(Stat.BleedingDamagePlusPct)
                    + (stacks > 0 ? Source(Stat.BleedingDamagePlusPctVsPoisonedEnemies) : 0)) / 100)
                * DotFactor(Stat.PhysicalDotMultiplierPlus, Stat.BleedingDotMultiplierPlus, Stat.CriticalBleedingDotMultiplierPlus,
                    stacks > 0 ? Source(Stat.BleedingDotMultiplierPlusVsPoisonedEnemies) : 0)
                * More(Stat.ActiveSkillBleedingDamagePlusPctFinal)
                * More(Stat.PunctureBleedingDamagePlusPctFinal) * More(Stat.VampiricIconBleedingDamagePlusPctFinal);
            if (GameServer.Core.World.RandomRolls.Chance(Source(Stat.BleedingDamagePlus100PctFinalChance), 100, player.IncomingHitRandom))
                more *= 2;
            int bleedFinal = Source(Stat.MonsterBleedingDamagePlusPctFinal)
                + (m.Hostile && !hasInnatePenalties ? MonsterModEffects.InnateBleedingDamageFinalPct : 0);
            double speed = Math.Max(0, 1 + ((double)Source(Stat.FasterBleedPct)
                + Source(Stat.DamagingAilmentsDealDamagePlusPctFaster)) / 100);
            double duration = (double)Source(Stat.BaseBleedDurationPlusPct) + Source(Stat.BleedDurationPlusPct)
                + Source(Stat.BaseAllAilmentDurationPlusPct);
            double basis = Source(Stat.BleedDurationIsSkillDuration) != 0 && skillSeconds > 0
                ? skillSeconds : Ailments.BleedDurationSeconds;
            double seconds = speed <= 0 ? 0 : basis
                * Math.Max(0, 1 + duration / 100) * durationMultiplier / speed;
            player.IncomingAilments.ApplyBleed(now, physical * 0.70 * more * speed * damageMultiplier
                * Math.Max(0, 1 + bleedFinal / 100.0), seconds, source,
                victim: victim, durationFactor: LetheShadeAilmentDuration(Player));
        }
        if (poisonChance > 0 && poisonBase > 0 && Source(Stat.DealNoPoisonDamageOverTime) == 0
            && !DamageStats.ProhibitedOverTime(DamageType.Chaos, Source)
            && (stacks == 0 || Source(Stat.CannotPoisonPoisonedEnemies) == 0)
            && !(Source(Stat.CannotPoisonEnemiesWithXPoisons) is > 0 and var cap && stacks >= cap)
            && Player(Stat.CannotBePoisoned) == 0
            && Player(Stat.ImmuneToPoison) == 0
            && MasteryMechanics.AllowsPlayerDamagingAilment(player, Player, now)
            && GameServer.Core.World.RandomRolls.Chance(poisonChance, 100, player.IncomingHitRandom)
            && !GameServer.Core.World.RandomRolls.Chance(Player(Stat.AvoidPoisonPct) + critAvoid, 100, player.IncomingHitRandom))
        {
            double more = Math.Max(0, 1 + (increased + Source(Stat.ChaosDamageOverTimePlusPct) + Source(Stat.BasePoisonDamagePlusPct)
                    + (bleeding ? Source(Stat.PoisonDamagePlusPctVsBleedingEnemies) : 0)
                    + (stacks == 0 ? Source(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) : 0)
                    + (Source(Stat.Dexterity) >= 300 ? Source(Stat.PoisonDamagePlusPctWithOver300Dexterity) : 0)) / 100)
                * DotFactor(Stat.ChaosDotMultiplierPlus, Stat.PoisonDotMultiplierPlus, Stat.CriticalPoisonDotMultiplierPlus,
                    bleeding && Source(Stat.KeystoneAilmentCrit) == 0 ? Source(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) : 0)
                * More(Stat.ActiveSkillPoisonDamagePlusPctFinal)
                * (critical ? More(Stat.PoisonFromCriticalStrikesDamagePlusPctFinal) : 1);
            int poisonFinal = Source(Stat.MonsterPoisonDamagePlusPctFinal)
                + (m.Hostile && !hasInnatePenalties ? MonsterModEffects.InnatePoisonDamageFinalPct : 0);
            double speed = MonsterPoisons.Faster(Source);
            if (speed <= 0) return;
            if (skillPoisonSeconds <= 0 && Source(Stat.PoisonDurationIsSkillDuration) != 0) skillPoisonSeconds = skillSeconds;
            double seconds = MonsterPoisons.BaseSeconds(Source) * durationMultiplier / speed
                * (skillPoisonSeconds > 0 ? skillPoisonSeconds / Ailments.PoisonDurationSeconds : 1)
                * Math.Max(0, 1 + Source(Stat.ActiveSkillPoisonDurationPlusPctFinal) / 100d);
            if (player.IncomingAilments.ApplyPoison(now, poisonBase * 0.30 * more * speed * damageMultiplier
                * Math.Max(0, 1 + poisonFinal / 100.0), seconds, source, reflected: false,
                victim: victim, durationFactor: LetheShadeAilmentDuration(Player),
                sourceCategory: m.Hostile ? m.Variety?.Category : null)
                && Player(Stat.AlchemistsMarkPoisonerCreatesCausticGroundPctPoisonDamage) > 0)
                MercenaryAlchemistGroundOnAilmentLocked(player, source, DamageType.Chaos, now, playerStats);
        }
    }

    // Ignited (row 0), chilled (row 1), frozen (row 2), and shocked (row 3) debuff icons on the player, with their
    // remaining countdowns (U68). Refreshes when magnitude or expiry changes, and clears when removed or expired.
    static async Task SendPlayerAilmentBuffs(Player player,
        (bool Ignite, int Chill, bool Freeze, int Shock) before, (bool Ignite, int Chill, bool Freeze, int Shock) after)
    {
        PlayerAilmentBuffs(player, before, after);
        await Task.CompletedTask;
    }

    public static void PlayerAilmentBuffs(Player player, (bool Ignite, int Chill, bool Freeze, int Shock) before,
        (bool Ignite, int Chill, bool Freeze, int Shock) after)
    {
        double now = AreaTime(player);
        var afterUntil = (
            after.Ignite ? player.ElementalAilments.Until(PlayerElementalAilments.Kind.Ignite, now) : double.NegativeInfinity,
            after.Chill > 0 ? player.ElementalAilments.Until(PlayerElementalAilments.Kind.Chill, now) : double.NegativeInfinity,
            after.Freeze ? player.ElementalAilments.Until(PlayerElementalAilments.Kind.Freeze, now) : double.NegativeInfinity,
            after.Shock > 0 ? player.ElementalAilments.Until(PlayerElementalAilments.Kind.Shock, now) : double.NegativeInfinity);
        var beforeUntil = (double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        PlayerAilmentBuffs(player, before, after, beforeUntil, afterUntil, now);
    }

    internal static void PlayerAilmentBuffs(Player player,
        (bool Ignite, int Chill, bool Freeze, int Shock) before, (bool Ignite, int Chill, bool Freeze, int Shock) after,
        (double Ignite, double Chill, double Freeze, double Shock) beforeUntil,
        (double Ignite, double Chill, double Freeze, double Shock) afterUntil, double now)
    {
        uint id = player.Id;
        var buffs = player.Area.Buffs;
        static uint? Timer(double until, double at) =>
            double.IsFinite(until) && until > at ? Buff.Seconds(until - at) : null;

        if (before.Ignite != after.Ignite || after.Ignite && beforeUntil.Ignite != afterUntil.Ignite)
        {
            buffs.ClearRow(id, 0);
            if (after.Ignite)
                buffs.Set(id, new(0, id, U68: Timer(afterUntil.Ignite, now)));
        }
        if (before.Chill != after.Chill || after.Chill > 0 && beforeUntil.Chill != afterUntil.Chill)
        {
            buffs.ClearRow(id, 1);
            if (after.Chill > 0)
                buffs.Set(id, new(1, id, U82: 0, Values: [(uint)after.Chill], U68: Timer(afterUntil.Chill, now)));
        }
        if (before.Freeze != after.Freeze || after.Freeze && beforeUntil.Freeze != afterUntil.Freeze)
        {
            buffs.ClearRow(id, 2);
            if (after.Freeze)
                buffs.Set(id, new(2, id, U82: 0, U68: Timer(afterUntil.Freeze, now)));
        }
        if (before.Shock != after.Shock || after.Shock > 0 && beforeUntil.Shock != afterUntil.Shock)
        {
            buffs.ClearRow(id, 3);
            if (after.Shock > 0)
                buffs.Set(id, new(3, id, U82: 0, Values: [(uint)after.Shock], U68: Timer(afterUntil.Shock, now)));
        }
    }

    sealed class PresentedAlternateAilments
    {
        public GameArea? Area;
        public readonly int[] Magnitude = new int[3];
        public readonly double[] Until = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
    }

    static readonly RuleTable<Player, PresentedAlternateAilments> PresentedAltAilments = new();

    // Scorched (row 1243), Brittle (row 1244), and Sapped (row 1245) debuff icons on the player from RuleAilments.
    static Task SendPlayerAlternateAilmentChanges(Player player)
    {
        bool hadShown = PresentedAltAilments.TryGetValue(player, out var shown);
        if (player.RuleAilments.Idle && !hadShown) return Task.CompletedTask;
        double now = AreaTime(player);
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0)
            player.RuleAilments.Clear();
        bool sameArea = shown is not null && ReferenceEquals(shown.Area, player.Area);
        // Drain RuleAilments' internal shown map too so Idle returns true once cleared.
        _ = player.RuleAilments.Present(now);
        double earliest = double.PositiveInfinity;
        bool anyActive = false;
        for (int i = 0; i < AlternateAilments.Length; i++)
        {
            var a = AlternateAilments[i];
            int mag = player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
                ? (int)player.RuleAilments.Magnitude((int)a.Kind, now) : 0;
            double until = mag > 0 ? player.RuleAilments.Until((int)a.Kind, now) : double.NegativeInfinity;
            int prevMag = sameArea ? shown!.Magnitude[i] : 0;
            double prevUntil = sameArea ? shown!.Until[i] : double.NegativeInfinity;
            if (mag > 0 && mag == prevMag && double.IsFinite(until) && double.IsFinite(prevUntil)
                && Math.Abs(until - prevUntil) < .25)
                until = prevUntil;
            if (mag != prevMag || until != prevUntil)
            {
                shown ??= PresentedAltAilments.GetOrCreateValue(player);
                shown.Area = player.Area;
                shown.Magnitude[i] = mag;
                shown.Until[i] = until;
                if (mag > 0)
                    player.Area.Buffs.Set(player.Id, new(a.BuffRow, player.Id, U82: 0,
                        Values: [unchecked((uint)(a.Sign * mag))],
                        U68: double.IsFinite(until) && until > now ? Buff.Seconds(until - now) : null));
                else
                    player.Area.Buffs.Clear(player.Id, a.BuffRow, player.Id);
            }
            if (mag > 0)
            {
                anyActive = true;
                if (player.RuleAilments.NextExpiry((int)a.Kind, now) is double next && next > now)
                    earliest = Math.Min(earliest, next);
            }
        }
        if (!anyActive && shown is not null)
            PresentedAltAilments.Remove(player);
        else if (double.IsFinite(earliest) && earliest > now)
            PresentIn(player, earliest - now + 1e-6);
        return Task.CompletedTask;
    }

    internal static void CleanseTimeOfNeedElementalAilmentsLocked(Player player, double now)
    {
        double previousAction = player.ElementalAilments.ActionFactor(now);
        var before = player.ElementalAilments.Snapshot(now);
        player.ElementalAilments.Clear();
        player.FreezeHeldUntil = player.ElementalAilments.ActionHeldUntil(now);
        if (before != default)
            PlayerAilmentBuffs(player, before, default);
        RemovePlayerAlternateElementalAilments(player, now);
        if (previousAction != player.ElementalAilments.ActionFactor(now))
            player.ApplyMovementSpeed();
    }

    // The bleeding and poisoned buffs on the player (one each, whoever caused them), set when they change.
    public static void IncomingAilmentBuffs(Player player, IncomingDamagingAilments.State before,
        IncomingDamagingAilments.State after, double now)
    {
        var buffs = player.Area.Buffs;
        uint id = player.Id;
        if (!before.Bleeding && after.Bleeding) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Bleed);
        if (before.Poisons == 0 && after.Poisons > 0) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Poison);
        if ((before.Bleeding != after.Bleeding || before.BleedRevision != after.BleedRevision || before.BleedUntil != after.BleedUntil)
            && LabyrinthTrials.BleedingBuffRow is ushort row)
        {
            if (after.Bleeding) buffs.Set(id, new(row, U68: Buff.Seconds(after.BleedUntil - now)));
            else buffs.Clear(id, row);
        }
        if (before.Poisons != after.Poisons || before.PoisonRevision != after.PoisonRevision || before.PoisonUntil != after.PoisonUntil)
        {
            if (after.Poisons > 0) buffs.Set(id, new(PoisonBuffRow, id, Stacks: (ushort)Math.Clamp(after.Poisons, 1, ushort.MaxValue),
                U68: Buff.Seconds(after.PoisonUntil - now)));
            else buffs.Clear(id, PoisonBuffRow, id);
        }
        if (before.Bleeding != after.Bleeding || (before.Poisons > 0) != (after.Poisons > 0))
            MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    public static bool PlayerActionBlocked(Player player, double requestedAt, double now, bool instant = false) =>
        player.HitRecovery.BlocksInput(requestedAt, now) || player.ElementalAilments.ActionFactor(now) == 0
        || !instant && VaalArcticArmourActive(player, now);

    /// <summary>The signed <c>action_speed_-%</c> from the character's raw sources and dev overrides: positive is slower.
    /// The client's own action-speed bucket, and the planned ActionSpeed/EffectClock contract (#246), keep it separate
    /// from attack/cast/movement increases so it is applied once.</summary>
    public static int ActionSpeedReduction(Player player)
    {
        uint key = Stat.ActionSpeedMinusPct;
                return StatSourceValues(player).GetValueOrDefault(key);
    }

    public static double PlayerActionFactor(Player player)
    {
        double factor = Math.Max(.01, EffectivePlayerActionFactor(player));
        return SkillDynamic.Tracker is null ? factor : SkillDynamic.RecordDouble(SkillDynamicKey.ActionFactor, factor);
    }

    static double EffectivePlayerActionFactor(Player player)
    {
        var sources = StatSourceValues(player);
        // The Spirit Leadership buff joins CharacterPlayerStats, not the raw source cache this path reads; Rakiata's
        // action-speed floor has to reach the server's own attack/cast timing too.
        SpiritChieftains.Leadership? leadership;
        leadership = player.PlayerLife > 0 ? player.SpiritChieftains.Active(AreaTime(player)) : null;
        return PlayerActionFactorFrom(player, name =>
        {
            if (!(name is var key)) return 0;
            long value = sources.GetValueOrDefault(key);
            if (key == Stat.TemporalChainsActionSpeedPlusPctFinal)
                value += player.Pools.MapTemporalChainsActionSpeedPct;
            if (leadership is { } active)
                foreach (var (stat, amount) in active.Stats)
                    if (stat == key) value += amount;
            return (int)Math.Clamp(value, int.MinValue, int.MaxValue);
        });
    }

    static int MapSkillActionSpeedPerUse(Player player) =>
        MapModsOf(player)?.Get(Stat.MapPlayerActionSpeedPlusPctPerRecentSkillUse) ?? 0;

    public static double PlayerActionFactorFrom(Player player, Func<uint, int> get)
    {
        double now = AreaTime(player);
        double extra = get(Stat.HasTailwind) == 0 ? 0 : Math.Floor(8 * Math.Max(0, 1 + get(Stat.TailwindEffectOnSelfPlusPct) / 100d)) - 8;
        extra += get(Stat.ActionSpeedPlusPctWhileAffectedByHaste);
        int groundChill = get(Stat.ActionSpeedMinusPctFromChill);
        if (get(Stat.ActionSpeedPlusPctWhileChilled) is int chilled and not 0
            && (groundChill > 0 || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now) > 0))
            extra += chilled;
        extra += ArcaneWakeActionSpeedPct(player, now);
        int mapSpeed = MapSkillActionSpeedPerUse(player);
        if (mapSpeed != 0) extra += (double)mapSpeed * player.RecentEvents.Amount(StatConditions.UsedSkill, now);
        bool unaffectedByTc = get(Stat.UnaffectedByTemporalChains) != 0
            || get(Stat.VirtualUnaffectedByTemporalChains) != 0
            || get(Stat.UnaffectedByCurses) != 0
            || get(Stat.VirtualUnaffectedByCurses) != 0
            || get(Stat.Hexproof) != 0
            || get(Stat.VirtualHexproof) != 0
            || get(Stat.UnaffectedByTemporalChainsWhileAffectedByHaste) != 0
                && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Haste")
            || get(Stat.UnaffectedByCursesWhileAffectedByZealotry) != 0
                && AffectingAuras(player).Any(a => AuraCatalog.Family(a.EffectId) == "Zealotry");
        double factor = player.ElementalAilments.TotalActionFactor(now, get(Stat.ActionSpeedMinusPct) - extra, groundChill)
            * (unaffectedByTc ? 1 : TemporalChainsActionFactor(get(Stat.TemporalChainsActionSpeedPlusPctFinal)));
        if (get(Stat.ActionSpeedCannotBeReducedBelowBase) != 0) factor = Math.Max(1, factor);
        else if (get(Stat.ActionSpeedIsAtLeast90Pct) != 0) factor = Math.Max(0.9, factor);
        // Rakiata's Leadership: action speed cannot be modified below 100% + this value (the level 1 spirit's 10 is
        // the wiki's "at least 110% of base value").
        int minimum = get(Stat.ActionSpeedPlusPctMinimumValueFromRakiatasLeadership);
        // A frozen player's factor is 0 and stays 0; the floor only lifts a lowered (positive) action speed.
        if (minimum != 0 && factor > 0) factor = Math.Max(factor, 1 + minimum / 100.0);
        return factor;
    }

    // The client clamps the curse's own action-speed modifier at -75 before multiplying other slow effects.
    static double TemporalChainsActionFactor(double modifier) => 1 + Math.Max(-75, modifier) / 100;

    static bool HasOverTimeShift(DamageType source, Func<uint, int> get, out DamagePacket unitShift)
    {
        unitShift = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(source, 1, 1), get);
        int count = 0;
        bool sameUnit = false;
        foreach (var (type, range) in unitShift.Components)
        {
            count++;
            sameUnit = count == 1 && type == source && Math.Abs(range.Min - 1.0) < 1e-9;
        }
        return !sameUnit;
    }

    static int TypedDotIncreasedPct(DamageType type, Func<uint, int> get, bool inCausticCloud = false) => type switch
    {
        DamageType.Physical => ActorScale.Saturate((long)get(Stat.PhysicalDamageTakenPlusPct)
            + get(Stat.BasePhysicalDamageOverTimeTakenPlusPct) + get(Stat.PhysicalDamageOverTimeTakenPlusPct)),
        DamageType.Fire => get(Stat.FireDamageTakenPlusPct) + get(Stat.ElementalDamageTakenPlusPct),
        DamageType.Cold => get(Stat.ColdDamageTakenPlusPct) + get(Stat.ElementalDamageTakenPlusPct),
        DamageType.Lightning => get(Stat.LightningDamageTakenPlusPct) + get(Stat.ElementalDamageTakenPlusPct),
        DamageType.Chaos => IncomingResourceDefences.ChaosOverTimeIncreasedPct(get, inCausticCloud),
        _ => 0,
    };

    // The generic DoT multiplier is registered by GameModule. Only the final type belongs here.
    static double TypedDotFinalFactor(DamageType type, Func<uint, int> get) =>
        PlayerDamageTaken.TypedFinalFactor(type, get) * Math.Max(0, 1 + get(type switch
        {
            DamageType.Physical => Stat.PhysicalDamageTakenOverTimePlusPctFinal,
            DamageType.Fire => Stat.FireDamageTakenOverTimePlusPctFinal,
            DamageType.Cold => Stat.ColdDamageTakenOverTimePlusPctFinal,
            DamageType.Lightning => Stat.LightningDamageTakenOverTimePlusPctFinal,
            _ => Stat.ChaosDamageTakenOverTimePlusPctFinal,
        }) / 100d);

    // Arenas and monster auras pass an already shifted packet. Keep fractions per final type
    // and apply guard windows before paying that type from shield, mana or life.
    internal static int ApplyPlayerHazard(Player player, DamagePacket raw, IReadOnlyDictionary<uint, int> stats,
        HashSet<DamageType> immune, double now, double seconds, double[] carry, bool monsterAura = false)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (raw[DamageType.Fire].Min > 0 && !immune.Contains(DamageType.Fire))
            player.TakingHazardFireUntil = Math.Max(player.TakingHazardFireUntil, now + seconds * 1.5);
        if (raw.IsZero) return 0;
        var reduction = PlayerDamageReduction(player, stats, hit: false);
        int physReduction = Math.Clamp(reduction.Physical, 0, DamageModel.DamageReductionCap);
        int elementalReduction = Math.Clamp(reduction.Elemental, 0, DamageModel.DamageReductionCap);
        double final = PlayerFinalOverTimeTakenFactor(player, Get, player.FlaskEffects.CategoriesAt(now).Life);
        long common = (long)Get(Stat.BaseDamageTakenPlusPct) + Get(Stat.DegenEffectPlusPct)
            + IncomingResourceDefences.IncreasedWhileLeeching(Get);
        long loss = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (raw[type].Min <= 0 || immune.Contains(type)) continue;
            var window = GuardDamageOverTime(player, type);
            double taken = window.Seconds(now - seconds, now);
            if (taken <= 0) continue;
            long increased = common + TypedDotIncreasedPct(type, Get, player.InCausticCloud);
            double factor = PlayerAilmentDamageTakenFactor(player, now, ActorScale.Saturate(increased));
            if (type == DamageType.Physical)
            {
                int moving = Get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving);
                if (moving != 0)
                {
                    double share = Math.Clamp(window.MovingSeconds(now - seconds, now, player.Walk.MovingSeconds) / taken, 0, 1);
                    factor = (1 - share) * factor + share * PlayerAilmentDamageTakenFactor(player, now, ActorScale.Saturate(increased + moving));
                }
                if (monsterAura) factor *= MonsterPrideTakenFactorLocked(player, now);
            }
            factor *= TypedDotFinalFactor(type, Get) * final;
            if (type is DamageType.Physical or DamageType.Chaos)
                factor *= Math.Max(0, 1 + Get(IncomingResourceDefences.UnhingedSaneDamageFinal) / 100d);
            else
                factor *= Math.Max(0, 1 - elementalReduction / 100d);
            double resistance = type == DamageType.Physical ? physReduction
                : Math.Min((long)DamageTakenResistance(player, type) + (type == DamageType.Chaos
                    ? Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0), MaxResistance(player, type));
            int slot = (int)type;
            double amount = raw[type].Min * Math.Max(0, 1 - resistance / 100d) * taken * factor + carry[slot];
            int damage = (int)Math.Min(int.MaxValue, Math.Floor(amount + 1e-9));
            carry[slot] = Math.Max(0, amount - damage);
            loss += type == DamageType.Chaos
                ? DamagePlayerChaosOverTime(player, damage, now, stats)
                : DamagePlayerNonChaosOverTime(player, type, damage, now, Get);
        }
        return ActorScale.Saturate(loss);
    }

    static double BaseOverTimeFactor(DamageType type, Func<uint, int> get, bool inCausticCloud, int extra, bool moving)
    {
        long inc = (long)get(Stat.BaseDamageTakenPlusPct) + get(Stat.DegenEffectPlusPct)
            + TypedDotIncreasedPct(type, get, inCausticCloud) + IncomingResourceDefences.IncreasedWhileLeeching(get)
            + extra + (moving && type == DamageType.Physical ? get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) : 0);
        double factor = Math.Max(0, 1 + inc / 100.0);
        if (type == DamageType.Physical)
            factor *= Math.Max(0, 1 - Math.Clamp(ChargeEffects.Reduction(get).Physical, 0, 100) / 100.0);
        else if (DamageTypes.IsElemental(type))
            factor *= Math.Max(0, 1 - Math.Clamp(ChargeEffects.Reduction(get).Elemental, 0, 100) / 100.0);
        if (type is DamageType.Physical or DamageType.Chaos)
            factor *= Math.Max(0, 1 + get(IncomingResourceDefences.UnhingedSaneDamageFinal) / 100.0);
        return factor;
    }

    enum DotShares { Ground, ShiftedPhysical, ShiftedChaos }

    sealed class DotRounding
    {
        public readonly double[]?[] Balances = new double[3][];
        public double[]? Bleed, Poison;
        public long BleedSeries, PoisonSeries;
        public long Revision;
    }

    static readonly Store<Player, DotRounding> DotRoundingByPlayer = new();

    static void ResetDotRounding(Player player)
    {
        player.LightningGroundDotCarry = 0;
        if (DotRoundingByPlayer.TryGetValue(player, out var rounding))
        {
            Array.Clear(rounding.Balances);
            rounding.Bleed = rounding.Poison = null;
        }
    }

    // The resource writer rounds mixed sources together. Keep their fractions across frames so a low-rate type
    // still gets its share of whole points. Slot 5 is for a mod that used an untyped degeneration setter.
    static void ReportDotShares(Player player, DotShares source, ReadOnlySpan<double> amounts, int whole, double now)
    {
        if (whole < 0) return;
        if (!DotRoundingByPlayer.TryGetValue(player, out var rounding)) rounding = DotRoundingByPlayer.GetOrCreateValue(player);
        long revision = GameEvents.PlayerDamageOverTime.Revision;
        if (rounding.Revision != revision)
        {
            Array.Clear(rounding.Balances);
            rounding.Revision = revision;
        }
        var balance = rounding.Balances[(int)source] ??= new double[amounts.Length];
        Span<int> paid = stackalloc int[amounts.Length];
        SplitDotShares(amounts, whole, balance, paid);
        for (int i = 0; i < 5; i++)
            if (paid[i] > 0) GameEvents.RunPlayerDamageOverTime(player, (DamageType)i, paid[i], now);
    }

    static void SplitDotShares(ReadOnlySpan<double> amounts, int whole, double[] balance, Span<int> paid)
    {
        int left = whole;
        for (int i = 0; i < balance.Length; i++)
        {
            balance[i] += amounts[i];
            paid[i] = (int)Math.Clamp(Math.Floor(balance[i]), 0, left);
            balance[i] -= paid[i];
            left -= paid[i];
        }
        while (left > 0)
        {
            int best = 0;
            for (int i = 1; i < balance.Length; i++)
                if (balance[i] > balance[best]) best = i;
            // Normally at most one point per slot remains. A newly attached observer may inherit resource carry.
            int portion = Math.Max(1, left - balance.Length + 1);
            paid[best] += portion;
            balance[best] -= portion;
            left -= portion;
        }
    }

    // The ailment store has already mitigated and rounded the total. Divide it by the
    // mitigated shares before applying type-specific healing, shield bypass and mana rules.
    static int RouteShiftedAilment(Player player, int amount, double at, IReadOnlyDictionary<uint, int> stats,
        double[] weights, bool bleed)
    {
        double total = weights.Sum();
        if (amount <= 0 || total <= 0) return 0;
        var rounding = DotRoundingByPlayer.GetOrCreateValue(player);
        ref var balances = ref (bleed ? ref rounding.Bleed : ref rounding.Poison);
        ref long series = ref (bleed ? ref rounding.BleedSeries : ref rounding.PoisonSeries);
        long current = bleed ? player.IncomingAilments.BleedSeries : player.IncomingAilments.PoisonSeries;
        balances ??= new double[5];
        if (series != current)
        {
            Array.Clear(balances);
            series = current;
        }
        Span<int> paid = stackalloc int[5];
        Span<double> amounts = stackalloc double[5];
        for (int i = 0; i < weights.Length; i++)
        {
            // Drop the old split if a type is now absent or immune.
            if (weights[i] <= 0 && balances[i] != 0) Array.Clear(balances);
            amounts[i] = weights[i] / total * amount;
        }
        SplitDotShares(amounts, amount, balances, paid);
        int life = 0;
        for (int i = 0; i < paid.Length; i++)
            if (paid[i] > 0)
                life += (DamageType)i == DamageType.Chaos
                    ? DamagePlayerChaosOverTime(player, paid[i], at, stats)
                    : DamagePlayerNonChaosOverTime(player, (DamageType)i, paid[i], at, stats.GetValueOrDefault);
        return life;
    }

    static void ReportShiftedDot(Player player, DotShares source, double[]? weights, DamageType fallback,
        int amount, double now)
    {
        if (amount <= 0) return;
        if (weights is null)
        {
            GameEvents.RunPlayerDamageOverTime(player, fallback, amount, now);
            return;
        }
        double total = weights.Sum();
        if (total <= 0) return;
        Span<double> amounts = stackalloc double[5];
        for (int i = 0; i < amounts.Length; i++) amounts[i] = weights[i] / total * amount;
        ReportDotShares(player, source, amounts, amount, now);
    }

    static (double Factor, double[] Weights) OverTimeShiftProfile(
        Player player, DamagePacket unitShift, Func<uint, int> get, HashSet<DamageType> immunities, double now,
        int extra = 0, bool moving = false)
    {
        double total = 0;
        var weights = new double[5];
        foreach (var (type, range) in unitShift.Components)
        {
            if (range.Min <= 0 || immunities.Contains(type)) continue;
            double part = range.Min;
            if (type != DamageType.Physical)
            {
                int res = DamageTakenResistance(player, type) + (type == DamageType.Chaos
                    ? get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0);
                part = DamageModel.Mitigate(part, res, MaxResistance(player, type));
            }
            else part *= MonsterPrideTakenFactorLocked(player, now);
            part *= BaseOverTimeFactor(type, get, type == DamageType.Chaos && player.InCausticCloud, extra, moving)
                * TypedDotFinalFactor(type, get);
            if (part <= 0) continue;
            total += part;
            weights[(int)type] += part;
        }
        return (total, weights);
    }

    static int ApplyShiftedOverTimeDamageLocked(Player player, DamageType source, double rawDamage,
        double from, double until, IReadOnlyDictionary<uint, int> stats, HashSet<DamageType> immunities,
        out int mitigatedTotal, out int chaosHealing, bool deferChaosHealing = false, double[]? typedCarry = null,
        ReadOnlySpan<double> guarded = default, MonsterSiphon? siphon = null)
    {
        mitigatedTotal = chaosHealing = 0;
        if (rawDamage <= 0) return 0;
        int Get(uint key) => stats.GetValueOrDefault(key);
        var shifted = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(source, rawDamage, rawDamage), Get);
        int less = IncomingResourceDefences.LessTakenPct(player.Pools, Get);
        var reduction = ChargeEffects.Reduction(Get);
        double interval = until - from;
        long totalMitigated = 0, lifeDamage = 0;
        foreach (var (type, range) in shifted.Components)
        {
            if (range.Min <= 0 || immunities.Contains(type)) continue;
            double part = guarded.IsEmpty
                ? range.Min * (interval > 0 ? GuardDamageOverTime(player, type).Seconds(from, until) / interval : 1)
                : guarded[(int)type] * range.Min;
            if (part <= 0) continue;
            if (type == DamageType.Physical)
                part *= MonsterPrideTakenFactorLocked(player, until);
            else
            {
                int res = DamageTakenResistance(player, type) + (type == DamageType.Chaos
                    ? Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0);
                part = DamageModel.Mitigate(part, res, MaxResistance(player, type));
            }
            part *= TypedDotFinalFactor(type, Get);
            ref double carry = ref (siphon is not null ? ref siphon.DamageCarry : ref typedCarry is null ? ref player.NonChaosDotTakenCarry : ref typedCarry[(int)type]);
            int whole = PlayerTakenOverTime(player, part, Get, ref carry, less,
                typedIncreasedPct: TypedDotIncreasedPct(type, Get, type == DamageType.Chaos && player.InCausticCloud)
                    + (type == DamageType.Physical && player.Walk.Moving(until) ? Get(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) : 0),
                reductionPct: type switch
                {
                    DamageType.Physical => reduction.Physical,
                    DamageType.Fire or DamageType.Cold or DamageType.Lightning => reduction.Elemental,
                    _ => 0,
                },
                finalTakenPct: type is DamageType.Physical or DamageType.Chaos ? Get(IncomingResourceDefences.UnhingedSaneDamageFinal) : 0);
            if (whole <= 0) continue;
            if (siphon is null || (type == DamageType.Chaos ? !deferChaosHealing : !ConvertsElementalDamageToHealing(type, Get)))
                totalMitigated += whole;
            if (type == DamageType.Chaos && deferChaosHealing)
            {
                chaosHealing = whole;
                continue;
            }
            lifeDamage += type == DamageType.Chaos
                ? DamagePlayerChaosOverTime(player, whole, until, stats)
                : DamagePlayerNonChaosOverTime(player, type, whole, until, Get);
        }
        mitigatedTotal = (int)Math.Min(int.MaxValue, totalMitigated);
        return (int)Math.Min(int.MaxValue, lifeDamage);
    }
}
