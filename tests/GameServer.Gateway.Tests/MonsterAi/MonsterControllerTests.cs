using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Stage 5 characterization: the new registry must answer exactly like the old hard-coded
/// <c>IsBossControllerVariety</c> list, and no variety may have two owners.</summary>
public sealed class MonsterControllerTests
{
    [Fact]
    public void Registry_matches_the_legacy_controller_predicate_for_every_variety()
    {
        InGame(_ =>
        {
            foreach (var variety in Game.Monsters.All)
            {
                bool legacy = LegacyIsBossControllerVariety(variety);
                bool registry = MonsterControllers.For(variety) is not null;
                Assert.True(legacy == registry, $"{variety.Id}: legacy {legacy}, registry {registry}");
            }
        });
    }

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
    public void Skill_provider_registry_matches_the_legacy_chain()
    {
        InGame(player =>
        {
            var attack = new MonsterAttack(0x0102, 1, 8, DamagePacket.Empty);
            foreach (var variety in Game.Monsters.All)
            {
                var legacy = LegacySkillsFor(player, variety, 1, attack);
                var registry = MonsterControllers.SkillsFor(
                    new(player, variety, 1, attack, Skill: null));
                Assert.Equal(legacy?.Select(s => s.Id), registry?.Select(s => s.Id));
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
            Assert.False(Game.IsBossControllerVariety(corpse));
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

    // The old chain, copied once so the registry cannot quietly change skill-list resolution.
    static IReadOnlyList<GrantedSkill>? LegacySkillsFor(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterAttack attack) =>
        Sirus.SkillsFor(player, variety, level) ?? KitavaActFive.SkillsFor(player, variety, level)
        ?? KitavaActTen.SkillsFor(player, variety, level) ?? DepravedTrinity.SkillsFor(player, variety, level)
        ?? VaalOversoul.SkillsFor(player, variety, level) ?? DoedreSewers.SkillsFor(player, variety, level)
        ?? BrineKing.SkillsFor(player, variety, level, attack) ?? Arakaali.SkillsFor(player, variety, level)
        ?? IzaroSkills.SkillsFor(player, variety, level, attack, null)
        ?? IzaroIdols.SkillsFor(player, variety, level, attack, null)
        ?? GoddessOfJustice.SkillsFor(player, variety, level, attack, null)
        ?? KingInMists.SkillsFor(player, variety, level, attack)
        ?? AtlasBosses.SkillsFor(player, variety, level, attack)
        ?? (KingInMists.IsFetish(variety) ? KingInMists.FetishSkillsFor(player, variety, level, attack) : null);

    // The old list, copied once so the registry cannot quietly change which varieties are controllers.
    static bool LegacyIsBossControllerVariety(MonsterCatalog.Variety v) =>
        Sirus.IsActor(v) || KitavaActFive.IsActor(v) || KitavaActTen.IsActor(v) || DepravedTrinity.IsBoss(v)
        || VaalOversoul.IsBoss(v) || DoedreSewers.IsBoss(v) || BrineKing.IsBoss(v) || Arakaali.IsBoss(v)
        || KingInMists.IsBoss(v) || KingInMists.IsFetish(v) || KingInMists.IsGuidingLight(v) || AtlasBosses.IsBoss(v)
        || Act6To8Encounters.IsBossControllerVariety(v.Id) || Act9To10Encounters.IsBossControllerVariety(v.Id);

    /// <summary>Runs the body with the game module mounted on a connection of its own, as BossKitsTests does.</summary>
    static void InGame(Action<Player> body)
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
