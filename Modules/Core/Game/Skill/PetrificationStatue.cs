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

    sealed class PetrificationDebuffState
    {
        public double GazeUntil;
        public int GazeSlowPct;
        public int GazeTicks;
        public double PetrifiedUntil;
        public uint SourceId;
    }

    sealed class ActivePetrificationStatue
    {
        public required GameArea Area;
        public required uint OwnerId;
        public required ushort SkillId;
        public required (int X, int Y) Position;
        public required double DirX;
        public required double DirY;
        public required int GazeSlowPct;
        public required double PetrifySeconds;
        public required double EndsAt;
        public required ulong Generation;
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
    public static int PetrificationStatueGazeSlowPct(SpawnedMonster monster, double now) =>
        AnyPetrificationStatueActive
        && PetrificationDebuffs.TryGetValue(monster, out var state)
        && !monster.Dead && monster.Life > 0 && now < state.GazeUntil
            ? state.GazeSlowPct
            : 0;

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

        SummonPetrificationStatueLocked(player, skillId, origin, (dx, dy), gazeSlow, petrifyMs / 1000d, duration, now);
        return Task.FromResult(true);
    }

    internal static void SummonPetrificationStatueLocked(Player player, ushort skillId, (int X, int Y) position,
        (double X, double Y) direction, int gazeSlowPct, double petrifySeconds, double duration, double now)
    {
        if (ActivePetrificationStatues.TryGetValue(player, out var prev))
            ClearPetrificationStatueGazeLocked(prev);

        ulong gen = (prev?.Generation ?? 0) + 1;
        var statue = new ActivePetrificationStatue
        {
            Area = player.Area,
            OwnerId = player.Id,
            SkillId = skillId,
            Position = position,
            DirX = direction.X,
            DirY = direction.Y,
            GazeSlowPct = gazeSlowPct,
            PetrifySeconds = Math.Max(0.5, petrifySeconds),
            EndsAt = now + duration,
            Generation = gen,
        };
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

            inCone.Add(id);
            var state = PetrificationDebuffs.GetOrCreateValue(monster);
            state.SourceId = statue.OwnerId;
            state.GazeSlowPct = statue.GazeSlowPct;
            state.GazeUntil = Math.Max(state.GazeUntil, stepUntil);
            state.GazeTicks++;
            AnyPetrificationStatueActive = true;
            statue.Area.Buffs.Keep(id, new(PetrificationStatueGazeBuffRow, statue.OwnerId, statue.SkillId));

            // After 3 gaze pulses (~1.5 s), petrify the monster for petrification_statue_pertrify_duration_ms (5 s).
            if (state.GazeTicks >= 3 && now >= state.PetrifiedUntil)
            {
                state.GazeTicks = 0;
                state.PetrifiedUntil = now + statue.PetrifySeconds;
                statue.Area.Buffs.Set(id, new(PetrificationStatuePetrifiedBuffRow, statue.OwnerId, statue.SkillId,
                    U68: Buff.Seconds(statue.PetrifySeconds)));
                double petrifyEnd = state.PetrifiedUntil;
                AfterSeconds(player, statue.PetrifySeconds + 0.05, () =>
                {
                    if (statue.Area.Time >= state.PetrifiedUntil && state.PetrifiedUntil == petrifyEnd)
                        statue.Area.Buffs.Clear(id, PetrificationStatuePetrifiedBuffRow, statue.OwnerId);
                });
            }
        }

        foreach (uint oldId in statue.Gazed)
        {
            if (inCone.Contains(oldId)) continue;
            statue.Area.Buffs.Clear(oldId, PetrificationStatueGazeBuffRow, statue.OwnerId);
            if (statue.Area.Monsters.TryGetValue(oldId, out var departed)
                && PetrificationDebuffs.TryGetValue(departed, out var st))
            {
                st.GazeTicks = 0;
                st.GazeUntil = 0;
            }
        }
        statue.Gazed.Clear();
        foreach (uint id in inCone) statue.Gazed.Add(id);
    }

    static void ClearPetrificationStatueGazeLocked(ActivePetrificationStatue statue)
    {
        foreach (uint id in statue.Gazed)
        {
            statue.Area.Buffs.Clear(id, PetrificationStatueGazeBuffRow, statue.OwnerId);
            if (statue.Area.Monsters.TryGetValue(id, out var m)
                && PetrificationDebuffs.TryGetValue(m, out var st))
            {
                st.GazeTicks = 0;
                st.GazeUntil = 0;
            }
        }
        statue.Gazed.Clear();
    }

    internal static void ClearPetrificationStatue(Player player)
    {
        if (!ActivePetrificationStatues.TryGetValue(player, out var statue)) return;
        ActivePetrificationStatues.Remove(player);
        ClearPetrificationStatueGazeLocked(statue);
    }

    internal static void ClearAllPetrificationStatues()
    {
        foreach (var (player, _) in ActivePetrificationStatues) ClearPetrificationStatue(player);
        AnyPetrificationStatueActive = false;
    }

    static void SchedulePetrificationStatueTick(Player player, ActivePetrificationStatue statue)
    {
        AfterSeconds(player, 0.5, () =>
        {
            if (!ActivePetrificationStatues.TryGetValue(player, out var current) || !ReferenceEquals(current, statue))
                return;
            double now = statue.Area.Time;
            if (!CurrentGameWork || now >= statue.EndsAt || player.Closed || player.LeavingArea
                || player.PlayerLife == 0 || !ReferenceEquals(player.Area, statue.Area))
            {
                ActivePetrificationStatues.Remove(player);
                ClearPetrificationStatueGazeLocked(statue);
                return;
            }
            PulsePetrificationStatue(player, statue, now);
            SchedulePetrificationStatueTick(player, statue);
        });
    }
}
