using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    void EscalateMonsters(Player p, Live live, double now)
    {
        if (now < live.NextEscalation || !live.Run.Active.Any(h => UltimatumTables.Find(h)?.Id == "MonsterBuffAcceleratingSpeed")) return;
        live.NextEscalation = now + .25;
        // UltimatumModifiers describes five percent per second alive, capped at fifty.
        uint[] living;
        lock (live.Checkpoint) living = [.. live.Run.Living];
        foreach (uint id in living)
        {
            if (!p.Area.Monsters.TryGetValue(id, out var body) || body.Dead || body.Life == 0) continue;
            double birth;
            lock (live.Checkpoint)
            {
                live.Births.TryAdd(id, now);
                birth = live.Births[id];
            }
            int speed = (int)Math.Clamp(Math.Floor(Math.Max(0, now - birth)) * 5, 0, 50);
            const string source = "Ultimatum/EscalatingSpeed";
            var area = p.Frames.Area;
            var old = area?.StatBuff(new(id), escalationOwner) ?? body.TemporaryStats.GetValueOrDefault(source);
            if (old?.GetValueOrDefault(Stat.AttackSpeedPlusPct) == speed) continue;
            var stats = new Dictionary<uint, int>
            {
                [Stat.AttackSpeedPlusPct] = speed, [Stat.BaseCastSpeedPlusPct] = speed,
                [Stat.BaseMovementVelocityPlusPct] = speed,
            };
            if (area is not null) area.SetStatBuff(new(id), escalationOwner, stats);
            else body.SetTemporaryStats(source, stats);
        }
    }
    readonly object escalationOwner = new();

    void ClearMonsterEffects(Player p, Live live)
    {
        uint[] births;
        lock (live.Checkpoint) births = [.. live.Births.Keys];
        foreach (uint id in births)
        {
            p.Frames.Area?.RemoveStatBuff(new(id), escalationOwner);
            if (p.Area.Monsters.TryGetValue(id, out var body)) body.RemoveTemporaryStats("Ultimatum/EscalatingSpeed");
        }
    }
}
