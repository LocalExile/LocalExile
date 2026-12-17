public static partial class Game
{
    const ushort MonsterWardBrokenRow = 1878;
    static readonly RuleTable<SpawnedMonster, WardState> MonsterWards = new();
    static volatile bool AnyMonsterWardState;

    public static void StepMonsterWardLocked(GameArea area, uint id, SpawnedMonster monster, double now)
    {
        if (MonsterWards.TryGetValue(monster, out var ward) && ward.Advance(now))
            area.Buffs.Clear(id, MonsterWardBrokenRow, id);
    }

    static int AbsorbMonsterWardLocked(GameArea area, SpawnedMonster monster, int damage, ref int chaos, double now)
    {
        if (damage <= 0 || monster.Invulnerable) return damage;
        var effects = monster.Effects;
        int percent = effects.BaseWardPct;
        uint id = monster.ObjectId;
        if (percent <= 0)
        {
            ClearMonsterWardLocked(area, id, monster);
            return damage;
        }

        uint maximum = WardState.Max(monster.MaxLife * (decimal)percent / 100m, effects[Stat.WardPlusPct]);
        if (maximum == 0)
        {
            ClearMonsterWardLocked(area, id, monster);
            return damage;
        }
        AnyMonsterWardState = true;
        var ward = MonsterWards.GetValue(monster, _ => new());
        ward.SetMaximum(maximum);
        StepMonsterWardLocked(area, id, monster, now);
        bool wasBroken = ward.Broken;
        int remaining = WardDamageLocked(ward, damage, now, effects);
        if (!wasBroken && ward.Broken && id != 0)
            area.Buffs.Set(id, new(MonsterWardBrokenRow, id));

        int absorbed = damage - remaining;
        int other = damage - Math.Clamp(chaos, 0, damage);
        int bypass = Math.Clamp(effects[Stat.BaseDamageBypassWardPct], 0, 100);
        int otherAbsorbed = Math.Min(absorbed, other - (int)((long)other * bypass / 100));
        chaos = Math.Clamp(chaos - (absorbed - otherAbsorbed), 0, remaining);
        return remaining;
    }

    static int WardDamageLocked(WardState ward, int damage, double now, MonsterModEffects effects) =>
        ward.Damage(damage, now, key => effects[key]);

    static void ClearMonsterWardLocked(GameArea area, uint id, SpawnedMonster monster)
    {
        if (AnyMonsterWardState && MonsterWards.Remove(monster) && id != 0) area.Buffs.Clear(id, MonsterWardBrokenRow, id);
    }
}
