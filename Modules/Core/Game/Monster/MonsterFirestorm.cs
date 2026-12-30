using GameServer.Core.Projectiles;

public static partial class Game
{
    /// <summary>The object a storm's fall is drawn with (Projectiles.dat): the generic monster fire projectile, a
    /// burning ball with a 466 ms impact clip. No Projectiles row is Firestorm's own (all 1410 rows searched), so this
    /// is the closest one that flies and explodes in fire; the damage is the skill's own (SkillCatalog.MonsterStorm).</summary>
    public const string StormFallProjectile = "Metadata/Projectiles/MonsterGenericProjectileFire";

    internal static SkillCatalog.StormInfo? MonsterStormOf(SkillCatalog catalog, int effect, int level)
    {
        int? cascadeBaseRadius = catalog.EffectId(effect) switch
        {
            "SwordStormCascade" or "FrostfireMageFireStormCascade" or "FrostfireMageFrostStormCascade"
                or "TotemMapBossLightningStormCascade" => 12,
            _ => null,
        };
        return catalog.MonsterStorm(effect, level, cascadeBaseRadius);
    }

    /// <summary>One cast's falls: when each lands (<paramref name="startsAt"/> is the first, seconds of the connection
    /// clock) and the cell it lands on. Every fall is scattered uniformly inside the skill's drop area around the cell
    /// the cast was aimed at — Fire Fury's 30 falls, 5.1 cells wide, 0.1 s apart. The scatter is seeded from the
    /// action's sequence, the fall's index and the monster, as the client's own aim scatter is (MonsterMortarTarget).
    /// Pure, so a test reads the schedule without a clock or a wire.</summary>
    public static (double At, (int X, int Y) Cell)[] StormFalls(SkillCatalog.StormInfo storm, double startsAt,
        (int X, int Y) aim, uint owner, ushort sequence)
    {
        var falls = new (double At, (int X, int Y) Cell)[storm.Falls];
        for (int i = 0; i < falls.Length; i++)
        {
            var random = new AnimationVariantSelector.NativeRandom([sequence, (uint)i, owner, 0, 0, 0, 0, 0]);
            double angle = random.Range(0, 6.2831855f);
            double distance = Math.Sqrt(random.Range(0, 1)) * storm.Radius * (i == 0 ? storm.FirstPlacementFactor : 1);
            falls[i] = (startsAt + i * storm.IntervalSeconds,
                ((int)Math.Round(aim.X + Math.Sin(angle) * distance), (int)Math.Round(aim.Y - Math.Cos(angle) * distance)));
        }
        return falls;
    }

    /// <summary>A storm skill's cast (Fire Fury's Firestorm): one fall per interval for the skill's duration, each
    /// resolving on the server where the bolt would have landed. The client draws the storm from the cast (0x01ab),
    /// so the server sends no lobbed bolt per fall: at each fall's time the bolt's own EndArea resolves on the fall's
    /// cell, with the monster's scaled skill damage (HostileHit -> CommitMonsterHitLocked). The falls outlive the
    /// action — the storm lasts its duration, not its caster's cast — and stop with the monster
    /// (<c>MonsterPresent</c>). <paramref name="startsAt"/> is the first fall's time, seconds of the connection
    /// clock.</summary>
    public static void MonsterFirestormStorm(Player player, uint id, SpawnedMonster m, MonsterAttack a, int action,
        SkillCatalog.StormInfo storm, double startsAt, (int X, int Y) aim, ushort sequence)
    {
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        session.Advance();
        var skills = SkillsFor(player);
        double iceSeconds = 0;
        if (a.Effect is int effect && NativeMonsterSkillStats(skills, effect, m.Level) is { } stormStats)
        {
            int rawIce = NativeMonsterStat(stormStats, Stat.FirestormDropGroundIceDurationMs);
            if (rawIce > 0)
            {
                int GetIce(uint key) => ActorScale.Saturate((long)NativeMonsterStat(stormStats, key) + m.Effects[key]);
                iceSeconds = SkillDurationModifiers.Seconds(rawIce, key => m.Effects[key], GetIce,
                    DurationKinds(player, effect));
            }
        }
        int speed = skills.Projectile(StormFallProjectile) is (_, int rowSpeed) ? rowSpeed : 3260;
        int collision = skills.ProjectileContactCells(StormFallProjectile) ?? 2;
        double aoeScale = m.Effects.AreaScaleFactor > 0 ? m.Effects.AreaScaleFactor : 1;
        double impactRadius = (storm.ImpactRadius > 0 ? storm.ImpactRadius : storm.Radius) * aoeScale;
        var scaledStorm = aoeScale == 1 ? storm : storm with { Radius = storm.Radius * aoeScale, ImpactRadius = impactRadius };
        // Preserve the monster's level-interpolated and mod-scaled damage when present; fall back to the raw storm row.
        var falling = a with { Damage = a.Damage.IsZero ? storm.Damage : a.Damage, Spell = true };
        var fall = new SkillCatalog.MonsterProjectileInfo(StormFallProjectile, speed, Lobbed: true, collision)
        {
            Count = 1,
            AreaRadius = impactRadius,
        };
        double cellsPerSecond = ProjectileSpeed.CellsPerSecond(fall.Speed, _ => 0, _ => 0,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED"));
        var profile = MonsterProjectileProfile(fall, cellsPerSecond, 1, Math.Max(1, falling.Range) * 1.5 + 5);
        if (profile.EndArea is not { } area) return;
        var offense = new HostileProjectileOffense(id, m, falling, action, $"{m.Label} {fall.Metadata}")
            { Sequence = sequence };
        var falls = scaledStorm.CascadeCount > 0
            ? DirectedCascadeFalls(scaledStorm, startsAt, m.Walk.Position(startsAt), aim)
            : StormFalls(scaledStorm, startsAt, aim, id, sequence);
        for (int i = 0; i < falls.Length; i++)
        {
            var (at, cell) = falls[i];
            var hit = i == 0 && storm.FirstDamageFactor != 1 ? offense with
                { Attack = falling with { Damage = falling.Damage.Scale(storm.FirstDamageFactor) } } : offense;
            var hitArea = i == 0 && storm.FirstAreaFactor != 1 ? area with { Radius = area.Radius * storm.FirstAreaFactor } : area;
            ScheduleMonsterFirestormFall(session, player, id, m, profile, hitArea, hit, at, cell, iceSeconds);
        }
    }

    static (double At, (int X, int Y) Cell)[] DirectedCascadeFalls(SkillCatalog.StormInfo storm, double startsAt,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var falls = new (double At, (int X, int Y) Cell)[storm.Falls];
        for (int i = 0; i < falls.Length; i++)
        {
            double progress = (i + 1d) / falls.Length;
            falls[i] = (startsAt + i * storm.IntervalSeconds,
                (origin.X + (int)Math.Round((aim.X - origin.X) * progress),
                    origin.Y + (int)Math.Round((aim.Y - origin.Y) * progress)));
        }
        return falls;
    }

    /// <summary>One fall of a storm: no projectile object. At the fall's time, resolve the bolt's own EndArea where
    /// it would have landed (Runtime.Impact: a grounded impact, no flight, no direct-hit victim), so the area hit
    /// reaches the player through the same HostileHit -> CommitMonsterHitLocked path as the bolt's explosion. A fresh
    /// use per fall, so the projectile hit ledger never refuses a later fall for an earlier one's hit; the falls
    /// outlive the action, so the rule is the monster still being present — never the action staying current.</summary>
    public static void LaunchMonsterFirestormFall(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, double at, (int X, int Y) cell, ushort sequence)
    {
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        session.Advance();
        double speed = ProjectileSpeed.CellsPerSecond(projectile.Speed, _ => 0, _ => 0,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED"));
        var profile = MonsterProjectileProfile(projectile, speed, 1, Math.Max(1, a.Range) * 1.5 + 5);
        if (profile.EndArea is not { } area) return;
        var offense = new HostileProjectileOffense(id, m, a, action, $"{m.Label} {projectile.Metadata}")
            { Sequence = sequence };
        ScheduleMonsterFirestormFall(session, player, id, m, profile, area, offense, at, cell);
    }

    static void ScheduleMonsterFirestormFall(ProjectileSession session, Player player, uint id, SpawnedMonster m,
        ProjectileProfile profile, ProjectileAreaRecipe area, HostileProjectileOffense offense, double at, (int X, int Y) cell,
        double iceSeconds = 0)
    {
        session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(at)), () =>
        {
            if (!session.Active || !MonsterPresent(player, id, m) || InGracePeriod(player)) return;
            try
            {
                // The impact's origin is the monster's cell at the fall's time, as a lobbed shot's would be; the hit
                // itself is read from the fall's cell (the contact position), exactly as the bolt's explosion is.
                double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                var from = ProjectileSession.Vector(m.Walk.Position(now));
                var centre = ProjectileSession.Vector(cell);
                var owner = session.ActorKey(id, m);
                var use = new ProjectileUse(profile, owner, owner, 2, from, centre)
                    { Payload = offense with { FromAbove = true } };
                session.Runtime.Impact(use, centre, area);
                if (iceSeconds > 0 && m.Hostile && GroundKindOf("Ice") is { } ice)
                {
                    var world = player.Area;
                    session.EnqueueLater(() => PlaceHostileGround(player, id, ice, MonsterSkills.MonsterChilledGroundStats,
                        cell, area.Radius, iceSeconds, combatParticipants: m.CombatParticipants, expectedArea: world));
                }
            }
            catch (InvalidOperationException ex)
            { Console.WriteLine($"[gateway] {player.Connection.Remote} firestorm fall unavailable: {ex.Message}"); }
        });
    }
}
