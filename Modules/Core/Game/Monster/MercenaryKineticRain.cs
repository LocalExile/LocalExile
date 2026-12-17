using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int MercenaryKineticRain = 11067;

    static void ReleaseMercenaryKineticRain(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var session = ProjectilesFor(player);
        var area = player.Area;
        bool Current() => session.Active && ReferenceEquals(player.Area, area) && source.Hostile
            && MonsterPresent(player, id, source) && !MonsterDamageSuppressed(source, AreaTime(player));
        if (!Current()) return;

        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, MercenaryKineticRain, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double scale = source.Effects.AreaScaleFactor;
        double reach = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false) * scale;
        double width = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: false) * scale;
        double radius = attack.AreaRadius * scale;
        int count = Math.Max(0, Get(Stat.BaseNumberOfProjectiles) + Get(Stat.NumberOfAdditionalProjectiles)
            + source.Effects.AdditionalProjectiles);
        if (reach <= 0 || width <= 0 || radius <= 0 || count == 0) return;
        var payload = catalog.Projectile(RainWandProjectile) is { } wand
            ? attack with { Projectile = new(wand.Id, wand.Speed, Lobbed: true, 1) }
            : attack;

        var origin = ProjectileSession.Vector(from);
        var target = ProjectileSession.Vector(aim);
        if (origin == target)
            target += new ProjectileVector(Math.Sin(player.Layout.SpawnRotation), -Math.Cos(player.Layout.SpawnRotation));
        var peers = AreaPlayers(player).ToArray();
        var positions = MercenaryCombatTargets(peers, area, source, AreaTime(player))
            .Select(victim => ProjectileSession.Vector(victim.Position));
        var landings = KineticRainLandings(origin, target, reach, width, count, positions,
            point => session.TraceTerrain(origin, point) is null, AreaRng(player));
        long released = session.Runtime.Now;
        for (int i = 0; i < landings.Count; i++)
        {
            var point = landings[i];
            var centre = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            double flight = KineticRainTravel + KineticRainSpacing * i;
            session.RainArt(point, KineticRainMarker, flight, clip: 0);
            session.Runtime.Schedule(released + ProjectileRuntime.Time(flight - .2), () =>
            {
                if (Current()) session.RainArt(point, KineticRainFall, .35, clip: 0);
            });
            session.Runtime.Schedule(released + ProjectileRuntime.Time(flight), () =>
            {
                if (Current()) session.Enqueue(Impact);
            });

            async Task Impact()
            {
                if (!Current()) return;
                var activePeers = AreaPlayers(player).ToArray();
                var targets = MercenaryCombatTargets(activePeers, area, source, AreaTime(player)).Select(victim => victim.Id).ToHashSet();
                var struck = new HashSet<uint>();
                bool Coverage((int X, int Y) at) => session.TraceTerrain(ProjectileSession.Vector(centre), ProjectileSession.Vector(at)) is null;
                foreach (var peer in activePeers)
                    await MonsterPeerAreaHit(peer, area, id, source, payload, centre, radius, sequence,
                        hitOnce: struck, coverage: Coverage, current: Current, targets: targets);
            }
        }
    }
}
