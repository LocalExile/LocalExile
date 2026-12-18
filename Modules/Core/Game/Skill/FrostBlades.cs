using GameServer.Core.Projectiles;

static partial class Game
{
    internal const int MercenaryFrostBladesEffect = 5044;
    sealed record MercenaryFrostBladesCast(int Action);
    static readonly RuleTable<SpawnedMonster, MercenaryFrostBladesCast> MercenaryFrostBladesCasts = new();

    static void ReleaseMercenaryFrostBlades(Player player, uint sourceId, SpawnedMonster source, MonsterAttack attack,
        uint target, (int X, int Y) contact, double now, ushort sequence)
    {
        if (!source.Hostile || !source.CanFight(player) || !MonsterPresent(player, sourceId, source)
            || MonsterDamageSuppressed(source, now)) return;
        int action = source.ActionGeneration;
        if (MercenaryFrostBladesCasts.TryGetValue(source, out var cast) && cast.Action == action)
            return;

        var catalog = SkillsFor(player);
        const string metadata = "Metadata/Projectiles/IceStrikeProjectileNew";
        if (catalog.Projectile(metadata) is not { } art) return;
        var own = GolemData.Skill(catalog, MercenaryFrostBladesEffect, source.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        int count = Math.Clamp(Get(Stat.BaseNumberOfProjectiles), 0, 256);
        if (count == 0) return;
        var origin = ProjectileSession.Vector(contact);
        var forward = (origin - ProjectileSession.Vector(source.Walk.Position(now))).Unit;
        if (forward.Length == 0) forward = new(0, -1);

        MercenaryFrostBladesCasts.AddOrUpdate(source, new(action));
        var projectile = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false,
            catalog.ProjectileContactCells(art.Id) ?? 1) { Count = count };
        var shot = attack with
        {
            Damage = attack.Damage.Scale(DamageFactor(Get(Stat.ActiveSkillHitAilmentDamageWithProjectilePlusPctFinal))),
        };
        double half = Math.Clamp(Get(Stat.TotalProjectileSpreadAngleOverride), 0, 360) * Math.PI / 360;
        var area = player.Area;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && source.CanFight(peer)).ToArray();
        var points = MercenaryCombatTargets(peers, area, source, now, includeTotems: true)
            .Where(candidate => candidate.Id != target)
            .Select(candidate => ProjectileSession.Vector(candidate.Position)).ToArray();
        ReleaseMercenaryProjectiles(player, peers, sourceId, source, shot, projectile, target, contact, forward, sequence, use =>
        {
            var profile = use.Profile;
            long lifetime = ProjectileRuntime.Time(.25);
            double reach = Math.Min(profile.Range, profile.Speed * lifetime / ProjectileRuntime.QuantaPerSecond);
            var angles = FrostBladeAngles(origin, forward, half, reach, profile.Count, points);
            System.Diagnostics.Debug.Assert(angles.Length == profile.Count);
            return use with { Profile = profile with { Lifetime = lifetime, NativeVolley = new() { Angles = angles } } };
        });
    }

    internal static bool IsFrostBlades(int effect) => Skills.EffectId(effect) == "FrostBlades";

    internal static bool IsFrostBladesOfKatabasis(int effect) => Skills.EffectId(effect) == "FrostBladesAltX";

    internal static void PlaceFrostBladesKatabasisGroundLocked(Player player, int effect,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, (int X, int Y) at, double damageMore = 1) =>
        ProjectilesFor(player).PlaceKatabasisGround(at, effect, own, caster, damageMore);

    static int FrostBladesReach(Player player, IReadOnlyDictionary<uint, int> stats) =>
        ActorScale.Saturate((long)PlayerStatValues(player).GetValueOrDefault(Stat.MeleeWeaponRangePlus)
            + stats.GetValueOrDefault(Stat.MeleeWeaponRangePlus));

    static ProjectileUse FrostBladesVolley(Player player, ProjectileUse use, IReadOnlyDictionary<uint, int> stats,
        double now, (int X, int Y) from, (int X, int Y) aim, ProjectileStrikeContact contact, double more)
    {
        // Each accepted strike releases its blades from the enemy it hit.
        var origin = ProjectileSession.Vector(contact.At);
        var shot = (ProjectileOffense)use.Payload!;
        var fromVec = ProjectileSession.Vector(from);
        var delta = origin - fromVec;
        var forward = (delta.Length >= 1e-6 ? delta : ProjectileSession.Vector(aim) - fromVec).Unit;
        int randomDirection = CharacterPlayerStats(player).GetValueOrDefault(Stat.RandomProjectileDirection)
            + stats.GetValueOrDefault(Stat.RandomProjectileDirection);
        if (randomDirection != 0)
            return use with
            {
                Origin = origin, Aim = origin + forward,
                Profile = NativeVolley(use.Profile, key => key == Stat.RandomProjectileDirection ? randomDirection : 0,
                    use.Sequence, forward, use.Emitter.Id, use.RepeatsLeft),
                Payload = shot.ScaleDamage(more) with { ExcludedTarget = contact.Excluded },
            };
        double heading = Math.Atan2(forward.Y, forward.X);
        double half = Math.Clamp(stats.GetValueOrDefault(Stat.TotalProjectileSpreadAngleOverride), 0, 360) * Math.PI / 360;
        double reachable = Math.Min(use.Profile.Range,
            use.Profile.Speed * use.Profile.Lifetime / ProjectileRuntime.QuantaPerSecond);
        var points = player.Area.MonstersNear(contact.At, reachable)
            .Where(pair => pair.Key != contact.Target && pair.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false })
            .Select(pair => ProjectileSession.Vector(pair.Value.Walk.Position(now)));
        var angles = FrostBladeAngles(origin, forward, half, reachable, use.Profile.Count, points);

        return use with
        {
            Origin = origin,
            Aim = origin + forward,
            Profile = use.Profile with { NativeVolley = new() { Angles = angles } },
            Payload = shot.ScaleDamage(more) with { ExcludedTarget = contact.Excluded },
        };
    }

    static double[] FrostBladeAngles(ProjectileVector origin, ProjectileVector forward, double half, double reachable,
        int count, IEnumerable<ProjectileVector> points)
    {
        double heading = Math.Atan2(forward.Y, forward.X);
        double Offset(ProjectileVector point)
        {
            var delta = point - origin;
            return Math.IEEERemainder(Math.Atan2(delta.Y, delta.X) - heading, Math.Tau);
        }
        var angles = points.Where(point => (point - origin).Length <= reachable && Math.Abs(Offset(point)) <= half)
            .OrderBy(point => (point - origin).Length).Select(Offset).Take(count).ToList();
        int free = count - angles.Count;
        for (int i = 0; i < free; i++)
            angles.Add(free == 1 ? 0 : -half + 2 * half * i / (free - 1));
        return [.. angles];
    }
}
