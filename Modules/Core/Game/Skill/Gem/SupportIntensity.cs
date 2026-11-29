using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Native skills and linked supports share one Intensity state per player.
    // BuffDefinitions 1279 is spell_boost_charge (Intensity).
    const ushort IntensityBuffRow = 1279;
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
        readonly Dictionary<ushort, (SupportedGem Base, int Stacks, SupportedGem Projected)> projections = [];
        public int Stacks { get; private set; }
        public int Presented { get; set; }
        public int IntervalMs { get; set; }
        int maximum, gainIntervalMs, lossIntervalMs;
        double recentlyUntil, nextGain = double.PositiveInfinity, nextLoss = double.PositiveInfinity;

        public bool Current(Player player) => ReferenceEquals(owner, player.Walk) && epoch == player.ProjectileEpoch;

        public void Refresh(Player player, double now)
        {
            if (Stacks == 0 && recentlyUntil <= now)
            {
                nextGain = nextLoss = double.PositiveInfinity;
                return;
            }
            if (!Current(player) || player.PlayerLife == 0)
            {
                Stacks = 0;
                recentlyUntil = 0;
                nextGain = nextLoss = double.PositiveInfinity;
                projections.Clear();
                return;
            }

            var travel = owner.ObserveTravel(now);
            if (observed.Teleports != travel.Teleports)
            {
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
            }

            UpdateTimedIntervals(player, now);
            double step = Math.Min(nextGain, nextLoss);
            while (step <= now && step < recentlyUntil)
            {
                if (nextLoss == step)
                {
                    Stacks = Math.Max(0, Stacks - 1);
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

        public SupportedGem Project(ushort id, SupportedGem gem, int stacks)
        {
            if (projections.TryGetValue(id, out var previous)
                && ReferenceEquals(previous.Base, gem) && previous.Stacks == stacks)
                return previous.Projected;

            var own = new Dictionary<uint, int>(gem.Stats);
            Add(Stat.SupportSpellBoostAreaOfEffectPlusPctFinal, Stat.SupportSpellBoostAreaOfEffectPlusPctFinalPerCharge);
            Add(Stat.AreaDamagePlusPctFinalFromSpellBoostCharges, Stat.SupportSpellBoostAreaDamagePlusPctFinalPerCharge);
            Add(Stat.SupportGreaterProjectileIntensityProjectileDamagePlusPctFinalFromIntensity,
                Stat.GreaterProjectileIntensityProjectileDamagePlusPctFinalPerIntensity);
            Add(Stat.NumberOfAdditionalProjectiles, Stat.AdditionalProjectilesPerIntensity);
            Add(Stat.SpellCriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPctPerIntensity);
            var projected = gem with { Stats = own };
            projections[id] = (gem, stacks, projected);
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
            && own.GetValueOrDefault(Stat.DisintegrateDamagePlusPctFinalPerIntensity) == 0) return;
        own[Stat.VirtualSkillGainsIntensity] = 1;
        if (SkillsFor(player).IsSpell(effect)
            && RawGemStat(player, Stat.CriticalStrikeChancePlusPctPerIntensity) is int perStack and not 0)
            own[Stat.CriticalStrikeChancePlusPctPerIntensity] = ActorScale.Add(Stat.CriticalStrikeChancePlusPctPerIntensity,
                own.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctPerIntensity), perStack);
        own[Stat.VirtualMaximumIntensity] = (int)Math.Clamp(3L + RawGemStat(player, Stat.MaximumIntensifyStacks), 1, ushort.MaxValue);
        own[Stat.VirtualIntensityLossMsWhileMovingInterval] = Math.Max(1, (int)(500 /
            Math.Max(.01, 1 + RawGemStat(player, Stat.IntensityLossFrequencyWhileMovingPlusPct) / 100d)));
    }

    static void GainIntensity(Player player, SupportedGem gem)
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
        int before = state.Stacks;
        state.Gain(player, now, gem.Stats[Stat.VirtualMaximumIntensity]);
        if (state.Stacks != before) PresentStats(player);
    }

    static SupportedGem ApplyCurrentIntensity(Player player, ushort skillId, SupportedGem gem)
    {
        if (gem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) == 0
            || !Intensities.TryGetValue(player, out var state)) return gem;
        int stacks;
        if (CastingIntensity(player, skillId) is { } cast) stacks = cast.Stacks;
        else
        {
            state.Refresh(player, AreaTime(player));
            stacks = Math.Min(state.Stacks, gem.Stats[Stat.VirtualMaximumIntensity]);
        }
        return stacks > 0 ? state.Project(skillId, gem, stacks) : gem;
    }

    static void CheckIntensityPresentation(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        if (state.Stacks != state.Presented) PresentStats(player);
    }

    static void PresentIntensity(Player player, double now)
    {
        if (!Intensities.TryGetValue(player, out var state)) return;
        state.Refresh(player, now);
        int stacks = state.Stacks;
        if (stacks == state.Presented) return;
        if (stacks > 0)
            player.Area.Buffs.Set(player.Id, new(IntensityBuffRow, player.Id, Stacks: (ushort)stacks));
        else
            player.Area.Buffs.Clear(player.Id, IntensityBuffRow, player.Id);
        state.Presented = stacks;
        player.SupportGems.PendingStats = true;
    }
}
