using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort MonsterGraspingVinesBuffRow = 1992, AstralChainsBuffRow = 2030;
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
    static readonly RuleTable<SpawnedMonster, MonsterGraspingVines> MonsterAstralChains = new();

    const int InextricableFateBuffTemplate = 454;
    sealed class InextricableFatePulse
    {
        public GameArea? Area;
        public Item? Boots;
        public double Next, Interval;
    }

    static readonly RuleTable<Player, InextricableFatePulse> InextricableFatePulses = new();
    static int InextricableFateRadius = 60;

    internal static void LoadInextricableFateData() => InextricableFateRadius =
        ClientTables.Has("BuffTemplates")
            ? ClientTables.Table("BuffTemplates").Row(InextricableFateBuffTemplate)?.Int("AuraRadius") ?? 60
            : 60;

    internal static Task TickInextricableFate(Player player, double _)
    {
        if (player.PlayerLife <= 0 || player.Closed || player.LeavingArea || InTown(player)
            || ItemsOf(player).Items(PlayerInventories.Boots) is not [var boots, ..] || IsInactive(player, boots.Id)
            || (!StatsPublishedByFrame(player) && boots.Item.Rarity != ItemRarity.Unique
                && PlainItemSum(boots.Item, ItemsFor(player).Mods).GetValueOrDefault(
                    Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) <= 0)
            || PlayerStat(player, Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines) <= 0)
        {
            InextricableFatePulses.Remove(player);
            return Task.CompletedTask;
        }

        var area = player.Area;
        double now = AreaTime(player);
        var pulse = InextricableFatePulses.GetOrCreateValue(player);
        bool changedBoots = !ReferenceEquals(pulse.Boots, boots.Item);
        if (changedBoots)
        {
            pulse.Boots = boots.Item;
            pulse.Interval = ItemModStats.LocalAuraParameter(boots.Item, ItemsFor(player).Mods, InextricableFateBuffTemplate,
                Stat.LocalDisplayNearbyStationaryEnemiesGainAGraspingVineEveryXMs) / 1000d;
        }
        if (changedBoots || !ReferenceEquals(pulse.Area, area))
        {
            pulse.Area = area;
            pulse.Next = now + pulse.Interval;
            return Task.CompletedTask;
        }
        if (pulse.Interval <= 0 || now < pulse.Next) return Task.CompletedTask;
        pulse.Next = now + pulse.Interval;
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
        AddMonsterVineLocked(MonsterVines, monster, now,
            BuffRows.Of(MonsterGraspingVinesBuffRow) is { Limit: > 0 } row ? row.Limit : 5);

    static void AddMonsterAstralChainLocked(SpawnedMonster monster, double now) =>
        AddMonsterVineLocked(MonsterAstralChains, monster, now, 3);

    static void AddMonsterVineLocked(RuleTable<SpawnedMonster, MonsterGraspingVines> states,
        SpawnedMonster monster, double now, int limit)
    {
        if (monster.EntranceGrace || monster.Dead || monster.Life == 0) return;
        if (!states.TryGetValue(monster, out var vines))
            states.AddOrUpdate(monster, vines = new(now));
        vines.Advance(monster, now);
        if (vines.Stacks < limit) vines.Stacks++;
    }

    static double StepMonsterGraspingVinesLocked(GameArea area, uint id, SpawnedMonster monster, double now) =>
        StepMonsterVinesLocked(MonsterVines, MonsterGraspingVinesBuffRow, area, id, monster, now)
        * StepMonsterVinesLocked(MonsterAstralChains, AstralChainsBuffRow, area, id, monster, now);

    static double StepMonsterVinesLocked(RuleTable<SpawnedMonster, MonsterGraspingVines> states,
        ushort buffRow, GameArea area, uint id, SpawnedMonster monster, double now)
    {
        if (!states.TryGetValue(monster, out var vines)) return 1;
        if (monster.Dead || monster.Life == 0) vines.Stacks = 0;
        else vines.Advance(monster, now);
        if (vines.Stacks == 0)
        {
            if (vines.ShownStacks > 0) area.Buffs.Clear(id, buffRow, id);
            states.Remove(monster);
            return 1;
        }
        if (vines.ShownStacks != vines.Stacks)
        {
            area.Buffs.Set(id, BuffRows.Spec(buffRow, id, null)
                with { Stacks = (ushort)vines.Stacks });
            vines.ShownStacks = vines.Stacks;
        }
        return Math.Max(0, 1 - GraspingVineSlow * vines.Stacks);
    }
}
