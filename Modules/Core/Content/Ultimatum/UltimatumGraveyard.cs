using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    static double GraveyardRadius => ClientTables.Table("BuffTemplates")[342].Int("AuraRadius");

    async Task RaiseGraveyard(MonsterKill kill, Live live)
    {
        var p = kill.Player;
        uint corpse = kill.Monster.ObjectId;
        if (live.Raised.Contains(corpse)) return;
        double now = AreaTime(p);
        var ground = live.Daemons.Where(d => UltimatumTables.Daemon(d.Hash)?.Kind == UltimatumTables.DaemonKind.Graveyard
                && p.Area.Monsters.TryGetValue(d.Id, out var source) && !source.Dead
                && Distance(source.Walk.Position(now), (kill.Monster.X, kill.Monster.Y)) <= GraveyardRadius)
            .MaxBy(d => UltimatumTables.Daemon(d.Hash)!.Rank);
        if (ground is null) return;
        var config = UltimatumTables.Daemon(ground.Hash)!;
        bool ruin = config.Rank >= 3;
        string name = config.TrialGraveyard
            ? "Metadata/Monsters/LeagueUltimatum/SummonedPhantasm/UltimatumPhantasm"
            : "Metadata/Monsters/FaridunLeague/FaridunZombie/FaridunZombieUltimatum";
        if (ruin) name += "Ruin";
        if (Monsters.Find(name) is not { Supported: true } variety) throw new InvalidDataException($"Ultimatum graveyard monster {name} is unavailable");
        var at = (X: kill.Monster.X, Y: kill.Monster.Y);
        uint id = await SpawnMonster(p, variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
            extraMods: WaveModifiers(p, live), instanceOwned: true,
            owned: (admitted, body) =>
            {
                live.Members.TryAdd(admitted, 0); body.NoRewards = true;
                if (ruin) body.SetTemporaryStats("Ultimatum/Ruin", new Dictionary<uint, int> { [Stat.ApplyUltimatumRuinOnHit] = 1 });
            });
        if (id == 0) throw new InvalidDataException("Ultimatum graveyard resurrection failed");
        await SetMonsterStateAsync(p, id, p.Area.Monsters[id], "ruinous", ruin ? 1 : 0);
        lock (live.Checkpoint)
        {
            live.Raised.Add(corpse); live.Raised.Add(id); live.Members.TryAdd(id, 0); live.Births[id] = now;
            live.Run.AddEnemies([id]);
        }
        Keep(p, live, defer: true);
    }
}
