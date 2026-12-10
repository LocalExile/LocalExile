using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int AscendedAbsolutionPrimary = 11996, AscendedAbsolutionZanaPrimary = 12000;
    const int AscendedAbsolutionBlast = 10307, AscendedAbsolutionDelayedBlast = 10674;
    const int AscendedAbsolutionEmerge = 7457;
    const int AscendedDominanceSlam = 7453, AscendedDominanceCelestialSlam = 7454;

    static bool AscendedAbsolutionCascade(int effect) => effect is 11997 or 12001;
    static bool AscendedDominanceTeleport(int effect) => effect is 6821 or 6822;

    static bool AscendedSentinelTrigger(int effect) =>
        effect is AscendedAbsolutionBlast or AscendedAbsolutionDelayedBlast || AscendedDominanceTeleport(effect);

    static void BeginAscendedAbsolutionEmergeLocked(Player player, GolemState.Golem sentinel, double now)
    {
        if (sentinel.Abilities.FirstOrDefault(a => a.Effect == AscendedAbsolutionEmerge) is not { } slam) return;
        // emerge_vaal_01 lasts 1.733 s in the rig, with its slam event at 0.185 s in the .ao.
        var monster = sentinel.Monster;
        var at = monster.Walk.Position(now);
        const double emergeSeconds = 1.733;
        monster.BusyUntil = now + emergeSeconds;
        EmergeStartsLocked(player, monster, emergeSeconds);
        double contact = now + .185;
        sentinel.Pulses.Add(new(slam, at, contact, 1, Follows: true, Once: true) { Next = contact });
        if (Emerges.SkillId is ushort emerge)
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStartedNow(sentinel.Id, at.X, at.Y, at.X, at.Y,
                emerge, monster.NextSequence(), 0x0800, sentinel.Id), "Ascended Absolution emergence",
                sentinel.Id, monster, WorldId: sentinel.Id));
    }

    static bool ReleaseAscendedSentinelAttack(Player player, GolemState.Golem sentinel, GolemState.Action action,
        (int X, int Y) origin, double now)
    {
        var ability = action.Ability;
        switch (ability.Effect)
        {
            case AscendedAbsolutionPrimary or AscendedAbsolutionZanaPrimary:
                sentinel.Combo = 0;
                return false;
            case 11997 or 12001:
                sentinel.Combo = 1;
                var centres = SpellCascadeAreas(player, ability.Effect, ability.Stats, origin, action.Aim,
                    (int)Math.Round(ability.Radius));
                centres.Insert(0, action.Aim);
                foreach (var centre in centres) HitAscendedSentinelArea(player, sentinel, ability, centre, now);
                return true;
            case AscendedAbsolutionBlast:
                if (sentinel.Abilities.FirstOrDefault(a => a.Effect == AscendedAbsolutionDelayedBlast) is { } blast)
                {
                    // The targeting action places the marker; the impact effect begins after its lead-in.
                    double impact = now + .286;
                    sentinel.Pulses.Add(new(blast, action.Aim, impact, 1, Once: true) { Next = impact });
                }
                return true;
            case 6821 or 6822:
                TeleportAscendedSentinel(player, sentinel, action, origin, now);
                return true;
            case AscendedDominanceSunderDefault or AscendedDominanceSunderCelestial:
                BeginAscendedDominanceSunderLocked(player, sentinel, action, origin, now);
                return true;
            default:
                return false;
        }
    }

    static void TeleportAscendedSentinel(Player player, GolemState.Golem sentinel, GolemState.Action action,
        (int X, int Y) origin, double now)
    {
        if (action.Victim is not { } target || player.Area.Monsters.GetValueOrDefault(action.Target) != target
            || !MinionMayTarget(target)) return;
        var aim = target.Walk.Position(now);
        var direction = GroundSlamWave.Direction(aim, origin);
        var destination = origin;
        if (direction != default)
        {
            int offset = GolemStat(action.Ability.Stats, Stat.TeleportAdditionalDistanceBetweenSelfAndTarget);
            int size = LivingCollision.Size(sentinel.Monster);
            destination = (X: aim.X + (int)Math.Round(direction.X * offset), Y: aim.Y + (int)Math.Round(direction.Y * offset));
            bool Floor(int x, int y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y));
            int width = player.Layout.GridW > 0 ? player.Layout.GridW : int.MaxValue;
            int height = player.Layout.GridH > 0 ? player.Layout.GridH : int.MaxValue;
            var blockers = player.MonsterPlacementBlockers(sentinel.Id);
            if (!CollisionEscape.Clear(destination, width, height, Floor, blockers, moverSize: size))
            {
                if (CollisionEscape.Find(destination, width, height, Floor, blockers, maxRadius: 6, moverSize: size) is not { } clear)
                    return;
                destination = clear;
            }
            sentinel.Monster.Walk.Teleport(destination.X, destination.Y, now);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.Teleport(sentinel.Id, destination.X, destination.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                "Ascended Sentinel teleport", sentinel.Id, sentinel.Monster, WorldId: sentinel.Id));
        }
        int slam = action.Ability.Effect == 6821 ? AscendedDominanceSlam : AscendedDominanceCelestialSlam;
        if (sentinel.Abilities.FirstOrDefault(a => a.Effect == slam) is { } payload)
            HitAscendedSentinelArea(player, sentinel, payload, destination, now);
    }

    static void HitAscendedSentinelArea(Player player, GolemState.Golem sentinel, GolemState.Ability ability,
        (int X, int Y) at, double now)
    {
        foreach (var (id, enemy) in player.Area.MonstersNear(at, ability.Radius + 16).ToArray())
            if (MinionMayTarget(enemy) && Dist(enemy.Walk.Position(now), at) <= ability.Radius + LivingCollision.Size(enemy))
                GolemHitLocked(player, sentinel, ability, id, enemy, now);
    }
}
