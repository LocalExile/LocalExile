using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int MonsterFireAegis = 8950, MonsterPhysicalAegis = 8957;
    static readonly RuleTable<SpawnedMonster, MonsterAegisState> MonsterAegises = new();

    internal static bool IsMonsterAegis(int? effect) => effect is MonsterFireAegis or MonsterPhysicalAegis;

    internal sealed class MonsterAegisSlot(int maximum, double rechargeDelay)
    {
        readonly int capacity = maximum;
        public int Current { get; private set; } = maximum;
        public double RestoresAt { get; private set; } = double.PositiveInfinity;

        public bool Advance(double now)
        {
            if (now < RestoresAt) return false;
            Current = capacity;
            RestoresAt = double.PositiveInfinity;
            return true;
        }

        public int Absorb(int damage, double now)
        {
            int spent = Math.Min(Current, damage);
            if (spent > 0)
            {
                Current -= spent;
                RestoresAt = now + rechargeDelay;
            }
            return spent;
        }
    }

    sealed record MonsterAegisState(MonsterAegisSlot? Fire, MonsterAegisSlot? Physical);

    static void InitMonsterAegisLocked(Player player, uint id, SpawnedMonster monster)
    {
        var fire = Slot(MonsterFireAegis);
        var physical = Slot(MonsterPhysicalAegis);
        if (fire is null && physical is null) return;

        MonsterAegises.GetValue(monster, _ => new(fire, physical));
        if (fire is not null) ShowMonsterAegis(player.Area, id, fire, DamageType.Fire, 0);
        if (physical is not null) ShowMonsterAegis(player.Area, id, physical, DamageType.Physical, 0);

        MonsterAegisSlot? Slot(int effect)
        {
            if (!monster.Kit.Any(skill => skill.Effect == effect)) return null;
            var stats = NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level);
            int maximum = NativeMonsterStat(stats, Stat.AegisUniqueShieldMaxValue);
            int delayMs = NativeMonsterStat(stats, Stat.AegisRechargeDelayMs);
            return maximum > 0 && delayMs > 0 ? new(maximum, delayMs / 1000.0) : null;
        }
    }

    internal static void StepMonsterAegisLocked(GameArea area, uint id, SpawnedMonster monster, double now)
    {
        if (!MonsterAegises.TryGetValue(monster, out var aegis)) return;
        if (aegis.Fire is { } fire && fire.Advance(now)) ShowMonsterAegis(area, id, fire, DamageType.Fire, now);
        if (aegis.Physical is { } physical && physical.Advance(now)) ShowMonsterAegis(area, id, physical, DamageType.Physical, now);
    }

    static int AbsorbMonsterAegisLocked(GameArea area, SpawnedMonster monster, int damage, int impale,
        int chaos, DamagePacket? breakdown, DamageType? singleType, double now)
    {
        if (damage <= 0 || monster.Invulnerable || !MonsterAegises.TryGetValue(monster, out var aegis)) return damage;

        uint id = monster.ObjectId;
        StepMonsterAegisLocked(area, id, monster, now);
        var types = MonsterHitDamageByType(monster, damage, impale, chaos, breakdown, singleType);
        int absorbed = Spend(aegis.Fire, types.Fire, DamageType.Fire) + Spend(aegis.Physical, types.Physical, DamageType.Physical);
        return damage - absorbed;

        int Spend(MonsterAegisSlot? slot, int amount, DamageType type)
        {
            if (slot is null) return 0;
            int spent = slot.Absorb(amount, now);
            if (spent > 0) ShowMonsterAegis(area, id, slot, type, now);
            return spent;
        }
    }

    static void ShowMonsterAegis(GameArea area, uint id, MonsterAegisSlot slot, DamageType type, double now)
    {
        bool fire = type == DamageType.Fire;
        ushort active = fire ? FireAegisBuffRow : PhysicalAegisBuffRow;
        ushort depleted = fire ? FireAegisDepletedBuffRow : PhysicalAegisDepletedBuffRow;
        ushort persist = fire ? FireAegisPersistBuffRow : PhysicalAegisPersistBuffRow;
        area.Buffs.Keep(id, new(persist, id));
        if (slot.Current == 0)
        {
            area.Buffs.Clear(id, active, id);
            area.Buffs.Keep(id, new(depleted, id, U68: Buff.Seconds(slot.RestoresAt - now)));
            return;
        }

        area.Buffs.Clear(id, depleted, id);
        area.Buffs.Keep(id, new(active, id, Values: [fire ? 1u : 5u], Stacks: (ushort)Math.Min(slot.Current, ushort.MaxValue)));
    }
}
