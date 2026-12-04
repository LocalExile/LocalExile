using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Modules.CosmeticsAndPets;
using GameServer.Modules.Game;

namespace GameServer.Gateway.Tests;

public sealed class RadiantFaithAndMtxTests
{
    sealed class Clock : IPlayerUpdateSchedule
    {
        internal double Time;
        public double Now(Player player) => Time;
        public Task Wait(int milliseconds, CancellationToken stopping)
        { stopping.ThrowIfCancellationRequested(); Time += milliseconds / 1000d; return Task.CompletedTask; }
    }

    [Fact]
    public async Task Radiant_faith_zombie_mtx_and_mirage_warrior_pacing()
    {
        await VerifyRadiantFaithBaseArmourEsAllyWalkingAndMinionCounting();
        await VerifyRaiseZombieMtxVarietyAndSlamSelection();
        await VerifyRagingSpiritArtAndSingleSpectreRefresh();
        await WarcryExertionTests.VerifyAutoexertionGeneralsCryMirageWarriors();
    }

    static async Task VerifyRadiantFaithBaseArmourEsAllyWalkingAndMinionCounting()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var clock = new Clock { Time = 1 };
        var outerContext = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        GameModule.RegisterRadiantFaithAndCosmeticEvents("Game");
        var guardian = f.Player;
        guardian.Instance.Presence.AddPlayer(guardian);
        guardian.Connection.Outbox = (_, _) => Task.CompletedTask;
        // Pick a flat mana reservation aura (Clarity level 20 = 279 flat mana reserved).
        ushort claritySkill = Assert.Single(f.Equip(("Clarity", 20), ("Raise Zombie", 20)),
            s => Game.SkillsFor(guardian).EffectId(Game.SupportedSkill(guardian, s).Effect) == "Clarity");
        var clarityGem = Game.SupportedSkill(guardian, claritySkill);
        var clarity = new AuraCatalog.Aura(claritySkill, clarityGem.Effect, "Clarity", "Clarity", 1,
            AuraCatalog.BuffRow("Clarity"), 279, 0, Level: clarityGem.Level, Quality: clarityGem.Quality,
            SkillStats: [.. clarityGem.Stats.Select(kv => (kv.Key, kv.Value))]);

        int increasedArmour = 0;
        int increasedEs = 0;
        using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, guardian))
            {
                values[Stat.GuardianReservedManaPctGivenToYouAndNearbyAlliesAsBaseMaximumEnergyShield] = 10;
                values[Stat.GuardianReservedManaGrantedToYouAndAlliesAsArmourPct] = 25;
                values[Stat.VirtualStrengthForRequirements] = 1000;
                values[Stat.VirtualDexterityForRequirements] = 1000;
                values[Stat.VirtualIntelligenceForRequirements] = 1000;
                if (increasedArmour != 0) values[Stat.PhysicalDamageReductionRatingPlusPct] = increasedArmour;
                if (increasedEs != 0) values[Stat.MaximumEnergyShieldPlusPct] = increasedEs;
            }
            return values;
        });

        var ally = new Player(new(2, "ally", 1000, 1000, 100, 100, null, []), 1, 2)
        {
            Character = { Name = "Ally" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
            Instance = guardian.Instance,
            PlayerLife = 5000,
            Connection = { PlayerSent = true, Outbox = (_, _) => Task.CompletedTask },
            Pools = new(100, 5000, 1000, 2, 0),
            LeagueModule = guardian.LeagueModule,
        };
        try
        {
            ally.Pools = Game.PoolsFor(ally, 100);
            int allyBaseArmour = ally.Pools.Armour;
            uint allyBaseEs = ally.Pools.EnergyShield;

            guardian.Pools = Game.PoolsFor(guardian, 100);
            int baseArmourBeforeAura = guardian.Pools.Armour;
            uint baseEsBeforeAura = guardian.Pools.EnergyShield;

            guardian.Auras[claritySkill] = clarity;
            Game.ClampReservedResources(guardian);
            int reserved = Game.ReservedMana(guardian);
            Assert.True(reserved > 0);
            int expectedBaseArmour = reserved * 25 / 100;
            int expectedBaseEs = reserved * 10 / 100;

            Assert.Equal(baseArmourBeforeAura + expectedBaseArmour, guardian.Pools.Armour);
            // Inherent Intelligence grants % increased ES, so flat base ES > 0 scales immediately (confirming it is base ES).
            Assert.InRange(guardian.Pools.EnergyShield, baseEsBeforeAura + (uint)expectedBaseEs,
                baseEsBeforeAura + (uint)expectedBaseEs * 120 / 100 + 1);

            // Flat base Armour and flat base ES scale with % increased Armour and % increased Maximum Energy Shield.
            increasedArmour = 100;
            increasedEs = 100;
            guardian.Pools = Game.PoolsFor(guardian, 100);
            Assert.True(guardian.Pools.Armour >= (baseArmourBeforeAura + expectedBaseArmour) * 2);
            Assert.True(guardian.Pools.EnergyShield >= (baseEsBeforeAura + (uint)expectedBaseEs) * 2);

            // Nearby party ally inside Guardian's instance receives Radiant Faith's base Armour and ES,
            // loses both after walking past 40 cells via the registered AreaTick handler, and regains both on returning.
            guardian.Instance.Presence.AddPlayer(ally);
            ally.Pools = Game.PoolsFor(ally, 100);
            int allyArmourInRange = ally.Pools.Armour;
            uint allyEsInRange = ally.Pools.EnergyShield;
            Assert.True(allyArmourInRange >= allyBaseArmour + expectedBaseArmour);
            Assert.True(allyEsInRange >= allyBaseEs + (uint)expectedBaseEs);

            var allyTick = new GameEvents.AreaTickRunner(ally);
            ally.Walk.Order(160, 100, clock.Time);
            clock.Time = 3.0;
            await allyTick.Run(0.05);
            Assert.Equal(allyBaseArmour, ally.Pools.Armour);
            Assert.Equal(allyBaseEs, ally.Pools.EnergyShield);

            ally.Walk.Order(100, 100, clock.Time);
            clock.Time = 5.0;
            await allyTick.Run(0.05);
            Assert.Equal(allyArmourInRange, ally.Pools.Armour);
            Assert.Equal(allyEsInRange, ally.Pools.EnergyShield);

            // Summoned Raise Zombie minion receives Radiant Faith base Armour and Energy Shield and stays counted as 1
            // across multiple 0.5s SummonsTick stat refreshes, returning to 0 on aura loss and on minion despawn/removal.
            guardian.PlayerMana = Math.Max(guardian.PlayerMana, 1000u);
            var corpseVariety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
            var at = guardian.Walk.Position(clock.Time);
            guardian.Area.Monsters[901] = new("corpse", new(at.X + 10, at.Y, 1), 100, 8, 1000)
                { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety, Level = 70 };
            uint zombieId = await f.Summon("RaiseZombie", 901);
            Assert.NotEqual(0u, zombieId);
            var zombie = guardian.Summons.Fighters[zombieId];
            Assert.Equal(expectedBaseArmour, zombie.Monster.Effects[Stat.BasePhysicalDamageReductionRating]);
            Assert.Equal(expectedBaseEs, zombie.Monster.Effects[Stat.BaseMaximumEnergyShield]);
            Assert.True(zombie.MaximumShield >= (uint)expectedBaseEs);
            Assert.Equal(1, Game.ActiveRadiantFaithMinionCount(guardian));

            for (int i = 0; i < 4; i++)
            {
                clock.Time += 0.6;
                await Game.SummonsTick(guardian, clock.Time);
            }
            Assert.Equal(1, Game.ActiveRadiantFaithMinionCount(guardian));
            Assert.Equal(expectedBaseArmour, zombie.Monster.Effects[Stat.BasePhysicalDamageReductionRating]);
            Assert.Equal(expectedBaseEs, zombie.Monster.Effects[Stat.BaseMaximumEnergyShield]);

            var guardianTick = new GameEvents.AreaTickRunner(guardian);
            guardian.Auras.Clear();
            increasedArmour = 0;
            increasedEs = 0;
            Game.ClampReservedResources(guardian);
            await guardianTick.Run(0.05);
            Assert.Equal(baseArmourBeforeAura, guardian.Pools.Armour);
            Assert.Equal(baseEsBeforeAura, guardian.Pools.EnergyShield);
            Assert.Equal(0, Game.ActiveRadiantFaithMinionCount(guardian));
            Assert.Equal(0, zombie.Monster.Effects[Stat.BasePhysicalDamageReductionRating]);
            Assert.Equal(0, zombie.Monster.Effects[Stat.BaseMaximumEnergyShield]);

            // Re-enable aura, confirm minion is recounted as 1, then despawn the minion and assert count returns to 0.
            guardian.Auras[claritySkill] = clarity;
            Game.ClampReservedResources(guardian);
            await guardianTick.Run(0.05);
            Assert.Equal(1, Game.ActiveRadiantFaithMinionCount(guardian));

            f.Equip(("Clarity", 20));
            clock.Time += 0.6;
            await Game.SummonsTick(guardian, clock.Time);
            Assert.Empty(guardian.Summons.Fighters);
            Assert.Equal(0, Game.ActiveRadiantFaithMinionCount(guardian));

            // A later pool hook observes the original flat grant, then raises maximum Mana. The completed
            // pools and the following ticks must use the larger reservation.
            int preliminaryArmour = 0;
            using var lateMana = GameEvents.PoolSources.Add("Game", (owner, values, _) =>
            {
                if (!ReferenceEquals(owner, guardian)) return;
                preliminaryArmour = values.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating);
                values[Stat.BaseMaximumMana] = 2000;
                values[Stat.MaximumManaPlusPct] = 100;
            });
            guardian.Auras.Clear();
            ushort wrathSkill = Assert.Single(f.Equip(("Wrath", 20)),
                s => Game.SkillsFor(guardian).EffectId(Game.SupportedSkill(guardian, s).Effect) == "Wrath");
            var wrathGem = Game.SupportedSkill(guardian, wrathSkill);
            guardian.Auras[wrathSkill] = new AuraCatalog.Aura(wrathSkill, wrathGem.Effect, "Wrath", "Wrath", 1,
                AuraCatalog.BuffRow("Wrath"), 0, 5000, Level: wrathGem.Level, Quality: wrathGem.Quality,
                SkillStats: [.. wrathGem.Stats.Select(kv => (kv.Key, kv.Value))]);
            guardian.Pools = Game.PoolsFor(guardian, 100);
            int pctReserved = Game.ReservedMana(guardian);
            Assert.True(pctReserved > 2000, $"Expected scaled percentage mana reservation, got {pctReserved}");
            Assert.InRange(preliminaryArmour, 1, guardian.Pools.Armour - 1);
            Assert.Equal(baseArmourBeforeAura + pctReserved * 25 / 100, guardian.Pools.Armour);
            guardian.AuraStatsDirty = false;
            int tickSends = 0;
            guardian.Connection.Outbox = (_, _) => { tickSends++; return Task.CompletedTask; };
            for (int i = 0; i < 5; i++)
                Game.RadiantFaithTick(guardian, clock.Time + i * 0.033);
            Assert.False(guardian.AuraStatsDirty);
            Assert.False(Game.RadiantFaithReservationChanged(guardian));
            Assert.Equal(0, tickSends);
        }
        finally
        {
            Game.RadiantFaithLeaving(ally);
            Game.RadiantFaithLeaving(guardian);
            guardian.Instance.Presence.RemovePlayer(ally.Id);
            guardian.Instance.Presence.RemovePlayer(guardian.Id);
            GameEventOwners.Release("Game", GameEventOwners.ModuleRank);
            Game.AreaUpdateContext.Value = outerContext;
        }
    }

    static async Task VerifyRaiseZombieMtxVarietyAndSlamSelection()
    {
        const uint mummyMtxHash = 1151211009u;
        const uint celestialMtxHash = 780811126u;
        var corpseVariety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
        var celestialRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(celestialMtxHash));

        // 1. Ordinary Raise Zombie keeps its exact melee-only (406) selection even with Celestial MTX equipped.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var player = f.Player;
            ushort ordinarySkill = Assert.Single(f.Equip(("Raise Zombie", 20)));
            var ordinaryGem = Assert.Single(Game.GemSkillEffects(player));
            var mummyRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(mummyMtxHash));
            CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), ordinaryGem.Gem, 0,
                new CharacterSaves.SavedCosmetic(mummyRecord.Id, 0, mummyMtxHash));

            // PlayerSkills carries Stat.SkillArtVariation = 1 for the Mummy MTX on the Raise Zombie skill record.
            var skillRecord = Assert.Single(Game.PlayerSkills(player), s => s.Id == ordinarySkill);
            Assert.Contains(skillRecord.Stats ?? [], st => st.Item1 == Stat.SkillArtVariation && st.Item2 == 1);

            player.Walk.Teleport(100, 100, 0);
            player.Area.Monsters[910] = new("corpse", new(110, 100, 1), 100, 8, 1000)
                { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety, Level = 70 };
            uint ordinaryZombieId = await f.Summon("RaiseZombie", 910);
            Assert.NotEqual(0u, ordinaryZombieId);
            var ordinaryZombie = player.Summons.Fighters[ordinaryZombieId];
            Assert.Equal("Metadata/Monsters/RaisedZombies/RaisedZombieMummy", ordinaryZombie.Monster.Variety?.Id);

            player.Character.DescendancyRow = 2;
            player.Character.DescendancyNodes = [52417]; // Black Mass grants Affliction.
            player.MarkStatsDirty(StatInput.Passives);
            var affliction = Game.GemSkillEffects(player).Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "Affliction");
            var previous = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(f.Lifetime, new Clock());
            try
            {
                Assert.True(await Game.CastGemSkill(player, affliction.Id, (100, 100), ordinaryZombie.Monster.Walk.Position(0)));
            }
            finally { Game.AreaUpdateContext.Value = previous; }
            Assert.True(player.Area.Buffs.HasRow(ordinaryZombieId, 2337));

            CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), ordinaryGem.Gem, 0,
                new CharacterSaves.SavedCosmetic(celestialRecord.Id, 0, celestialMtxHash));
            await Game.RefreshSummonCosmetics(player, ordinaryGem.Gem);
            ordinaryZombie = Assert.Single(player.Summons.Fighters.Values);
            Assert.Equal("Metadata/Monsters/RaisedZombies/RaisedZombieCelestial", ordinaryZombie.Monster.Variety?.Id);
            Assert.True(player.Area.Buffs.HasRow(ordinaryZombie.Id, 2337));
            Assert.False(player.Area.Buffs.HasRow(ordinaryZombieId, 2337));
            Assert.True(player.Area.Buffs.HasRow(player.Id, 2338));

            player.Area.Monsters[911] = new("target", new(103, 100, 0), 100, 3, 100000) { Hostile = true };
            ordinaryZombie.Monster.Walk.Teleport(100, 100, 0);
            Game.GolemStepLocked(player, ordinaryZombie, 1);
            Assert.Equal(406, ordinaryZombie.Pending?.Ability.Effect);
        }

        // 2. Raise Zombie of Slamming selects and executes its slam with slam modifiers both unskinned (5590) and
        //    with Celestial MTX (10858, sharing ActiveSkills row 798).
        using (var f = new TriggeredSummonTests.Fixture())
        {
            var player = f.Player;
            player.Walk.Teleport(100, 100, 0);
            int slamAreaPct = 0;
            int slamCooldownPct = 0;
            using var slamMods = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (ReferenceEquals(owner, player))
                {
                    if (slamAreaPct != 0) values[Stat.ZombieSlamAreaOfEffectPlusPct] = slamAreaPct;
                    if (slamCooldownPct != 0) values[Stat.ZombieSlamCooldownSpeedPlusPct] = slamCooldownPct;
                }
                return values;
            });

            f.Equip(("Raise Zombie of Slamming", 20));
            var slamGem = Assert.Single(Game.GemSkillEffects(player));
            player.Area.Monsters[912] = new("corpse", new(105, 100, 1), 100, 8, 1000)
                { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety, Level = 70 };
            uint unskinnedSlamId = await f.Summon("RaiseZombieAltX", 912);
            Assert.NotEqual(0u, unskinnedSlamId);
            var unskinned = player.Summons.Fighters[unskinnedSlamId];
            var baseUnskinnedSlam = Assert.Single(unskinned.Abilities, a => a.Effect == 5590);

            slamAreaPct = 300;
            slamCooldownPct = 100;
            unskinned.Own[Stat.ZombieSlamAreaOfEffectPlusPct] = slamAreaPct;
            unskinned.Own[Stat.ZombieSlamCooldownSpeedPlusPct] = slamCooldownPct;
            var modifiedUnskinnedAbilities = Game.GolemAbilities(player, unskinned.Monster.Variety!, unskinned.Monster.Level, unskinned, unskinned.Player);
            var modifiedUnskinnedSlam = Assert.Single(modifiedUnskinnedAbilities, a => a.Effect == 5590);
            Assert.True(modifiedUnskinnedSlam.Radius > baseUnskinnedSlam.Radius);
            Assert.True(modifiedUnskinnedSlam.Cooldown < baseUnskinnedSlam.Cooldown);

            player.Area.Monsters[913] = new("primary", new(103, 100, 0), 100, 3, 100000) { Hostile = true };
            player.Area.Monsters[914] = new("aoe", new(110, 100, 0), 100, 3, 100000) { Hostile = true };
            unskinned.Monster.Walk.Teleport(100, 100, 0);
            Game.GolemStepLocked(player, unskinned, 1);
            Assert.Equal(5590, unskinned.Pending?.Ability.Effect);
            Game.GolemAbilityContactLocked(player, unskinned, unskinned.Pending!, 1);
            Assert.True(player.Area.Monsters[913].Life < 100000);
            Assert.True(player.Area.Monsters[914].Life < 100000);

            // Equip Celestial zombie MTX on Raise Zombie of Slamming and refresh.
            player.Area.Monsters[913].Life = 100000;
            player.Area.Monsters[914].Life = 100000;
            slamAreaPct = 0;
            slamCooldownPct = 0;
            CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), slamGem.Gem, 0,
                new CharacterSaves.SavedCosmetic(celestialRecord.Id, 0, celestialMtxHash));
            await Game.RefreshSummonCosmetics(player, slamGem.Gem);
            var celestialSlammer = Assert.Single(player.Summons.Fighters.Values);
            Assert.Equal("Metadata/Monsters/RaisedZombies/RaisedZombieCelestial", celestialSlammer.Monster.Variety?.Id);
            var baseCelestialSlam = Assert.Single(celestialSlammer.Abilities, a => a.Effect == 10858);

            celestialSlammer.Own[Stat.ZombieSlamAreaOfEffectPlusPct] = 300;
            celestialSlammer.Own[Stat.ZombieSlamCooldownSpeedPlusPct] = 100;
            celestialSlammer.Abilities = Game.GolemAbilities(player, celestialSlammer.Monster.Variety!, celestialSlammer.Monster.Level,
                celestialSlammer, celestialSlammer.Player);
            var modifiedCelestialSlam = Assert.Single(celestialSlammer.Abilities, a => a.Effect == 10858);
            Assert.True(modifiedCelestialSlam.Radius > baseCelestialSlam.Radius);
            Assert.True(modifiedCelestialSlam.Cooldown < baseCelestialSlam.Cooldown);

            celestialSlammer.Monster.Walk.Teleport(100, 100, 0);
            Game.GolemStepLocked(player, celestialSlammer, 1);
            Assert.Equal(10858, celestialSlammer.Pending?.Ability.Effect);
            Game.GolemAbilityContactLocked(player, celestialSlammer, celestialSlammer.Pending!, 1);
            Assert.True(player.Area.Monsters[913].Life < 100000);
            Assert.True(player.Area.Monsters[914].Life < 100000);
        }

        // 3. Statue Skeleton MTX (RaisedSkeletonStatue, effect 10857 MonsterQuickDodgeRun) keeps aggressive dash and
        //    never treats 10857 as a regular melee attack.
        using (var f = new TriggeredSummonTests.Fixture())
        {
            const uint statueMtxHash = 3563328036u;
            var player = f.Player;
            player.Walk.Teleport(100, 100, 0);
            f.Equip(("Summon Skeletons", 20));
            var skelGem = Assert.Single(Game.GemSkillEffects(player));
            var statueRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(statueMtxHash));
            CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), skelGem.Gem, 0,
                new CharacterSaves.SavedCosmetic(statueRecord.Id, 0, statueMtxHash));

            uint skelId = await f.Summon("SummonSkeletons", 0);
            Assert.NotEqual(0u, skelId);
            var statue = player.Summons.Fighters[skelId];
            Assert.Equal("Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatue", statue.Monster.Variety?.Id);
            Assert.Contains(statue.Abilities, a => a.Effect == 10857);

            player.Area.Monsters[915] = new("close", new(103, 100, 0), 100, 3, 100000) { Hostile = true };
            statue.Monster.Walk.Teleport(100, 100, 0);
            Game.GolemStepLocked(player, statue, 1);
            Assert.Equal(406, statue.Pending?.Ability.Effect);

            statue.Pending = null;
            statue.Monster.BusyUntil = 0;
            statue.Own[Stat.MinionLargerAggroRadius] = 1;
            player.Area.Monsters[915].Walk.Teleport(125, 100, 2);
            Game.GolemStepLocked(player, statue, 2);
            Assert.Equal(10857, statue.Pending?.Ability.Effect);
        }
    }

    static async Task VerifyRagingSpiritArtAndSingleSpectreRefresh()
    {
        // 1. Raging Spirit client table resolution: variation 6 -> SummonedEye, variation 7 -> SummonedArcaneEye.
        var srsDef = Game.SummonData.Find("SummonRagingSpirit")!;
        Assert.NotNull(srsDef);
        Assert.Equal("Metadata/Monsters/SummonedSkull/SummonedEye", Game.CosmeticSummonVarietyPath(srsDef, 6));
        Assert.Equal("Metadata/Monsters/SummonedSkull/SummonedArcaneEye", Game.CosmeticSummonVarietyPath(srsDef, 7));

        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Connection.Outbox = (_, _) => Task.CompletedTask;
        player.Commands = new ChatCommands { Send = (_, _) => Task.CompletedTask, Reply = _ => Task.CompletedTask };
        GameModule.RegisterRadiantFaithAndCosmeticEvents("Game");

        try
        {
            // Equipping MicrotransactionSummonRagingEyeballs (SkillArtVariation = 7) spawns SummonedArcaneEye.
            f.Equip(("Summon Raging Spirit", 20), ("Raise Spectre", 20));
            var srsGem = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "SummonRagingSpirit");
            const uint ragingEyeballsMtxHash = 94739522u;
            var eyeballsRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(ragingEyeballsMtxHash));
            CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), srsGem.Gem, 0,
                new CharacterSaves.SavedCosmetic(eyeballsRecord.Id, 0, ragingEyeballsMtxHash));
            Assert.Equal(7, Game.SkillArtVariation(player, srsGem.Gem));

            uint srsId = await f.Summon("SummonRagingSpirit", 0);
            Assert.NotEqual(0u, srsId);
            Assert.Equal("Metadata/Monsters/SummonedSkull/SummonedArcaneEye",
                player.Summons.Fighters[srsId].Monster.Variety?.Id);

            // 2. Picking a skill cosmetic for Raise Spectre refreshes spectres ONCE per pick (and once per clear).
            var corpseVariety = Game.Monsters.Find("Metadata/Monsters/Zombies/Zombie")!;
            player.Area.Monsters[950] = new("corpse", new(100, 100, 0), 100, 3, 1000)
                { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety };
            ushort buffInstance = player.Area.Buffs.Next;
            uint spectreId = await f.Summon("RaiseSpectre", 950);
            Assert.NotEqual(0u, spectreId);

            var spectreSlot = Game.SkillSlots(player).Single(s => s.GemHash == Game.GemSkillEffects(player)
                .Single(g => Program.Skills.EffectId(g.Effect) == "RaiseSpectre").Gem);
            var stygianSpectre = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(230254224u));

            long beforeEquip = Interlocked.Read(ref Game.SpectreCosmeticRefreshCount);
            await CosmeticsFeature.PickSkillCosmetic(player, (spectreSlot.Key, stygianSpectre.Id));
            long afterEquip = Interlocked.Read(ref Game.SpectreCosmeticRefreshCount);
            Assert.Equal(1, afterEquip - beforeEquip);

            player.Area.Buffs.Publish();
            var applied = Assert.IsType<Buff>(player.Area.Buffs.Find(spectreId, buffInstance));
            ushort stygianVisual = Assert.IsType<ushort>(applied.Visual);
            Assert.Equal("stygian_spectres", GameServer.Core.ClientTables.Table("BuffVisuals").Row((int)stygianVisual)?.Text("Id"));

            long beforeClear = Interlocked.Read(ref Game.SpectreCosmeticRefreshCount);
            await CosmeticsFeature.PickSkillCosmetic(player, (spectreSlot.Key, 0));
            long afterClear = Interlocked.Read(ref Game.SpectreCosmeticRefreshCount);
            Assert.Equal(1, afterClear - beforeClear);

            player.Area.Buffs.Publish();
            var reverted = Assert.IsType<Buff>(player.Area.Buffs.Find(spectreId, buffInstance));
            Assert.Null(reverted.Visual);
        }
        finally
        {
            GameEventOwners.Release("Game", GameEventOwners.ModuleRank);
        }
    }
}
