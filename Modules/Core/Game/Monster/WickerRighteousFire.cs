using GameServer.Core.World;
using System.Collections.Concurrent;

public static partial class Game
{
    const int WickerRighteousFireEffect = 718;

    sealed record WickerBurn(WeakReference<SpawnedMonster> Monster, MonsterPlacedObjects.Ground Aura, int Rate,
        MonsterModEffects Effects, int FightDamagePlusPct);
    static readonly RuleTable<GameArea, ConcurrentDictionary<uint, WickerBurn>> WickerBurns = new();

    internal static bool IsWickerRighteousFire(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 5167 && effect == WickerRighteousFireEffect;

    internal static bool WickerRighteousFireActive(GameArea area, SpawnedMonster monster) =>
        WickerBurns.TryGetValue(area, out var burns) && burns.TryGetValue(monster.ObjectId, out var burn)
        && burn.Monster.TryGetTarget(out var live) && ReferenceEquals(live, monster);

    static int WickerBurnDamage(SpawnedMonster monster, int rate) =>
        (int)Math.Clamp(Math.Round(monster.Mods.Effects.OverTime(rate, DamageType.Fire,
            monster.Effects[MonsterModEffects.FightDamagePlusPct])), 0, int.MaxValue);

    static void ArmWickerRighteousFire(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        int rate = GolemData.Skill(SkillsFor(player), WickerRighteousFireEffect, monster.Level).Stats
            .GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        int damage = WickerBurnDamage(monster, rate);
        if (damage == 0 || !MonsterPresent(player, id, monster)) return;
        var stats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = damage };
        // Ground is only the held debuff here. Sample the live source position each frame.
        var aura = new MonsterPlacedObjects.Ground(id, id, RighteousFireAuraBuffRow, stats, default,
            attack.AreaRadius * monster.Effects.AreaScaleFactor, double.PositiveInfinity, false);
        WickerBurns.GetOrCreateValue(player.Area)[id] = new(new WeakReference<SpawnedMonster>(monster), aura, rate,
            monster.Mods.Effects, monster.Effects[MonsterModEffects.FightDamagePlusPct]);
        player.Area.Buffs.Set(id, new(RighteousFireBuffRow, id, attack.SkillId));
    }

    static void SampleWickerRighteousFire(GameArea area, ConcurrentDictionary<uint, WickerBurn>? burns,
        (int X, int Y) playerAt, double now, bool exposed, Dictionary<ushort, MonsterPlacedObjects.Ground?> standing)
    {
        if (burns is null) return;
        foreach (var (id, burn) in burns)
        {
            if (!burn.Monster.TryGetTarget(out var monster)
                || monster.Dead || monster.Life == 0 || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
            {
                if (burns.TryRemove(new KeyValuePair<uint, WickerBurn>(id, burn)))
                    area.Buffs.Clear(id, RighteousFireBuffRow, id);
                continue;
            }
            if (!exposed || !monster.Hostile || MonsterDamageSuppressed(monster, now)) continue;
            var aura = burn.Aura;
            if (!ReferenceEquals(monster.Mods.Effects, burn.Effects)
                || monster.Effects[MonsterModEffects.FightDamagePlusPct] != burn.FightDamagePlusPct)
            {
                int damage = WickerBurnDamage(monster, burn.Rate);
                if (damage != aura.Stats[Stat.BaseFireDamageTakenPerMinute])
                {
                    var stats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = damage };
                    aura = aura with { Stats = stats };
                }
                burns[id] = new(new WeakReference<SpawnedMonster>(monster), aura, burn.Rate, monster.Mods.Effects,
                    monster.Effects[MonsterModEffects.FightDamagePlusPct]);
            }
            var at = monster.Walk.Position(now);
            if (Dist(playerAt, at) > aura.Radius) continue;
            if (standing.GetValueOrDefault(RighteousFireAuraBuffRow) is not { } best
                || aura.Stats[Stat.BaseFireDamageTakenPerMinute]
                    > best.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute))
                standing[RighteousFireAuraBuffRow] = aura;
        }
    }
}
