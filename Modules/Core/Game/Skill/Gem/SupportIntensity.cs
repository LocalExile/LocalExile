using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Native skills and linked supports share one Intensity state per player.
    // BuffDefinitions 1279 is spell_boost_charge (Intensity); 1280 is overloaded_spell_boost_charge.
    const ushort IntensityBuffRow = 1279;
    const ushort OverloadedIntensityBuffRow = 1280;
    const int OverloadedIntensityLossThreshold = 6;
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
        readonly Dictionary<ushort, (SupportedGem Base, int Stacks, bool Overloaded, SupportedGem Projected)> projections = [];
        public int Stacks { get; private set; }
        public int Presented { get; set; }
        public int IntervalMs { get; set; }
        public int OverloadDurationMs { get; set; }
        public double OverloadedUntil { get; private set; }
        public bool PresentedOverloaded { get; set; }
        int maximum, gainIntervalMs, lossIntervalMs, lostForOverload;
        double recentlyUntil, nextGain = double.PositiveInfinity, nextLoss = double.PositiveInfinity;

        public bool Current(Player player) => ReferenceEquals(owner, player.Walk) && epoch == player.ProjectileEpoch;
        public bool IsOverloaded(double at) => at < OverloadedUntil;

        void RecordLoss(int lost, double at)
        {
            if (lost <= 0 || OverloadDurationMs <= 0) return;
            lostForOverload += lost;
            while (lostForOverload >= OverloadedIntensityLossThreshold)
            {
                lostForOverload -= OverloadedIntensityLossThreshold;
                OverloadedUntil = Math.Max(OverloadedUntil, at + OverloadDurationMs / 1000d);
            }
        }

        public void Refresh(Player player, double now)
        {
            if (Stacks == 0 && recentlyUntil <= now && OverloadedUntil <= now && !PresentedOverloaded)
            {
                nextGain = nextLoss = double.PositiveInfinity;
                return;
            }
            if (!Current(player) || player.PlayerLife == 0)
            {
                Stacks = 0;
                recentlyUntil = 0;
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

        public SupportedGem Project(ushort id, SupportedGem gem, int stacks, bool overloaded)
        {
            if (projections.TryGetValue(id, out var previous)
                && ReferenceEquals(previous.Base, gem) && previous.Stacks == stacks && previous.Overloaded == overloaded)
                return previous.Projected;

            var own = new Dictionary<uint, int>(gem.Stats);
            Add(Stat.SupportSpellBoostAreaOfEffectPlusPctFinal, Stat.SupportSpellBoostAreaOfEffectPlusPctFinalPerCharge);
            Add(Stat.AreaDamagePlusPctFinalFromSpellBoostCharges, Stat.SupportSpellBoostAreaDamagePlusPctFinalPerCharge);
            Add(Stat.SupportGreaterProjectileIntensityProjectileDamagePlusPctFinalFromIntensity,
                Stat.GreaterProjectileIntensityProjectileDamagePlusPctFinalPerIntensity);
            Add(Stat.NumberOfAdditionalProjectiles, Stat.AdditionalProjectilesPerIntensity);
            Add(Stat.SpellCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPctPerIntensity);
            if (overloaded && own.GetValueOrDefault(OverloadedIntensityDurationStat) > 0)
            {
                int critChance = own.GetValueOrDefault(OverloadedIntensityCritChanceStat);
                if (critChance != 0)
                    own[Stat.SpellAdditionalCriticalStrikeChancePermyriad] = ActorScale.Saturate(
                        (long)own.GetValueOrDefault(Stat.SpellAdditionalCriticalStrikeChancePermyriad) + critChance);
                int critMult = own.GetValueOrDefault(OverloadedIntensityCritMultStat);
                if (critMult != 0)
                    own[Stat.BaseCriticalStrikeMultiplierPlus] = ActorScale.Saturate(
                        (long)own.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + critMult);
            }
            var projected = gem with { Stats = own };
            projections[id] = (gem, stacks, overloaded, projected);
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
        int overloadMs = gem.Stats.GetValueOrDefault(OverloadedIntensityDurationStat);
        if (overloadMs > 0) state.OverloadDurationMs = overloadMs;
        int before = state.Stacks;
        state.Gain(player, now, gem.Stats[Stat.VirtualMaximumIntensity]);
        if (state.Stacks != before) PresentStats(player);
    }

    internal static bool OverloadedIntensityActive(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return false;
        state.Refresh(player, now);
        return state.IsOverloaded(now);
    }

    internal static SupportedGem ApplyCurrentIntensity(Player player, ushort skillId, SupportedGem gem)
    {
        if (gem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) == 0
            || !Intensities.TryGetValue(player, out var state)) return gem;
        double now = AreaTime(player);
        int stacks;
        if (CastingIntensity(player, skillId) is { } cast) stacks = cast.Stacks;
        else
        {
            state.Refresh(player, now);
            stacks = Math.Min(state.Stacks, gem.Stats[Stat.VirtualMaximumIntensity]);
        }
        bool overloaded = state.IsOverloaded(now);
        return stacks > 0 || overloaded ? state.Project(skillId, gem, stacks, overloaded) : gem;
    }

    static void CheckIntensityPresentation(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        if (state.Stacks != state.Presented || state.IsOverloaded(now) != state.PresentedOverloaded)
            PresentStats(player);
    }

    static void PresentIntensity(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        int stacks = state.Stacks;
        bool overloaded = state.IsOverloaded(now);
        if (stacks == state.Presented && overloaded == state.PresentedOverloaded) return;
        if (stacks != state.Presented)
        {
            if (stacks > 0)
                player.Area.Buffs.Set(player.Id, new(IntensityBuffRow, player.Id, Stacks: (ushort)stacks));
            else
                player.Area.Buffs.Clear(player.Id, IntensityBuffRow, player.Id);
            state.Presented = stacks;
        }
        if (overloaded != state.PresentedOverloaded)
        {
            if (overloaded)
                player.Area.Buffs.Set(player.Id, new(OverloadedIntensityBuffRow, player.Id, U68: Buff.Seconds(state.OverloadedUntil - now)));
            else
                player.Area.Buffs.Clear(player.Id, OverloadedIntensityBuffRow, player.Id);
            state.PresentedOverloaded = overloaded;
        }
        player.SupportGems.PendingStats = true;
    }
}
