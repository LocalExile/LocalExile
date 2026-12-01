using GameServer.Core.Projectiles;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

public sealed class BowProjectileCountTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Burning_arrow_of_vigour_sends_a_flight_object_only_for_a_triggered_shot(bool triggered)
    {
        const string arrow = "Burning Arrow of Vigour";
        using var battle = new ArrowRainAndMirageTests.Battle(triggered ? [arrow, "Manaforged Arrows Support"] : [arrow]);
        var player = battle.Player;
        var gem = Assert.Single(Game.GemSkillEffects(player));
        var aim = (100, 180);
        if (triggered)
        {
            Assert.NotNull(Game.GemSkillInstanceDisabled(player, gem.Effect, gem.Id));
            var release = Game.PrepareTriggeredPayload(player, battle.Session, gem.Id, aim, () => true);
            Assert.NotNull(release);
            release();
            battle.Session.AdvanceTo(battle.Session.Runtime.Now);
        }
        else
        {
            await Game.ScheduleGemProjectile(player, gem.Id, gem, aim, player.ActionCount,
                player.ActionInterruptionGeneration, null, Game.CaptureSkillCriticalRoll(player, gem.Id), swingAt: 0);
            double contact = Game.AttackContactDelay(player, Game.SupportedAttackSeconds(player, gem.Id), false);
            battle.Session.AdvanceTo(ProjectileRuntime.Time(Game.AttackReleaseDelay(contact)));
        }
        var flight = Assert.Single(battle.Session.Runtime.Projectiles);
        Assert.Equal("Metadata/Projectiles/BurningArrow", flight.Profile.Id);
        Assert.Equal(triggered ? 1 : 0, player.ProjectileObjects.Count);
    }

    // Bow attacks read the native arrow alias in addition to the generic projectile additions. The arrow stats must
    // not leak into a wand/spell projectile or a melee projectile skill.
    [Fact]
    public void Bow_attacks_add_generic_and_arrow_projectiles()
    {
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseNumberOfProjectiles] = 1,
            [Stat.NumberOfAdditionalProjectiles] = 1,
            [Stat.NumberOfAdditionalArrows] = 1,
        };
        int Get(uint name) => stats.GetValueOrDefault(name);

        var bow = GatewayProjectileDefaults.Resolve("Metadata/Projectiles/DefaultArrow", Get, 1000, attack: true, arrows: true);
        Assert.Equal(3, bow.Count);
        var wand = GatewayProjectileDefaults.Resolve("Metadata/Projectiles/WandProjectile", Get, 1000, attack: true,
            arrows: false);
        Assert.Equal(2, wand.Count);   // the bow-only arrow term is absent

        stats[Stat.BaseNumberOfArrows] = 2;
        stats[Stat.NumberOfAdditionalProjectiles] = 0;
        stats[Stat.NumberOfAdditionalArrows] = 0;
        Assert.Equal(3, GatewayProjectileDefaults.Resolve("Metadata/Projectiles/DefaultArrow", Get, 1000,
            attack: true, arrows: true).Count);

        stats[Stat.MainHandAccuracyRating] = 3000;
        stats[Stat.NumberOfAdditionalArrowsWhileMainHandAccuracyIs3000OrMore] = 1;
        Assert.Equal(4, GatewayProjectileDefaults.Resolve("Metadata/Projectiles/DefaultArrow", Get, 1000,
            attack: true, arrows: true).Count);

        var skills = new SkillCatalog();
        int tornado = skills.EffectRow("TornadoShot");
        Assert.True(tornado >= 0);
        var panel = new Dictionary<uint, int>
        {
            [Stat.BaseNumberOfProjectiles] = 1,
            [Stat.NumberOfAdditionalArrows] = 1,
        };
        Game.ApplyProjectilePanelStats(tornado, panel);
        Assert.Equal(2, panel[Stat.TotalNumberOfProjectilesToFire]);
        Assert.Equal(2, panel[Stat.TotalNumberOfArrowsToFire]);

        var fireball = new Dictionary<uint, int>
        {
            [Stat.NumberOfAdditionalArrows] = 1,
        };
        Game.ApplyProjectilePanelStats(skills.EffectRow("Fireball"), fireball);
        Assert.Equal(1, fireball[Stat.TotalNumberOfProjectilesToFire]);
        // A native mouse-triggered Burning Arrow creates a client primary even though its existing simulation
        // does not take the spell/Spectral Throw geometry path. Do not generalize this to unverified attacks.
        Assert.True(Game.ClientDrawsPrimaryProjectile(false, skills.EffectId(skills.EffectRow("BurningArrow"))));
        Assert.False(Game.ClientDrawsPrimaryProjectile(false, skills.EffectId(skills.EffectRow("VaalBurningArrow"))));
        Assert.False(Game.ClientDrawsPrimaryProjectile(false, "Melee"));
        Assert.True(Game.ClientDrawsPrimaryProjectile(true, "Fireball"));
        Assert.True(Game.ClientDrawsPrimaryProjectile(true, "SpectralThrow"));

        // A lockstep client draws its own wand bolt or arrow when the default attack's record has the count the server
        // simulates (a bow's arrow totals too, as GGG's bow records); the server then sends no object for it. A
        // predictive client's record and a melee one carry none.
        string path = Path.Combine(Path.GetTempPath(), $"localexile-ordinary-count-{Guid.NewGuid():N}.db");
        var previousLogic = Program.GameLogicOrNull;
        Saves.Open(path);
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        Player Holding(string character, string? weapon)
        {
            var player = new Player(new(1, "ordinary-count", 1000, 1000, 100, 100, null, []), 1, 1)
            {
                Character = { Name = character },
                PlayerLife = 1000,
                PlayerMana = 1000,
                Instance = new(),
                Connection = { LockstepClient = true },
                Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
                LeagueModule = new(new GameServer.Core.Accounts.League("test", "Standard", false, false), new HashSet<string>(["Game"]))
            };
            if (weapon is not null) Game.ItemsOf(player).Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(Program.Items.Find(weapon)!));
            return player;
        }
        var bowConn = Holding("OrdinaryBowChar", "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow1");
        var wandConn = Holding("OrdinaryWandChar", "Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1");
        var meleeConn = Holding("OrdinaryMeleeChar", null);
        try
        {
            var character = new Dictionary<uint, int> { [Stat.NumberOfAdditionalArrows] = 1 };
            Assert.Equal([(Stat.TotalNumberOfProjectilesToFire, 2), (Stat.VirtualTotalNumberOfProjectiles, 2),
                (Stat.TotalNumberOfArrowsToFire, 2), (Stat.VirtualTotalNumberOfArrows, 2)], Game.OrdinaryRangedCountStats(bowConn, character));
            Assert.Equal([(Stat.TotalNumberOfProjectilesToFire, 1), (Stat.VirtualTotalNumberOfProjectiles, 1)],
                Game.OrdinaryRangedCountStats(wandConn, character));
            Assert.Empty(Game.OrdinaryRangedCountStats(meleeConn, character));
            // The record holds each count once, over a stale value in the stats it is built from.
            var record = Assert.Single(Game.PlayerDefaultSkills(bowConn, [(Stat.TotalNumberOfProjectilesToFire, 9)], character));
            foreach (uint key in new[] { Stat.TotalNumberOfProjectilesToFire, Stat.VirtualTotalNumberOfProjectiles,
                Stat.TotalNumberOfArrowsToFire, Stat.VirtualTotalNumberOfArrows })
                Assert.Equal(2, Assert.Single(record.Stats!, s => s.Key == key).Value);
            Assert.True(bowConn.Connection.ClientDrawnShot == OrdinaryRangedAttack.Arrow && bowConn.Connection.DefaultAttackRecordLockstep);
            Game.PlayerDefaultSkills(meleeConn, [], character);
            Assert.Null(meleeConn.Connection.ClientDrawnShot);
            // A drawn shot collides on the client's contact (the row's radii: DefaultArrow 1, WandProjectile 2 cells, plus
            // the target's size), not the server's 4-cell stand-in, and flies the client's 150 cells.
            int None(uint _) => 0;
            var drawn = Game.ClientDrawnProfile(bowConn, new(OrdinaryRangedAttack.Arrow), None, 0x8001, new(1, 0));
            Assert.Equal((1, 150d), (drawn.ContactCells, drawn.Range));
            Assert.Equal(2, Game.ClientDrawnProfile(wandConn, new(OrdinaryRangedAttack.Wand), None, 0x8001, new(1, 0)).ContactCells);
            bowConn.Connection.LockstepClient = false;
            Assert.Empty(Game.OrdinaryRangedCountStats(bowConn, character));
            Assert.DoesNotContain(Assert.Single(Game.PlayerDefaultSkills(bowConn, [], character)).Stats ?? [],
                s => s.Key == Stat.VirtualTotalNumberOfArrows);
            Assert.False(bowConn.Connection.ClientDrawnShot is not null || bowConn.Connection.DefaultAttackRecordLockstep);

            // The initial predictive list is cached. Mode confirmation must rebuild it with the same equipment,
            // stats and pools, even after SendLockstepDefaultAttack has latched its refresh request.
            var predictive = Game.PlayerSkills(bowConn);
            Assert.Same(predictive, Game.PlayerSkills(bowConn));
            Assert.DoesNotContain(Assert.Single(predictive, s => s.Id == SkillCatalog.FirstSkillId).Stats ?? [],
                s => s.Key == Stat.VirtualTotalNumberOfArrows);
            bowConn.Connection.LockstepClient = true;
            bowConn.Connection.DefaultAttackRecordLockstep = true;
            var confirmed = Game.PlayerSkills(bowConn);
            Assert.NotSame(predictive, confirmed);
            var confirmedDefault = Assert.Single(confirmed, s => s.Id == SkillCatalog.FirstSkillId);
            foreach (uint key in new[] { Stat.TotalNumberOfProjectilesToFire, Stat.VirtualTotalNumberOfProjectiles,
                Stat.TotalNumberOfArrowsToFire, Stat.VirtualTotalNumberOfArrows })
                Assert.Equal(1, Assert.Single(confirmedDefault.Stats!, s => s.Key == key).Value);
            Assert.Equal(OrdinaryRangedAttack.Arrow, bowConn.Connection.ClientDrawnShot);
            Assert.True(bowConn.Connection.DefaultAttackRecordLockstep);
            Assert.Same(confirmed, Game.PlayerSkills(bowConn));
        }
        finally
        {
            foreach (var player in new[] { bowConn, wandConn, meleeConn }) PlayerInventories.Forget(player.Character.Name!);
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseSaves(path);
        }
    }

    // Tornado Shot's primary arrow ends at the targeted location where the client releases its child group. It must
    // not keep flying to the generic range after that burst; ordinary projectiles keep their range.
    [Fact]
    public void Tornado_shot_primary_stops_at_the_target_location()
    {
        Assert.Equal(45, Game.PrimaryRange("TornadoShot", 150, 45), 6);
        Assert.Equal(45, Game.PrimaryRange("TornadoShotAltX", 150, 45), 6);
        Assert.Equal(150, Game.PrimaryRange("TornadoShot", 150, 200), 6);
        Assert.Equal(0.001, Game.PrimaryRange("TornadoShot", 150, 0), 6);
        Assert.Equal(150, Game.PrimaryRange("Fireball", 150, 45), 6);

        static int Get(uint _) => 0;
        var fan = Game.NativeVolley(new ProjectileProfile("fan") { Count = 3 }, Get);
        Assert.NotNull(fan.NativeVolley);
        Assert.Equal(0, fan.NativeVolley!.Angle(1, 3, 100), 6);
        Assert.True(fan.NativeVolley.Angle(0, 3, 100) < 0);
        Assert.True(fan.NativeVolley.Angle(2, 3, 100) > 0);
    }
}
