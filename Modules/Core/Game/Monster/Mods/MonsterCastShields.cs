using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort MonsterCastShieldAura = 227;
    const ushort MonsterCastShieldBuff = 236;
    // Match the ordinary proximity shield's existing area size (Essence of Misery).
    const int MonsterCastShieldRadius = 22;

    sealed class MonsterCastShield(SpawnedMonster source, double until)
    {
        public SpawnedMonster Source { get; } = source;
        public double Until { get; set; } = until;
        public HashSet<uint> Protected { get; } = [];
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MonsterCastShield>> MonsterCastShields = new();

    static bool InsideMonsterCastShield((int X, int Y) at, (int X, int Y) centre)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y;
        return dx * dx + dy * dy <= MonsterCastShieldRadius * MonsterCastShieldRadius;
    }

    static bool MonsterCastShieldCurrent(GameArea area, uint id, MonsterCastShield shield, double now) =>
        now < shield.Until && shield.Source.Hostile && !shield.Source.Dead && shield.Source.Life > 0
        && ReferenceEquals(area.Monsters.GetValueOrDefault(id), shield.Source);

    internal static void StartMonsterCastProximityShieldLocked(GameArea area, uint id, SpawnedMonster source, double now, double seconds)
    {
        var shields = MonsterCastShields.GetValue(area, _ => []);
        if (shields.TryGetValue(id, out var current) && ReferenceEquals(current.Source, source))
            current.Until = now + seconds;
        else
            shields[id] = new(source, now + seconds);
        area.Buffs.Set(id, new(MonsterCastShieldAura, id, U68: double.IsPositiveInfinity(seconds) ? null : Buff.Seconds(seconds)));
    }

    static void StepMonsterCastShieldsLocked(GameArea area, double now)
    {
        if (!MonsterCastShields.TryGetValue(area, out var shields) || shields.Count == 0) return;
        foreach (var (sourceId, shield) in shields.ToArray())
        {
            if (!MonsterCastShieldCurrent(area, sourceId, shield, now))
            {
                foreach (uint id in shield.Protected) area.Buffs.Clear(id, MonsterCastShieldBuff, sourceId);
                area.Buffs.Clear(sourceId, MonsterCastShieldAura, sourceId);
                shields.Remove(sourceId);
                continue;
            }
            var centre = shield.Source.Walk.Position(now);
            foreach (uint id in shield.Protected.ToArray())
                if (!area.Monsters.TryGetValue(id, out var ally) || !ally.Hostile || ally.Dead
                    || !InsideMonsterCastShield(ally.Walk.Position(now), centre))
                {
                    shield.Protected.Remove(id);
                    area.Buffs.Clear(id, MonsterCastShieldBuff, sourceId);
                }
            foreach (var (id, ally) in area.MonstersNear(centre, MonsterCastShieldRadius))
                if (ally.Hostile && !ally.Dead && ally.Life > 0
                    && InsideMonsterCastShield(ally.Walk.Position(now), centre) && shield.Protected.Add(id))
                    area.Buffs.Set(id, new(MonsterCastShieldBuff, sourceId));
        }
    }
}
