using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Runtime registry contract: one owner per variety, Atlas/King/special adapters resolve, null and ordinary
/// varieties do not. The temporary copied-oracle comparisons were retired with the legacy path.</summary>
[Trait("contract", "runtime")]
public sealed class MonsterControllerTests
{
    [Fact]
    public void Registry_has_no_duplicate_matches()
    {
        InGame(_ =>
        {
            foreach (var variety in Game.Monsters.All)
            {
                List<string> matches = [];
                foreach (var controller in MonsterControllers.All)
                    if (controller.Matches(variety))
                        matches.Add(controller.Name);
                Assert.True(matches.Count <= 1, $"{variety.Id} matched {string.Join(", ", matches)}");
            }
        });
    }

    [Fact]
    public void Atlas_bosses_resolve_through_their_adapter()
    {
        InGame(player =>
        {
            var shaper = Game.Monsters.Find("Metadata/Monsters/AtlasBosses/TheShaperBoss");
            Assert.NotNull(shaper);
            var controller = Assert.IsType<AtlasBossController>(MonsterControllers.For(shaper));
            var attack = new MonsterAttack(0x0102, 1, 8, DamagePacket.Empty);
            var skills = MonsterControllers.SkillsFor(new(player, shaper, 84, attack, Skill: null));
            Assert.NotNull(skills);
            Assert.NotEmpty(skills);
        });
    }

    [Fact]
    public void King_in_the_mists_and_fetishes_resolve_to_their_controller()
    {
        InGame(_ =>
        {
            var boss = Game.Monsters.Find(KingInMists.Boss2);
            var fetish = Game.Monsters.Find(KingInMists.MysticFetish);
            Assert.NotNull(boss);
            Assert.NotNull(fetish);
            Assert.IsType<KingInMistsController>(MonsterControllers.For(boss));
            Assert.IsType<KingInMistsController>(MonsterControllers.For(fetish));
        });
    }

    [Fact]
    public void Registry_rejects_null_and_ordinary_varieties()
    {
        InGame(_ =>
        {
            Assert.Null(MonsterControllers.For(null));
            var corpse = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite");
            Assert.NotNull(corpse);
            Assert.Null(MonsterControllers.For(corpse));
        });
    }

    [Fact]
    public void A_controller_variety_resolves_to_its_one_owner()
    {
        InGame(_ =>
        {
            var sirus = Game.Monsters.Find("Metadata/Monsters/AtlasExiles/AtlasExile5");
            Assert.NotNull(sirus);
            var controller = MonsterControllers.For(sirus);
            Assert.NotNull(controller);
            Assert.Equal("sirus", controller.Name);
            Assert.Same(controller, MonsterControllers.For(sirus));
        });
    }

    /// <summary>Runs the body with the game module mounted on a connection of its own, as BossKitsTests does.</summary>
    internal static void InGame(Action<Player> body)
    {
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        try
        {
            Game.CombatLifetime = lifetime;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
            body(new Player(new(1, "controllers", 100, 100, 10, 10, null, []), 1, 1));
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }
}
