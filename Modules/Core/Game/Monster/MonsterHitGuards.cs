public static partial class Game
{
    sealed class Guard(uint id, uint source, ushort buff, int percent, int remaining, double until)
    {
        public readonly uint Id = id;
        public readonly uint Source = source;
        public readonly ushort Buff = buff;
        public readonly int Percent = percent;
        public readonly double Until = until;
        public int Remaining = remaining;
    }

    static readonly RuleTable<SpawnedMonster, Guard> Guards = new();

    public static void SetMonsterHitGuard(SpawnedMonster boss, uint id, uint source, ushort buff, int percent,
        int capacity, double until) =>
        Guards.AddOrUpdate(boss, new(id, source, buff, percent, capacity, until));

    internal static int AbsorbMonsterGuardHit(GameArea area, SpawnedMonster boss, int damage, ref int chaos, double now)
    {
        if (damage <= 0 || boss.Invulnerable || !Guards.TryGetValue(boss, out var guard)) return damage;
        if (now >= guard.Until)
        {
            ClearGuard(area, boss, guard);
            return damage;
        }

        int absorbed = (int)Math.Min(guard.Remaining, (long)damage * guard.Percent / 100);
        guard.Remaining -= absorbed;
        chaos -= (int)((long)chaos * absorbed / damage);
        if (guard.Remaining == 0) ClearGuard(area, boss, guard);
        return damage - absorbed;
    }

    static void ClearGuard(GameArea area, SpawnedMonster boss, Guard guard)
    {
        Guards.Remove(boss);
        area.Buffs.Clear(guard.Id, guard.Buff, guard.Source);
    }
}
