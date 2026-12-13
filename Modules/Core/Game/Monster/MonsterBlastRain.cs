public static partial class Game
{
    // BanditChampionBlastRain, BlastRainUltimatum and BlastRainUltimatumRuin.
    internal static bool MonsterBlastRain(int? effect) => effect is 5277 or 5291 or 5292;

    static (int FallSpeed, int RadiusPercent) MonsterRainStats(IReadOnlyDictionary<uint, int> stats, MonsterModEffects effects)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int FromActor(uint key) => effects[key];
        int arrows = Get(Stat.BaseProjectileSpeedPlusPct) + Get(Stat.BaseArrowSpeedPlusPct)
            + effects[Stat.BaseProjectileSpeedPlusPct] + effects[Stat.BaseArrowSpeedPlusPct];
        int finalSpeed = (int)Math.Round(100 * ProjectileSpeed.MoreMultiplier(FromActor, Get) - 100, MidpointRounding.AwayFromZero);
        int attackSpeed = effects[Stat.AttackSpeedPlusPct] + effects[Stat.AttackAndCastSpeedPlusPct];
        double more = (1 + effects[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d)
            * (1 + effects[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d);
        double area = effects.AreaScaleFactor;
        return (SkillAttackTiming.FinalSpeedPercent(attackSpeed + arrows / 2, more * Math.Max(0, 1 + finalSpeed / 2 / 100d)),
            SkillArea.RadiusPercent(Get, spell: false, area * area));
    }

    // Damage was converted when the kit was scaled. Carry it to the ground intact.
    // Shots already in flight belong to the area even if their original target leaves.
    static async Task ReleaseMonsterBlastRain(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, ushort sequence)
    {
        if (attack.Damage.IsZero || attack.Effect is not int effect
            || NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level) is not { } stats) return;
        var effects = monster.Mods.Effects;
        var (speed, percent) = MonsterRainStats(stats, effects);
        int count = Math.Max(1, 1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows) + effects.AdditionalProjectiles);
        double first = BlastRainFirstImpact(speed, attack.Seconds);
        double spacing = BlastRainInterval(stats.GetValueOrDefault(Stat.BlastRainArrowDelayMs));
        if (ActionClasses.OfEffect(effect)?.BaseRadius is not int baseRadius) return;
        int radius = baseRadius * (100 + percent) / 100;
        if (radius <= 0) return;
        var payload = attack with { AreaRadius = radius, Projectile = null };
        foreach (var (cell, i) in BlastRainCells(player, aim, count, 1 + percent / 100d, sequence, id))
            await PlaceMonsterMarker(player, id, monster, payload, new(first + i * spacing, null, null, 0, false), cell, sequence: sequence);
    }
}
