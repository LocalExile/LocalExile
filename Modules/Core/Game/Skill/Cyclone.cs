using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort CycloneStagesBuffRow = 1305;
    static readonly PlayerEffectTable<CycloneStageState> CycloneStages = new();

    sealed class CycloneStageState(Player player, ushort skill, SupportedGem gem, int action, int generation, double at)
    {
        public readonly GameArea Area = player.Area;
        public readonly int Epoch = player.ProjectileEpoch;
        public readonly ushort Skill = skill;
        public readonly object? Source = gem.SourceGem is { } item ? PlayerInventories.GemIdentity(item) : null;
        public readonly int Action = action;
        public readonly int Generation = generation;
        public readonly int Maximum = gem.Stats.GetValueOrDefault(Stat.CycloneMaxNumberOfStages);
        public readonly double GainSeconds = gem.Stats.GetValueOrDefault(Stat.CycloneGainStageEveryXMsWhileChannelling) / 1000.0;
        public readonly double DecaySeconds = gem.Stats.GetValueOrDefault(Stat.CycloneStageDecayTimeMs) / 1000.0;
        public readonly int MovementPerStage = gem.Stats.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinalPerStage);
        public readonly int BaseMovement = gem.Stats.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinal);
        public int Stages;
        public bool Held = true;
        public double LastTransition = at;

        public bool InArea(Player player) => player.Area == Area && player.ProjectileEpoch == Epoch;

        public bool MatchesSource(SupportedGem gem) =>
            gem.SourceGem is { } item && ReferenceEquals(Source, PlayerInventories.GemIdentity(item));
    }

    internal static long CycloneStagesToken(Player player) =>
        CycloneStages.TryGetValue(player, out var state) && state.InArea(player) && player.PlayerLife > 0
            ? ((long)state.Skill << 32) | (uint)state.Stages : 0;

    static int CycloneStageCount(Player player, ushort skill)
    {
        if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.CycloneStages, CycloneStagesToken(player));
        return CycloneStages.TryGetValue(player, out var state) && state.InArea(player)
            && state.Skill == skill && player.PlayerLife > 0
            ? state.Stages : 0;
    }

    internal static int CycloneHitRadius(Player player, ushort skill, int effect, IReadOnlyDictionary<uint, int> own)
    {
        var area = SkillAreaStats(player, own, effect);
        int Get(uint key) => area.GetValueOrDefault(key);
        int radius = SkillArea.BaseRadius("CycloneAltX", Get)
            + Get(Stat.CycloneMeleeWeaponRangePlusPerStage) * CycloneStageCount(player, skill);
        return SkillArea.Radius(radius, Get, spell: false);
    }

    internal static void BeginCycloneStages(Player player, ushort skill, SupportedGem gem, int action, int generation, double at)
    {
        if (gem.Stats.GetValueOrDefault(Stat.CycloneMaxNumberOfStages) <= 0 || !player.CanPublishToArea) return;
        lock (LevelUpdatesFor(player).Gate)
        {
            var state = new CycloneStageState(player, skill, gem, action, generation, at);
            if (state.GainSeconds <= 0 || state.DecaySeconds <= 0) return;
            if (CycloneStages.TryGetValue(player, out var previous) && previous.InArea(player))
            {
                state.Stages = previous.MatchesSource(gem) ? Math.Min(state.Maximum, previous.Stages) : 0;
                if (state.Stages != previous.Stages) PublishCycloneStages(player, state.Stages);
            }
            CycloneStages.AddOrUpdate(player, state);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.CycloneStages);
            player.ChannelMovement = (state.Skill, CycloneMovementPercent(player, state));
            if (state.Stages < state.Maximum) ScheduleCycloneStep(player, state, held: true);
        }
    }

    static void EndCycloneStages(Player player, int generation, double at)
    {
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!CycloneStages.TryGetValue(player, out var state) || !state.Held || state.Generation != generation) return;
            if (!state.InArea(player) || player.PlayerLife == 0 || player.LeavingArea || player.Closed
                || !state.MatchesSource(SupportedSkill(player, state.Skill)))
            {
                ClearCycloneStages(player);
                return;
            }
            state.Held = false;
            state.LastTransition = Math.Max(at, AreaTime(player));
            if (player.ChannelMovement.Skill == state.Skill)
            {
                player.ChannelMovement = default;
                SyncCycloneMovementStats(player, state.LastTransition);
            }
            if (state.Stages > 0) ScheduleCycloneStep(player, state, held: false);
            else
            {
                CycloneStages.Remove(player);
                SkillDynamic.MarkChanged(player, SkillDynamicKey.CycloneStages);
            }
        }
    }

    static void ScheduleCycloneStep(Player player, CycloneStageState state, bool held)
    {
        double due = state.LastTransition + (held ? state.GainSeconds : state.DecaySeconds);
        AfterSeconds(player, due - AreaTime(player), () =>
        {
            using var mutation = ProjectileMutation(player);
            if (!CycloneStages.TryGetValue(player, out var current) || current != state || state.Held != held) return;
            if (!state.InArea(player) || player.PlayerLife == 0 || player.LeavingArea
                || !state.MatchesSource(SupportedSkill(player, state.Skill)))
            {
                ClearCycloneStages(player);
                return;
            }
            if (held && !ChannelCurrent(player, state.Skill, state.Action, state.Generation))
            {
                EndCycloneStages(player, state.Generation, AreaTime(player));
                return;
            }
            state.LastTransition = due;
            state.Stages += held ? 1 : -1;
            PublishCycloneStages(player, state.Stages);
            if (held) ApplyCycloneMovement(player, state, AreaTime(player));
            if (held ? state.Stages < state.Maximum : state.Stages > 0)
                ScheduleCycloneStep(player, state, held);
            else if (!held)
            {
                CycloneStages.Remove(player);
                SkillDynamic.MarkChanged(player, SkillDynamicKey.CycloneStages);
            }
        });
    }

    static void ApplyCycloneMovement(Player player, CycloneStageState state, double at)
    {
        int percent = CycloneMovementPercent(player, state);
        if (player.ChannelMovement == (state.Skill, percent)) return;
        player.ChannelMovement = (state.Skill, percent);
        SyncCycloneMovementStats(player, at);
    }

    // The moving channel's movement stats: cyclone_movement_speed_+%_final is a multiplicative final factor on the
    // player's movement_velocity_+% (Progression's final-movement fold), and the client's Pathfinding::GetSpeed
    // (0x141e827a0) reads movement_velocity_+% (0xf5), virtual_action_speed_+% (0xce6) and movement_velocity_cap
    // (0x44f). Publish all four values in the same frame as the channel's start/stage/end (0x01b3) and keep the
    // server walker on the same published speed. Also publishes the Cyclone intrinsic cannot_be_knocked_back.
    internal static void SyncCycloneMovementStats(Player player, double at)
    {
        bool active = player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill;
        int basePct = player.Pools.MovementVelocityPct
            + (player.Pools.FixedMovementVelocity ? 0 : player.Rampage.Current.MovementPercent);
        int finalPct = active ? player.ChannelMovement.Percent : 0;
        int publishedPct = finalPct == 0 ? basePct
            : ActorScale.Saturate((long)Math.Round((100.0 + basePct) * Math.Max(0, 100 + finalPct) / 100.0) - 100);
        if (player.Frames.Running && player.Area.Stats.HasWritten(player.Id))
        {
            player.Area.Stats.SetForPlayer(player, Stat.MovementVelocityPlusPct, publishedPct);
            player.Area.Stats.SetForPlayer(player, Stat.CycloneMovementSpeedPlusPctFinal, finalPct);
            player.Area.Stats.SetForPlayer(player, Stat.VirtualMovementVelocityPlusPctFinal, finalPct);
            player.Area.Stats.SetForPlayer(player, Stat.IsChannelling, active ? 1 : 0);
            player.Area.Stats.SetForPlayer(player, Stat.CannotBeKnockedBack,
                active ? 1 : CharacterPlayerStats(player).GetValueOrDefault(Stat.CannotBeKnockedBack));
        }
        player.ApplyMovementSpeedAt(at, forceRelay: true, movementPctOverride: publishedPct);
    }

    // Full player stat snapshots (PublishPlayerStats -> ClientStats) carry the same channel keys so a republish during
    // Cyclone cannot drop the -30% final speed or its knockback immunity.
    internal static void ApplyActiveChannelClientStats(Player player, List<(uint Key, int Value)> stats)
    {
        if (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill)
        {
            int finalPct = player.ChannelMovement.Percent;
            int index = stats.FindIndex(row => row.Key == Stat.MovementVelocityPlusPct);
            int basePct = index >= 0 ? stats[index].Value
                : player.Pools.MovementVelocityPct
                    + (player.Pools.FixedMovementVelocity ? 0 : player.Rampage.Current.MovementPercent);
            int publishedPct = finalPct == 0 ? basePct
                : ActorScale.Saturate((long)Math.Round((100.0 + basePct) * Math.Max(0, 100 + finalPct) / 100.0) - 100);
            Upsert(Stat.MovementVelocityPlusPct, publishedPct);
            Upsert(Stat.CycloneMovementSpeedPlusPctFinal, finalPct);
            Upsert(Stat.VirtualMovementVelocityPlusPctFinal, finalPct);
            Upsert(Stat.IsChannelling, 1);
            Upsert(Stat.CannotBeKnockedBack, 1);
        }
        else if (player.Area is not null && VaalCycloneHoldsQuiet(player))
        {
            Upsert(Stat.CannotBeKnockedBack, 1);
            Upsert(Stat.BaseCannotBeStunned, 1);
            Upsert(Stat.CannotBeStunned, 1);
            Upsert(Stat.CannotBeStunnedBySpells, 1);
        }

        void Upsert(uint key, int value)
        {
            int at = stats.FindIndex(row => row.Key == key);
            if (at < 0) stats.Add((key, value));
            else stats[at] = (key, value);
        }
    }

    // A predictive client walks its own Cyclone without the per-stage slow-down (live: Cyclone of Tumult at 5 stages
    // walked 84-88 cells/s, this walker 44), so the walker leaves it out too, or the client is pulled back.
    static int CycloneMovementPercent(Player player, CycloneStageState state) =>
        ActorScale.Saturate((long)state.BaseMovement
            + (player.Connection.LockstepClient ? (long)state.MovementPerStage * state.Stages : 0));

    // The stage override is separate from the whole stat list. A decay during a roster
    // gap can leave a written count even when the last stage and its timer are gone.
    static void RestoreCycloneStages(Player player)
    {
        int count = CycloneStages.TryGetValue(player, out var state) && state.InArea(player)
            && player.PlayerLife > 0 ? state.Stages : 0;
        PublishCycloneStages(player, count);
    }

    static void PublishCycloneStages(Player player, int count)
    {
        player.Area.Stats.SetForPlayer(player, Stat.CycloneCurrentNumberOfStages, count);
        if (count > 0)
            player.Area.Buffs.SetForPlayer(player, new(CycloneStagesBuffRow, player.Id, Stacks: (ushort)count, KeepInstance: true));
        else
            player.Area.Buffs.ClearForPlayer(player, CycloneStagesBuffRow, player.Id);
        SkillDynamic.MarkChanged(player, SkillDynamicKey.CycloneStages);
    }

    internal static double? CycloneNextChangeAt(Player player, double now)
    {
        if (!CycloneStages.TryGetValue(player, out var state) || !state.InArea(player) || player.PlayerLife == 0) return null;
        if (!state.Held && state.Stages == 0) return null;
        double seconds = state.Held ? state.GainSeconds : state.DecaySeconds;
        if (seconds <= 0) return null;
        if (state.Held && state.Stages >= state.Maximum) return null;
        double next = state.LastTransition + seconds;
        return next > now ? next : now;
    }

    static void ClearCycloneStages(Player player)
    {
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!CycloneStages.TryGetValue(player, out var state)) return;
            CycloneStages.Remove(player);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.CycloneStages);
            if (!state.InArea(player) || player.LeavingArea || player.Closed) return;
            if (state.Stages != 0) PublishCycloneStages(player, 0);
            if (state.Held && player.ChannelMovement.Skill == state.Skill)
            {
                player.ChannelMovement = default;
                SyncCycloneMovementStats(player, AreaTime(player));
            }
        }
    }
}
