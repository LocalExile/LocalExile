public static partial class Game
{
    const string TakenProjectileDamage = "have_taken_projectile_damage_recently";
    const string EnemyAttackHit = "have_been_hit_by_an_attack_recently";

    sealed class OnHitMovementRoll
    {
        public int Minimum, Maximum, Roll, Epoch;
    }
    static readonly RuleTable<Player, OnHitMovementRoll> OnHitMovementRolls = new();

    static void AddOnHitMovementStats(Player player, Dictionary<uint, int> stats)
    {
        int minimum = stats.GetValueOrDefault(Stat.MinimumRandomMovementVelocityPlusPctWhenHit);
        int maximum = stats.GetValueOrDefault(Stat.MaximumRandomMovementVelocityPlusPctWhenHit);
        if (player.PlayerLife == 0 || minimum > maximum || minimum == 0 && maximum == 0)
        {
            if (OnHitMovementRolls.TryGetValue(player, out _)) OnHitMovementRolls.Remove(player);
            return;
        }
        var state = OnHitMovementRolls.GetOrCreateValue(player);
        if (state.Minimum != minimum || state.Maximum != maximum || state.Epoch != player.IncomingHitEpoch)
        {
            state.Minimum = minimum;
            state.Maximum = maximum;
            state.Epoch = player.IncomingHitEpoch;
            state.Roll = 0;
        }
        uint speed = Stat.BaseMovementVelocityPlusPct;
        if (state.Roll != 0) stats[speed] = ActorScale.Saturate((long)stats.GetValueOrDefault(speed) + state.Roll);
    }

    static void RollMovementOnHitLocked(Player player)
    {
        if (player.PlayerLife == 0 || !OnHitMovementRolls.TryGetValue(player, out var state)
            || state.Epoch != player.IncomingHitEpoch) return;
        int roll = (int)AreaRng(player).NextInt64(state.Minimum, (long)state.Maximum + 1);
        if (roll == state.Roll) return;
        state.Roll = roll;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
    }

    sealed class FragileRegrowth
    {
        public double Started;
        public int Epoch, Count;
        public bool ResetOnHit;
    }
    static readonly RuleTable<Player, FragileRegrowth> FragileRegrowths = new();
    const ushort FragileRegrowthBuffRow = 1554;

    static void AddFragileRegrowthStats(Player player, Dictionary<uint, int> stats)
    {
        int maximum = stats.GetValueOrDefault(Stat.BaseMaximumFragileRegrowth);
        int perSecond = stats.GetValueOrDefault(Stat.GainXFragileRegrowthPerSecond);
        if (player.PlayerLife == 0 || maximum <= 0 || perSecond <= 0)
        {
            if (FragileRegrowths.TryGetValue(player, out _)) FragileRegrowths.Remove(player);
            return;
        }
        double now = AreaTime(player);
        var state = FragileRegrowths.GetValue(player, _ => new() { Started = now, Epoch = player.IncomingHitEpoch });
        if (state.Epoch != player.IncomingHitEpoch)
        {
            state.Epoch = player.IncomingHitEpoch;
            state.Started = now;
        }
        state.ResetOnHit = stats.GetValueOrDefault(Stat.LoseAllFragileRegrowthWhenHit) != 0;
        double seconds = Math.Floor(Math.Max(0, now - state.Started));
        state.Count = (int)Math.Min(maximum, seconds * perSecond);
        if (state.Count < maximum) StatsChangeAt(state.Started + seconds + 1, () => AreaTime(player));
        stats[Stat.VirtualMaximumFragileRegrowth] = maximum;
        stats[Stat.CurrentFragileRegrowth] = state.Count;
        uint regeneration = Stat.LifeRegenerationRatePerMinutePct;
        stats[regeneration] = ActorScale.Saturate(stats.GetValueOrDefault(regeneration)
            + (long)state.Count * stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePctPerFragileRegrowth));
    }

    static void ResetFragileRegrowthOnHitLocked(Player player, double now)
    {
        if (!FragileRegrowths.TryGetValue(player, out var state) || !state.ResetOnHit) return;
        state.Count = 0;
        state.Started = now;
        player.Area.Buffs.Clear(player.Id, FragileRegrowthBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static void PresentFragileRegrowth(Player player)
    {
        if (FragileRegrowths.TryGetValue(player, out var state) && state.Count > 0 && player.PlayerLife > 0)
            player.Area.Buffs.Keep(player.Id, new(FragileRegrowthBuffRow, player.Id));
        else player.Area.Buffs.Clear(player.Id, FragileRegrowthBuffRow, player.Id);
    }

    static double WindDancerHitFactor(Player player, bool attack, double now, IReadOnlyDictionary<uint, int> stats)
        => !attack || stats.GetValueOrDefault(Stat.KeystoneWindDancer) == 0 ? 1
            : player.RecentEvents.Happened(EnemyAttackHit, now) ? 1.2 : .8;

    sealed record ChannelHitSupport(int Generation, PlayerInventories Items, long ItemChanges, CharacterStats.Pools Pools,
        object? PublishedSkills, long ExtraModsRevision, long RequirementsRevision, double Factor)
    {
        public bool Current(Player player, ChannelPaymentReceipt paid, PlayerInventories? items) =>
            Generation == paid.Generation && ReferenceEquals(items, Items) && Items.Changes == ItemChanges
            && ReferenceEquals(player.Pools, Pools) && ReferenceEquals(player.PlayerSkillsCache, PublishedSkills)
            && ExtraModsRevision == GameEvents.ItemExtraMods.Revision && RequirementsRevision == GameEvents.RequirementExemptions.Revision;
    }
    static readonly RuleTable<Player, ChannelHitSupport> ChannelHitSupports = new();

    static double CaptureChannelHitSupport(Player player, ChannelPaymentReceipt paid, SupportedGem skill, PlayerInventories items)
    {
        int pct = skill.Effect == paid.Effect && skill.RequirementsMet
            ? skill.Stats.GetValueOrDefault(Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling) : 0;
        double factor = Math.Max(0, 1 + pct / 100d);
        ChannelHitSupports.AddOrUpdate(player, new(paid.Generation, items, items.Changes, player.Pools, player.PlayerSkillsCache,
            GameEvents.ItemExtraMods.Revision, GameEvents.RequirementExemptions.Revision, factor));
        return factor;
    }

    // Keep the paid skill's factor until its source changes. A hit can arrive after a socket change and before
    // the next skill publication, or outside area frames where a SupportedSkill lookup builds the entire skill.
    public static double InfusedChannellingHitFactor(Player player, double now)
    {
        if (player.PaidChannel is not { } paid) return 1;
        var items = PlayerInventories.Current(CharacterName(player));
        double factor = ChannelHitSupports.TryGetValue(player, out var kept) && kept.Current(player, paid, items)
            ? kept.Factor : CaptureChannelHitSupport(player, paid, BaseSupportedSkill(player, paid.Skill), items ?? ItemsOf(player));
        return factor != 1 && ChannelPaymentActionCurrent(player, paid, now) ? factor : 1;
    }

    static void AdrenalineOnStunLocked(Player player, double now, double seconds, IReadOnlyDictionary<uint, int> stats)
    {
        const uint source = Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou;
        int millisecondsPerGroup = stats.GetValueOrDefault(source);
        if (millisecondsPerGroup <= 0) return;
        int milliseconds = (int)Math.Min(int.MaxValue, Math.Floor(seconds * 10 + 1e-6) * millisecondsPerGroup);
        if (!player.WardBreak.GrantAdrenaline(now, milliseconds, source)) return;
        ApplyOnGainAdrenalineEffectsLocked(player, now, stats);
        EnsureWardBreakPools(player);
    }

    // Every accepted enemy hit records the same events, whether it came from a monster action or a testing tool.
    // Call in the area's frame after applying damage. Presentation must not create gameplay events a second time.
    static void RecordIncomingHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool spell, bool blocked, bool suppressed,
        long lifeDamage, bool damaged, bool critical = false, bool enemy = true, bool projectile = false, bool attack = false,
        SpawnedMonster? attacker = null, int fireDamage = 0)
    {
        if (enemy)
        {
            player.RecentEnemyHits.Record(now);
            if (attack) player.RecentEvents.Record(EnemyAttackHit, now);
            if (damaged)
            {
                player.RecentEvents.Record(DamagedByHitEvent, now);
                if (spell) player.RecentEvents.Record(StatConditions.TakenSpellDamage, now);
                if (fireDamage > 0) player.RecentEvents.RecordAmount(StatConditions.TakenFireHitDamage, now, fireDamage);
                if (projectile) player.RecentEvents.Record(TakenProjectileDamage, now);
            }
            if (lifeDamage > 0) GainDefianceOnLifeLossLocked(player, now, stats);
        }
        bool losesKintsugiProtection = !player.RecentEvents.Happened(StatConditions.BeenHit, now)
            && PlayerStatValues(player).GetValueOrDefault(Stat.DamageTakenPlusPctIfNotHitRecentlyFinal) != 0;
        player.RecentEvents.Record(StatConditions.BeenHit, now);
        if (losesKintsugiProtection)
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
        ResetFragileRegrowthOnHitLocked(player, now);
        RollMovementOnHitLocked(player);
        if (critical) player.LastCritTakenAt = now;
        if (blocked)
        {
            player.RecentEvents.Record(StatConditions.Blocked, now);
            OpenRetaliationWindows(player, blocked: true, now);
            player.RecentEvents.Record(spell ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Block);
            if (enemy) TryQueueManaStaffWave(player, now);
            if (ItemEffectRules.Enabled) CastSocketedSpellOnBlock(player, now, attacker);
            ApplyOnBlockEffectsLocked(player, PlayerStatValues(player), attacker, now);
        }
        if (suppressed)
        {
            player.RecentEvents.RecordAmount(StatConditions.SuppressedSpell, now);
            if (player.PlayerLife > 0)
            {
                var recoveryStats = PlayerStatValues(player);
                if (recoveryStats.GetValueOrDefault(Stat.LifeFlasksGainXChargesOnSuppressingSpell) is > 0 and var charges)
                    _ = AreaFrames.Start(() => GainLifeFlaskCharges(player, charges, "spell suppression"));
                if (recoveryStats.GetValueOrDefault(Stat.RecoverXEnergyShieldOnSuppressingSpell) is > 0 and var recoverShield
                    && recoveryStats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                    && recoveryStats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
                {
                    player.EnergyShield.Gain((uint)recoverShield,
                        EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, recoveryStats));
                    TrimLeechLocked(player);
                }
                if (recoveryStats.GetValueOrDefault(Stat.RecoverXLifeOnSuppressingSpell) is > 0 and var recoverLife
                    && !LifeRecovery.NonLeechBlocked(recoveryStats.GetValueOrDefault))
                {
                    var leech = LeechOf(player);
                    player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, recoverLife,
                        ref leech.LifeInstantCarry, minimum: 1);
                    TrimLeechLocked(player);
                }
            }
            if (attacker is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, EntranceGrace: false }
                && attacker.Effects[Stat.ImmuneToExposure] == 0)
            {
                var sources = PlayerStatValues(player);
                if (sources.GetValueOrDefault(Stat.InflictAllExposureOnEnemiesWhenSuppressingTheirSpell) != 0)
                {
                    bool inflicted = false;
                    for (int i = 0; i < ExposureTypes.Length; i++)
                        if (InflictedExposure(sources.GetValueOrDefault, ExposureTypes[i], DefaultExposure) is < 0 and var magnitude)
                        {
                            Expose(attacker, i, magnitude, now);
                            inflicted = true;
                        }
                    if (inflicted) player.RecentEvents.Record("inflicted_exposure", now);
                }
            }
        }
        if (lifeDamage > 0 && lifeDamage * 100 >= (long)player.PlayerMaxLife * 15)
        {
            player.RecentEvents.Record(StatConditions.TakenSavageHit, now);
            OpenRetaliationWindows(player, blocked: false, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.SavageHit);
        }
        ChargesWhenHit(player, blocked, spell, critical);
    }
}
