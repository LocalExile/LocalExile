using GameServer.Core.Projectiles;

public static partial class Game
{
    internal static bool IsOrdinaryMoltenStrike(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (4229, 3743) or (5167, 3752);

    static void QueueOrdinaryMoltenStrike(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) here, ushort sequence)
    {
        const string art = "Metadata/Projectiles/MoltenStrikeChunk";
        var catalog = SkillsFor(player);
        if (catalog.Projectile(art) is not { } ball) return;
        var stats = NativeMonsterSkillStats(catalog, attack.Effect!.Value, monster.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        int count = (int)Math.Clamp(Math.Max(1L, Get(Stat.BaseNumberOfProjectiles))
            + Get(Stat.NumberOfAdditionalProjectiles) + (long)monster.Effects.AdditionalProjectiles, 1, 64);
        int radiusPct = SkillArea.RadiusPercent(Get, spell: false);
        var (min, max) = MoltenStrikeGeometry.DistanceBounds(radiusPct, Get(Stat.BaseProjectileSpeedPlusPct),
            Get(Stat.ChainingRangePlusPct));
        int animation = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(Get(Stat.MoltenStrikeProjectileAnimationSpeedPlusPct), count);
        double clip = (catalog.Clips(art)?.Flight?.Ms ?? 633) / 1000d;
        var origin = ProjectileSession.Vector(here);
        var forward = origin - ProjectileSession.Vector(from);
        var targets = new ProjectileVector[count];
        var speeds = new double[count];
        var rng = AreaRng(player);
        for (int i = 0; i < count; i++)
            (targets[i], speeds[i]) = MoltenStrikeGeometry.SampleBall(origin, forward, min, max, clip, animation, rng);

        var shot = new SkillCatalog.MonsterProjectileInfo(ball.Id, ball.Speed, true, 2) { Count = count };
        double radius = SkillArea.Radius(MoltenStrikeGeometry.BaseExplosionRadius, Get, spell: false) * monster.Effects.AreaScaleFactor;
        var profile = MonsterProjectileProfile(shot, speeds[0], max, max) with
        {
            EndArea = new("hostile-molten-strike", radius),
        };
        var damage = attack.Damage.Scale(DamageFactor(Get(Stat.ActiveSkillProjectileDamagePlusPctFinal)));
        var payload = new HostileProjectileOffense(id, monster, attack with { Damage = damage, Projectile = shot, Ranged = true },
            monster.ActionGeneration, "monster Molten Strike") { Sequence = sequence };
        var session = ProjectilesFor(player);
        var owner = session.ActorKey(id, monster);
        session.Schedule(session.Runtime.Now, () => MonsterPresent(player, id, monster),
            () => new ProjectileUse(profile, owner, owner, 2, origin, targets[0])
            {
                Sequence = sequence, Payload = payload, ProjectileTargets = targets, ProjectileSpeeds = speeds,
            });
    }
}
