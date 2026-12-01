using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    const string EnemyAuraSource = "Ultimatum/PlayerAuras";
    sealed record AuraRecipient(SpawnedMonster Body, Dictionary<uint, int> Stats, HashSet<(ushort Row, uint Source)> Icons);

    void EnemyAuras(Player p, Live live, double now)
    {
        if (now < live.NextAuras) return;
        live.NextAuras = now + .25;
        var sources = Clients(p).Where(peer => peer.PlayerLife > 0 && Active(peer, live)
            && PlayerStatValues(peer).GetValueOrDefault(Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies) != 0)
            .SelectMany(peer => peer.SharedAuras.Where(a => !a.Aura.SelfOnly)
                .Select(a => (peer.Id, At: peer.Walk.Position(now), Aura: a))).ToArray();
        var wanted = new HashSet<uint>();
        if (sources.Length > 0)
            foreach (var (id, monster) in p.Area.Monsters.ToArray())
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0) continue;
                var at = monster.Walk.Position(now);
                var reaching = sources.Where(s => Distance(s.At, at) <= s.Aura.Radius).ToArray();
                if (reaching.Length == 0) continue;
                wanted.Add(id);
                var stats = AuraRecipientStats(reaching.Select(s => s.Aura.Aura with
                    { AffectsSelf = true, ExternalEffectPct = s.Aura.Effect }), SkillsFor(p));
                var icons = reaching.Select(s => (s.Aura.Aura.BuffRow, s.Id)).ToHashSet();
                if (live.EnemyAuras.TryGetValue(id, out var old))
                {
                    foreach (var (row, source) in old.Icons.Except(icons)) p.Area.Buffs.Clear(id, row, source);
                    if (old.Stats.Count != stats.Count || old.Stats.Any(s => stats.GetValueOrDefault(s.Key) != s.Value))
                        monster.SetTemporaryStats(EnemyAuraSource, stats);
                }
                else monster.SetTemporaryStats(EnemyAuraSource, stats);
                foreach (var (row, source) in icons) p.Area.Buffs.Keep(id, new(row, source));
                live.EnemyAuras[id] = new(monster, stats, icons);
            }
        foreach (uint id in live.EnemyAuras.Keys.Except(wanted).ToArray())
        {
            var old = live.EnemyAuras[id]; old.Body.RemoveTemporaryStats(EnemyAuraSource);
            foreach (var (row, source) in old.Icons) p.Area.Buffs.Clear(id, row, source);
            live.EnemyAuras.Remove(id);
        }
    }

    static void ClearEnemyAuras(Player p, Live live)
    {
        foreach (var (id, old) in live.EnemyAuras)
        {
            old.Body.RemoveTemporaryStats(EnemyAuraSource);
            foreach (var (row, source) in old.Icons) p.Area.Buffs.Clear(id, row, source);
        }
        live.EnemyAuras.Clear();
    }
}
