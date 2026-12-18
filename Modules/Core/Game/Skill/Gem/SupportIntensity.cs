using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Native skills and linked supports share one Intensity state per player.
    // BuffDefinitions 1279 is spell_boost_charge (Intensity); 1280 is overloaded_spell_boost_charge.
    const ushort IntensityBuffRow = 1279;
    const ushort OverloadedIntensityBuffRow = 1280;
    const int OverloadedIntensityLossThreshold = 6;
    const int OverloadedIntensityMaxStacks = 3;
    static readonly uint OverloadedIntensityDurationStat = Stat.Of("gain_overloaded_intensity_for_x_ms_after_losing_6_intensity");
    static readonly uint OverloadedIntensityCritChanceStat = Stat.Of("additional_critical_strike_chance_per_overloaded_intensity");
    static readonly uint OverloadedIntensityCritMultStat = Stat.Of("critical_strike_multiplier_+_per_overloaded_intensity");
    static readonly Store<Player, IntensityState> Intensities = new();
    static readonly AsyncLocal<IntensityCast?> IntensityInUse = new();

    sealed class IntensityCast(Player owner, ushort skill, SupportedGem gem, int stacks)
    {
        int gained;
        public readonly int Stacks = stacks;
        public bool IsFor(Player player, ushort id) => ReferenceEquals(owner, player) && skill == id;
        public void Complete()
        {
            if (Interlocked.Exchange(ref gained, 1) != 0) return;
            GainIntensity(owner, gem);
        }
    }

    sealed class IntensityScope : IDisposable
    {
        readonly IntensityCast? previous = IntensityInUse.Value;
        public IntensityScope(IntensityCast cast) => IntensityInUse.Value = cast;
        public void Dispose() => IntensityInUse.Value = previous;
    }

    static IntensityCast? CaptureIntensityCast(Player player, ushort skill, SupportedGem? gem)
    {
        if (gem is null) return null;
        int stacks = 0;
        if (Intensities.TryGetValue(player, out var state))
        {
            state.Refresh(player, AreaTime(player));
            stacks = Math.Min(state.Stacks, gem.Stats[Stat.VirtualMaximumIntensity]);
        }
        return new(player, skill, gem, stacks);
    }

    static IntensityCast? CastingIntensity(Player player, ushort skill) =>
        IntensityInUse.Value is { } use && use.IsFor(player, skill) ? use : null;

    sealed class IntensityState(PlayerWalk walk, int areaEpoch, double now)
    {
        readonly PlayerWalk owner = walk;
        readonly int epoch = areaEpoch;
        (double Moving, int Teleports) observed = walk.ObserveTravel(now);
        readonly Dictionary<ushort, (SupportedGem Base, int Stacks, int OverloadedStacks, SupportedGem Projected)> projections = [];
        public int Stacks { get; private set; }
        public int Presented { get; set; }
        public int IntervalMs { get; set; }
        public double OverloadDurationSeconds { get; set; }
        public int OverloadedStacks { get; private set; }
        public double OverloadedUntil { get; private set; }
        public int PresentedOverloadedStacks { get; set; }
        public double PresentedOverloadedUntil { get; set; }
        int maximum, gainIntervalMs, lossIntervalMs, lostForOverload;
        double recentlyUntil, nextGain = double.PositiveInfinity, nextLoss = double.PositiveInfinity;

        public bool Current(Player player) => ReferenceEquals(owner, player.Walk) && epoch == player.ProjectileEpoch;
        public int CurrentOverloadedStacks(double at) => at < OverloadedUntil ? OverloadedStacks : 0;
        public bool IsOverloaded(double at) => CurrentOverloadedStacks(at) > 0;

        void RecordLoss(int lost, double at)
        {
            if (lost <= 0 || OverloadDurationSeconds <= 0) return;
            if (OverloadedStacks > 0 && at >= OverloadedUntil)
            {
                OverloadedStacks = 0;
                OverloadedUntil = 0;
            }
            lostForOverload += lost;
            while (lostForOverload >= OverloadedIntensityLossThreshold)
            {
                lostForOverload -= OverloadedIntensityLossThreshold;
                OverloadedStacks = Math.Min(OverloadedStacks + 1, OverloadedIntensityMaxStacks);
                OverloadedUntil = Math.Max(OverloadedUntil, at + OverloadDurationSeconds);
            }
        }

        public void Refresh(Player player, double now)
        {
            if (OverloadedStacks > 0 && now >= OverloadedUntil)
            {
                OverloadedStacks = 0;
                OverloadedUntil = 0;
                projections.Clear();
            }
            if (Stacks == 0 && recentlyUntil <= now && OverloadedStacks == 0 && OverloadedUntil <= now && PresentedOverloadedStacks == 0)
            {
                nextGain = nextLoss = double.PositiveInfinity;
                return;
            }
            if (!Current(player) || player.PlayerLife == 0)
            {
                Stacks = 0;
                recentlyUntil = 0;
                OverloadedStacks = 0;
                OverloadedUntil = 0;
                lostForOverload = 0;
                nextGain = nextLoss = double.PositiveInfinity;
                projections.Clear();
                return;
            }

            var travel = owner.ObserveTravel(now);
            if (observed.Teleports != travel.Teleports)
            {
                RecordLoss(Stacks, now);
                Stacks = 0;
                observed = travel;
                projections.Clear();
            }
            else if (Stacks > 0)
            {
                double interval = IntervalMs / 1000d;
                int lost = (int)Math.Clamp(Math.Floor((travel.Moving - observed.Moving + 1e-9) / interval), 0, Stacks);
                Stacks -= lost;
                observed.Moving += lost * interval;
                RecordLoss(lost, now);
            }

            UpdateTimedIntervals(player, now);
            double step = Math.Min(nextGain, nextLoss);
            while (step <= now && step < recentlyUntil)
            {
                if (nextLoss == step)
                {
                    if (Stacks > 0)
                    {
                        Stacks--;
                        RecordLoss(1, step);
                    }
                    nextLoss += lossIntervalMs / 1000d;
                }
                if (nextGain == step)
                {
                    if (Stacks < maximum)
                    {
                        if (Stacks == 0) observed = travel;
                        Stacks++;
                        recentlyUntil = step + 4;
                    }
                    nextGain += gainIntervalMs / 1000d;
                }
                step = Math.Min(nextGain, nextLoss);
            }
            if (now >= recentlyUntil) nextGain = nextLoss = double.PositiveInfinity;
        }

        public void Gain(Player player, double now, int limit)
        {
            maximum = limit;
            int earlier = Stacks;
            Stacks = Math.Min(Stacks + 1, maximum);
            observed = owner.ObserveTravel(now);
            if (Stacks <= earlier) return;
            recentlyUntil = now + 4;
            if (double.IsPositiveInfinity(nextGain)) gainIntervalMs = 0;
            if (double.IsPositiveInfinity(nextLoss)) lossIntervalMs = 0;
            UpdateTimedIntervals(player, now);
        }

        void UpdateTimedIntervals(Player player, double now)
        {
            var stats = player.StatSourcesCache?.Sources;
            if (stats is null) return;
            Update(stats.GetValueOrDefault(Stat.SkillsGainIntensityEveryXMillisecondsIfGainedIntensityRecently),
                ref gainIntervalMs, ref nextGain);
            Update(stats.GetValueOrDefault(Stat.SkillsLoseIntensityEveryXMillisecondsIfGainedIntensityRecently),
                ref lossIntervalMs, ref nextLoss);

            void Update(int milliseconds, ref int previous, ref double at)
            {
                if (previous == milliseconds) return;
                previous = milliseconds;
                at = milliseconds > 0 ? now + milliseconds / 1000d : double.PositiveInfinity;
            }
        }

        public double? NextChangeAt(Player player, double now)
        {
            if (!Current(player) || player.PlayerLife == 0) return null;
            double next = double.PositiveInfinity;
            if (OverloadedStacks > 0 && OverloadedUntil > now) next = Math.Min(next, OverloadedUntil);
            double interval = IntervalMs / 1000d;
            if (Stacks > 0 && interval > 0 && player.Walk.Moving(now))
            {
                double active = player.Walk.ObserveTravel(now).Moving - observed.Moving;
                next = Math.Min(next, now + Math.Max(0, interval - active));
            }
            if (double.IsFinite(nextLoss) && nextLoss > now && nextLoss < recentlyUntil) next = Math.Min(next, nextLoss);
            if (double.IsFinite(nextGain) && nextGain > now && nextGain < recentlyUntil) next = Math.Min(next, nextGain);
            if (recentlyUntil > now) next = Math.Min(next, recentlyUntil);
            return double.IsFinite(next) ? next : null;
        }

        public SupportedGem Project(ushort id, SupportedGem gem, int stacks, int overloadedStacks)
        {
            if (projections.TryGetValue(id, out var previous)
                && ReferenceEquals(previous.Base, gem) && previous.Stacks == stacks && previous.OverloadedStacks == overloadedStacks)
                return previous.Projected;

            var own = new Dictionary<uint, int>(gem.Stats);
            Add(Stat.SupportSpellBoostAreaOfEffectPlusPctFinal, Stat.SupportSpellBoostAreaOfEffectPlusPctFinalPerCharge);
            Add(Stat.AreaDamagePlusPctFinalFromSpellBoostCharges, Stat.SupportSpellBoostAreaDamagePlusPctFinalPerCharge);
            Add(Stat.SupportGreaterProjectileIntensityProjectileDamagePlusPctFinalFromIntensity,
                Stat.GreaterProjectileIntensityProjectileDamagePlusPctFinalPerIntensity);
            Add(Stat.NumberOfAdditionalProjectiles, Stat.AdditionalProjectilesPerIntensity);
            Add(Stat.SpellCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPctPerIntensity);
            if (overloadedStacks > 0 && own.GetValueOrDefault(OverloadedIntensityDurationStat) > 0)
            {
                int critChance = own.GetValueOrDefault(OverloadedIntensityCritChanceStat);
                if (critChance != 0)
                    own[Stat.SpellAdditionalCriticalStrikeChancePermyriad] = ActorScale.Saturate(
                        (long)own.GetValueOrDefault(Stat.SpellAdditionalCriticalStrikeChancePermyriad) + (long)critChance * overloadedStacks);
                int critMult = own.GetValueOrDefault(OverloadedIntensityCritMultStat);
                if (critMult != 0)
                    own[Stat.BaseCriticalStrikeMultiplierPlus] = ActorScale.Saturate(
                        (long)own.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + (long)critMult * overloadedStacks);
            }
            var projected = gem with { Stats = own };
            projections[id] = (gem, stacks, overloadedStacks, projected);
            return projected;

            void Add(uint total, uint perStack)
            {
                int value = own.GetValueOrDefault(perStack);
                if (value != 0) own[total] = ActorScale.Saturate((long)own.GetValueOrDefault(total) + (long)value * stacks);
            }
        }
    }

    static void AddIntensityBaseStats(Player player, int effect, Dictionary<uint, int> own)
    {
        if (own.GetValueOrDefault(Stat.SupportSpellBoostAreaOfEffectPlusPctFinalPerCharge) == 0
            && own.GetValueOrDefault(Stat.AdditionalProjectilesPerIntensity) == 0
            && own.GetValueOrDefault(Stat.DisintegrateDamagePlusPctFinalPerIntensity) == 0
            && own.GetValueOrDefault(OverloadedIntensityDurationStat) == 0) return;
        own[Stat.VirtualSkillGainsIntensity] = 1;
        if (SkillsFor(player).IsSpell(effect)
            && RawGemStat(player, Stat.CriticalStrikeChancePlusPctPerIntensity) is int perStack and not 0)
            own[Stat.CriticalStrikeChancePlusPctPerIntensity] = ActorScale.Add(Stat.CriticalStrikeChancePlusPctPerIntensity,
                own.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctPerIntensity), perStack);
        own[Stat.VirtualMaximumIntensity] = (int)Math.Clamp(3L + RawGemStat(player, Stat.MaximumIntensifyStacks), 1, ushort.MaxValue);
        own[Stat.VirtualIntensityLossMsWhileMovingInterval] = Math.Max(1, (int)(500 /
            Math.Max(.01, 1 + RawGemStat(player, Stat.IntensityLossFrequencyWhileMovingPlusPct) / 100d)));
    }

    internal static void GainIntensity(Player player, SupportedGem gem)
    {
        if (!CurrentGameWork || player.PlayerLife == 0 || gem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) == 0) return;
        double now = AreaTime(player);
        if (!Intensities.TryGetValue(player, out var state) || !state.Current(player))
        {
            state = new(player.Walk, player.ProjectileEpoch, now);
            Intensities.AddOrUpdate(player, state);
        }

        state.Refresh(player, now);
        state.IntervalMs = gem.Stats[Stat.VirtualIntensityLossMsWhileMovingInterval];
        int baseOverloadMs = gem.Stats.GetValueOrDefault(OverloadedIntensityDurationStat);
        if (baseOverloadMs > 0)
        {
            var playerStats = CharacterPlayerStats(player);
            state.OverloadDurationSeconds = Math.Max(0, SkillDurationModifiers.Seconds(baseOverloadMs,
                playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault,
                DurationKinds(player, gem.Effect) | SkillDurationModifiers.Kinds.Buff));
        }
        else
            state.OverloadDurationSeconds = 0;
        int before = state.Stacks;
        state.Gain(player, now, gem.Stats[Stat.VirtualMaximumIntensity]);
        if (state.Stacks == before) return;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.Intensity);
        PresentStats(player);
    }

    internal static bool OverloadedIntensityActive(Player player, double now) => OverloadedIntensityStacks(player, now) > 0;

    internal static int OverloadedIntensityStacks(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return 0;
        state.Refresh(player, now);
        return state.CurrentOverloadedStacks(now);
    }

    internal static long IntensityDynamicToken(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return 0;
        state.Refresh(player, now);
        return ((long)state.Stacks) | ((long)state.CurrentOverloadedStacks(now) << 32);
    }

    internal static double? IntensityNextChangeAt(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return null;
        state.Refresh(player, now);
        return state.NextChangeAt(player, now);
    }

    internal static SupportedGem ApplyCurrentIntensity(Player player, ushort skillId, SupportedGem gem)
    {
        if (gem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) == 0) return gem;
        double now = AreaTime(player);
        if (!Intensities.TryGetValue(player, out var state))
        {
            if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.Intensity, 0);
            return gem;
        }
        long token = IntensityDynamicToken(player, now);
        if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.Intensity, token);
        int stacks = CastingIntensity(player, skillId) is { } cast
            ? cast.Stacks : Math.Min(state.Stacks, gem.Stats[Stat.VirtualMaximumIntensity]);
        int overloadedStacks = state.CurrentOverloadedStacks(now);
        return stacks > 0 || overloadedStacks > 0 ? state.Project(skillId, gem, stacks, overloadedStacks) : gem;
    }

    static void CheckIntensityPresentation(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        int overloadedStacks = state.CurrentOverloadedStacks(now);
        if (state.Stacks != state.Presented || overloadedStacks != state.PresentedOverloadedStacks
            || (overloadedStacks > 0 && state.OverloadedUntil != state.PresentedOverloadedUntil))
            PresentStats(player);
    }

    static void PresentIntensity(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        int stacks = state.Stacks;
        int overloadedStacks = state.CurrentOverloadedStacks(now);
        bool overloadedChanged = overloadedStacks != state.PresentedOverloadedStacks
            || (overloadedStacks > 0 && state.OverloadedUntil != state.PresentedOverloadedUntil);
        if (stacks == state.Presented && !overloadedChanged) return;
        if (stacks != state.Presented)
        {
            if (stacks > 0)
                player.Area.Buffs.Set(player.Id, new(IntensityBuffRow, player.Id, Stacks: (ushort)stacks));
            else
                player.Area.Buffs.Clear(player.Id, IntensityBuffRow, player.Id);
            state.Presented = stacks;
        }
        if (overloadedChanged)
        {
            if (overloadedStacks > 0)
                player.Area.Buffs.Set(player.Id, new(OverloadedIntensityBuffRow, player.Id,
                    Stacks: (ushort)overloadedStacks, U68: Buff.Seconds(state.OverloadedUntil - now)));
            else
                player.Area.Buffs.Clear(player.Id, OverloadedIntensityBuffRow, player.Id);
            state.PresentedOverloadedStacks = overloadedStacks;
            state.PresentedOverloadedUntil = overloadedStacks > 0 ? state.OverloadedUntil : 0;
        }
        player.SupportGems.PendingStats = true;
    }
}
