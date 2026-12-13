using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class NamharimAttacks
{
    internal const int VineTrap = 11303, Entangle = 9204;
    const ushort VinesBuff = 2031;
    const string VineModel = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_boss/scale/vine_entrap.ao";
    const int VineCount = 10, SlowPerVine = -5;
    const double DistancePerVine = 2;

    internal static bool IsNamharim(MonsterCatalog.Variety? variety) => variety?.Row == 8654;

    static Player? Viewer(Player owner, InstanceState instance) =>
        ReferenceEquals(owner.Instance, instance) && !owner.Closed && !owner.LeavingArea ? owner
            : instance.PlayersExcept(owner.Id).FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea);

    internal static async Task PlantVineTrap(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) aim,
        double start, double seconds)
    {
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * .418)) return;
        var at = CampaignBossHelpers.WalkableNear(player, aim);
        if (player.Barrier.Contains(at)) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss);
        uint trap = player.TakeObjectId();
        // The server owns arming and contact. Show the trap's native model for its lifetime.
        var vine = new EffectObject(at.X, at.Y, VineModel);
        if (!await SendWorldCreate(player, trap,
                () => InstanceEntities.CreateObject(trap, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), vine.Blob()),
                null, still: Current, wake: true, awaitBirth: false)) return;
        SendAfter(player, .55, WatchTrap);

        async Task WatchTrap()
        {
            Player[] caught = [];
            try
            {
                double until = AreaTime(player) + 8;
                while (Current() && AreaTime(player) < until)
                {
                    double now = AreaTime(player);
                    caught = instance.Presence.PlayersExcept(player.Id).Prepend(player)
                        .Where(peer => CanEntangle(peer) && !InGracePeriod(peer) && !HasPlayerDebuff(peer, VinesBuff)
                            && ArenaHazards.Distance(at, peer.Walk.Position(now)) <= 6)
                        .ToArray();
                    if (caught.Length > 0) break;
                    await AreaDelay(player, .05);
                }
            }
            finally
            {
                if (Viewer(player, instance) is { } viewer)
                    await SendWorldRemoval(viewer, trap);
            }
            await Task.WhenAll(caught.Select(BindUntilMovement));
        }

        bool CanEntangle(Player peer) => !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0
            && ReferenceEquals(peer.Instance, instance);

        async Task BindUntilMovement(Player peer)
        {
            object holder = new();
            double distance = 0;
            var last = peer.Walk.Position(AreaTime(peer));
            try
            {
                int vines = VineCount;
                while (Current() && CanEntangle(peer) && vines > 0)
                {
                    await HoldPlayerDebuff(peer, holder, VinesBuff, id, new Dictionary<uint, int>
                    {
                        [Stat.GraspingVinesMovementSpeedPlusPctFinal] = SlowPerVine * vines,
                        [Stat.YourTravelSkillsAreDisabled] = 1,
                    });
                    int remaining = vines;
                    while (Current() && CanEntangle(peer) && remaining == vines)
                    {
                        await AreaDelay(peer, .05);
                        var next = peer.Walk.Position(AreaTime(peer));
                        distance += ArenaHazards.Distance(last, next);
                        last = next;
                        remaining = Math.Max(0, VineCount - (int)(distance / DistancePerVine));
                    }
                    vines = remaining;
                }
            }
            finally
            {
                await ReleasePlayerDebuff(peer, holder);
            }
        }
    }
}
