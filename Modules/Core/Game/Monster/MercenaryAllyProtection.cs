using GameServer.Core.World;
using static Game;

public static partial class MonsterSkills
{
    const int MercenarySteelskinAlly = 10614, MercenaryPrismplate = 6868, MercenaryBastion = 8959;
    const double MercenaryProtectionRange = 45;
    const ushort MercenaryAllyGuardRow = 1302;
    const string MercenaryGuardStatKey = "mercenary_ally_guard";
    static readonly RuleTable<SpawnedMonster, AllyGuard> MercenaryAllyGuards = new();

    sealed class AllyGuard(GameArea area, uint source, uint target, ushort row, ushort tag, int percent, int life,
        IReadOnlyDictionary<uint, int> stats, double until)
    {
        public readonly GameArea Area = area;
        public readonly uint Source = source, Target = target;
        public readonly ushort Row = row, Tag = tag;
        public readonly int Percent = percent;
        public readonly IReadOnlyDictionary<uint, int> Stats = stats;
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

    static bool CanReceiveMercenaryProtection(Player player, uint casterId, SpawnedMonster caster, uint allyId,
        SpawnedMonster ally, int effect, double now)
    {
        if (ReferenceEquals(caster, ally) || !caster.Hostile || !ally.Hostile || caster.TemporaryAllyUntil > now
            || ally.TemporaryAllyUntil > now || ally.Dead || ally.Life == 0 || ally.EntranceGrace || ally.WorldHidden
            || ally.Invulnerable || ally.Effects[Stat.BaseCannotBeDamaged] != 0 || ally.Attack is { Proxy: true }
            || !caster.CanFight(player) || !ally.CanFight(player)
            || !MercenaryAllyInParty(caster, casterId, ally, allyId)) return false;
        if (effect == MercenarySteelskinAlly && MercenaryAllyGuards.TryGetValue(ally, out var guard) && now < guard.Until)
            return false;
        if (ActiveSkillBuff(ally, effect, now) is not null) return false;
        var from = caster.Walk.Position(now);
        var to = ally.Walk.Position(now);
        return Dist(from, to) <= MercenaryProtectionRange && MinionHasClearShot(player, from, to, targetRadius: 0);
    }

    static void ApplyMercenaryAllyProtection(Player player, uint casterId, SpawnedMonster caster, uint targetId,
        SpawnedMonster target, MonsterSkillUse use, int effect, double now)
    {
        if (use.Seconds <= 0) return;
        int baseMs = use.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration,
            (int)Math.Round(use.Seconds * 1000));
        double duration = SkillDurationModifiers.Seconds(baseMs, key => caster.Effects[key], use.Stats.GetValueOrDefault);
        if (duration <= 0) return;
        if (effect != MercenarySteelskinAlly)
        {
            ApplyBuff(player, targetId, target, casterId, use with { Seconds = duration }, effect);
            return;
        }
        int Get(uint key) => ActorScale.Saturate((long)use.Stats.GetValueOrDefault(key) + caster.Effects[key]);
        long scale = Math.Max(0, 100L + Get(Stat.SteelskinDamageLimitPlusPct));
        int life = ActorScale.Saturate(Math.Max(0, Get(Stat.QuickGuardDamageAbsorbLimit)) * scale / 100);
        int percent = Math.Clamp(Get(Stat.QuickGuardDamageAbsorbedPct), 0, 100);
        if (life <= 0 || percent <= 0) return;
        var area = player.Area;
        ClearMercenaryAllyGuard(area, target);
        ushort tag = player.NextBuff++;
        var guard = new AllyGuard(area, casterId, targetId, use.BuffRow, tag, percent, life, use.Stats, now + duration);
        MercenaryAllyGuards.Add(target, guard);
        target.SetTemporaryStats(MercenaryGuardStatKey, new Dictionary<uint, int> { [Stat.ImmuneToBleeding] = 1 });
        PresentMercenaryAllyGuard(guard, now);
        ExpireMercenaryAllyGuard(player, area, target, guard, duration);
    }

    static void PresentMercenaryAllyGuard(AllyGuard guard, double now)
    {
        double remaining = Math.Max(0, guard.Until - now);
        if (remaining <= 0) return;
        guard.Area.Buffs.Set(guard.Target, global::BuffRows.Spec(guard.Row, guard.Source, guard.Stats, remaining, guard.Tag)
            with { List = [(uint)Math.Max(0, guard.Life)] });
    }

    static void ExpireMercenaryAllyGuard(Player player, GameArea area, SpawnedMonster target, AllyGuard guard, double seconds) =>
        MonsterAreaAfter(player, area, seconds, () =>
        {
            if (MercenaryAllyGuards.TryGetValue(target, out var current) && ReferenceEquals(current, guard))
                ClearMercenaryAllyGuard(area, target);
            return Task.CompletedTask;
        });

    internal static void ClearMercenaryAllyGuard(GameArea area, SpawnedMonster target)
    {
        if (!MercenaryAllyGuards.TryGetValue(target, out var guard)) return;
        MercenaryAllyGuards.Remove(target);
        target.RemoveTemporaryStats(MercenaryGuardStatKey);
        area.Buffs.Clear(guard.Target, guard.Row, guard.Source, tag: guard.Tag);
    }

    internal static void RemoveMercenaryAllyGuardsOnUnload()
    {
        foreach (var (target, guard) in MercenaryAllyGuards)
        {
            target.RemoveTemporaryStats(MercenaryGuardStatKey);
            void Remove(GameArea world) => world.Buffs.Clear(guard.Target, guard.Row, guard.Source, tag: guard.Tag);
            if (guard.Area.Driven && !guard.Area.Owned) guard.Area.Defer(Remove);
            else Remove(guard.Area);
        }
        MercenaryAllyGuards.Clear();
    }

    internal static int AbsorbMercenaryAllyGuard(SpawnedMonster target, int damage, ref int chaos, double now)
    {
        if (damage <= 0 || target.Invulnerable || target.EntranceGrace || target.Effects[Stat.BaseCannotBeDamaged] != 0
            || !MercenaryAllyGuards.TryGetValue(target, out var guard) || now >= guard.Until) return damage;
        int absorbed = Math.Min(guard.Life, (int)((long)damage * guard.Percent / 100));
        if (absorbed <= 0) return damage;
        guard.Life -= absorbed;
        if (guard.Life == 0) ClearMercenaryAllyGuard(guard.Area, target);
        else PresentMercenaryAllyGuard(guard, now);
        int left = damage - absorbed;
        chaos = (int)((long)chaos * left / damage);
        return left;
    }
}
