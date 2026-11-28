using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MinionAuditFixesTests
{
    [Fact]
    public async Task Renewal_does_not_double_count_full_life_double_damage()
    {
        using var f = new TriggeredSummonTests.Fixture();
        f.Equip(("Summon Carrion Golem", 20));
        uint golemId = f.Player.Golems.All.Keys.FirstOrDefault();
        if (golemId == 0)
        {
            ushort source = Game.GemSkillEffects(f.Player).Single().Id;
            golemId = await Game.SummonGolem(f.Player, source, Game.GolemData.Find("SummonCarrionGolem")!, (100, 100));
        }
        var golem = f.Player.Golems.All[golemId];
        golem.Player = new Dictionary<uint, int>
        {
            [Stat.MinionChanceToDealDoubleDamageWhileOnFullLifePct] = 5,
        };
        golem.Monster.Mods = new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int>
        {
            [Stat.MinionChanceToDealDoubleDamagePct] = 7,
        }));

        Assert.Equal(7, Game.MinionDoubleDamageChanceLocked(f.Player, golem, minionFullLife: true, 10));
    }

    [Fact]
    public async Task Hit_summons_and_infernal_legion_apply_visual_buffs()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var ids = f.Equip(("Absolution", 20), ("Dominating Blow", 20), ("Summon Skeletons", 20), ("Infernal Legion Support", 20));
        var variety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
        var pos = f.Player.Walk.Position(0);

        const uint mobAbs = 701, mobDom = 702, mobBurn = 703;
        SpawnedMonster Mob(uint id, int x)
        {
            var m = new SpawnedMonster("mob", new(x, pos.Y, 1), 100, 8, 5000)
                { Hostile = true, Life = 5000, Variety = variety, Level = 70 };
            f.Player.Area.Monsters[id] = m;
            return m;
        }
        var mAbs = Mob(mobAbs, pos.X + 2);
        var mDom = Mob(mobDom, pos.X + 4);
        Mob(mobBurn, pos.X + 2);

        Game.HitSummonsOnHitLocked(f.Player, mAbs, Game.SupportedSkill(f.Player, ids[0]).Stats, ids[0], 10, new Random(1));
        Game.HitSummonsOnHitLocked(f.Player, mDom, Game.SupportedSkill(f.Player, ids[1]).Stats, ids[1], 10, new Random(1));
        Assert.True(f.Player.Area.Buffs.HasRow(mobAbs, 1868));
        Assert.True(f.Player.Area.Buffs.HasRow(mobDom, 107));

        uint skelId = await Game.SummonFighter(f.Player, ids[2], Game.SummonData.Find("SummonSkeletons")!, pos);
        Assert.NotEqual(0u, skelId);
        Game.InfernalLegionTickLocked(f.Player, 10.0);
        Game.InfernalLegionTickLocked(f.Player, 10.5);
        Assert.True(f.Player.Area.Buffs.HasRow(skelId, 1404));
        Assert.True(f.Player.Area.Buffs.HasRow(mobBurn, 1403));
    }

    [Fact]
    public void Desecration_ground_kind_and_vaal_skeleton_cosmetic_variants_resolve()
    {
        var kind = Game.GroundKindOf("Desecration");
        Assert.NotNull(kind);
        Assert.NotEmpty(kind!.Art);

        Assert.NotNull(Game.Monsters.Find("Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicMelee1Army________"));
        Assert.NotNull(Game.Monsters.Find("Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestialSpellcaster1Army_"));
    }

    [Fact]
    public async Task Guardian_time_of_need_bastion_of_hope_and_inspiring_bond_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var ids = f.Equip(("Heavy Strike", 20), ("Arc", 20), ("Summon Skeletons", 20));
        ushort strikeId = ids[0], arcId = ids[1], skelSkillId = ids[2];
        var strike = Game.GemSkillEffects(f.Player).Single(g => g.Id == strikeId);
        var arc = Game.GemSkillEffects(f.Player).Single(g => g.Id == arcId);

        // Time of Need curse + elemental ailment cleanse
        f.Player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, 20, 4, 10, _ => 0, new Random(1));
        f.Player.RuleAilments.Add((int)Game.AlternateKind.Scorch, 10, 4, 15);
        await Game.AddPlayerDebuff(f.Player, 69, 999, new Dictionary<uint, int>(), 5);
        Assert.True(Game.HasPlayerDebuff(f.Player, 69));

        Game.CleanseTimeOfNeedElementalAilmentsLocked(f.Player, 10.5);
        Assert.Equal(0, f.Player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, 10.5));
        Assert.Equal(0, f.Player.RuleAilments.Magnitude((int)Game.AlternateKind.Scorch, 10.5));
        await Game.CleanseTimeOfNeedCursesAsync(f.Player);
        Assert.False(Game.HasPlayerDebuff(f.Player, 69));

        // Bastion of Hope (+25 attack block if attacked recently, +25 spell block if cast spell recently)
        using var bastionSub = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, f.Player))
            {
                values[Stat.YouAndAlliesAdditionalBlockPctIfHaveAttackedRecently] = 25;
                values[Stat.YouAndAlliesAdditionalSpellBlockPctIfCastSpellRecently] = 25;
            }
            return values;
        });
        f.Player.Pools = Game.PoolsFor(f.Player, 70);
        int baseAttackBlock = f.Player.Pools.BlockChance;
        int baseSpellBlock = f.Player.Pools.SpellBlockChance;

        double now = Game.AreaTime(f.Player);
        Game.RecordAcceptedGemUseAt(f.Player, strike.Effect, (10, 10), now);
        Game.RecordAcceptedGemUseAt(f.Player, arc.Effect, (10, 10), now);
        f.Player.Pools = Game.PoolsFor(f.Player, 70);
        Assert.Equal(baseAttackBlock + 25, f.Player.Pools.BlockChance);
        Assert.Equal(baseSpellBlock + 25, f.Player.Pools.SpellBlockChance);

        // Inspiring Bond (+20% Link Skill buff effect if linked target recently)
        uint skelId = await Game.SummonFighter(f.Player, skelSkillId, Game.SummonData.Find("SummonSkeletons")!, f.Player.Walk.Position(now));
        var fighter = f.Player.Summons.Fighters[skelId];
        f.Player.RecentEvents.Record(StatConditions.LinkedTarget, now);
        var linkStats = new Dictionary<uint, int> { [Stat.LinkSkillBuffEffectPlusPctIfLinkedTargetRecently] = 20 };
        Assert.Equal(120, Game.LinkBuffPercent(f.Player, fighter, linkStats));
    }
}
