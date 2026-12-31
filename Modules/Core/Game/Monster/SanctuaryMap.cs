using GameServer.Core.Protocol.Instance;
using static Game;

internal static class SanctuaryMap
{
    internal const string Area = "MapWorldsSanctuary";
    internal const int Lycia = 9782, Beidat = 9414;
    internal const int Blast = 10459, SmallBlast = 10460;

    internal static LifePhaseGate? Phases(string area, MonsterCatalog.Variety variety) =>
        area == Area && variety.Row == Lycia && Monsters.Find(Beidat) is { Supported: true } ? new([50]) : null;

    public static Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player))
            return Task.CompletedTask;
        var area = player.Area;
        uint pending = 0;
        SpawnedMonster? summonFor = null;
        using (ProjectileMutationFast(player, advance: false))
        {
            if (Roster(area).Sanctuary is not { } actors) return Task.CompletedTask;
            foreach (var (id, boss) in actors)
            {
                if (boss.Variety?.Row != Lycia || boss.LifePhases is not { } gate || !MonsterPresent(player, id, boss))
                    continue;
                // The gate and summoner id live on the actors, so a new runner or a reloaded module can resume.
                if (gate.Active)
                {
                    if (!HasBeidat(actors, id)) gate.Finish();
                }
                else if (gate.CanBegin(boss.Life, boss.MaxLife))
                {
                    pending = id;
                    summonFor = boss;
                    break;
                }
            }
        }
        return summonFor is null ? Task.CompletedTask : Summon(player, pending, summonFor, summonFor.LifePhases!);
    }

    static bool HasBeidat(Dictionary<uint, SpawnedMonster> actors, uint id)
    {
        foreach (var monster in actors.Values)
            if (monster.SummonerId == id && monster.Variety?.Row == Beidat && !monster.Dead && monster.Life > 0)
                return true;
        return false;
    }

    static Task Summon(Player player, uint id, SpawnedMonster boss, LifePhaseGate gate)
    {
        var area = player.Area;
        if (Monsters.Find(Beidat) is not { Supported: true } add) return Task.CompletedTask;
        var here = boss.Walk.Position(area.Time);
        var at = player.Layout.Near((here.X + boss.Variety!.ObjectSize + add.ObjectSize + 1, here.Y));
        // The life floor holds until admission. Two runners can prepare a spawn, but only one can commit it.
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, boss)
            && gate.CanBegin(boss.Life, boss.MaxLife);
        return SpawnPackMonster(0, player, add, boss.Level, MonsterRarity.Unique, at.X, at.Y,
            alone: false, unrisen: false, ownedCurrent: Current, ownedAdmission: Current,
            onAdmission: (_, child) =>
            {
                gate.Begin(boss.Life, boss.MaxLife);
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                child.SummonerId = id;
                child.CombatParticipants = boss.CombatParticipants;
                child.NoRewards = true;
            });
    }
}
