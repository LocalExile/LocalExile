using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class RadiantFaithAndMtxTests
{
    [Fact]
    public async Task Radiant_faith_zombie_mtx_and_mirage_warrior_pacing()
    {
        await VerifyRadiantFaithBaseArmourEsAndAllySharing();
        await VerifyRaiseZombieMtxVarietyAndRefresh();
        await WarcryExertionTests.VerifyAutoexertionGeneralsCryMirageWarriors();
    }

    static async Task VerifyRadiantFaithBaseArmourEsAndAllySharing()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var hook = GameEvents.PoolSources.Add("Game", Game.RadiantFaithPoolSources);
        var guardian = f.Player;
        guardian.Instance.Presence.AddPlayer(guardian);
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

        // Nearby party ally inside Guardian's instance receives Radiant Faith's base Armour and ES.
        var ally = new Player(new(2, "ally", 1000, 1000, 100, 100, null, []), 1, 2)
        {
            Character = { Name = "Ally" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
            Instance = guardian.Instance,
            PlayerLife = 5000,
            Connection = { PlayerSent = true },
            Pools = new(100, 5000, 1000, 2, 0),
        };
        guardian.Instance.Presence.AddPlayer(ally);
        try
        {
            ally.Pools = Game.PoolsFor(ally, 100);
            Assert.True(ally.Pools.Armour >= expectedBaseArmour);
            Assert.True(ally.Pools.EnergyShield >= (uint)expectedBaseEs);

            // Summoned Raise Zombie minion also receives Radiant Faith base Armour and Energy Shield.
            guardian.PlayerMana = Math.Max(guardian.PlayerMana, 1000u);
            var corpseVariety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
            var at = guardian.Walk.Position(0);
            guardian.Area.Monsters[901] = new("corpse", new(at.X + 10, at.Y, 1), 100, 8, 1000)
                { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety, Level = 70 };
            uint zombieId = await f.Summon("RaiseZombie", 901);
            Assert.NotEqual(0u, zombieId);
            var zombie = guardian.Summons.Fighters[zombieId];
            Assert.Equal(expectedBaseArmour, zombie.Monster.Effects[Stat.BasePhysicalDamageReductionRating]);
            Assert.Equal(expectedBaseEs, zombie.Monster.Effects[Stat.BaseMaximumEnergyShield]);
            Assert.True(zombie.MaximumShield >= (uint)expectedBaseEs);
        }
        finally
        {
            guardian.Instance.Presence.RemovePlayer(ally.Id);
            guardian.Instance.Presence.RemovePlayer(guardian.Id);
        }

        // Turning off the reservation clears the Guardian's Radiant Faith bonus cleanly.
        guardian.Auras.Clear();
        increasedArmour = 0;
        increasedEs = 0;
        Game.ClampReservedResources(guardian);
        Assert.Equal(baseArmourBeforeAura, guardian.Pools.Armour);
        Assert.Equal(baseEsBeforeAura, guardian.Pools.EnergyShield);
    }

    static async Task VerifyRaiseZombieMtxVarietyAndRefresh()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        ushort skill = Assert.Single(f.Equip(("Raise Zombie", 20)));
        var gem = Assert.Single(Game.GemSkillEffects(player));
        Assert.Equal(1151211009u, Game.Mtx.ByHash(1151211009u)?.MtxTypeHash ?? 1151211009u);

        const uint mummyMtxHash = 1151211009u;
        const uint celestialMtxHash = 780811126u;
        var mummyRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(mummyMtxHash));
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), gem.Gem, 0,
            new CharacterSaves.SavedCosmetic(mummyRecord.Id, 0, mummyMtxHash));

        // PlayerSkills carries Stat.SkillArtVariation = 1 for the Mummy MTX on the Raise Zombie skill record.
        var skillRecord = Assert.Single(Game.PlayerSkills(player), s => s.Id == skill);
        Assert.Contains(skillRecord.Stats ?? [], st => st.Item1 == Stat.SkillArtVariation && st.Item2 == 1);

        var corpseVariety = new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie")!;
        var at = player.Walk.Position(0);
        player.Area.Monsters[910] = new("corpse", new(at.X + 10, at.Y, 1), 100, 8, 1000)
            { Hostile = true, Dead = true, Life = 0, Variety = corpseVariety, Level = 70 };

        uint zombieId = await f.Summon("RaiseZombie", 910);
        Assert.NotEqual(0u, zombieId);
        Assert.Equal("Metadata/Monsters/RaisedZombies/RaisedZombieMummy",
            player.Summons.Fighters[zombieId].Monster.Variety?.Id);

        // Switching to Celestial Raise Zombie MTX refreshes living persistent zombies in place.
        var celestialRecord = Assert.IsType<InstanceMicrotransactions.Record>(Game.Mtx.ByHash(celestialMtxHash));
        CharacterSaves.SetSkillCosmetic(Program.CharacterName(player), gem.Gem, 0,
            new CharacterSaves.SavedCosmetic(celestialRecord.Id, 0, celestialMtxHash));
        await Game.RefreshSummonCosmetics(player, gem.Gem);
        var refreshed = Assert.Single(player.Summons.Fighters.Values);
        Assert.Equal("Metadata/Monsters/RaisedZombies/RaisedZombieCelestial", refreshed.Monster.Variety?.Id);
    }
}
