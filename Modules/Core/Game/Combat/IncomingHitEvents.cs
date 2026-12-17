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
        if (player.PlayerLife == 0) return;
        bool changed = false;
        if (OnHitMovementRolls.TryGetValue(player, out var state) && state.Epoch == player.IncomingHitEpoch)
        {
            int roll = (int)AreaRng(player).NextInt64(state.Minimum, (long)state.Maximum + 1);
            changed = roll != state.Roll;
            state.Roll = roll;
        }
        if (RollMapMovementOnHit(player) || changed)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(player);
        }
    }

    sealed class FragileRegrowth
    {
        public double Started;
        public int Epoch, Count, Maximum, PerSecond, StartingStacks;
        public bool ResetOnHit, FillOnHit;
    }
    static readonly RuleTable<Player, FragileRegrowth> FragileRegrowths = new();
    const ushort FragileRegrowthBuffRow = 1554;

    static void AddFragileRegrowthStats(Player player, Dictionary<uint, int> stats)
    {
        int maximum = stats.GetValueOrDefault(Stat.BaseMaximumFragileRegrowth);
        int perSecond = stats.GetValueOrDefault(Stat.GainXFragileRegrowthPerSecond);
        bool fillOnHit = stats.GetValueOrDefault(Stat.GainUpToMaximumFragileRegrowthWhenHit) != 0;
        if (player.PlayerLife == 0 || maximum <= 0 || perSecond <= 0 && !fillOnHit)
        {
            if (FragileRegrowths.TryGetValue(player, out _)) FragileRegrowths.Remove(player);
            return;
        }
        double now = AreaTime(player);
        var state = FragileRegrowths.GetOrCreateValue(player);
        if (state.Epoch != player.IncomingHitEpoch || state.FillOnHit != fillOnHit || state.Maximum == 0)
        {
            state.Epoch = player.IncomingHitEpoch;
            state.Started = now;
            state.StartingStacks = 0;
        }
        else if (state.PerSecond != perSecond || state.Maximum != maximum)
        {
            state.StartingStacks = Math.Min(maximum, state.Count);
            state.Started = now;
        }
        state.Maximum = maximum;
        state.PerSecond = perSecond;
        state.ResetOnHit = stats.GetValueOrDefault(Stat.LoseAllFragileRegrowthWhenHit) != 0;
        state.FillOnHit = fillOnHit;
        double seconds = Math.Floor(Math.Max(0, now - state.Started));
        state.Count = (int)Math.Clamp(state.StartingStacks + seconds * perSecond, 0, maximum);
        if (perSecond > 0 && state.Count < maximum || perSecond < 0 && state.Count > 0)
            StatsChangeAt(state.Started + seconds + 1, () => AreaTime(player));
        stats[Stat.VirtualMaximumFragileRegrowth] = maximum;
        stats[Stat.CurrentFragileRegrowth] = state.Count;
        uint regeneration = Stat.LifeRegenerationRatePerMinutePct;
        stats[regeneration] = ActorScale.Saturate(stats.GetValueOrDefault(regeneration)
            + (long)state.Count * stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePctPerFragileRegrowth));
    }

    static void ChangeFragileRegrowthOnHitLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || !FragileRegrowths.TryGetValue(player, out var state)
            || state.Epoch != player.IncomingHitEpoch || !state.ResetOnHit && !state.FillOnHit) return;
        state.Count = state.StartingStacks = state.FillOnHit ? state.Maximum : 0;
        state.Started = now;
        if (state.Count == 0) player.Area.Buffs.Clear(player.Id, FragileRegrowthBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static void PresentFragileRegrowth(Player player)
    {
        if (FragileRegrowths.TryGetValue(player, out var state) && state.Epoch == player.IncomingHitEpoch
            && state.Count > 0 && player.PlayerLife > 0)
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
            && ReferenceEquals(player.Pools, Pools) && ReferenceEquals(CurrentPlayerSkills(player), PublishedSkills)
            && ExtraModsRevision == GameEvents.ItemExtraMods.Revision && RequirementsRevision == GameEvents.RequirementExemptions.Revision;
    }
    static readonly RuleTable<Player, ChannelHitSupport> ChannelHitSupports = new();

    static double CaptureChannelHitSupport(Player player, ChannelPaymentReceipt paid, SupportedGem skill, PlayerInventories items)
    {
        int pct = skill.Effect == paid.Effect && skill.RequirementsMet
            ? skill.Stats.GetValueOrDefault(Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling) : 0;
        double factor = Math.Max(0, 1 + pct / 100d);
        ChannelHitSupports.AddOrUpdate(player, new(paid.Generation, items, items.Changes, player.Pools, CurrentPlayerSkills(player),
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

    // Every accepted enemy hit records the same events, whether it came from a monster action or a testing tool.
    // Call in the area's frame after applying damage. Presentation must not create gameplay events a second time.
    static void RecordIncomingHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool spell, bool blocked, bool suppressed,
        long lifeDamage, bool damaged, bool critical = false, bool enemy = true, bool projectile = false, bool attack = false,
        SpawnedMonster? attacker = null, int fireDamage = 0, int physicalDamage = 0)
    {
        if (enemy)
        {
            if (critical && !blocked) RecordUniqueTriggerCritHitLocked(player, stats, now);
            player.RecentEnemyHits.Record(now);
            CountArsenalHitLocked(player, now);
            if (attack) player.RecentEvents.Record(EnemyAttackHit, now);
            if (damaged)
            {
                player.RecentEvents.Record(DamagedByHitEvent, now);
                if (spell) player.RecentEvents.Record(StatConditions.TakenSpellDamage, now);
                if (projectile) player.RecentEvents.Record(TakenProjectileDamage, now);
            }
            if (lifeDamage > 0) GainDefianceOnLifeLossLocked(player, now, stats);
        }
        if (damaged && fireDamage > 0)
            player.RecentEvents.RecordAmount(StatConditions.TakenFireHitDamage, now, fireDamage);
        bool losesKintsugiProtection = !player.RecentEvents.Happened(StatConditions.BeenHit, now)
            && PlayerStatValues(player).GetValueOrDefault(Stat.DamageTakenPlusPctIfNotHitRecentlyFinal) != 0;
        player.RecentEvents.Record(StatConditions.BeenHit, now);
        if (losesKintsugiProtection)
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
        ChangeFragileRegrowthOnHitLocked(player, now);
        if (enemy) ClearZerphiOnHitLocked(player);
        RollMovementOnHitLocked(player);
        if (enemy && player.PlayerLife > 0) TriggerMaxLifeAoeFireWhenHitLocked(player, stats, now);
        if (critical)
        {
            if (enemy && damaged && player.PlayerLife > 0)
            {
                int vines = stats.GetValueOrDefault(Stat.GainXGraspingVinesWhenYouTakeACriticalStrike);
                if (vines > 0) AddHitGraspingVinesLocked(player, vines, now);
            }
            player.LastCritTakenAt = now;
            player.RecentEvents.Record(LabBootEnchantMechanics.TakenCritRecently, now);
        }
        if (blocked)
        {
            player.RecentEvents.Record(StatConditions.Blocked, now);
            OpenRetaliationWindows(player, blocked: true, now);
            player.RecentEvents.Record(spell ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Block);
            DesecrateOnBlockLocked(player, now, stats);
            if (enemy) TryQueueManaStaffWave(player, now);
            if (ItemEffectRules.Enabled) CastSocketedSpellOnBlock(player, now, attacker);
        }
        if (suppressed)
        {
            // Counted only for Spell Suppression Mastery: a counted record re-runs the stat sources on every change.
            if (stats.GetValueOrDefault(Stat.SpellSuppressionChancePctPerHitSuppressedRecently) != 0
                || stats.GetValueOrDefault(Stat.SpellDamagePctSuppressedPerHitSuppressedRecently) != 0)
                player.RecentEvents.RecordAmount(StatConditions.SuppressedSpell, now);
            else
                player.RecentEvents.Record(StatConditions.SuppressedSpell, now);
            RecoverOnSuppressLocked(player, stats);
        }
        if (lifeDamage > 0 && lifeDamage * 100 >= (long)player.PlayerMaxLife * 15)
        {
            player.RecentEvents.Record(StatConditions.TakenSavageHit, now);
            if (player.PlayerLife > 0 && stats.GetValueOrDefault(Stat.GainLifeRegenerationPctPerSecondFor1SecondIfTakenSavageHit)
                is int savageRegen and > 0)
                BeginOneSecondHitRecovery(player, player.SavageRegenRecovery ??= new(), now, savageRegen, stats.GetValueOrDefault);
            OpenRetaliationWindows(player, blocked: false, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.SavageHit);
            RecoverBloodPhylacteryOnSavageHitLocked(player, stats);
            ConsumeSpiritChargesOnSavageHitLocked(player, stats, now);
        }
        if (enemy && !blocked && attacker is { Hostile: true, Dead: false, Life: > 0 }
            && stats.GetValueOrDefault(Stat.KeystoneMagneticCharge) != 0 && AreaRng(player).Next(100) < 10)
        {
            var types = Charges.Types;
            GrantMonsterChargeLocked(player.Area, attacker.ObjectId, attacker, types[AreaRng(player).Next(types.Length)], now);
        }
        ChargesWhenHit(player, blocked, spell, critical, attacker, stats, now, attacker?.ObjectId ?? 0,
            attack && !projectile, Math.Max(0, physicalDamage), suppressed);
    }

    // The Reliquarian's Elevore: "Recover {0} Life when you Suppress Spell Damage" (recover_X_life_on_suppressing_spell),
    // after the suppressed hit's damage (GGG's order for suppression is not traced; the "on Suppress" Energy Shield
    // recharge in Monsters also follows the damage). A dead player recovers nothing.
    static void RecoverOnSuppressLocked(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        if (stats.GetValueOrDefault(Stat.LifeFlasksGainXChargesOnSuppressingSpell) is > 0 and var charges)
            _ = AreaFrames.Start(() => GainLifeFlaskCharges(player, charges, "spell suppression"));
        long life = Math.Max(0, stats.GetValueOrDefault(Stat.RecoverXLifeOnSuppressingSpell))
            + (long)player.PlayerMaxLife * Math.Max(0, stats.GetValueOrDefault(Stat.RecoverPctMaximumLifeOnSuppressingSpell)) / 100;
        if (life <= 0) return;
        if (LifeRecovery.NonLeechBlocked(key => stats.GetValueOrDefault(key))) return;
        var leech = LeechOf(player);
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, life, ref leech.LifeInstantCarry, minimum: 1);
        TrimLeechLocked(player);
    }
}
