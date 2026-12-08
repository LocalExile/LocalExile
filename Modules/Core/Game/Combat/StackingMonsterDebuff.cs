using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class StackingMonsterDebuff(ushort row, string key, int cap, double seconds,
        IReadOnlyDictionary<uint, int> perStack)
    {
        sealed class Applied(GameArea area)
        {
            public GameArea Area { get; } = area;
            public List<AreaTimer> Stacks { get; } = [];
        }

        readonly RuleTable<SpawnedMonster, Applied> active = new();

        public void Apply(GameArea area, SpawnedMonster target)
        {
            var state = active.GetValue(target, _ => new(area));
            if (state.Stacks.Count == cap)
            {
                state.Stacks[0].Cancel();
                state.Stacks.RemoveAt(0);
            }
            long frames = (long)Math.Ceiling(seconds / FrameSeconds);
            state.Stacks.Add(area.Timers.After(area.Frame, frames, timer =>
            {
                state.Stacks.Remove(timer);
                Update(target, state);
            }, source: CombatLifetime));
            Update(target, state);
        }

        void Update(SpawnedMonster target, Applied state)
        {
            int stacks = state.Stacks.Count;
            if (stacks == 0 || target.Dead || target.Life == 0)
            {
                Clear(target, state);
                return;
            }
            var stats = perStack.ToDictionary(stat => stat.Key, stat => stat.Value * stacks);
            target.SetTemporaryStats(key, stats);
            double remaining = state.Stacks[0].FramesLeft(state.Area.Frame) * FrameSeconds;
            var buff = BuffRows.Spec(row, target.ObjectId, stats, remaining);
            state.Area.Buffs.Set(target.ObjectId, buff with { Stacks = (ushort)stacks });
            target.PresentationChanged?.Invoke();
        }

        void Clear(SpawnedMonster target, Applied state)
        {
            foreach (var timer in state.Stacks) timer.Cancel();
            state.Stacks.Clear();
            target.RemoveTemporaryStats(key);
            state.Area.Buffs.Clear(target.ObjectId, row, target.ObjectId);
            active.Remove(target);
            target.PresentationChanged?.Invoke();
        }

        public void ClearAll()
        {
            foreach (var (target, state) in active)
            {
                if (state.Area.Driven && !state.Area.Owned) state.Area.Defer(_ => Clear(target, state));
                else Clear(target, state);
            }
        }
    }

    internal static IDisposable CleanupStackingEnemyDebuffs() => new StackingEnemyDebuffCleanup();

    sealed class StackingEnemyDebuffCleanup : IDisposable
    {
        public void Dispose()
        {
            Mania.ClearAll();
            Barnacles.ClearAll();
            foreach (var (player, _) in BarnaclePulses) BarnaclePulses.Remove(player);
        }
    }
}
