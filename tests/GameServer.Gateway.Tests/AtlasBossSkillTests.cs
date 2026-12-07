using GameServer.Core;
namespace GameServer.Gateway.Tests;

// The Atlas pinnacle bosses played one granted effect as a plain swing, because nothing took their kit: their varieties
// list it in GrantedEffectsKeys and the client can only play an action whose skill id its actor owns (AtlasBosses.cs).
[Trait("contract", "authored-content")]
public class AtlasBossSkillTests
{
    // The four rows that fight with Sirus' kit; the standalone arenas grant everything but the two teleports.
    static readonly string[] SirusVarieties =
    [
        AtlasBosses.Sirus, AtlasBosses.SirusGauntlet, AtlasBosses.SirusStandalone, AtlasBosses.SirusStandaloneMirage,
    ];

    [Fact]
    public void The_bosses_kits_are_the_effects_their_varieties_granted()
    {
        var skills = new SkillCatalog();
        var monsters = new MonsterCatalog();
        var shaper = monsters.Find(AtlasBosses.Shaper);
        var elder = monsters.Find(AtlasBosses.Elder);
        Assert.NotNull(shaper);
        Assert.NotNull(elder);
        Assert.True(AtlasBosses.IsShaper(shaper));
        Assert.True(AtlasBosses.IsElder(elder));
        Assert.False(AtlasBosses.IsBoss(monsters.Find("Metadata/Monsters/Zombie/Zombie")));

        Assert.Equal("ShaperMelee", skills.EffectId(AtlasBosses.BasicEffect(shaper!)));
        Assert.Equal("Melee", skills.EffectId(AtlasBosses.BasicEffect(elder!)));
        // Each id in the kit is one of the boss's own granted effects and carries a clip the actor can play.
        foreach (int effect in AtlasBosses.ShaperEffects) Assert.Contains(effect, shaper!.GrantedEffects!);
        foreach (int effect in AtlasBosses.ElderEffects) Assert.Contains(effect, elder!.GrantedEffects!);
        Assert.Equal("AtlasBossCelestialBeam", skills.EffectId(6093));
        Assert.Equal("ElderSiphon", skills.EffectId(9058));

        // Sirus never swings a weapon: his record's own skill is the beam blast, and every id of his kit is granted too.
        foreach (string id in SirusVarieties)
        {
            var sirus = monsters.Find(id);
            Assert.NotNull(sirus);
            Assert.True(AtlasBosses.IsSirus(sirus));
            Assert.True(AtlasBosses.IsBoss(sirus));
            Assert.False(AtlasBosses.MeleeLike(sirus!));
            Assert.Equal(AtlasBosses.SirusBeamBlastEffect, AtlasBosses.BasicEffect(sirus!));
            foreach (int effect in AtlasBosses.SirusEffects) Assert.Contains(effect, sirus!.GrantedEffects!);
        }
        // AtlasExilesBoss5 is a phased arena (MapBossFights): WorldAreas lists the throne row first and the walking row as
        // the held-back last boss, so a freshly opened arena contains only the throne — it has to be Sirus too, or the
        // player walks into an arena whose only boss does nothing.
        var throne = monsters.Find(AtlasBosses.SirusThrone);
        Assert.NotNull(throne);
        Assert.True(AtlasBosses.IsSirus(throne));
        Assert.True(AtlasBosses.IsSirusSeated(throne));
        Assert.False(AtlasBosses.IsSirusSeated(monsters.Find(AtlasBosses.Sirus)));
        // The throne row grants no effects of its own: the kit it plays is the controller's, which is why it needs the
        // actor list from SirusEffects and not from its own row.
        Assert.Empty(throne!.GrantedEffects!);

        // Sirus' effect rows carry their base physical damage as a fraction of his own, not as a flat hit: the corridor
        // beam is 1.6-2.4 of it, so a 10 base becomes 16-24 (the fractions are why the row cannot be read as the hit).
        var corridor = AtlasBosses.SirusDamage(AtlasBosses.SirusCorridorBlastEffect, 10, 10);
        Assert.Equal(16, corridor.MinTotal);
        Assert.Equal(24, corridor.MaxTotal);
    }

    [Fact]
    public void The_three_bosses_never_share_a_skill_id_and_none_is_a_gem_id()
    {
        var monsters = new MonsterCatalog();
        var shaper = monsters.Find(AtlasBosses.Shaper)!;
        var elder = monsters.Find(AtlasBosses.Elder)!;
        var sirus = monsters.Find(AtlasBosses.Sirus)!;
        var ids = new List<ushort>();
        foreach (int effect in AtlasBosses.ShaperEffects) ids.Add(AtlasBosses.Skill(shaper, effect));
        foreach (int effect in AtlasBosses.ElderEffects) ids.Add(AtlasBosses.Skill(elder, effect));
        foreach (int effect in AtlasBosses.SirusEffects) ids.Add(AtlasBosses.Skill(sirus, effect));

        // A gem id here makes the client start that gem's action instead of the boss's clip (0xc0000005, live 2026-10-31).
        foreach (ushort id in ids)
            Assert.True(id >= 0x4000, $"skill id 0x{id:x4} is in the player's range");
        Assert.Equal(ids.Count, ids.Distinct().Count());
        // The families are what keeps them apart: the Shaper and the Elder stand in one arena together.
        Assert.All(AtlasBosses.SirusEffects, e => Assert.InRange(AtlasBosses.Skill(sirus, e), 0x4020, 0x403f));
    }

    [Fact]
    public void Eldritch_maven_and_originator_boss_kits_match_granted_effects_with_disjoint_skill_ids()
    {
        var monsters = new MonsterCatalog();
        var skills = new SkillCatalog();
        string[] bossIds =
        [
            AtlasBosses.Shaper, AtlasBosses.Elder, AtlasBosses.Sirus,
            AtlasBosses.InfiniteHunger, AtlasBosses.BlackStar, AtlasBosses.EaterOfWorlds, AtlasBosses.SearingExarch,
            AtlasBosses.Maven, AtlasBosses.MavenBrain,
            AtlasBosses.NeglectBoss, AtlasBosses.NeglectBossUber,
            AtlasBosses.FearBoss, AtlasBosses.FearBossUber,
            AtlasBosses.DreadBoss, AtlasBosses.DreadBossUber,
            AtlasBosses.FragmentOfNeglect, AtlasBosses.FragmentOfFear, AtlasBosses.FragmentOfDread,
        ];
        var usedByFamily = new Dictionary<ushort, HashSet<ushort>>();
        foreach (string id in bossIds)
        {
            var variety = monsters.Find(id);
            Assert.NotNull(variety);
            Assert.True(AtlasBosses.IsBoss(variety), $"{id} should be recognized by AtlasBosses.IsBoss");
            var effects = AtlasBosses.EffectsFor(variety!);
            Assert.NotEmpty(effects);
            foreach (int effect in effects)
            {
                Assert.True(variety!.GrantedEffects!.Contains(effect) || AtlasBosses.TriggeredEffect(variety, effect),
                    $"{id} effect {effect} is neither granted nor a triggered kit effect");
                ushort skillId = AtlasBosses.Skill(variety, effect);
                Assert.True(skillId >= 0x4000, $"{id} effect {effect} produced player-range skill id 0x{skillId:x4}");
            }
            ushort familyBase = AtlasBosses.SkillBaseFor(variety!);
            if (!usedByFamily.ContainsKey(familyBase))
                usedByFamily[familyBase] = [.. effects.Select(e => AtlasBosses.Skill(variety!, e))];
        }
        // Every boss family gets its own non-overlapping skill id range.
        var allFamilyIds = usedByFamily.Values.SelectMany(s => s).ToList();
        Assert.Equal(allFamilyIds.Count, allFamilyIds.Distinct().Count());

        // Shaper Guardians, Elder Guardians, and Conquerors opt into BossKits with verified projectiles.
        string[] guardiansAndConquerors =
        [
            "Metadata/Monsters/AtlasBosses/ChimeraBoss", "Metadata/Monsters/AtlasBosses/HydraBoss",
            "Metadata/Monsters/AtlasBosses/MinotaurBoss", "Metadata/Monsters/AtlasBosses/PhoenixBoss",
            "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1", "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2",
            "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3", "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_",
            "Metadata/Monsters/AtlasExiles/AtlasExile1Apparition", "Metadata/Monsters/AtlasExiles/AtlasExile2Apparition",
            "Metadata/Monsters/AtlasExiles/AtlasExile3Apparition", "Metadata/Monsters/AtlasExiles/AtlasExile4Apparition",
        ];
        foreach (string id in guardiansAndConquerors)
        {
            var v = monsters.Find(id);
            Assert.NotNull(v);
            Assert.True(BossKits.IsAtlasGuardianOrConqueror(v));
            Assert.True(BossKits.IsKitBoss(skills, v), $"{id} should be a kit boss");
        }
        Assert.NotNull(Game.MavenNucleus.Shot(skills, 6039)); // HydraBarrage
        Assert.NotNull(Game.MavenNucleus.Shot(skills, 9344)); // AtlasExilesEyrieIceShardProjectile
        Assert.NotNull(Game.MavenNucleus.Shot(skills, 1822)); // AtlasBasiliskDualProjectile

        // Infinite Hunger's LifePhaseGate ([66, 33]) clamps a lethal first hit at 66%, then 33%, then allows 0%.
        var gate = new LifePhaseGate([66, 33]);
        Assert.Equal(660u, gate.Damage(1000, 1000, 999_999));
        Assert.True(gate.Begin(660, 1000));
        gate.Finish();
        Assert.Equal(330u, gate.Damage(660, 1000, 999_999));
        Assert.True(gate.Begin(330, 1000));
        gate.Finish();
        Assert.Equal(0u, gate.Damage(330, 1000, 999_999));

        // Eldritch boss phase/drown/portal arts avoid fullscreen FmtParent shaders.
        string[] elderArts =
        [
            InfiniteHungerFight.EscapePortalArt,
            InfiniteHungerFight.ShieldPhaseArt,
            InfiniteHungerFight.ShieldPhaseOffArt,
            EaterOfWorldsFight.DrownArt,
        ];
        Assert.All(elderArts, art =>
        {
            Assert.DoesNotContain("doom_fadeout.ao", art, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("doom_fadein.ao", art, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("doom_transition.ao", art, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("drown.ao", art, StringComparison.OrdinalIgnoreCase);
        });

        // The Drowning Orbs map ambush finds its InfluenceAmbushVariations row (17: 10 s, 20 units, one orb 9597) by the
        // table's Stat column and shares the Eater's orb chase constants.
        MapAmbushes.LoadGameData();
        var orbs = MapAmbushes.VariationOf(Stat.MapUberDrowningOrbAmbush);
        Assert.NotNull(orbs);
        Assert.Equal((17, 10d, 20, 20, 1), (orbs!.Row, orbs.IntervalSeconds, orbs.MinDistance, orbs.MaxDistance, orbs.Count));
        Assert.Equal([9597], orbs.Monsters);
        Assert.True(DrownOrbs.Touches((0, 0), (4, 4)) && !DrownOrbs.Touches((0, 0), (6, 6)));
        // Marked Ground is the second kind on the runner: stat 22555 finds row 20 (12 s, 10 units, one daemon 3017), and
        // that daemon carries the shared state "mark" the client draws the zone from.
        var marks = MapAmbushes.VariationOf(Stat.MapPlayerPeriodicallyAffectedByRandomMarks);
        Assert.NotNull(marks);
        Assert.Equal((20, 12d, 10, 10, 1), (marks!.Row, marks.IntervalSeconds, marks.MinDistance, marks.MaxDistance, marks.Count));
        Assert.Equal([3017], marks.Monsters);
        Assert.True(monsters.Find("Metadata/Monsters/Daemon/UberMapModMarkCurseDaemon_")!.StateMachine!.IndexOf("mark") >= 0);
        // Bloodstained Sawblades is the third kind: stat 19969 finds row 16 (12 s, 10 units, one daemon 9212) whose move_daemon
        // skill (MoveDaemon row 94) leads to blade variety 4885 with the geometry hit 11919 and the blood ground 5757.
        var saws = MapAmbushes.VariationOf(Stat.MapUberSawbladesAmbush);
        Assert.NotNull(saws);
        Assert.Equal((16, 12d, 10, 10, 1), (saws!.Row, saws.IntervalSeconds, saws.MinDistance, saws.MaxDistance, saws.Count));
        Assert.Equal([9212], saws.Monsters);
        int sawSkill = ClientTables.Table("GrantedEffects")[monsters.All[9212].GrantedEffects![0]].Int("SkillID");
        var sawMove = ClientTables.Table("MoveDaemon").First(r => r.Int("__col0") == sawSkill);
        Assert.Equal((96, 94, 3, 4885), (sawSkill, sawMove.Index, sawMove.Int("__col1"), sawMove.Int("MonsterVarietiesKeys")));
        Assert.Equal([11919, 5757], monsters.Find("Metadata/Monsters/MoveDaemon/MoveDaemonSawbladeBloodGroundUberMaps")!.GrantedEffects);
        // Final Gasp's ghost nova daemon (variety 6705) carries GrantedEffects 2797 and is a supported actor.
        Assert.True(monsters.Find("Metadata/Monsters/Daemon/GodmodeGhostNovaDaemon") is { Supported: true });
    }
}
