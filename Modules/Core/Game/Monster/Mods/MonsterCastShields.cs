using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort MonsterCastShieldAura = 227;
    const ushort MonsterCastShieldBuff = 236;
    // Match the ordinary proximity shield's existing area size (Essence of Misery).
    const int MonsterCastShieldRadius = 22;

    sealed class MonsterCastShield(SpawnedMonster source, double until, bool friendly)
    {
        public SpawnedMonster Source { get; } = source;
        public bool Friendly { get; } = friendly;
        public double Until { get; set; } = until;
        public HashSet<uint> Protected { get; } = [];
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MonsterCastShield>> MonsterCastShields = new();

    static bool InsideMonsterCastShield((int X, int Y) at, (int X, int Y) centre)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y;
        return dx * dx + dy * dy <= MonsterCastShieldRadius * MonsterCastShieldRadius;
    }

    // A revealed monolith shell can take damage before it breaks out. It cannot join the battle yet.
    static bool CanShareMonsterAura(SpawnedMonster m, bool friendly = false) =>
        m.Hostile != friendly && !m.Dead && m.Life > 0 && !m.EntranceGrace && m.OnNonLethalZero is null && !m.ScriptHeld;

    static bool MonsterCastShieldCurrent(GameArea area, uint id, MonsterCastShield shield, double now) =>
        now < shield.Until && CanShareMonsterAura(shield.Source, shield.Friendly)
        && ReferenceEquals(area.Monsters.GetValueOrDefault(id), shield.Source);

    internal static void StartMonsterCastProximityShieldLocked(GameArea area, uint id, SpawnedMonster source, double now, double seconds, bool friendly = false)
    {
        if (!CanShareMonsterAura(source, friendly) || seconds <= 0) return;
        var shields = MonsterCastShields.GetValue(area, _ => []);
        if (shields.TryGetValue(id, out var current) && ReferenceEquals(current.Source, source))
            current.Until = now + seconds;
        else
            shields[id] = new(source, now + seconds, friendly);
        area.Buffs.Set(id, new(MonsterCastShieldAura, id, U68: double.IsPositiveInfinity(seconds) ? null : Buff.Seconds(seconds)));
    }

    static bool CastShieldBlocksLocked(GameArea area, (int X, int Y) from, (int X, int Y) target, double now, bool friendly)
    {
        if (!MonsterCastShields.TryGetValue(area, out var shields)) return false;
        foreach (var (id, shield) in shields)
        {
            if (shield.Friendly != friendly || !MonsterCastShieldCurrent(area, id, shield, now)) continue;
            var centre = shield.Source.Walk.Position(now);
            if (InsideMonsterCastShield(target, centre) && !InsideMonsterCastShield(from, centre)) return true;
        }
        return false;
    }

    static bool FriendlyCastShieldBlocksLocked(Player player, SpawnedMonster source, (int X, int Y) target, double now) =>
        source.Hostile && MonsterCastShields.TryGetValue(player.Area, out var shields) && shields.Count != 0
        && CastShieldBlocksLocked(player.Area, source.Walk.Position(now), target, now, friendly: true);

    static void StepMonsterCastShieldsLocked(GameArea area, Player[] players, double now)
    {
        if (!MonsterCastShields.TryGetValue(area, out var shields) || shields.Count == 0) return;
        foreach (var (sourceId, shield) in shields.ToArray())
        {
            if (!MonsterCastShieldCurrent(area, sourceId, shield, now))
            {
                ClearCastShield(area, sourceId, shield);
                shields.Remove(sourceId);
                continue;
            }
            var centre = shield.Source.Walk.Position(now);
            var inside = area.MonstersNear(centre, MonsterCastShieldRadius)
                .Where(p => CanShareMonsterAura(p.Value, shield.Friendly)
                    && InsideMonsterCastShield(p.Value.Walk.Position(now), centre))
                .Select(p => p.Key).ToHashSet();
            if (shield.Friendly)
                foreach (var peer in players)
                    if (ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0 && !peer.Closed && !peer.LeavingArea
                        && InsideMonsterCastShield(peer.Walk.Position(now), centre))
                        inside.Add(peer.Id);
            foreach (uint id in shield.Protected)
                if (!inside.Contains(id)) area.Buffs.Clear(id, MonsterCastShieldBuff, sourceId);
            foreach (uint id in inside)
                if (!shield.Protected.Contains(id)) area.Buffs.Set(id, new(MonsterCastShieldBuff, sourceId));
            shield.Protected.IntersectWith(inside);
            shield.Protected.UnionWith(inside);
        }
    }

    static void ClearCastShield(GameArea area, uint sourceId, MonsterCastShield shield)
    {
        foreach (uint id in shield.Protected) area.Buffs.Clear(id, MonsterCastShieldBuff, sourceId);
        area.Buffs.Clear(sourceId, MonsterCastShieldAura, sourceId);
    }

    internal static void RemoveMonsterAurasOnUnload()
    {
        foreach (var (area, shields) in MonsterCastShields)
        {
            void Remove(GameArea world)
            {
                foreach (var (id, shield) in shields) ClearCastShield(world, id, shield);
                shields.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        foreach (var (monster, state) in MonsterAuraStates)
            if (state.BannerArea is { } area)
            {
                void Remove(GameArea world) => ClearEmpireBanner(world, monster, state);
                if (area.Driven && !area.Owned) area.Defer(Remove);
                else Remove(area);
            }
    }
}
