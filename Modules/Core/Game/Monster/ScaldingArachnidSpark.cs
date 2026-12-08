using GameServer.Core.Protocol.Instance;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    public const int ScaldingArachnidDelay = 7809;
    const int ScaldingArachnidSummon = 7813, ScaldingArachnidSpark = 7840;

    static void ArmScaldingArachnidSpark(Player player, uint id, SpawnedMonster spider, (int X, int Y) aim)
    {
        var catalog = SkillsFor(player);
        var delay = GolemData.Skill(catalog, ScaldingArachnidDelay, spider.Level).Stats;
        var trigger = GolemData.Skill(catalog, ScaldingArachnidSummon, spider.Level).Stats;
        int ms = delay.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (ms <= 0 || catalog.MonsterSummon(ScaldingArachnidSummon,
                catalog.MonsterEffectLevel(ScaldingArachnidSummon, spider.Level)) is not { Variety: 5721 } summon
            || !RandomRolls.Chance(trigger.GetValueOrDefault(Stat.CastOnDelayedSkillTriggerPct), 100, AreaRng(player)))
            return;
        var area = player.Area;
        var frames = player.Frames;
        InArea(player, a => a.Timers.After(a.Frame, AreaDelayFrames(ms / 1000d), _ =>
        {
            if (!CurrentGameWork) return;
            var driver = frames.Players().FirstOrDefault(peer => ReferenceEquals(peer.Area, area)
                && MonsterSummonerCurrentLocked(peer, id, spider));
            if (driver is not null)
                ProjectilesFor(driver).Enqueue(() => SpawnScaldingSparkDaemon(driver, id, spider, summon, aim));
        }, source: CombatLifetime));
    }

    static async Task SpawnScaldingSparkDaemon(Player player, uint parentId, SpawnedMonster parent,
        SkillCatalog.MonsterSummonInfo summon, (int X, int Y) aim)
    {
        if (!MonsterSummonerCurrentLocked(player, parentId, parent)
            || Monsters.Find(summon.Variety.ToString()) is not { Supported: true } variety)
            return;
        var catalog = SkillsFor(player);
        const ushort slot = 0x4000;
        var attack = BossKits.AttackFor(player, variety, parent.Level, ScaldingArachnidSpark, slot)
            with { Effect = ScaldingArachnidSpark, Spell = true, Ranged = true };
        var native = GolemData.Skill(catalog, ScaldingArachnidSpark, parent.Level).Stats;
        int count = Math.Clamp(1 + native.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 256);
        double life = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        var projectile = catalog.MonsterProjectile(ScaldingArachnidSpark)
            ?? new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/FireSpiderSpark", 560, false, 1);
        projectile = projectile with { Count = count };
        var skills = BossKits.SkillsOf(player, variety, parent.Level, [new(ScaldingArachnidSpark, attack, 0)]);
        var spot = CampaignBossHelpers.WalkableNear(player, aim);
        var recipe = summon with { NoRewards = true };
        SpawnedMonster? daemon = null;
        uint id = await SpawnMonster(player, variety, parent.Level, MonsterRarity.Normal, spot.X, spot.Y,
            scripted: true, nonBlocking: true, instanceOwned: true, ownedSkills: skills, ownedMaximumLife: 1,
            extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1), (Stat.IsHiddenMonster, 1)],
            ownedAdmission: () => MonsterSummonerCurrentLocked(player, parentId, parent),
            owned: (_, child) =>
            {
                daemon = child;
                RegisterMonsterSummonLocked(child, parentId, parent, recipe);
                child.ExpiresAt = AreaTime(player) + attack.Seconds + life + .2;
                child.DamageImmune = true;
            });
        if (id == 0 || daemon is not { } source || life <= 0) return;
        ushort sequence = player.NextActionSequence();
        if (!await SendMonsterAction(player, id, source, source.ActionGeneration, () =>
                InstanceProtocol.ActionStartedNow(id, spot.X, spot.Y, spot.X, spot.Y, slot, sequence, player.MonsterOrderFlags, targetObjectId: 0)))
            return;

        int generation = source.ActionGeneration;
        var session = ProjectilesFor(player);
        session.Advance();
        session.Schedule(session.Runtime.Now + ProjectileRuntime.Time(attack.Seconds),
            () => MonsterPresent(player, id, source), () =>
            {
                var use = MonsterProjectileUse(session, id, source, attack, projectile, generation,
                    orderedAim: spot, sequence: sequence, releasedFrom: spot);
                double speed = use.Profile.Speed;
                return use with
                {
                    Profile = use.Profile with
                    {
                        Legs = index => new SparkLegs(sequence, index, id, life,
                            native.GetValueOrDefault(Stat.SparkRandomDurationPct), speed, 0),
                        LegLeash = 150,
                        HideVisual = false,
                        HitRule = new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(.66)),
                    },
                    Payload = use.Payload is HostileProjectileOffense shot
                        ? shot with { Presentation = MonsterProjectilePresentation(catalog.Clips(projectile.Metadata), life) }
                        : use.Payload,
                };
            });
    }
}
