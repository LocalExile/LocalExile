using GameServer.Core;

public sealed record EnemyAuraRecipient(SpawnedMonster Body, Dictionary<uint, int> Stats, HashSet<(ushort Row, uint Source)> Icons);

public static partial class Game
{
    /// <summary>The casters' shareable auras also reach every living hostile monster inside their radius: the monster gets the
    /// aura stats as temporary stats under <paramref name="key"/> and the buff icon. <paramref name="state"/> holds what the
    /// previous sweep applied, so a monster that left every radius is cleared. Callers throttle (a 0.25 s sweep).</summary>
    public static void SweepEnemyAuras(Player p, IEnumerable<Player> casters, string key,
        Dictionary<uint, EnemyAuraRecipient> state, double now, bool skipHidden = false)
    {
        var sources = casters.SelectMany(peer => peer.SharedAuras.Where(a => !a.Aura.SelfOnly)
            .Select(a => (peer.Id, At: peer.Walk.Position(now), Aura: a))).ToArray();
        var wanted = new HashSet<uint>();
        if (sources.Length > 0)
        {
            // Only the monsters near some aura, not every monster of the area.
            var candidates = new SortedDictionary<uint, SpawnedMonster>();
            foreach (var s in sources)
                foreach (var (cid, cm) in p.Area.MonstersNear(s.At, s.Aura.Radius)) candidates[cid] = cm;
            foreach (var (id, monster) in candidates)
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0 || skipHidden && monster.WorldHidden) continue;
                var at = monster.Walk.Position(now);
                List<(uint Id, (int X, int Y) At, SharedAura Aura)>? reaching = null;
                foreach (var s in sources)
                {
                    double dx = s.At.X - at.X, dy = s.At.Y - at.Y;
                    if (Math.Sqrt(dx * dx + dy * dy) <= s.Aura.Radius) (reaching ??= []).Add(s);
                }
                if (reaching is null) continue;
                wanted.Add(id);
                var stats = AuraRecipientStats(reaching.Select(s => s.Aura.Aura with
                    { AffectsSelf = true, ExternalEffectPct = s.Aura.Effect }), SkillsFor(p));
                var icons = reaching.Select(s => (s.Aura.Aura.BuffRow, s.Id)).ToHashSet();
                state.TryGetValue(id, out var old);
                if (old is not null)
                {
                    foreach (var (row, source) in old.Icons.Except(icons)) p.Area.Buffs.Clear(id, row, source);
                }
                if (old is null || !ReferenceEquals(old.Body, monster) || old.Stats.Count != stats.Count
                    || old.Stats.Any(s => stats.GetValueOrDefault(s.Key) != s.Value))
                {
                    monster.SetTemporaryStats(key, stats);
                    RefreshMonsterMaxEnergyShieldLocked(p.Area, id, monster);
                }
                foreach (var (row, source) in icons) p.Area.Buffs.Keep(id, new(row, source));
                state[id] = new(monster, stats, icons);
            }
        }
        foreach (uint id in state.Keys.Except(wanted).ToArray())
        {
            var old = state[id];
            if (old.Body.RemoveTemporaryStats(key) && p.Area.Monsters.GetValueOrDefault(id) == old.Body)
                RefreshMonsterMaxEnergyShieldLocked(p.Area, id, old.Body);
            foreach (var (row, source) in old.Icons) p.Area.Buffs.Clear(id, row, source);
            state.Remove(id);
        }
    }

    /// <summary>Takes back everything <see cref="SweepEnemyAuras"/> gave and forgets it.</summary>
    public static void ReleaseEnemyAuras(GameArea area, string key, Dictionary<uint, EnemyAuraRecipient> state)
    {
        foreach (var (id, old) in state)
        {
            if (old.Body.RemoveTemporaryStats(key) && area.Monsters.GetValueOrDefault(id) == old.Body)
                RefreshMonsterMaxEnergyShieldLocked(area, id, old.Body);
            foreach (var (row, source) in old.Icons) area.Buffs.Clear(id, row, source);
        }
        state.Clear();
    }
}
