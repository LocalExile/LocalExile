using GameServer.Core.Projectiles;

namespace GameServer.Gateway.Tests;

public sealed class RollingMagmaCatalogTests
{
    [Fact]
    public void RollingMagmaFiresTheMagmaOrbAndBouncesOncePerChain()
    {
        // Rolling Magma (once Magma Orb) creates MagmaOrbShort, a row not named after the effect: without the fallback every
        // cast was refused (11-skills.md §10). Its chains are its ground bounces, 2 at level 1 and 3 at level 20.
        var skills = new SkillCatalog();
        int effect = skills.EffectRow("RollingMagma");
        Assert.True(effect >= 0 && skills.IsProjectile(effect));
        Assert.Equal("Metadata/Projectiles/MagmaOrbShort", skills.ProjectileFor(effect)?.Id);
        int Chains(int level) => skills.EffectStats(effect, level).FirstOrDefault(s => s.Item1 == Stat.NumberOfChains).Item2;
        Assert.Equal(2, Chains(1));
        Assert.Equal(3, Chains(20));

        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        player.Walk.Teleport(100, 100, 1);
        var bare = Release(("Rolling Magma", 1));
        var slow = Release(("Rolling Magma", 1), ("Slower Projectiles Support", 20));
        Assert.Equal(new ProjectileVector(130, 100), bare.Landings[0]);
        Assert.Equal(bare.Landings[0], slow.Landings[0]);
        double bareHop = (bare.Landings[1] - bare.Landings[0]).Length;
        double slowHop = (slow.Landings[1] - slow.Landings[0]).Length;
        Assert.Equal(16, bareHop, 6);
        Assert.Equal(bareHop * .70, slowHop, 6);
        Assert.Equal(1, bare.Hits);
        Assert.Equal(2, slow.Hits);

        LandingWorld Release(params (string Name, int Level)[] gems)
        {
            ushort id = Assert.Single(fixture.Equip(gems));
            var gem = Assert.Single(Game.GemSkillEffects(player), gem => gem.Id == id);
            var use = Game.CaptureGemProjectile(player, fixture.Session, id, gem, (130, 100), new SkillCriticalRoll(0));
            var witness = new ProjectileActor(new(999), use.Team + 1, _ => new(129, 100), 0);
            var world = new LandingWorld(witness);
            var runtime = new ProjectileRuntime(world);
            Assert.Equal(1, use.Profile.Count);
            runtime.Release(use);
            runtime.AdvanceTo(ProjectileRuntime.Time(4));
            Assert.Equal(3, world.Landings.Count);
            return world;
        }
    }

    sealed class LandingWorld(ProjectileActor witness) : IProjectileWorld
    {
        public readonly List<ProjectileVector> Landings = [];
        public int Hits { get; private set; }

        public IReadOnlyList<ProjectileActor> Actors(long from, long until) => [witness];
        public TerrainContact? TraceTerrain(ProjectileVector from, ProjectileVector to) => null;
        public ProjectileHitResult Hit(ProjectileDamage hit)
        {
            Assert.Equal(witness.Key, hit.Target);
            Assert.True(hit.IsArea);
            Hits++;
            return ProjectileHitResult.Hit;
        }
        public void Publish(ProjectileEvent value)
        {
            if (value is { Kind: ProjectileEventKind.Area, Stage: "rolling-magma" }) Landings.Add(value.Position);
        }
    }
}
