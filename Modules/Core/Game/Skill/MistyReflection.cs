public static partial class Game
{
    internal const string MistyReflectionEffect = "MistyReflection";
    const ushort MistyReflectionDebuffRow = 2668;
    // BuffVisuals.misty_reflection_clone on the same visual-only buff used by other player copies.
    const ushort MistyReflectionVisual = 1138;
    const int MistyReflectionDamagePct = 30;
    const int MistyReflectionDebuffMs = 4000;

    static readonly SummonCatalog.Definition MistyReflection = new(MistyReflectionEffect,
        MistyReflectionEffect, "Metadata/Monsters/Clone/MarauderCloneImmobile", 0, 0, Follows: false);

    sealed record ReflectionDebuff(double Until);

    static readonly RuleTable<SpawnedMonster, ReflectionDebuff> MistyReflectionDebuffs = new();
    static volatile bool AnyMistyReflections;

    static double MistyReflectionBaseLife(Player player, SupportedGem gem) =>
        Math.Max(1, player.PlayerMaxLife * (double)GolemStat(gem.Stats,
            Stat.MistyReflectionCloneBaseMaximumLifePctOfOwnerMaximumLife) / 100);

    static async Task<bool> CreateMistyReflection(Player player, ushort skill, (int X, int Y) from, Func<bool> current) =>
        await SummonFighterCore(player, skill, MistyReflection, from, current: current) != 0;

    static bool MistyReflectionEnemy(SpawnedMonster monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false, EntranceGrace: false };

    static void MistyReflectionAppeared(Player player, GolemState.Golem clone, SupportedGem gem, double now)
    {
        player.Area.Buffs.Set(clone.Id, new(MirageWarriorDisplayBuffRow, Visual: MistyReflectionVisual,
            U68: Buff.Seconds(player.Summons.Until[clone.Id] - now)));
        int radius = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        double seconds = FlaskGrounds.TauntSeconds * Math.Max(0, 1 + PlayerStat(player, Stat.TauntDurationPlusPct) / 100d);
        TauntFromSummonLocked(player, clone, radius, seconds, now);
    }

    static void TauntFromSummonLocked(Player player, GolemState.Golem clone, int radius, double seconds, double now)
    {
        if (seconds <= 0) return;
        var at = clone.Monster.Walk.Position(now);
        foreach (var (id, enemy) in player.Area.MonstersNear(at, radius))
        {
            if (!MistyReflectionEnemy(enemy) || MonsterAsleep(player, id) || Dist(at, enemy.Walk.Position(now)) > radius
                || enemy.Effects[Stat.CannotBeTaunted] != 0 || enemy.TauntedUntil > now
                || DecoyTarget(enemy, now) is not null || ActiveMinionTaunter(player, id, enemy, now) is not null) continue;
            clone.Taunts[id] = now + seconds / enemy.RecipientDebuffRate;
            MinionTauntSources.AddOrUpdate(enemy, new(player.Area, id, clone));
            enemy.Aggro = true;
        }
    }

    internal static void MistyReflectionKilled(Player player, GolemState.Golem clone, double now)
    {
        if (!player.Summons.Until.TryGetValue(clone.Id, out double until) || now >= until) return;
        var at = clone.Monster.Walk.Position(now);
        var gem = SupportedSkill(player, clone.Source);
        if (!gem.RequirementsMet || SkillsFor(player).EffectId(gem.Effect) != MistyReflectionEffect) return;
        int radius = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        double seconds = SkillDurationModifiers.Seconds(MistyReflectionDebuffMs,
            k => PlayerStat(player, k), k => GolemStat(gem.Stats, k), DurationKinds(player, gem.Effect));
        foreach (var (id, enemy) in player.Area.MonstersNear(at, radius))
        {
            if (!MistyReflectionEnemy(enemy) || Dist(at, enemy.Walk.Position(now)) > radius) continue;
            double duration = seconds / enemy.RecipientDebuffRate;
            if (duration <= 0 || MistyReflectionDebuffs.TryGetValue(enemy, out var old) && old.Until >= now + duration) continue;
            SetMistyReflectionDebuff(player, id, enemy, now, now + duration);
        }
    }

    static void SetMistyReflectionDebuff(Player player, uint id, SpawnedMonster enemy, double now, double until)
    {
        AnyMistyReflections = true;
        MistyReflectionDebuffs.AddOrUpdate(enemy, new(until));
        player.Area.Buffs.Set(id, new(MistyReflectionDebuffRow,
            Values: [unchecked((uint)-MistyReflectionDamagePct), MistyReflectionDamagePct], U68: Buff.Seconds(until - now)));
    }

    static void RetimeMistyReflection(Player player, uint id, SpawnedMonster enemy, double now, double oldRate, double rate)
    {
        if (!MistyReflectionDebuffs.TryGetValue(enemy, out var debuff) || debuff.Until <= now) return;
        double until = RecipientEffectTime.RetimedDeadline(debuff.Until, now, oldRate, rate);
        System.Diagnostics.Debug.Assert(until >= now, "Retiming an active debuff must preserve its remaining duration.");
        SetMistyReflectionDebuff(player, id, enemy, now, until);
    }

    internal static int MistyReflectionDamageTaken(SpawnedMonster enemy, double now) =>
        AnyMistyReflections && MistyReflectionDebuffs.TryGetValue(enemy, out var debuff) && now < debuff.Until ? MistyReflectionDamagePct : 0;
}
