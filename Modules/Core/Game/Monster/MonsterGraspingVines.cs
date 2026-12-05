using GameServer.Core;

public static partial class Game
{
    const ushort MonsterGraspingVinesBuffRow = 1992;
    const double GraspingVineSlow = .05;
    // Movement breaks vines one by one. The client rows do not specify the interval.
    const double GraspingVineBreakSeconds = .25;

    sealed class MonsterGraspingVines(double now)
    {
        public double LastUpdate = now, MovingSeconds;
        public int Stacks, ShownStacks;

        public void Advance(SpawnedMonster monster, double now)
        {
            if (now <= LastUpdate) return;
            MovingSeconds += monster.Walk.MovingSeconds(LastUpdate, now);
            LastUpdate = now;
            int broken = (int)Math.Min(Stacks, MovingSeconds / GraspingVineBreakSeconds);
            Stacks -= broken;
            MovingSeconds = Stacks > 0 ? MovingSeconds - broken * GraspingVineBreakSeconds : 0;
        }
    }

    static readonly RuleTable<SpawnedMonster, MonsterGraspingVines> MonsterVines = new();

    const int InextricableFateBuffTemplate = 454;
    sealed class InextricableFatePulse
    {
        public GameArea? Area;
        public double Next;
    }

    static readonly RuleTable<Player, InextricableFatePulse> InextricableFatePulses = new();
    static int InextricableFateRadius = 60;

    internal static void LoadInextricableFateData() => InextricableFateRadius =
        ClientTables.Has("BuffTemplates")
            ? ClientTables.Table("BuffTemplates").Row(InextricableFateBuffTemplate)?.Int("AuraRadius") ?? 60
            : 60;

    internal static Task TickInextricableFate(Player player, double elapsed)
    {
        int intervalMs = 0;
        if (player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && !InTown(player)
            && PlayerStat(player, Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) > 0
            && ItemsOf(player).Items(PlayerInventories.Boots).FirstOrDefault() is { } boots && !IsInactive(player, boots.Id))
            intervalMs = ItemModStats.AuraModifierValues(boots.Item, ItemsFor(player).Mods, InextricableFateBuffTemplate,
                localParameter: Stat.LocalDisplayNearbyStationaryEnemiesGainAGraspingVineEveryXMs).Sum(stat => stat.Value);
        if (intervalMs <= 0)
        {
            InextricableFatePulses.Remove(player);
            return Task.CompletedTask;
        }

        var area = player.Area;
        double now = AreaTime(player), interval = intervalMs / 1000d;
        var pulse = InextricableFatePulses.GetOrCreateValue(player);
        if (!ReferenceEquals(pulse.Area, area))
        {
            pulse.Area = area;
            pulse.Next = now + interval;
            return Task.CompletedTask;
        }
        if (now < pulse.Next) return Task.CompletedTask;
        pulse.Next = now + interval;
        var at = player.Walk.Position(now);
        int radius = InextricableFateRadius;
        lock (area.Monsters)
            foreach (var (id, target) in area.MonstersNear(at, radius))
            {
                if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.WorldHidden
                    || target.Walk.Moving(now) || Dist(at, target.Walk.Position(now)) > radius) continue;
                AddMonsterGraspingVineLocked(target, now);
                StepMonsterGraspingVinesLocked(area, id, target, now);
            }
        return Task.CompletedTask;
    }

    static bool HasMonsterGraspingVinesLocked(SpawnedMonster monster, double now, int minimum)
    {
        if (minimum <= 0 || !MonsterVines.TryGetValue(monster, out var vines)) return false;
        vines.Advance(monster, now);
        return vines.Stacks >= minimum;
    }

    public static void AddMonsterGraspingVineLocked(SpawnedMonster monster, double now) =>
        AddMonsterGraspingVineLocked(monster, now, BuffRows.Of(MonsterGraspingVinesBuffRow) is { Limit: > 0 } row ? row.Limit : 5);

    static void AddMonsterGraspingVineLocked(SpawnedMonster monster, double now, int limit)
    {
        if (monster.EntranceGrace) return;
        if (!MonsterVines.TryGetValue(monster, out var vines))
            MonsterVines.AddOrUpdate(monster, vines = new(now));
        vines.Advance(monster, now);
        if (vines.Stacks < limit) vines.Stacks++;
    }

    static double StepMonsterGraspingVinesLocked(GameArea area, uint id, SpawnedMonster monster, double now)
    {
        if (!MonsterVines.TryGetValue(monster, out var vines)) return 1;
        if (monster.Dead || monster.Life == 0) vines.Stacks = 0;
        else vines.Advance(monster, now);
        if (vines.Stacks == 0)
        {
            if (vines.ShownStacks > 0) area.Buffs.Clear(id, MonsterGraspingVinesBuffRow, id);
            MonsterVines.Remove(monster);
            return 1;
        }
        if (vines.ShownStacks != vines.Stacks)
        {
            area.Buffs.Set(id, BuffRows.Spec(MonsterGraspingVinesBuffRow, id, null)
                with { Stacks = (ushort)vines.Stacks });
            vines.ShownStacks = vines.Stacks;
        }
        return Math.Max(0, 1 - GraspingVineSlow * vines.Stacks);
    }
}
