using GameServer.Core.World;

public static partial class Game
{
    public const string PetrificationStatueEffect = "SummonPetrificationStatue";
    // BuffDefinitions rows verified in data/client.db:
    // 1020 = petrification_statue_gaze (Stats=['action_speed_-%']),
    // 613  = petrified (Stats=['is_petrified', 'buff_impl_stat']).
    public const ushort PetrificationStatueGazeBuffRow = 1020;
    public const ushort PetrificationStatuePetrifiedBuffRow = 613;
    public const int PetrificationStatueRange = 55;
    // The skill places the statue in front of the caster. The exact offset needs client calibration.
    const int PetrificationStatueForwardOffset = 5;

    readonly record struct StatueGaze(double Until, int SlowPct, int Ticks, Buff Source);

    sealed class PetrificationDebuffState
    {
        public readonly Dictionary<uint, StatueGaze> Gazes = [];
        public double PetrifiedUntil;
        public uint PetrifiedBy;
        public ushort PetrifiedSkillId;
    }

    sealed class ActivePetrificationStatue
    {
        public required GameArea Area;
        public required uint OwnerId;
        public required ushort SkillId;
        public required Buff Gaze;
        public required (int X, int Y) Position;
        public required double DirX;
        public required double DirY;
        public required int GazeSlowPct;
        public required double PetrifySeconds;
        public required double EndsAt;
        public required ulong Generation;
        public SingleUseCooldownState? Cooldown;
        public int CooldownKey;
        public readonly HashSet<uint> Gazed = [];
    }

    static readonly RuleTable<Player, ActivePetrificationStatue> ActivePetrificationStatues = new();
    static readonly RuleTable<SpawnedMonster, PetrificationDebuffState> PetrificationDebuffs = new();
    static volatile bool AnyPetrificationStatueActive;

    /// <summary>Whether <paramref name="monster"/> is currently petrified (action speed 0) by a Petrification Statue.</summary>
    public static bool MonsterPetrifiedByStatue(SpawnedMonster monster, double now) =>
        AnyPetrificationStatueActive
        && PetrificationDebuffs.TryGetValue(monster, out var state)
        && !monster.Dead && monster.Life > 0 && now < state.PetrifiedUntil;

    /// <summary>Action speed slow (%) from a Petrification Statue's gaze while not yet petrified.</summary>
    public static int PetrificationStatueGazeSlowPct(SpawnedMonster monster, double now)
    {
        if (!AnyPetrificationStatueActive || !PetrificationDebuffs.TryGetValue(monster, out var state)
            || monster.Dead || monster.Life == 0) return 0;
        int strongest = 0;
        foreach (var gaze in state.Gazes.Values)
            if (now < gaze.Until) strongest = Math.Max(strongest, gaze.SlowPct);
        return strongest;
    }

    static Task<bool> CastPetrificationStatue(Player player, ushort skillId, (int X, int Y) aim, Func<bool> current)
    {
        if (!current() || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return Task.FromResult(false);

        double now = AreaTime(player);
        var gem = SupportedSkill(player, skillId);
        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        int gazeSlow = gem.Stats.GetValueOrDefault(Stat.PetrificationStatueTargetActionSpeedMinusPct);
        int petrifyMs = gem.Stats.GetValueOrDefault(Stat.PetrificationStatuePertrifyDurationMs);
        if (duration <= 0 || gazeSlow <= 0) return Task.FromResult(false);

        var origin = player.Walk.Position(now);
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.001) { dx = 1; dy = 0; }
        else { dx /= len; dy /= len; }

        var forward = (origin.X + (int)Math.Round(dx * PetrificationStatueForwardOffset),
            origin.Y + (int)Math.Round(dy * PetrificationStatueForwardOffset));
        var position = origin;
        foreach (var cell in ClientPathfinder.Line(origin, forward).Skip(1))
        {
            if (cell.X < 0 || cell.Y < 0 || cell.X >= player.Layout.GridW || cell.Y >= player.Layout.GridH
                || !player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
            position = cell;
        }
        SummonPetrificationStatueLocked(player, skillId, position, (dx, dy), gazeSlow, petrifyMs / 1000d, duration, now);
        return Task.FromResult(true);
    }

    internal static void SummonPetrificationStatueLocked(Player player, ushort skillId, (int X, int Y) position,
        (double X, double Y) direction, int gazeSlowPct, double petrifySeconds, double duration, double now)
    {
        if (ActivePetrificationStatues.TryGetValue(player, out var prev))
            EndPetrificationStatue(player, prev, now);

        ulong gen = (prev?.Generation ?? 0) + 1;
        var statue = new ActivePetrificationStatue
        {
            Area = player.Area,
            OwnerId = player.Id,
            SkillId = skillId,
            Gaze = new(PetrificationStatueGazeBuffRow, player.Id, skillId),
            Position = position,
            DirX = direction.X,
            DirY = direction.Y,
            GazeSlowPct = gazeSlowPct,
            PetrifySeconds = Math.Max(0.5, petrifySeconds),
            EndsAt = now + duration,
            Generation = gen,
        };
        int effect = SupportedSkill(player, skillId).Effect;
        if (SingleUseState(player, effect, skillId) is { FullyRecovered: false } cooldown)
        {
            statue.Cooldown = cooldown;
            statue.CooldownKey = CooldownKey(player, effect, skillId);
            cooldown.Hold(cooldown.TotalBaseMilliseconds);
            if (player.Connection.Connected && !player.Closed && !player.LeavingArea)
                ProjectilesFor(player).Enqueue(() => SendNativeCooldownRefresh(player));
        }
        ActivePetrificationStatues.AddOrUpdate(player, statue);
        PulsePetrificationStatue(player, statue, now);
        SchedulePetrificationStatueTick(player, statue);
    }

    /// <summary>Pulses the player's active Petrification Statue at <paramref name="now"/>.</summary>
    public static bool PulseActivePetrificationStatue(Player player, double now)
    {
        if (!ActivePetrificationStatues.TryGetValue(player, out var statue) || now >= statue.EndsAt)
            return false;
        PulsePetrificationStatue(player, statue, now);
        return true;
    }

    static void PulsePetrificationStatue(Player player, ActivePetrificationStatue statue, double now)
    {
        var inCone = new HashSet<uint>();
        double stepUntil = Math.Min(statue.EndsAt, now + 0.65);
        foreach (var (id, monster) in statue.Area.MonstersNear(statue.Position, PetrificationStatueRange))
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.OwnerId is not null
                || monster.Invulnerable || monster.WorldHidden)
                continue;
            var pos = monster.Walk.Position(now);
            double dx = pos.X - statue.Position.X, dy = pos.Y - statue.Position.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > PetrificationStatueRange) continue;
            if (dist > 2 && (dx * statue.DirX + dy * statue.DirY) / dist < 0.35) continue;

            var facing = monster.Walk.Facing(now);
            if (dist > 2 && facing.X * dx + facing.Y * dy >= 0) continue;

            inCone.Add(id);
            var state = PetrificationDebuffs.GetOrCreateValue(monster);
            var previous = state.Gazes.GetValueOrDefault(statue.OwnerId);
            bool continuing = ReferenceEquals(previous.Source, statue.Gaze);
            int ticks = continuing && now < previous.Until ? Math.Min(3, previous.Ticks + 1) : 1;
            int slow = ActorScale.Saturate((long)statue.GazeSlowPct * ticks);
            AnyPetrificationStatueActive = true;
            if (continuing) statue.Area.Buffs.Keep(id, statue.Gaze);
            else statue.Area.Buffs.Set(id, statue.Gaze);

            // After 3 gaze pulses (~1.5 s), petrify the monster for petrification_statue_pertrify_duration_ms (5 s).
            if (ticks >= 3 && now >= state.PetrifiedUntil)
            {
                ticks = 0;
                state.PetrifiedBy = statue.OwnerId;
                state.PetrifiedSkillId = statue.SkillId;
                state.PetrifiedUntil = now + statue.PetrifySeconds / monster.RecipientDebuffRate;
                PresentPetrification(statue.Area, id, monster, state, now, monster.RecipientDebuffRate);
            }
            state.Gazes[statue.OwnerId] = new(stepUntil, slow, ticks, statue.Gaze);
        }

        foreach (uint oldId in statue.Gazed)
        {
            if (inCone.Contains(oldId)) continue;
            RemovePetrificationStatueGaze(statue, oldId);
        }
        statue.Gazed.Clear();
        foreach (uint id in inCone) statue.Gazed.Add(id);
    }

    static void RemovePetrificationStatueGaze(ActivePetrificationStatue statue, uint monsterId)
    {
        statue.Area.Buffs.ClearIfCurrent(monsterId, statue.Gaze);
        if (statue.Area.Monsters.TryGetValue(monsterId, out var monster)
            && PetrificationDebuffs.TryGetValue(monster, out var state)
            && ReferenceEquals(state.Gazes.GetValueOrDefault(statue.OwnerId).Source, statue.Gaze))
            state.Gazes.Remove(statue.OwnerId);
    }

    static void RetimePetrification(GameArea area, uint id, SpawnedMonster monster, double now, double oldRate, double rate)
    {
        if (!AnyPetrificationStatueActive || !PetrificationDebuffs.TryGetValue(monster, out var state)
            || state.PetrifiedUntil <= now) return;
        state.PetrifiedUntil = RecipientEffectTime.RetimedDeadline(state.PetrifiedUntil, now, oldRate, rate);
        PresentPetrification(area, id, monster, state, now, rate);
    }

    static void PresentPetrification(GameArea area, uint id, SpawnedMonster monster, PetrificationDebuffState state,
        double now, double rate)
    {
        double end = state.PetrifiedUntil;
        uint source = state.PetrifiedBy;
        area.Buffs.Set(id, new(PetrificationStatuePetrifiedBuffRow, source, state.PetrifiedSkillId,
            U68: Buff.Seconds((end - now) * rate)));
        area.Timers.After(area.Frame, AreaDelayFrames(end - area.Time + 0.05), _ =>
        {
            if (state.PetrifiedUntil == end && state.PetrifiedBy == source
                && area.Time >= end && area.Monsters.GetValueOrDefault(id) == monster)
                area.Buffs.Clear(id, PetrificationStatuePetrifiedBuffRow, source);
        }, source: CombatLifetime);
    }

    static void ClearPetrificationStatueGazeLocked(ActivePetrificationStatue statue)
    {
        foreach (uint id in statue.Gazed) RemovePetrificationStatueGaze(statue, id);
        statue.Gazed.Clear();
    }

    internal static void ClearPetrificationStatue(Player player)
    {
        if (!ActivePetrificationStatues.TryGetValue(player, out var statue)) return;
        EndPetrificationStatue(player, statue, statue.Area.Time);
    }

    static void EndPetrificationStatue(Player player, ActivePetrificationStatue statue, double now)
    {
        if (!ActivePetrificationStatues.TryGetValue(player, out var current) || current != statue) return;
        ActivePetrificationStatues.Remove(player);
        ClearPetrificationStatueGazeLocked(statue);
        if (statue.Cooldown is { Held: true } cooldown)
        {
            double resumedAt = Math.Min(now, statue.EndsAt);
            cooldown.Resume(resumedAt, cooldown.TotalBaseMilliseconds);
            player.SkillReadyAt[statue.CooldownKey] = resumedAt + cooldown.RemainingSeconds;
            if (CurrentGameWork && player.Connection.Connected && !player.Closed && !player.LeavingArea
                && ReferenceEquals(player.Area, statue.Area))
                ProjectilesFor(player).Enqueue(() => SendNativeCooldownRefresh(player));
        }
    }

    internal static void ClearAllPetrificationStatues()
    {
        foreach (var (player, _) in ActivePetrificationStatues) ClearPetrificationStatue(player);
        AnyPetrificationStatueActive = false;
    }

    static void SchedulePetrificationStatueTick(Player player, ActivePetrificationStatue statue)
    {
        AfterSeconds(player, Math.Min(0.5, Math.Max(0, statue.EndsAt - statue.Area.Time)), () =>
        {
            if (!ActivePetrificationStatues.TryGetValue(player, out var current) || !ReferenceEquals(current, statue))
                return;
            double now = statue.Area.Time;
            if (!CurrentGameWork || now >= statue.EndsAt || player.Closed || player.LeavingArea
                || player.PlayerLife == 0 || !ReferenceEquals(player.Area, statue.Area))
            {
                EndPetrificationStatue(player, statue, now);
                return;
            }
            PulsePetrificationStatue(player, statue, now);
            SchedulePetrificationStatueTick(player, statue);
        }, cancelled: () => EndPetrificationStatue(player, statue, statue.Area.Time));
    }
}
