using GameServer.Core.Projectiles;

public static partial class Game
{
    static void HostileLightningArrowContact(ProjectileSession session, ProjectileDamage contact, HostileProjectileOffense shot)
    {
        if (contact.Stage != "direct" || shot.Attack.Effect is not (1949 or 1950)) return;
        var player = session.Player;
        var stats = NativeMonsterSkillStats(SkillsFor(player), shot.Attack.Effect.Value, shot.Monster.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        int count = Math.Clamp(Get(Stat.LightningArrowMaximumNumberOfExtraTargets), 0, 32);
        if (count == 0) return;
        double radius = SkillArea.Radius(18, Get, spell: false) * shot.Monster.Effects.AreaScaleFactor;
        var centre = contact.Position;
        var area = player.Area;
        long at = contact.At;
        double now = at / (double)ProjectileRuntime.QuantaPerSecond;
        var local = session.ActorsNear(centre, radius, at)
            .Where(actor => actor.Team != contact.Projectile.Use.Team && actor.Key != contact.Target)
            .Select(actor => (Actor: (ProjectileActor?)actor, Peer: (Player?)null, Id: actor.Key.Id,
                Distance: (actor.Position(at) - centre).Length));
        var remote = AreaPlayers(player)
            .Where(peer => !ReferenceEquals(peer, player) && ReferenceEquals(peer.Area, area)
                && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0 && !InGracePeriod(peer))
            .Select(peer => (Actor: (ProjectileActor?)null, Peer: (Player?)peer, Id: peer.Id,
                Distance: (ProjectileSession.Vector(peer.Walk.Position(now)) - centre).Length));
        var selected = local.Concat(remote).Where(candidate => candidate.Distance <= radius)
            .OrderBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Id).Take(count).ToArray();

        foreach (var target in selected)
        {
            if (target.Actor is { } actor)
                session.Runtime.RepeatContact(contact.Projectile, actor, "hostile-lightning-arrow");
            else if (target.Peer is { } peer)
            {
                var attack = HostileContactAttack(shot, contact, shot.ContactMultiplier(contact));
                session.Enqueue(() => ArenaHazards.Hit(peer, shot.MonsterId, shot.Monster, attack,
                    point => (ProjectileSession.Vector(point) - centre).Length <= radius,
                    () => session.Active && ReferenceEquals(peer.Area, area) && MonsterPresent(peer, shot.MonsterId, shot.Monster),
                    minionFactor: 1, actorSource: true, affectsMinions: false));
            }
        }
    }
}
