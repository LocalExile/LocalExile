using GameServer.Core.World;

public static partial class Game
{
    // "You're the crazy one!" (Delirious Bloodline): while affected by Glorious Madness, every second each nearby enemy gets
    // one Mania stack. BuffDefinitions "maina" (row 1500): base_damage_taken_+%, action_speed_-%, life_recovery_rate_+% and
    // energy_shield_recovery_rate_+%, BuffLimit 15; the per-stack amounts and the 15 s are the passive's ReminderTextMania.
    const uint ManiaStat = Stat.InflictManiaOnNearbyEnemiesEverySecondWhileAffectedByGloriousMadness;
    static ushort ManiaBuffRow => BuffRows.Find("maina");
    const int ManiaMaxStacks = 15;
    const double ManiaSeconds = 15;
    // Client data names no radius; the code base's "nearby enemies" distance (Slayer's) stands in.
    const int ManiaRadius = Slayer.NearbyRadius;
    const int ManiaDamageTakenPct = 4, ManiaActionSlowPct = 2, ManiaRecoveryPct = -10;
    const string ManiaKey = "glorious_madness_mania";

    // Per monster, whoever inflicts it: one shared list capped at 15 (as Withered), one temporary-stat key, one buff whose
    // source is the monster. Each stack remembers the player that gave it, so that player leaving takes only his stacks off.
    sealed class ManiaStacks(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly List<(double Until, Player Source)> Stacks = [];
        public bool Shown, Awake;
        public int ShownStacks;
        public double ShownUntil;
    }

    // Per player: only the pulse clock.
    sealed class ManiaState
    {
        public bool Enabled;
        public double NextTick;
        public object? Area;
    }

    static readonly RuleTable<Player, ManiaState> ManiaStates = new();
    static readonly RuleTable<SpawnedMonster, ManiaStacks> ManiaMonsters = new();
    // Set when any player of this load has had the stat: until then the stat build and the debuff step skip all of it.
    static volatile bool ManiaAny;

    // Called while the player's stats are built: whether the stat is on and Glorious Madness is up. Players without the
    // stat never get a state, so nothing runs for them.
    static void ManiaEnable(Player player, bool enabled)
    {
        if (!enabled)
        {
            if (ManiaAny && ManiaStates.TryGetValue(player, out var off)) off.Enabled = false;
            return;
        }
        ManiaAny = true;
        ManiaStates.GetValue(player, static _ => new()).Enabled = true;
    }

    static void ManiaReconcileLocked(Player player, double now, bool active)
    {
        if (!ManiaAny || !ManiaStates.TryGetValue(player, out var state)) return;
        if (!ReferenceEquals(state.Area, player.Area))
        {
            state.NextTick = 0;
            state.Area = player.Area;
        }
        if (active && state.Enabled && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && CurrentGameRules)
        {
            if (state.NextTick == 0) state.NextTick = now + 1;
            else if (now >= state.NextTick)
            {
                state.NextTick = now - state.NextTick > 1 ? now + 1 : state.NextTick + 1;
                ManiaPulseLocked(player, now);
            }
        }
        else state.NextTick = 0;
    }

    static void ManiaPulseLocked(Player player, double now)
    {
        var here = player.Walk.Position(now);
        foreach (var (id, m) in player.Area.MonstersNear(here, ManiaRadius))
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.WorldHidden || m.Invulnerable
                || ArenaHazards.Untargetable(player, m) || Dist(here, m.Walk.Position(now)) > ManiaRadius) continue;
            var stacks = ManiaMonsters.GetValue(m, _ => new(player.Area));
            var list = stacks.Stacks;
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].Until <= now) list.RemoveAt(i);
            if (list.Count >= ManiaMaxStacks)
            {
                int earliest = 0;
                for (int i = 1; i < list.Count; i++) if (list[i].Until < list[earliest].Until) earliest = i;
                list.RemoveAt(earliest);
            }
            list.Add((now + ManiaSeconds, player));
            ManiaStepLocked(id, m, now);
            // The debuff step wakes the monster at the earliest end and keeps doing so while stacks remain.
            if (!stacks.Awake)
            {
                stacks.Awake = true;
                MonsterDebuffsChanged(player, id);
            }
        }
    }

    // Drops ended stacks (all of them once the monster is dead or hostile no more), shows the buff again when the count or
    // the time left changed, and returns the next end. Run from the monster-debuff step and from each pulse.
    static double ManiaStepLocked(uint id, SpawnedMonster m, double now)
    {
        if (!ManiaAny || !ManiaMonsters.TryGetValue(m, out var s)) return double.PositiveInfinity;
        var list = s.Stacks;
        if (m.Dead || m.Life == 0 || !m.Hostile) list.Clear();
        double latest = 0, next = double.PositiveInfinity;
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Until <= now) list.RemoveAt(i);
        foreach (var (until, _) in list)
        {
            latest = Math.Max(latest, until);
            next = Math.Min(next, until);
        }
        int count = list.Count;
        ushort buffRow = ManiaBuffRow;
        if (s.Shown && (count != s.ShownStacks || latest != s.ShownUntil))
        {
            if (buffRow != 0) s.Area.Buffs.Clear(id, buffRow, id);
            s.Shown = false;
        }
        if (count == 0)
        {
            m.RemoveTemporaryStats(ManiaKey);
            m.PresentationChanged?.Invoke();
            ManiaMonsters.Remove(m);
            return double.PositiveInfinity;
        }
        if (s.Shown) return next;
        if (count != s.ShownStacks)
        {
            m.SetTemporaryStats(ManiaKey, new Dictionary<uint, int>(4)
            {
                [Stat.BaseDamageTakenPlusPct] = ManiaDamageTakenPct * count,
                [Stat.ActionSpeedMinusPct] = ManiaActionSlowPct * count,
                [Stat.LifeRecoveryRatePlusPct] = ManiaRecoveryPct * count,
                [Stat.EnergyShieldRecoveryRatePlusPct] = ManiaRecoveryPct * count,
            });
            m.PresentationChanged?.Invoke();
        }
        s.Shown = true;
        (s.ShownStacks, s.ShownUntil) = (count, latest);
        if (buffRow != 0)
            s.Area.Buffs.Set(id, new(buffRow, id,
                Values: [ManiaDamageTakenPct * (uint)count, ManiaActionSlowPct * (uint)count,
                    unchecked((uint)(ManiaRecoveryPct * count)), unchecked((uint)(ManiaRecoveryPct * count))],
                U68: Buff.Seconds(latest - now), Stacks: (ushort)count, U82: 0));
        return next;
    }

    // A leaving player (Left) takes only the stacks he gave off the instance's monsters.
    static void ForgetManiaSource(Player player, SpawnedMonster m, double now)
    {
        if (!ManiaAny || !ManiaMonsters.TryGetValue(m, out var s)) return;
        for (int i = s.Stacks.Count - 1; i >= 0; i--)
            if (ReferenceEquals(s.Stacks[i].Source, player)) s.Stacks.RemoveAt(i);
        s.Awake = false;
        ManiaStepLocked(m.ObjectId, m, now);
        if (s.Stacks.Count > 0)
        {
            Player? peer = null;
            for (int i = 0; i < s.Stacks.Count; i++)
            {
                var candidate = s.Stacks[i].Source;
                if (!ReferenceEquals(candidate, player) && !candidate.Closed && !candidate.LeavingArea
                    && ReferenceEquals(candidate.Area, s.Area))
                { peer = candidate; break; }
            }
            if (peer is null)
                foreach (var candidate in AreaPlayers(player))
                    if (!ReferenceEquals(candidate, player) && !candidate.Closed && !candidate.LeavingArea)
                    { peer = candidate; break; }
            if (peer is not null)
            {
                s.Awake = true;
                MonsterDebuffsChanged(peer, m.ObjectId);
            }
        }
    }

    internal static IDisposable CleanupMania() => new ManiaCleanup();

    sealed class ManiaCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (monster, state) in ManiaMonsters)
                if (state.Area.Driven && !state.Area.Owned) state.Area.Defer(_ => Off(monster, state));
                else Off(monster, state);
        }

        static void Off(SpawnedMonster monster, ManiaStacks state)
        {
            state.Stacks.Clear();
            if (state.Shown && ManiaBuffRow is > 0 and var buffRow)
                state.Area.Buffs.Clear(monster.ObjectId, buffRow, monster.ObjectId);
            state.Shown = false;
            monster.RemoveTemporaryStats(ManiaKey);
            monster.PresentationChanged?.Invoke();
        }
    }
}
