using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MinionAuditFixesTests
{
    static async Task Drain(Game.ProjectileSession session)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Enqueue(() => { done.TrySetResult(); return Task.CompletedTask; });
        await done.Task;
    }

    static InstanceMicrotransactions.Record FindSkillMtxForGem(ItemCatalog.BaseType gemType, int variation) =>
        Game.Mtx.Owned.First(r =>
        {
            var fx = Game.MtxEffects.Of(r.MtxTypeHash);
            return fx?.Skill is { } skill
                && (skill.Gems.Contains(gemType.Row) || skill.Classes.Contains(gemType.ClassRow))
                && fx.Stats.Any(s => s.Stat == Stat.SkillArtVariation && s.Value == variation);
        });

    [Fact]
    public async Task Minion_offerings_visuals_ascendancy_and_mtx_skins_work()
    {
        await Offerings_retrigger_while_active_clean_up_created_corpses_and_skip_triggers_without_corpses();
        await MinionUtilityTests.VerifyOfferingWithoutCorpse();
        await Renewal_does_not_double_count_full_life_double_damage();
        await Hit_summons_and_infernal_legion_apply_visual_buffs();
        Desecration_ground_kind_and_vaal_skeleton_cosmetic_variants_resolve();
        await Guardian_time_of_need_bastion_of_hope_and_inspiring_bond_work();
        Art_monster_variety_resolves_golem_herald_absolution_and_spider_skins();
        await Carrion_golem_and_herald_mtx_apply_on_spawn_and_refresh_live();
    }

    static async Task Offerings_retrigger_while_active_clean_up_created_corpses_and_skip_triggers_without_corpses()
    {
        var clock = new TestClock { At = 10 };
        using var f = new TriggeredSummonTests.Fixture(clock);
        var prev = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            var ids = f.Equip(("Arc", 20), ("Bone Offering", 20), ("Flesh Offering", 20), ("Desecrate", 20));
            ushort boneId = ids[1], fleshId = ids[2];
            var boneGem = Game.SupportedSkill(f.Player, boneId);
            var fleshGem = Game.SupportedSkill(f.Player, fleshId);
            var variety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
            var pos = f.Player.Walk.Position(clock.At);

            // No corpses: triggered Offering prepares no payload, spends no mana, and leaves cooldown untouched.
            Assert.False(Game.CanTriggerOfferingLocked(f.Player, boneGem, pos, 0, clock.At));
            Assert.Null(Game.PrepareTriggeredPayload(f.Player, f.Session, boneId, pos, () => true));

            uint AddCorpse(uint id, bool created)
            {
                f.Player.Area.Monsters[id] = new("corpse", new(pos.X + 2, pos.Y, 1), 100, 8, 1000)
                    { Hostile = true, Dead = true, Life = 0, Variety = variety, Level = 70, CreatedAsCorpse = created };
                if (created) f.Player.Summons.Corpses.Enqueue(id);
                return id;
            }
            uint c1 = AddCorpse(901, created: true);

            // 1st Offering while none active: consumes corpse, removes CreatedAsCorpse from Area.Monsters, emits RemoveObject.
            Assert.True(Game.StartOfferingLocked(f.Player, boneId, boneGem, "BoneOffering", pos, 0, clock.At, selfCast: true));
            Assert.False(f.Player.Area.Monsters.ContainsKey(c1));
            Assert.Contains(f.Player.Minions.OutputQueue, o => o.RemovesObject && o.WorldId == c1);
            Assert.Single(f.Player.Summons.Offerings, o => o.Effect == "BoneOffering");
            double firstUntil = f.Player.Summons.Offerings[0].Until;

            // Advance clock deterministically while Bone Offering is active, then re-trigger Bone Offering!
            clock.At += 0.1;
            uint c2 = AddCorpse(902, created: true);
            uint c3 = AddCorpse(903, created: true);
            var triggeredBone = Game.PrepareTriggeredPayload(f.Player, f.Session, boneId, pos, () => true);
            Assert.NotNull(triggeredBone);
            triggeredBone!();
            await Drain(f.Session);
            Assert.Single(f.Player.Summons.Offerings);
            Assert.Equal("BoneOffering", f.Player.Summons.Offerings[0].Effect);
            Assert.True(f.Player.Summons.Offerings[0].Until > firstUntil);
            Assert.False(f.Player.Area.Monsters.ContainsKey(c2));
            Assert.False(f.Player.Area.Monsters.ContainsKey(c3));

            // Casting/triggering Flesh Offering while Bone Offering is still active overwrites it cleanly (default cap = 1).
            uint c4 = AddCorpse(904, created: false);
            Assert.True(Game.StartOfferingLocked(f.Player, fleshId, fleshGem, "FleshOffering", pos, 0, clock.At, selfCast: true));
            Assert.Single(f.Player.Summons.Offerings);
            Assert.Equal("FleshOffering", f.Player.Summons.Offerings[0].Effect);
            Assert.False(f.Player.Area.Monsters.ContainsKey(c4));
        }
        finally { Game.AreaUpdateContext.Value = prev; }
    }

    static async Task Renewal_does_not_double_count_full_life_double_damage()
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

        // Normal minion with 0 devoured/spectre souls must not allocate on per-tick soul presentation checks.
        _ = Game.PresentMinionDevouredSoulsLocked(f.Player, golem, 10);
        int nonZero = 0;
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            if (Game.PresentMinionDevouredSoulsLocked(f.Player, golem, 10 + i * 0.01) != 0)
                nonZero++;
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, nonZero);
        Assert.Equal(0, allocAfter - allocBefore);
    }

    static async Task Hit_summons_and_infernal_legion_apply_visual_buffs()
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
        var mBurn = Mob(mobBurn, pos.X + 2);

        Game.HitSummonsOnHitLocked(f.Player, mAbs, Game.SupportedSkill(f.Player, ids[0]).Stats, ids[0], 10, new Random(1));
        Game.HitSummonsOnHitLocked(f.Player, mDom, Game.SupportedSkill(f.Player, ids[1]).Stats, ids[1], 10, new Random(1));
        Assert.True(f.Player.Area.Buffs.HasRow(mobAbs, 1868));
        Assert.True(f.Player.Area.Buffs.HasRow(mobDom, 107));

        uint skelId = await Game.SummonFighter(f.Player, ids[2], Game.SummonData.Find("SummonSkeletons")!, pos);
        Assert.NotEqual(0u, skelId);
        Game.InfernalLegionTickLocked(f.Player, 10.0);
        Game.InfernalLegionTickLocked(f.Player, 10.5);
        var selfBuff = f.Player.Area.Buffs.Get(skelId, 1404, f.Player.Id);
        var enemyBuff = f.Player.Area.Buffs.Get(mobBurn, 1403, f.Player.Id);
        Assert.NotNull(selfBuff);
        Assert.NotNull(enemyBuff);
        Assert.Null(selfBuff!.U68);
        Assert.Null(enemyBuff!.U68);
        // Moving the enemy outside the aura clears its burn buff cleanly.
        mBurn.Walk = f.Player.NewMonsterWalk(mobBurn, pos.X + 200, pos.Y, 100, 8, false);
        Game.InfernalLegionTickLocked(f.Player, 11.0);
        Assert.False(f.Player.Area.Buffs.HasRow(mobBurn, 1403));
    }

    static void Desecration_ground_kind_and_vaal_skeleton_cosmetic_variants_resolve()
    {
        var kind = Game.GroundKindOf("Desecration");
        Assert.NotNull(kind);
        Assert.NotEmpty(kind!.Art);

        Assert.NotNull(Game.Monsters.Find("Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicMelee1Army________"));
        Assert.NotNull(Game.Monsters.Find("Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestialSpellcaster1Army_"));
    }

    static async Task Guardian_time_of_need_bastion_of_hope_and_inspiring_bond_work()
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
        Assert.True(Game.EnsureConditionalItemPools(f.Player));
        Assert.Equal(baseAttackBlock + 25, f.Player.Pools.BlockChance);
        Assert.Equal(baseSpellBlock + 25, f.Player.Pools.SpellBlockChance);

        // Inspiring Bond (+20% Link Skill buff effect if linked target recently)
        uint skelId = await Game.SummonFighter(f.Player, skelSkillId, Game.SummonData.Find("SummonSkeletons")!, f.Player.Walk.Position(now));
        var fighter = f.Player.Summons.Fighters[skelId];
        f.Player.RecentEvents.Record(StatConditions.LinkedTarget, now);
        var linkStats = new Dictionary<uint, int> { [Stat.LinkSkillBuffEffectPlusPctIfLinkedTargetRecently] = 20 };
        var link = new LinkSkills.Link(skelId, 0, "SoulLink") { HalfAt = now + 5 };
        Assert.Equal(120, Game.LinkBuffPercent(f.Player, fighter, link, linkStats, now));
    }

    static void Art_monster_variety_resolves_golem_herald_absolution_and_spider_skins()
    {
        foreach (var (artId, variations) in new (string, int[])[]
        {
            ("flame_golem", [-4, -3, -2, -1, 1]),
            ("ice_golem", [-4, -3, -2, -1, 1]),
            ("lightning_golem", [-4, -3, -2, -1, 1]),
            ("stone_golem", [-4, -3, -2, -1]),
            ("chaos_golem", [-4, -3, -2, -1]),
            ("bone_golem", [1, 2, 3]),
            ("agony_crawler", [10, 11, 15, 20]),
            ("purity_champion", [10, 11, 15, 21]),
            ("absolution_blast", [2]),
            ("vaal_absolution_blast", [2]),
            ("triggered_summon_spider", [1]),
        })
        {
            foreach (int v in variations)
            {
                string? path = Game.Art.MonsterVariety(artId, v);
                Assert.False(string.IsNullOrEmpty(path), $"{artId}@{v}");
                Assert.True(Game.Monsters.Find(path!)?.Supported == true, $"{artId}@{v} -> {path}");
            }
        }
    }

    static async Task Carrion_golem_and_herald_mtx_apply_on_spawn_and_refresh_live()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        f.Equip(("Summon Carrion Golem", 20), ("Herald of Agony", 20), ("Herald of Purity", 20));
        var gems = Game.GemSkillEffects(player).ToDictionary(g => Program.Skills.EffectId(g.Effect)!, g => g);

        var carrionGemEntry = gems["SummonCarrionGolem"];
        var carrionBase = Program.Items.FindGem("Summon Carrion Golem")!.Value.Type;
        var stygian = FindSkillMtxForGem(carrionBase, 1);
        var celestial = FindSkillMtxForGem(carrionBase, 3);

        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), carrionGemEntry.Gem, 0,
            new CharacterSaves.SavedCosmetic(stygian.Id, 0, stygian.MtxTypeHash));
        uint golemId = await Game.SummonGolem(player, carrionGemEntry.Id,
            Game.GolemData.Find("SummonCarrionGolem")!, (100, 100));
        Assert.NotEqual(0u, golemId);
        Assert.Equal("Metadata/Monsters/StygianBoneGolem/StygianBoneGolem",
            player.Golems.All[golemId].Monster.Variety?.Id);

        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), carrionGemEntry.Gem, 0,
            new CharacterSaves.SavedCosmetic(celestial.Id, 0, celestial.MtxTypeHash));
        await Game.RefreshSummonCosmetics(player, carrionGemEntry.Gem);
        var swapped = Assert.Single(player.Golems.All.Values);
        Assert.Equal("Metadata/Monsters/CelestialCarrionGolem/CelestialBoneGolem", swapped.Monster.Variety?.Id);

        var agonyGem = gems["HeraldOfAgony"];
        var agonyBase = Program.Items.FindGem("Herald of Agony")!.Value.Type;
        var agonyMtx = FindSkillMtxForGem(agonyBase, 10);
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), agonyGem.Gem, 0,
            new CharacterSaves.SavedCosmetic(agonyMtx.Id, 0, agonyMtx.MtxTypeHash));
        Assert.Equal(Game.Art.MonsterVariety("agony_crawler", 10),
            Game.ResolveReservationMinionCosmeticVariety(player, agonyGem.Id, "Agony"));

        var purityGem = gems["HeraldOfPurity"];
        var purityBase = Program.Items.FindGem("Herald of Purity")!.Value.Type;
        var purityMtx = FindSkillMtxForGem(purityBase, 21);
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), purityGem.Gem, 0,
            new CharacterSaves.SavedCosmetic(purityMtx.Id, 0, purityMtx.MtxTypeHash));
        Assert.Equal(Game.Art.MonsterVariety("purity_champion", 21),
            Game.ResolveReservationMinionCosmeticVariety(player, purityGem.Id, "Purity"));
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 10;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
