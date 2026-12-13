using GameServer.Core.World;
using System.Collections.Concurrent;

public static partial class Game
{
    const int WickerRighteousFireEffect = 718;

    sealed record WickerBurn(SpawnedMonster Monster, double Radius, IReadOnlyDictionary<uint, int> Stats);
    static readonly RuleTable<GameArea, ConcurrentDictionary<uint, WickerBurn>> WickerBurns = new();

    internal static bool IsWickerRighteousFire(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 5167 && effect == WickerRighteousFireEffect;

    internal static bool WickerRighteousFireActive(GameArea area, SpawnedMonster monster) =>
        WickerBurns.TryGetValue(area, out var burns) && burns.TryGetValue(monster.ObjectId, out var burn)
        && ReferenceEquals(burn.Monster, monster);

    static void ArmWickerRighteousFire(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        int rate = GolemData.Skill(SkillsFor(player), WickerRighteousFireEffect, monster.Level).Stats
            .GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        int damage = (int)Math.Clamp(Math.Round(monster.Mods.Effects.OverTime(rate, DamageType.Fire)), 0, int.MaxValue);
        if (damage == 0 || !MonsterPresent(player, id, monster)) return;
        var stats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = damage };
        WickerBurns.GetOrCreateValue(player.Area)[id] = new(monster, attack.AreaRadius * monster.Effects.AreaScaleFactor, stats);
        player.Area.Buffs.Set(id, new(RighteousFireBuffRow, id, attack.SkillId));
    }

    static void SampleWickerRighteousFire(GameArea area, ConcurrentDictionary<uint, WickerBurn>? burns,
        (int X, int Y) playerAt, double now, bool exposed, Dictionary<ushort, MonsterPlacedObjects.Ground?> standing)
    {
        if (burns is null) return;
        foreach (var (id, burn) in burns)
        {
            var monster = burn.Monster;
            if (monster.Dead || monster.Life == 0 || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
            {
                burns.TryRemove(id, out _);
                continue;
            }
            if (!exposed || !monster.Hostile || MonsterDamageSuppressed(monster, now)) continue;
            var at = monster.Walk.Position(now);
            if (Dist(playerAt, at) > burn.Radius) continue;
            var source = new MonsterPlacedObjects.Ground(id, id, RighteousFireAuraBuffRow, burn.Stats, at, burn.Radius,
                double.PositiveInfinity, false);
            if (standing.GetValueOrDefault(RighteousFireAuraBuffRow) is not { } best || Strength(source) > Strength(best))
                standing[RighteousFireAuraBuffRow] = source;
        }
    }
}
