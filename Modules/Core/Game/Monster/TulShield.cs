using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static class TulShield
{
    public const int Throw = 3930;
    public const int Catch = 7673;

    public static bool Handles(SpawnedMonster monster, int? effect) =>
        monster.Variety?.Row == 10485 && effect == Throw;

    public static bool Blocked(SpawnedMonster monster, int effect) =>
        monster.TulShieldInFlight && Handles(monster, effect);

    public static ProjectileProfile Profile(ProjectileProfile profile, Func<uint, int> stat) => profile with
    {
        Count = 1,
        Range = Math.Max(1, stat(Stat.ProjectilesBounceMaxTravelDistanceAllBounces) / WorldUnits.PerCell),
        TerrainBounces = Math.Max(0, stat(Stat.ProjectilesBounceRandomlyOnCollisionXTimes)),
        TerrainBounceVarianceRadians = stat(Stat.ProjectilesBounceMaxVarianceDeg) * Math.PI / 180,
        Pierce = -1,
        Chain = 0,
        Fork = 0,
        Split = 0,
        StopOnEnemy = false,
        Returns = true,
        TrackReturnAnchor = true,
        IgnoreTerrainOnReturn = true,
        HideVisual = false,
    };
}

public static partial class Game
{
    static async Task FinishTulShield(Player player, uint id, SpawnedMonster tul, bool caught)
    {
        if (!tul.TulShieldInFlight) return;
        tul.TulShieldInFlight = false;
        if (!MonsterPresent(player, id, tul)) return;
        await SetMonsterStateAsync(player, id, tul, "shieldthrown", 0);
        bool CanHit() => MonsterPresent(player, id, tul) && !tul.ScriptHeld && !tul.StageRunning;
        if (!caught || !CanHit() || tul.Kit?.FirstOrDefault(e => e.Effect == TulShield.Catch) is not { } entry)
            return;
        var hit = entry.Attack;
        var at = tul.Walk.Position(AreaTime(player));
        await SendWorldRecord(player, id, InstanceProtocol.InstantAction(id, hit.SkillId, at.X, at.Y, null,
            targetObjectId: 0, sequence: MonsterActionSequence, triggered: true), null, CanHit);
        double radius = hit.AreaRadius;
        var instance = player.Instance;
        foreach (var peer in AreaPlayers(player))
        {
            bool Present() => CanHit() && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance)
                && ReferenceEquals(peer.Area, player.Area);
            if (Present() && peer.PlayerUpdatesState is PlayerUpdatesState updates)
                await AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, id, tul, hit, at, radius,
                    MonsterActionSequence, Present));
        }
    }
}
