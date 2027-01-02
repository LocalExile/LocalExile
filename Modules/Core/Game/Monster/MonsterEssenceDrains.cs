using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

static partial class Game
{
    /// <summary>BuffDefinitions row 503 <c>siphon_damage</c>.</summary>
    internal const ushort EssenceDrainBuffRow = 503;
    internal const int MercenaryEssenceDrainEffect = 5514;

    internal sealed class MonsterSiphon(SpawnedMonster caster, double started, int recoveryPermyriad)
    {
        public readonly SpawnedMonster Caster = caster;
        public readonly double Started = started;
        public readonly int RecoveryPermyriad = recoveryPermyriad;
        public double DamageCarry, RecoveryCarry;
    }

    static bool HasHostileSiphon(Player player, double now)
    {
        if (!DebuffsOf.TryGetValue(player, out var set)) return false;
        lock (set)
            return ReferenceEquals(set.GameArea, player.Area) && set.SiphonUntil > now;
    }

    // The mercenary Essence Drain hit's debuff spec: scaled at hit time from the caster's effects (OverTime covers
    // global, chaos, DoT and DoT-multiplier plus the monster's rarity/map modifiers; spell/area/with-spells terms
    // are added here), with duration through SkillDurationModifiers.
    internal static MonsterDebuffSpec? MercenaryEssenceDrainDebuff(Player player, SpawnedMonster monster)
    {
        var own = NativeMonsterSkillStats(SkillsFor(player), MercenaryEssenceDrainEffect, monster.Level);
        if (own is null) return null;
        int Own(uint key) => own.GetValueOrDefault(key);
        int basis = Own(Stat.BaseChaosDamageToDealPerMinute);
        if (basis <= 0) return null;
        var effects = monster.Effects;
        var merged = MergeSkillStats(effects.Stats, own);
        int Get(uint key) => merged.GetValueOrDefault(key);
        if (DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) return null;
        int ownIncrease = (int)Math.Round(DamageStats.GlobalDamageIncrease(Own) + Own(Stat.ChaosDamagePlusPct)
            + Own(Stat.DamageOverTimePlusPct) + Own(Stat.ChaosDamageOverTimePlusPct));
        int increased = ownIncrease
            + (int)Math.Round((Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0)
                + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.EssenceDrainDamagePlusPct)
                + (SkillsFor(player).HasType(MercenaryEssenceDrainEffect, "Area") ? Get(Stat.AreaDamagePlusPct) : 0));
        double dps = effects.OverTime(basis, DamageType.Chaos, increased)
            * OverTimeDotCorrection(effects, DamageType.Chaos,
                (double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells));
        dps = new SkillDamageContext(SkillHitKind.Spell, merged).OverTime(new(DamageType.Chaos, dps, 1)).DamagePerSecond;
        if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            dps *= PlayerHitDamage.SpellDamageMore(Get, DamageTypeHistory.Chaos);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            key => effects[key], Own) * Math.Max(0, 1 + Get(Stat.SiphonDurationPlusPct) / 100d);
        int perMinute = (int)Math.Clamp(Math.Round(dps), 0, int.MaxValue);
        return perMinute > 0 && seconds > 0
            ? new(EssenceDrainBuffRow, new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute }, seconds)
            : null;
    }

    static int StepHostileSiphonLocked(Player player, double from, double until, IReadOnlyDictionary<uint, int> stats,
        DamageTakenWindow lethe, int previousLifeDamage, out int dealt, out int chaosHealing)
    {
        dealt = chaosHealing = 0;
        if (player.Immune || InGracePeriod(player) || HardcoreProgressBlocked(player)
            || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0
            || !DebuffsOf.TryGetValue(player, out var set)) return 0;
        List<PlayerDebuff>? activeSiphons = null;
        lock (set)
        {
            if (!ReferenceEquals(set.GameArea, player.Area) || set.SiphonUntil <= from) return 0;
            for (int i = 0; i < set.Active.Count; i++)
            {
                var debuff = set.Active[i];
                if (debuff.Siphon is not null && debuff.Until > from)
                    (activeSiphons ??= []).Add(debuff);
            }
        }
        if (activeSiphons is null) return 0;
        int lifeDamage = 0;
        foreach (var debuff in activeSiphons)
        {
            if (debuff.Siphon is not { } siphon || debuff.Until <= from) continue;
            double start = Math.Max(from, siphon.Started);
            double end = Math.Min(until, debuff.Until);
            double raw = debuff.Stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute) / 60d * lethe.Seconds(start, end);
            if (raw <= 0) continue;
            bool healsChaos = PlayerDamageTaken.IsHealingChaosOverTime(player, end, stats.GetValueOrDefault);
            int life = ApplyShiftedOverTimeDamageLocked(player, DamageType.Chaos, raw, start, end, stats,
                PlayerImmunities(player, stats), out int damage, out int healing, deferChaosHealing: healsChaos, siphon: siphon);
            long remainingLife = Math.Max(0, (long)player.PlayerLife - previousLifeDamage - lifeDamage);
            int creditedDamage = damage - (int)Math.Min(damage, Math.Max(0, life - remainingLife));
            dealt = ActorScale.Saturate((long)dealt + damage);
            chaosHealing = ActorScale.Saturate((long)chaosHealing + healing);
            lifeDamage = ActorScale.Saturate((long)lifeDamage + life);
            var caster = siphon.Caster;
            if (creditedDamage <= 0 || siphon.RecoveryPermyriad <= 0
                || !MonsterPresent(player, debuff.Caster, caster)) continue;
            // Recovery loops run per damaged player; serialize the shared caster's life update and publish it to
            // every client through the area's Life component instead of one connection's session.
            lock (caster)
            {
                if (!MonsterPresent(player, debuff.Caster, caster) || caster.Dead || caster.Life == 0
                    || caster.Effects[Stat.CannotRecoverLife] != 0) continue;
                if (caster.Life >= caster.MaxLife) { siphon.RecoveryCarry = 0; continue; }
                siphon.RecoveryCarry += creditedDamage * (siphon.RecoveryPermyriad / 10_000d);
                long room = (long)caster.MaxLife - caster.Life;
                uint recovered = (uint)Math.Min(Math.Max(0L, room), Math.Floor(siphon.RecoveryCarry));
                if (recovered == 0) continue;
                caster.Life = (uint)Math.Min(caster.MaxLife, (long)caster.Life + recovered);
                siphon.RecoveryCarry = caster.Life >= caster.MaxLife ? 0 : Math.Max(0, siphon.RecoveryCarry - recovered);
                System.Diagnostics.Debug.Assert(caster.Life <= caster.MaxLife);
                player.Area.Life.Set(debuff.Caster, AreaLife.LifePool, caster.Life);
            }
        }
        return lifeDamage;
    }

    // The "more" support stats that scale Essence Drain's debuff: a projectile spell's chaos damage over time.
    static readonly uint[] EssenceDrainSupportMore =
    [
        Stat.SupportControlledDestructionSpellDamagePlusPctFinal, Stat.SupportVoidManipulationChaosDamagePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal, Stat.SupportEfficacySpellDamagePlusPctFinal,
        Stat.SupportEfficacyDamageOverTimePlusPctFinal, Stat.SupportPhysChaosProjectileChaosDamageOverTimePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal, Stat.SupportDivineCryDamagePlusPctFinal,
        Stat.SupportCrabTotemDamagePlusPctFinal,
    ];

    /// <summary>Essence Drain (GrantedEffects <c>EssenceDrain</c>) and its transfigured versions: the debuff one projectile
    /// hit puts on the monster; null for any other skill. Its damage is base_chaos_damage_to_deal_per_minute (the gem level's
    /// resolved value) with the increases a spell's chaos damage over time takes (its implicit
    /// spell_damage_modifiers_apply_to_skill_dot admits spell damage; it is not area damage, and projectile damage does not
    /// apply to its damage over time), essence_drain_damage_+%, the supports' more multipliers and the damage over time
    /// multipliers. Duration: base_skill_effect_duration with skill effect duration and siphon_duration_+%.
    /// siphon_life_leech_from_damage_permyriad supplies regeneration from the debuff's unmitigated damage rate. Of Desperation also loses
    /// Life and Energy Shield as its debuff deals damage.</summary>
    static double EssenceDrainDps(Player player, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> merged, bool isTotem, bool? placedMine, double seconds,
        IReadOnlyDictionary<uint, int>? actualCaster = null, IReadOnlyDictionary<uint, int>? ownerStats = null)
    {
        var damageContext = new SkillDamageContext(SkillHitKind.Spell, playerStats);
        if (damageContext.Suppressed) return 0;
        int Get(uint k) => merged.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);

        double perSecond = Get(Stat.BaseChaosDamageToDealPerMinute) / 60.0;
        if (!(perSecond > 0) || DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells)
            + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.EssenceDrainDamagePlusPct);
        double leechMore = actualCaster is null && placedMine is null && !isTotem ? EnergyLeechDotMore(player, Own) : 1;
        double more = EssenceDrainSupportMore.Aggregate(leechMore,
            (m, name) => m * DamageFactor(Own(name)));
        if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            more *= PlayerHitDamage.SpellDamageMore(Player, DamageTypeHistory.Chaos);
        if (placedMine is { } mine)
        {
            increased += Get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct)
                + (double)Get(Stat.TrapOrMineDamagePlusPct);
            more *= Math.Max(0, 1 + Own(Stat.SupportTrapAndMineDamagePlusPctFinal) / 100.0)
                * ChaosProjectilePlacementMore(Own, mine);
        }
        if (isTotem)
        {
            increased += Get(Stat.TotemDamagePlusPct);
            more *= TotemDamageMorePerAllowance(player, effect, own, ownerStats ?? CharacterPlayerStats(player),
                Get(Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem));
        }
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100.0;
        double dps = perSecond * Math.Max(0, 1 + increased / 100.0) * more * Math.Max(0, multiplier)
            * GhorrDotMore(player, skillId) * Game.SupportedDotMore(DamageType.Chaos, Get, lifetap: false);
        return damageContext.OverTime(new(DamageType.Chaos, dps, seconds)).DamagePerSecond;
    }

    internal static MonsterEssenceDrain.Cast? EssenceDrainCast(Player player, ushort skillId, int effect,
        SupportedGem? capturedSkill = null, IReadOnlyDictionary<uint, int>? actualCaster = null,
        bool? placedMine = null,
        TotemState.Totem? castingTotem = null)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (id is not ("EssenceDrain" or "EssenceDrainAltX" or "EssenceDrainAltY" or "EssenceDrainRoyale")) return null;
        var playerStats = actualCaster ?? CharacterPlayerStats(player);
        var own = (capturedSkill ?? SupportedSkill(player, skillId)).Stats;
        var merged = MergeSkillStats(playerStats, own);
        int Get(uint k) => merged.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own)
            * Math.Max(0, 1 + Get(Stat.SiphonDurationPlusPct) / 100.0);
        double dps = EssenceDrainDps(player, skillId, effect, playerStats, own, merged,
            castingTotem is not null, placedMine, seconds, actualCaster);
        if (dps <= 0) return null;
        return new(dps, seconds, Math.Max(0, Get(Stat.SiphonLifeLeechFromDamagePermyriad)), skillId, player)
        {
            Loot = KillLootSupport.Read(own),
            FromProxy = castingTotem is not null || placedMine.HasValue,
            CanSpread = id != "EssenceDrainAltY",
            CastingTotem = castingTotem,
            LossPermyriad = id == "EssenceDrainAltX" && placedMine is null ? Math.Max(0, Own(Stat.EssenceDrainLoseLifeFromDamagePermyriad)) : 0,
        };
    }

    static double EnergyLeechDotMore(Player player, Func<uint, int> own)
    {
        int full = own(Stat.SupportEnergyShieldLeechDamagePlusPctOnFullEnergyShieldFinal);
        int leeching = own(Stat.SupportEnergyShieldLeechDamagePlusPctWhileLeechingEnergyShieldFinal);
        if (full == 0 && leeching == 0) return 1;
        var state = LeechContext(player);
        return DamageFactor(state.FullEnergyShield ? full : 0) * DamageFactor(state.EnergyShield ? leeching : 0);
    }

    static double ChaosProjectilePlacementMore(Func<uint, int> own, bool mine) => mine
        ? Math.Max(0, 1 + own(Stat.SupportGemMineDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + own(Stat.SupportRemoteMine2DamagePlusPctFinal) / 100d)
        : Math.Max(0, 1 + own(Stat.SupportTrapDamagePlusPctFinal) / 100d);

    /// <summary>A projectile hit that the monster survived: puts the shot's Essence Drain debuff on it.</summary>
    public static void EssenceDrainOnHitLocked(uint id, SpawnedMonster m, MonsterEssenceDrain.Cast cast, double now)
    {
        m.EssenceDrain.SetExpiryRate(now, m.RecipientDebuffRate);
        m.EssenceDrain.Apply(now, cast);
        if (m.ActiveArea is { } area) Activities.GetOrCreateValue(area).ObserveDots(id, m);
        Console.WriteLine($"[gateway] essence drain: hit 0x{id:x} ({m.Label}), {cast.DamagePerSecond:0.#}/s for " +
            $"{cast.Seconds:0.##} s, {cast.PlayerRegenerationPerSecond:0.##}/s base regeneration");
    }

    // A totem's, trap's or mine's shot scales the debuff by its own damage over time factor.
    static MonsterEssenceDrain.Cast ShotEssenceDrain(ProjectileOffense shot, MonsterEssenceDrain.Cast drain) =>
        shot.FromTotem || shot.FromTrapOrMine
            ? drain with { DamagePerSecond = drain.DamagePerSecond * shot.DotProfileMore, FromProxy = true } : drain;

    /// <summary>An enemy caught in the projectile's burst takes the debuff without being hit.</summary>
    static ProjectileHitResult EssenceDrainBurstLocked(uint id, SpawnedMonster m, ProjectileOffense shot, double now)
    {
        if (shot.EssenceDrain is not { } drain || !m.Hostile || m.OwnerId is not null || m.Invulnerable
            || m.Effects[Stat.BaseCannotBeDamaged] != 0) return ProjectileHitResult.Miss;
        EssenceDrainOnHitLocked(id, m, ShotEssenceDrain(shot, drain), now);
        return ProjectileHitResult.Hit;
    }

    sealed class SiphonRegeneration { public double Earned; }
    static readonly RuleTable<Player, SiphonRegeneration> SiphonRegenerationByPlayer = new();
    sealed class SiphonPulses(double start, long next)
    {
        public readonly double Start = start;
        public long Next = next;
        public readonly List<(long Pulse, double Rate)> Samples = [];
    }
    static readonly RuleTable<GameArea, Dictionary<Player, SiphonPulses>> SiphonPulsesByArea = new();

    static double RecoveryMasteryPulseAt(double start, long pulse) => start + 4d * pulse;

    static long NextRecoveryMasteryPulse(double start, double after)
    {
        long pulse = 1 + (long)Math.Floor(Math.Max(0, after - start) / 4);
        if (pulse > 1 && RecoveryMasteryPulseAt(start, pulse - 1) > after) return pulse - 1;
        return RecoveryMasteryPulseAt(start, pulse) > after ? pulse : pulse + 1;
    }

    static void ScheduleSiphonPulse(Player player, double? start, long next = 0)
    {
        if (start is not double at)
        {
            if (SiphonPulsesByArea.TryGetValue(player.Area, out var active)) active.Remove(player);
            return;
        }

        var watchers = SiphonPulsesByArea.GetOrCreateValue(player.Area);
        if (!watchers.TryGetValue(player, out var pulses) || pulses.Start != at) watchers[player] = new(at, next);
        else
        {
            if (pulses.Samples.Count > 0 && pulses.Samples[0].Pulse < next)
                pulses.Samples.RemoveAll(sample => sample.Pulse < next);
            pulses.Next = Math.Max(pulses.Next, next);
        }
    }

    // Monster ailments can discard debuffs before the resource step settles an earlier mastery pulse.
    static void CaptureSiphonPulsesBefore(GameArea area, double until)
    {
        if (!SiphonPulsesByArea.TryGetValue(area, out var watchers)) return;
        foreach (var (caster, pulses) in watchers)
        {
            if (!ReferenceEquals(caster.Area, area) || caster.Closed || caster.LeavingArea
                || caster.PlayerLife == 0)
            {
                watchers.Remove(caster);
                continue;
            }
            if (caster.Paused) continue;
            double at = RecoveryMasteryPulseAt(pulses.Start, pulses.Next);
            while (at < until)
            {
                pulses.Samples.Add((pulses.Next, SiphonRegenerationRate(caster, at)));
                at = RecoveryMasteryPulseAt(pulses.Start, ++pulses.Next);
            }
        }
    }

    static void CreditSiphonRegenerationLocked(Player runner, Player? caster, double amount)
    {
        if (!(amount > 0) || DotOwner(runner, caster) is not { } owner) return;
        if (ReferenceEquals(runner, owner))
        {
            AccrueSiphonRegenerationLocked(owner, amount);
            return;
        }

        var instance = owner.Instance;
        int epoch = owner.ProjectileEpoch;
        owner.KillShares.Enqueue(_ =>
        {
            using (ProjectileMutation(owner))
                if (owner.ProjectileActive(epoch) && ReferenceEquals(owner.Instance, instance))
                    AccrueSiphonRegenerationLocked(owner, amount);
            return Task.CompletedTask;
        });
    }

    static void AccrueSiphonRegenerationLocked(Player player, double amount)
    {
        if (!player.Closed && !player.LeavingArea && !player.Paused && player.PlayerLife > 0)
            SiphonRegenerationByPlayer.GetOrCreateValue(player).Earned += amount;
    }

    static (double Life, double EnergyShield) TakeSiphonRegenerationLocked(Player player, Func<uint, int> get, double factor)
    {
        if (!SiphonRegenerationByPlayer.TryGetValue(player, out var recovery) || recovery.Earned <= 0) return default;
        double earned = recovery.Earned;
        recovery.Earned = 0;
        return PanelStats.FlatLifeRegeneration(get, earned, factor);
    }

    static double SiphonLifeRegenerationRate(Player player, double start, long pulse, double at,
        Func<uint, int> get, double factor)
    {
        if (!MonsterEssenceDrain.AnyApplied) return 0;
        if (SiphonPulsesByArea.TryGetValue(player.Area, out var watchers)
            && watchers.TryGetValue(player, out var pulses) && pulses.Start == start)
            foreach (var sample in pulses.Samples)
                if (sample.Pulse == pulse) return PanelStats.FlatLifeRegeneration(get, sample.Rate, factor).Life;
        return PanelStats.FlatLifeRegeneration(get, SiphonRegenerationRate(player, at), factor).Life;
    }

    static double SiphonRegenerationRate(Player player, double at)
    {
        double rate = 0;
        foreach (var monster in player.Area.Monsters.Values)
            if (!monster.Invulnerable
                && ((!monster.Dead && monster.Life > 0) || monster.LastLifeEndedAt > at)
                && monster.EssenceDrain.ActiveAt(at) is { PlayerRegenerationPerSecond: > 0 } cast
                && ReferenceEquals(cast.Caster, player))
                rate += cast.PlayerRegenerationPerSecond;
        return rate;
    }

    // Shows the debuff while the monster has it, with the time left of its last instance, and ends it after.
    static void ShowEssenceDrain(Player player, uint id, SpawnedMonster m)
    {
        var drain = m.EssenceDrain;
        if (m.Dead || m.Life == 0 || drain.Idle || drain.Active is not { } active)
            EndDot(player, id, ref drain.Buff, drain.BuffSource);
        else if (drain.Buff is null || drain.Until > drain.BuffUntil
            || active.SourceId != 0 && active.SourceId != drain.BuffSource)
        {
            drain.BuffUntil = drain.Until;
            uint source = active.SourceId != 0 ? active.SourceId : active.Caster?.Id ?? player.Id;
            ShowDot(player, id, ref drain.Buff, ref drain.BuffSource, new(EssenceDrainBuffRow, source,
                active.SkillId, U68: Buff.Seconds(drain.Until - ProjectileWorldTime(player))));
        }
    }

    sealed class EssenceDrainLoss { public double Fraction; }
    static readonly RuleTable<Player, EssenceDrainLoss> EssenceDrainLosses = new();
    static readonly RuleTable<TotemState.Totem, EssenceDrainLoss> TotemEssenceDrainLosses = new();

    static void ApplyTotemEssenceDrainLossLocked(Player owner, TotemState.Totem totem, double amount)
    {
        double now = AreaTime(owner);
        if (!totem.Alive(now) || !owner.Totems.Living(now).Contains(totem)) return;
        var loss = TotemEssenceDrainLosses.GetOrCreateValue(totem);
        double total = loss.Fraction + amount;
        double spent = Math.Floor(total);
        loss.Fraction = total - spent;
        if (TotemVitality.TryGetValue(totem, out var vitality))
            vitality.Shield.Spend((uint)Math.Min(vitality.Shield.Current, spent));
        totem.Life -= (uint)Math.Min(totem.Life, spent);
        if (totem.Life != 0) return;
        totem.DiedAt = now;
        TotemsDiedLocked(owner, now, CharacterPlayerStats(owner));
    }

    static (int? DeathEpoch, bool EsSpent) CreditEssenceDrainLossLocked(Player runner, Player? caster, double amount)
    {
        if (!(amount > 0) || DotOwner(runner, caster) is not { } owner) return (null, false);
        if (ReferenceEquals(runner, owner))
            return ApplyEssenceDrainLossLocked(owner, amount);
        var instance = owner.Instance;
        int epoch = owner.ProjectileEpoch;
        owner.KillShares.Enqueue(async _ =>
        {
            int? deathEpoch = null;
            bool esSpent = false;
            using (ProjectileMutation(owner))
                if (owner.ProjectileActive(epoch) && ReferenceEquals(owner.Instance, instance))
                    (deathEpoch, esSpent) = ApplyEssenceDrainLossLocked(owner, amount);
            if (deathEpoch is int lethalEpoch)
                await PlayerDiedAtEpoch(owner, "0x0055 Essence Drain life loss", lethalEpoch,
                    deathKind: InstanceProtocol.DeathKindDegen, cause: DeathCause.EssenceDrain);
            if (esSpent || deathEpoch is not null)
                await SendPlayerEnergyShield(owner);
        });
        return (null, false);
    }

    static (int? DeathEpoch, bool EsSpent) ApplyEssenceDrainLossLocked(Player player, double amount)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Immune
            || HardcoreProgressBlocked(player))
            return (null, false);
        var loss = EssenceDrainLosses.GetOrCreateValue(player);
        double total = loss.Fraction + amount;
        double whole = Math.Floor(total);
        loss.Fraction = total - whole;
        if (whole <= 0) return (null, false);
        uint spend = (uint)Math.Min(uint.MaxValue, whole);
        player.PlayerLife = VaalImmortalCallLife(player, player.PlayerLife - Math.Min(spend, player.PlayerLife), AreaTime(player));
        uint esSpend = Math.Min(spend, player.EnergyShield.Current);
        if (esSpend > 0) player.EnergyShield.Spend(esSpend);
        TrimLeechLocked(player);
        if (player.PlayerLife != 0) return (null, esSpend > 0);
        player.InvalidateIncomingHits();
        ClearWardBreakOnDeath(player);
        RecordHardcoreDeath(player);
        loss.Fraction = 0;
        return (player.IncomingHitEpoch, esSpend > 0);
    }

    internal static async Task TickEssenceDrains(Player player)
    {
        if (!MonsterEssenceDrain.AnyApplied) return;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, int Damage, Player? Owner)>();
        double regeneration = 0;
        int? runnerDeathEpoch = null;
        bool runnerEsSpent = false;
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea) return;
            double now = ProjectileWorldTime(player);
            CaptureSiphonPulsesBefore(player.Area, now);
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (m.EssenceDrain.Idle)
                {
                    ShowEssenceDrain(player, id, m);
                    continue;
                }
                if (m.Dead || m.Life == 0)
                {
                    m.EssenceDrain.Clear();
                    ShowEssenceDrain(player, id, m);
                    continue;
                }
                if (m.NonTargetable)
                {
                    m.EssenceDrain.Advance(now, 0);
                    ShowEssenceDrain(player, id, m);
                    continue;
                }
                // The kill belongs to the instance whose damage crossed the monster's remaining life.
                double before = m.Life, sum = 0;
                var cuts = MonsterDotTakenBoundaries(m, m.EssenceDrain.AccruedThrough, now);
                List<(MonsterEssenceDrain.Cast Cast, double Damage)>? losses = null;
                List<(Action<double> Recover, double Life)>? recoveries = null;
                var (damage, _) = m.EssenceDrain.Advance(now,
                    cuts is null ? MonsterDotTaken(m, DamageType.Chaos, Math.BitDecrement(now)) : 0,
                    (_, dealt, _) => sum += dealt,
                    cuts is null ? null : (_, end) => MonsterDotTaken(m, DamageType.Chaos, Math.BitDecrement(end)),
                    ChaosDamageToKill(m), m.Invulnerable ? null : (cast, earned) =>
                    {
                        // An invulnerable target grants none (SiphonRegenerationRate skips it the same way).
                        if (cast.RecoverLife is { } recover) (recoveries ??= []).Add((recover, earned));
                        else
                        {
                            CreditSiphonRegenerationLocked(player, cast.Caster, earned);
                            regeneration += earned;
                        }
                    }, cast => cast.Caster is { } caster && ReferenceEquals(caster.Area, player.Area)
                        ? RavenousDealtFactor(caster, m) : 1,
                    m.Invulnerable ? null : (cast, basis) => (losses ??= []).Add((cast, basis)), cuts, out var winner);
                ShowEssenceDrain(player, id, m);
                ApplyLosses();
                if (damage <= 0) continue;
                // Its damage, Rampage, Vaal soul and kill go to that instance's owner, never to this connection for running
                // the world; with the owner gone, the death without any player's on-kill effects.
                var owner = DotOwner(player, winner?.Caster);
                uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, m);
                int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, chaos: true, AreaTime(player));
                bool stageStarts = false;
                if (lifeDamage > 0)
                    (m.Life, stageStarts) = owner is null ? TakeAreaDamageLocked(player.Area, m, lifeDamage, now)
                        : TakeOwnerDamageLocked(owner, m, lifeDamage);
                if (recoveries is not null && m.Life < before)
                {
                    double applied = sum > 0 ? Math.Clamp((before - m.Life) / sum, 0, 1) : 1;
                    foreach (var (recover, life) in recoveries) recover(life * applied);
                }
                m.Aggro = m.Life > 0;
                if (m.Life == 0)
                {
                    CommitDotDeathLocked(player.Area, id, m, m.EssenceDrain.DamageLootAt, m.EssenceDrain.DamageLoot);
                    m.LastHitBy = owner;
                    if (owner is not null) CollectVaalSoulAtDeathLocked(owner, m);
                    else CollectPartyVaalSoulsAtDeathLocked(player, m, winner?.Caster);
                    TryProliferateIgniteOnDotKillLocked(player, owner, m, now, m.EssenceDrain.DamageLootAt);
                    m.EssenceDrain.Clear();
                    ShowEssenceDrain(player, id, m);
                }
                ReportMonsterDotLocked(owner ?? player, id, m, DamageType.Chaos, damage, (uint)before, shieldBefore, now);
                hits.Add((id, m, m.Life, damage, owner));
                if (stageStarts) CommitBossStage(player, id, m, now);

                void ApplyLosses()
                {
                    if (losses is null) return;
                    foreach (var (cast, basis) in losses)
                    {
                        double loss = basis * cast.LossPermyriad / 10_000d;
                        if (cast.CastingTotem is { } totem)
                        {
                            if (DotOwner(player, cast.Caster) is { } totemOwner)
                                ApplyTotemEssenceDrainLossLocked(totemOwner, totem, loss);
                            continue;
                        }
                        var (deathEpoch, esSpent) = CreditEssenceDrainLossLocked(player, cast.Caster, loss);
                        if (deathEpoch is int lethal) runnerDeathEpoch = lethal;
                        runnerEsSpent |= esSpent;
                    }
                }
            }
        }
        if (runnerDeathEpoch is int runnerLethalEpoch)
            await PlayerDiedAtEpoch(player, "0x0055 Essence Drain life loss", runnerLethalEpoch,
                deathKind: InstanceProtocol.DeathKindDegen, cause: DeathCause.EssenceDrain);
        if (runnerEsSpent || runnerDeathEpoch is not null)
            await SendPlayerEnergyShield(player);
        foreach (var (id, m, life, damage, owner) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            if (life == 0 && DotDeathKind(m, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                        orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u),
                    $"0x01b1 monster 0x{id:x} ({m.Label}) died of essence drain");
            else
                Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) died of essence drain" : null);
            if (life == 0)
            {
                Console.WriteLine($"[gateway] essence drain killed 0x{id:x} ({m.Label})");
                if (owner is not null) await DotKilled(player, id, m);
                else await MonsterKilled(player, id, m, byMinion: true);
            }
        }
        // One log line a second at most: the damage and base regeneration accrued since the last line.
        if (hits.Count == 0) return;
        essenceDrainLogDamage += hits.Sum(h => (long)h.Damage);
        essenceDrainLogRegeneration += regeneration;
        double clock = AreaTime(player);
        if (clock - essenceDrainLogAt < 1) return;
        Console.WriteLine($"[gateway] essence drain ticks: {essenceDrainLogDamage} damage, {essenceDrainLogRegeneration:0.##} " +
            $"base regeneration over {Math.Min(clock - essenceDrainLogAt, 99):0.#} s (player life {player.PlayerLife}/{player.PlayerMaxLife})");
        essenceDrainLogAt = clock;
        essenceDrainLogDamage = 0;
        essenceDrainLogRegeneration = 0;
    }

    static double essenceDrainLogAt, essenceDrainLogRegeneration;
    static long essenceDrainLogDamage;
}
