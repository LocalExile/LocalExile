using GameServer.Core.World;
using static Game;

public static partial class MonsterSkills
{
    const int MercenarySteelskinAlly = 10614, MercenaryPrismplate = 6868, MercenaryBastion = 8959;
    const double MercenaryProtectionRange = 45;
    const ushort MercenaryAllyGuardRow = 1302;
    static readonly RuleTable<SpawnedMonster, AllyGuard> MercenaryAllyGuards = new();

    sealed class AllyGuard(GameArea area, uint source, uint target, ushort tag, int percent, int life, double until)
    {
        public readonly GameArea Area = area;
        public readonly uint Source = source, Target = target;
        public readonly ushort Tag = tag;
        public readonly int Percent = percent;
        public readonly double Until = until;
        public int Life = life;
    }

    static bool IsMercenaryAllyProtection(int? effect) =>
        effect is MercenarySteelskinAlly or MercenaryPrismplate or MercenaryBastion;

    static MonsterSkillUse MercenaryAllyProtectionOf(SkillCatalog skills, int effect, byte level, MonsterSkillShape shape)
    {
        var own = GolemData.Skill(skills, effect, level).Stats;
        double seconds = own.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (effect == MercenarySteelskinAlly) return new(shape, MercenaryAllyGuardRow, seconds, own);
        // AddBuffToTargetVarieties[79,81] supplies the buff rows and values outside the skill stat sets.
        return effect == MercenaryPrismplate
            ? new(shape, 2609, seconds, new Dictionary<uint, int> { [Stat.ArmourPctAppliesToFireColdLightningDamage] = 10 })
            : new(shape, 848, seconds, new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1, [Stat.CannotDie] = 1 });
    }

    static bool CanReceiveMercenaryProtection(Player player, SpawnedMonster caster, SpawnedMonster ally, int effect, double now)
    {
        if (ReferenceEquals(caster, ally) || !caster.Hostile || !ally.Hostile || caster.TemporaryAllyUntil > now
            || ally.TemporaryAllyUntil > now || ally.Dead || ally.Life == 0 || ally.EntranceGrace || ally.WorldHidden
            || !caster.CanFight(player) || !ally.CanFight(player)) return false;
        if (effect == MercenarySteelskinAlly && MercenaryAllyGuards.TryGetValue(ally, out var guard) && now < guard.Until)
            return false;
        if (ActiveSkillBuff(ally, effect, now) is not null) return false;
        var from = caster.Walk.Position(now);
        var to = ally.Walk.Position(now);
        return Dist(from, to) <= MercenaryProtectionRange && MinionHasClearShot(player, from, to, targetRadius: 0);
    }

    static void ApplyMercenaryAllyProtection(Player player, uint casterId, uint targetId, SpawnedMonster target,
        MonsterSkillUse use, int effect, double now)
    {
        if (use.Seconds <= 0) return;
        if (effect != MercenarySteelskinAlly)
        {
            ApplyBuff(player, targetId, target, casterId, use, effect);
            return;
        }
        int life = use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbLimit);
        int percent = use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbedPct);
        if (life <= 0 || percent <= 0) return;
        var area = player.Area;
        ClearMercenaryAllyGuard(area, target);
        ushort tag = player.NextBuff++;
        var guard = new AllyGuard(area, casterId, targetId, tag, percent, life, now + use.Seconds);
        MercenaryAllyGuards.Add(target, guard);
        area.Buffs.Set(targetId, global::BuffRows.Spec(use.BuffRow, casterId, use.Stats, use.Seconds, tag));
        _ = ExpireMercenaryAllyGuard(player, area, target, guard, use.Seconds);
    }

    static async Task ExpireMercenaryAllyGuard(Player player, GameArea area, SpawnedMonster target, AllyGuard guard, double seconds)
    {
        await AreaDelay(player, seconds);
        if (MercenaryAllyGuards.TryGetValue(target, out var current) && ReferenceEquals(current, guard))
            ClearMercenaryAllyGuard(area, target);
    }

    internal static void ClearMercenaryAllyGuard(GameArea area, SpawnedMonster target)
    {
        if (!MercenaryAllyGuards.TryGetValue(target, out var guard)) return;
        MercenaryAllyGuards.Remove(target);
        area.Buffs.Clear(guard.Target, MercenaryAllyGuardRow, guard.Source, tag: guard.Tag);
    }

    internal static int AbsorbMercenaryAllyGuard(SpawnedMonster target, int damage, ref int chaos, double now)
    {
        if (damage <= 0 || !MercenaryAllyGuards.TryGetValue(target, out var guard) || now >= guard.Until) return damage;
        int absorbed = Math.Min(guard.Life, (int)((long)damage * guard.Percent / 100));
        guard.Life -= absorbed;
        if (guard.Life == 0) ClearMercenaryAllyGuard(guard.Area, target);
        int left = damage - absorbed;
        chaos = (int)((long)chaos * left / damage);
        return left;
    }
}
