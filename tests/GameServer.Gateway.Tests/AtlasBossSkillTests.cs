using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
namespace GameServer.Gateway.Tests;

// The Atlas pinnacle bosses played one granted effect as a plain swing, because nothing took their kit: their varieties
// list it in GrantedEffectsKeys and the client can only play an action whose skill id its actor owns (AtlasBosses.cs).
public class AtlasBossSkillTests
{
    [Fact]
    public async Task Eater_Doom_Laser_tracks_contact_pulses_and_clears_stacks_at_the_end_of_the_phase()
    {
        var clock = new BossClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "eater-doom-laser", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;
        player.ProjectileRuntimeState = fixture.Session;
        var items = Game.ItemsOf(player);
        ushort lifeMod = Program.Items.Mods.ById("IncreasedLife1")!.Hash;
        items.Change(PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1).Single().Id, item => item with
        {
            Mods = [new(ModSection.Explicit, lifeMod, [1_000_000])],
        });
        Game.RecomputePoolsAndSpeed(player);
        player.PlayerLife = player.Pools.Life;
        var variety = new MonsterCatalog().Find(AtlasBosses.EaterOfWorlds);
        Assert.NotNull(variety);
        Assert.Contains(AtlasBosses.EaterDoomLaserEffect, variety.GrantedEffects!);
        var boss = new SpawnedMonster("Eater of Worlds", new(100, 100, 0), 35, 0, 1000)
        {
            ObjectId = 1900,
            Hostile = true,
            Variety = variety,
            Life = 500,
            LifePhases = new([50]),
        };
        player.Area.Monsters.Add(boss.ObjectId, boss);
        player.Area.Grid.Set(new(boss.ObjectId), (100, 100));
        var fight = new EaterOfWorldsFight(boss.ObjectId, boss, player);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            uint original = player.PlayerLife;
            double start = clock.At;
            double windup = AtlasBosses.Attack(player, variety, boss.Level, AtlasBosses.EaterDoomLaserEffect, null).Seconds;
            await Step(start, 180, 100);
            Assert.True(boss.LifePhases.Active);
            await Step(start + windup + .01, 180, 100);
            Assert.Equal(0, Stacks());
            Assert.Equal(original, player.PlayerLife);
            double hit = start + windup + .52;
            await Step(hit, 140, 100);
            Assert.Equal(1, Stacks());
            Assert.True(player.PlayerLife < original);
            uint one = player.PlayerLife;
            await Step(hit + .49, 100, 140);
            Assert.Equal(1, Stacks());
            Assert.Equal(one, player.PlayerLife);
            await Step(hit + .51, 100, 140);
            Assert.Equal(2, Stacks());
            Assert.True(player.PlayerLife < one);
            uint two = player.PlayerLife;
            await Step(hit + 1.02, 100, 180);
            Assert.Equal(2, Stacks());
            Assert.Equal(two, player.PlayerLife);
            await Step(start + 14.01, 100, 180);
            Assert.False(boss.LifePhases.Active);
            Assert.Equal(0, Stacks());
            Assert.False(player.Area.Buffs.HasRow(player.Id, AtlasBosses.EaterLaserRow));
        }
        finally { Game.AreaUpdateContext.Value = previous; }

        int Stacks() => AtlasBosses.EffectsOf(player).InescapableDoomStacks;

        async Task Step(double now, int x, int y)
        {
            clock.At = now;
            player.EvasionEntropy = 99;
            player.LastEvasionAt = now;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(now));
            player.Walk.Teleport(x, y, now);
            player.Area.Grid.Set(new(player.Id), (x, y));
            await fight.Step(player, now);
        }
    }

    sealed class BossClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.Delay(Timeout.Infinite, stopping);
    }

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
    }
}
