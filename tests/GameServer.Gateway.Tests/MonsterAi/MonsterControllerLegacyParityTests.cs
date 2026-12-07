using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Gateway.Tests;

/// <summary>Temporary parity scaffold: the new registry answers exactly like the copied legacy controller list and
/// skill chain. Copied oracles prove two implementations of the same assumptions agree, not base parity. Retire this
/// file when the legacy lists/chains are deleted.</summary>
[Trait("contract", "parity")]
public sealed class MonsterControllerLegacyParityTests
{
    [Fact]
    public void Registry_matches_the_legacy_controller_predicate_for_every_variety()
    {
        MonsterControllerTests.InGame(_ =>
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
    public void Skill_provider_registry_matches_the_legacy_chain()
    {
        MonsterControllerTests.InGame(player =>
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
}
