using GameServer.Core;

public sealed record EnemyAuraRecipient(SpawnedMonster Body, Dictionary<uint, int> Stats, HashSet<(ushort Row, uint Source)> Icons);

public static partial class Game
{
    /// <summary>The casters' shareable auras also reach every living hostile monster inside their radius: the monster gets the
    /// aura stats as temporary stats under <paramref name="key"/> and the buff icon. <paramref name="state"/> holds what the
    /// previous sweep applied, so a monster that left every radius is cleared. Callers throttle (a 0.25 s sweep).</summary>
    public static void SweepEnemyAuras(Player p, IEnumerable<Player> casters, string key,
        Dictionary<uint, EnemyAuraRecipient> state, double now)
    {
        var sources = casters.SelectMany(peer => peer.SharedAuras.Where(a => !a.Aura.SelfOnly)
            .Select(a => (peer.Id, At: peer.Walk.Position(now), Aura: a))).ToArray();
        var wanted = new HashSet<uint>();
        if (sources.Length > 0)
            foreach (var (id, monster) in p.Area.Monsters.ToArray())
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0) continue;
                var at = monster.Walk.Position(now);
                var reaching = sources.Where(s => Math.Sqrt((double)(s.At.X - at.X) * (s.At.X - at.X)
                    + (double)(s.At.Y - at.Y) * (s.At.Y - at.Y)) <= s.Aura.Radius).ToArray();
                if (reaching.Length == 0) continue;
                wanted.Add(id);
                var stats = AuraRecipientStats(reaching.Select(s => s.Aura.Aura with
                    { AffectsSelf = true, ExternalEffectPct = s.Aura.Effect }), SkillsFor(p));
                var icons = reaching.Select(s => (s.Aura.Aura.BuffRow, s.Id)).ToHashSet();
                if (state.TryGetValue(id, out var old))
                {
                    foreach (var (row, source) in old.Icons.Except(icons)) p.Area.Buffs.Clear(id, row, source);
                    if (old.Stats.Count != stats.Count || old.Stats.Any(s => stats.GetValueOrDefault(s.Key) != s.Value))
                        monster.SetTemporaryStats(key, stats);
                }
                else monster.SetTemporaryStats(key, stats);
                foreach (var (row, source) in icons) p.Area.Buffs.Keep(id, new(row, source));
                state[id] = new(monster, stats, icons);
            }
        foreach (uint id in state.Keys.Except(wanted).ToArray())
        {
            var old = state[id]; old.Body.RemoveTemporaryStats(key);
            foreach (var (row, source) in old.Icons) p.Area.Buffs.Clear(id, row, source);
            state.Remove(id);
        }
    }

    /// <summary>Takes back everything <see cref="SweepEnemyAuras"/> gave and forgets it.</summary>
    public static void ReleaseEnemyAuras(GameArea area, string key, Dictionary<uint, EnemyAuraRecipient> state)
    {
        foreach (var (id, old) in state)
        {
            old.Body.RemoveTemporaryStats(key);
            foreach (var (row, source) in old.Icons) area.Buffs.Clear(id, row, source);
        }
        state.Clear();
    }
}
