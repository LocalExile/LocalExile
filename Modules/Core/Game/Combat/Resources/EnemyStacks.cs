using GameServer.Core.World;

public static partial class Game
{
    // A debuff that a player gives nearby enemies one stack at a time. Per monster, whoever inflicts it: one shared list capped
    // at the buff's limit (as Withered), one temporary-stat key, one buff whose source is the monster. Each stack has its own
    // end and remembers the player that gave it, so that player leaving takes only his stacks off.
    // perStack: the buff row's stats in their order, each with the amount of one stack.
    internal sealed class EnemyStacks(string buff, string key, int max, double seconds, params (uint Stat, int Amount)[] perStack)
    {
        // Client data names no radius; the code base's "nearby enemies" distance (Slayer's) stands in.
        const int Radius = Slayer.NearbyRadius;

        sealed class State(GameArea area)
        {
            public readonly GameArea Area = area;
            public readonly List<(double Until, Player Source)> Stacks = [];
            public bool Shown, Awake;
            public int ShownStacks;
            public double ShownUntil;
        }

        readonly RuleTable<SpawnedMonster, State> monsters = new();
        // Set by the first stack of this load: until then the debuff step skips all of it.
        volatile bool any;

        ushort BuffRow => BuffRows.Find(buff);

        // One stack for each enemy near the player.
        public void PulseLocked(Player player, double now)
        {
            any = true;
            var here = player.Walk.Position(now);
            foreach (var (id, m) in player.Area.MonstersNear(here, Radius))
            {
                if (!m.Hostile || m.Dead || m.Life == 0 || m.WorldHidden || m.Invulnerable
                    || ArenaHazards.Untargetable(player, m) || Dist(here, m.Walk.Position(now)) > Radius) continue;
                var state = monsters.GetValue(m, _ => new(player.Area));
                var list = state.Stacks;
                for (int i = list.Count - 1; i >= 0; i--)
                    if (list[i].Until <= now) list.RemoveAt(i);
                if (list.Count >= max)
                {
                    int earliest = 0;
                    for (int i = 1; i < list.Count; i++) if (list[i].Until < list[earliest].Until) earliest = i;
                    list.RemoveAt(earliest);
                }
                list.Add((now + seconds, player));
                StepLocked(id, m, now);
                // The debuff step wakes the monster at the earliest end and keeps doing so while stacks remain.
                if (!state.Awake)
                {
                    state.Awake = true;
                    MonsterDebuffsChanged(player, id);
                }
            }
        }

        // Drops ended stacks (all of them once the monster is dead or hostile no more), shows the buff again when the count or
        // the time left changed, and returns the next end. Run from the monster-debuff step and from each pulse.
        public double StepLocked(uint id, SpawnedMonster m, double now)
        {
            if (!any || !monsters.TryGetValue(m, out var s)) return double.PositiveInfinity;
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
            ushort buffRow = BuffRow;
            if (s.Shown && (count != s.ShownStacks || latest != s.ShownUntil))
            {
                if (buffRow != 0) s.Area.Buffs.Clear(id, buffRow, id);
                s.Shown = false;
            }
            if (count == 0)
            {
                m.RemoveTemporaryStats(key);
                m.PresentationChanged?.Invoke();
                monsters.Remove(m);
                return double.PositiveInfinity;
            }
            if (s.Shown) return next;
            if (count != s.ShownStacks)
            {
                m.SetTemporaryStats(key, perStack.ToDictionary(p => p.Stat, p => p.Amount * count));
                m.PresentationChanged?.Invoke();
            }
            s.Shown = true;
            (s.ShownStacks, s.ShownUntil) = (count, latest);
            if (buffRow != 0)
                s.Area.Buffs.Set(id, new(buffRow, id, Values: [.. perStack.Select(p => unchecked((uint)(p.Amount * count)))],
                    U68: Buff.Seconds(latest - now), Stacks: (ushort)count, U82: 0));
            return next;
        }

        // A leaving player (Left) takes only the stacks he gave off the instance's monsters.
        public void ForgetSource(Player player, SpawnedMonster m, double now)
        {
            if (!any || !monsters.TryGetValue(m, out var s)) return;
            for (int i = s.Stacks.Count - 1; i >= 0; i--)
                if (ReferenceEquals(s.Stacks[i].Source, player)) s.Stacks.RemoveAt(i);
            s.Awake = false;
            StepLocked(m.ObjectId, m, now);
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

        public IDisposable Cleanup() => new Unload(this);

        sealed class Unload(EnemyStacks stacks) : IDisposable
        {
            public void Dispose()
            {
                foreach (var (monster, state) in stacks.monsters)
                    if (state.Area.Driven && !state.Area.Owned) state.Area.Defer(_ => stacks.Off(monster, state));
                    else stacks.Off(monster, state);
            }
        }

        void Off(SpawnedMonster monster, State state)
        {
            state.Stacks.Clear();
            if (state.Shown && BuffRow is > 0 and var buffRow)
                state.Area.Buffs.Clear(monster.ObjectId, buffRow, monster.ObjectId);
            state.Shown = false;
            monster.RemoveTemporaryStats(key);
            monster.PresentationChanged?.Invoke();
        }
    }
}
