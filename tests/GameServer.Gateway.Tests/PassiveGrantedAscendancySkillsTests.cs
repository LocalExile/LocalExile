using GameServer.Core;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

internal sealed class PassiveGrantedAscendancySkillsTests
{
    const ushort BastionOfElementsNode = 4917;
    const ushort RadiantCrusadeNode = 4494;
    const ushort PerfectCrimeNode = 28535;
    const ushort MothersTeachingsNode = 4849;
    const ushort LessonOfTheSeasonsNode = 11597;
    const ushort AvatarOfTheWildsNode = 55509;
    const ushort TawhoaNode = 5029;
    const ushort BeaconOfRuinNode = 64588;       // Elementalist notable
    const ushort ShaperOfFlamesNode = 53123;     // Elementalist notable

    static void SetAscendancyNodes(Player player, params ushort[] nodes) =>
        player.Character.MainAscendancy = new(player.Character.MainAscendancy.Selection, nodes, []);

    internal void Primal_Aegis_Sentinel_of_Radiance_and_Triggerbots_follow_client_db_rules()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 1000;

        // 1. Elementalist Primal Aegis (Bastion of Elements): 75 x allocated notables, elemental hit absorb, 5s recharge.
        SetAscendancyNodes(player, BastionOfElementsNode, BeaconOfRuinNode, ShaperOfFlamesNode);
        Assert.Equal(3, Game.AllocatedNotableCount(player));
        var aegis = Game.PrimalAegisStatus(player, now: 10);
        Assert.True(aegis.Active);
        Assert.Equal(225, aegis.Maximum);
        Assert.Equal(225, aegis.Current);

        // Partial absorb leaves remaining shield and starts 5s timer.
        Assert.Equal(0, Game.PrimalAegisDamage(player, 100, now: 10));
        Assert.Equal(125, aegis.Current);
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.PrimalAegisBuffRow));

        // Overflow depletes shield and returns unabsorbed elemental damage.
        Assert.Equal(75, Game.PrimalAegisDamage(player, 200, now: 12));
        Assert.True(aegis.Depleted);
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.PrimalAegisDepletedBuffRow));

        // The hit that depleted the Aegis started its 5s timer (12 + 5 = 17).
        // An elemental hit while it is depleted does not delay that restoration.
        Assert.Equal(50, Game.PrimalAegisDamage(player, 50, now: 14));
        Assert.False(aegis.Advance(16.5));
        Assert.True(aegis.Depleted);
        Assert.Equal(17, aegis.RestoresAt);
        Assert.True(aegis.Advance(17));
        Assert.Equal(225, aegis.Current);
        Assert.True(aegis.Active);

        // 2. Guardian Sentinel of Radiance (Radiant Crusade): burning aura (40 cells, 1200%/min = 20%/s) + 20% hit diversion.
        SetAscendancyNodes(player, BastionOfElementsNode, BeaconOfRuinNode, ShaperOfFlamesNode, RadiantCrusadeNode);
        var sentinelVariety = Game.Monsters.Find(Game.SentinelOfRadianceVariety)!;
        var sentinelMonster = new SpawnedMonster("Sentinel of Radiance", new(100, 100, 0), 0, 0, 1000)
        {
            Variety = sentinelVariety,
            Hostile = false,
            Life = 1000,
            MaxLife = 1000,
            ObjectId = 9001,
        };
        player.Area.Monsters[9001] = sentinelMonster;
        int sentinelEffect = Program.Skills.EffectRow(Game.SentinelOfRadianceEffect);
        var sentinelOwn = Program.Skills.EffectStats(sentinelEffect, 20).ToDictionary(s => s.Item1, s => s.Item2);
        var sentinelFighter = new GolemState.Golem(9001, sentinelMonster,
            new GolemCatalog.Definition(sentinelEffect, Game.SentinelOfRadianceEffect, Game.SentinelOfRadianceFamily,
                Game.SentinelOfRadianceVariety, 0, [], false, false, IsGolem: false), 1)
        {
            Own = sentinelOwn,
            Player = [],
            Limit = 1,
            SummonedAt = 0,
            LastStep = 0,
        };
        player.Summons.Fighters[9001] = sentinelFighter;
        player.Summons.Until[9001] = double.PositiveInfinity;

        var (burnRadius, burnDps) = Game.SentinelBurningAuraProfile(sentinelFighter);
        Assert.Equal(40, burnRadius, 6);
        Assert.Equal(200, burnDps, 6); // 1200%/min = 20%/s of 1000 max life

        // Burning aura damages a hostile enemy inside 40 cells and applies radiant_sentinel_burning_aura (2255).
        var hostile = new SpawnedMonster("enemy", new(110, 100, 0), 0, 0, 1000)
        {
            Variety = Game.Monsters.Find("Metadata/Monsters/LeagueHeist/Military/MilitaryMelee1"),
            Hostile = true,
            Life = 1000,
            MaxLife = 1000,
            ObjectId = 9002,
        };
        player.Area.Monsters[9002] = hostile;
        Game.TickSentinelBurningAuraLocked(player, now: 20.0);
        Game.TickSentinelBurningAuraLocked(player, now: 21.0);
        Assert.True(hostile.Life < 1000u);
        Assert.True(player.Area.Buffs.HasRow(9002, Game.RadiantSentinelBurningAuraBuffRow));

        // 20% hit damage diversion to Sentinel's Life, plus end-to-end DamagePlayerHitFrom integration
        // (Primal Aegis absorbs elemental damage before Sentinel diversion and Life).
        var guardianStats = new Dictionary<uint, int>
        {
            [Stat.DamageRemovedFromRadiantSentinelBeforeLifeOrEsPct] = 20,
        };
        int diverted = Game.RadiantSentinelTakeOwnerHitLocked(player, 500, now: 21.0, guardianStats);
        Assert.Equal(100, diverted);
        Assert.Equal(900u, sentinelMonster.Life);
        // With Primal Aegis refreshed (300 max across 4 ascendancy notables), a 100 phys + 200 ele hit:
        // Primal Aegis absorbs all 200 ele, leaving 100 phys -> Sentinel diverts 20, player takes 80 life damage.
        var refreshedAegis = Game.PrimalAegisStatus(player, now: 30.0);
        Assert.Equal(300, refreshedAegis.Maximum);
        int lifeDamage = Game.DamagePlayerHitTyped(player, physical: 100, other: 200, chaos: 0,
            at: 30.0, playerStats: guardianStats, types: DamagePacket.Of(DamageType.Physical, 100, 100));
        Assert.Equal(80, lifeDamage);
        Assert.Equal(880u, sentinelMonster.Life);
        Assert.Equal(100, refreshedAegis.Current);

        // 3. Saboteur Triggerbots (Perfect Crime): -30% triggered spell damage in 3.29 client.db.
        SetAscendancyNodes(player, PerfectCrimeNode);
        var noBotStats = new Dictionary<uint, int> { [Stat.TriggerbotsDamagePlusPctFinalWithTriggeredSpells] = -30 };
        Assert.Equal(1.0, Game.TriggerbotsDamageFactor(noBotStats.GetValueOrDefault), 6);
        var activeBotStats = new Dictionary<uint, int>
        {
            [Stat.TriggeredSkillsTriggerFromTriggerbots] = 1,
            [Stat.TriggerbotsDamagePlusPctFinalWithTriggeredSpells] = -30,
        };
        Assert.Equal(0.7, Game.TriggerbotsDamageFactor(activeBotStats.GetValueOrDefault), 6);
    }

    internal void Warden_Barkskin_Unbound_Avatar_and_Tawhoas_Chosen_follow_client_db_rules()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 1000;

        // 1. Warden Barkskin (Mother's Teachings) + Lesson of the Seasons.
        SetAscendancyNodes(player, MothersTeachingsNode, LessonOfTheSeasonsNode);
        Assert.True(Game.ToggleBarkskinLocked(player, skillId: 10, now: 10.0));
        var bark = Game.BarkskinStatus(player);
        Assert.True(bark.Active);
        Assert.Equal(0, bark.Stacks);
        Assert.Equal(10, bark.MaxStacks);

        // At 0 Bark (10 missing): +40% more evade (L20 = 4%/missing), +30% spell suppression prevented (Lesson of the Seasons).
        var statsAt0 = Game.WithPassiveGrantedSkillStats(player, new Dictionary<uint, int>
        {
            [Stat.SpellDamagePctSuppressedPerBarkBelowMax] = 3,
        });
        Assert.Equal(0, statsAt0.GetValueOrDefault(Stat.PhysicalAttackDamageTakenPlus));
        Assert.Equal(40, statsAt0.GetValueOrDefault(Stat.ChanceToEvadeAttacksPlusPctFinal));
        Assert.Equal(30, statsAt0.GetValueOrDefault(Stat.BaseSpellDamagePctSuppressed));

        // Advance 4 seconds -> builds 4 Bark stacks (-240 phys attack taken, +24% more evade, +18% spell supp).
        bark.Stacks = 4;
        var statsAt4 = Game.WithPassiveGrantedSkillStats(player, new Dictionary<uint, int>
        {
            [Stat.SpellDamagePctSuppressedPerBarkBelowMax] = 3,
        });
        Assert.Equal(-240, statsAt4.GetValueOrDefault(Stat.PhysicalAttackDamageTakenPlus));
        Assert.Equal(24, statsAt4.GetValueOrDefault(Stat.ChanceToEvadeAttacksPlusPctFinal));
        Assert.Equal(18, statsAt4.GetValueOrDefault(Stat.BaseSpellDamagePctSuppressed));

        // Enemy attack removes 1 Bark; enemy spell removes 1 Bark with Lesson of the Seasons.
        var lessonStats = new Dictionary<uint, int> { [Stat.LoseXBarkOnEnemySpellHit] = 1 };
        Game.BarkskinOnEnemyHitLocked(player, attackHit: true, spellHit: false, now: 15.0, lessonStats);
        Assert.Equal(3, bark.Stacks);
        Game.BarkskinOnEnemyHitLocked(player, attackHit: false, spellHit: true, now: 15.5, lessonStats);
        Assert.Equal(2, bark.Stacks);

        // 2. Warden Unbound Avatar (AilmentBearer / Avatar of the Wilds).
        SetAscendancyNodes(player, MothersTeachingsNode, LessonOfTheSeasonsNode, AvatarOfTheWildsNode);
        int ailmentBearerEffect = Program.Skills.EffectRow(Game.AilmentBearerEffect);
        Assert.NotNull(Game.AilmentBearerRefused(player, ailmentBearerEffect));

        // Per-ailment 0.2s CD: same ailment rejected within 0.2s, distinct ailments succeed at same timestamp.
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.0));
        Assert.False(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Shock, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Ignite, now: 20.1));
        Assert.True(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Freeze, now: 20.2));
        var unbound = Game.UnboundAvatarStatus(player);
        Assert.Equal(4, unbound.Charges);

        // Reach 100 Unbound Fury and activate Unbound (fixed 10s duration, +100% more elemental damage, always freeze/shock/ignite).
        unbound.Charges = 100;
        Assert.Null(Game.AilmentBearerRefused(player, ailmentBearerEffect));
        ushort avatarSkill = Game.GemSkillEffects(player).Single(s => s.Effect == ailmentBearerEffect).Id;
        var avatarPlan = Game.CooldownForSkill(player, avatarSkill)!.Value;
        int avatarKey = Game.CooldownKey(player, ailmentBearerEffect, avatarSkill);
        var avatarCooldown = Game.CooldownStateLocked(player, avatarKey, avatarPlan, now: 30.0);
        Assert.True(avatarCooldown.TryUse(now: 30.0, avatarPlan));
        Assert.True(Game.ActivateUnboundAvatarLocked(player, avatarSkill, now: 30.0));
        Assert.True(unbound.UnboundActive);
        Assert.Equal(0, unbound.Charges);
        Assert.Equal(40.0, unbound.UnboundUntil, 6);
        Assert.True(player.Area.Buffs.HasRow(player.Id, Game.UnboundBuffRow));
        avatarCooldown.Refresh(now: 39.0, avatarPlan.RecoveryRate);
        Assert.True(avatarCooldown.Held);
        Assert.False(avatarCooldown.Ready);
        Assert.Equal(500d, avatarCooldown.RemainingBaseMilliseconds);
        // Cannot gain Unbound Fury while Unbound.
        Assert.False(Game.RecordUnboundFuryLocked(player, Game.UnboundFuryAilment.Shock, now: 35.0));

        var unboundSources = Game.WithPassiveGrantedSkillStats(player, new Dictionary<uint, int>
        {
            [Stat.AilmentBearerAlwaysFreezeShockIgnite] = 1,
            [Stat.AilmentBearerElementalDamagePlusPctFinal] = 100,
        });
        Assert.Equal(1, unboundSources.GetValueOrDefault(Stat.AilmentBearerActive));
        Assert.Equal(1, unboundSources.GetValueOrDefault(Stat.AlwaysFreeze));
        Assert.Equal(1, unboundSources.GetValueOrDefault(Stat.AlwaysShock));
        Assert.Equal(1, unboundSources.GetValueOrDefault(Stat.AlwaysIgnite));

        // Outgoing damage: 100% more Elemental Damage (2.0x Fire/Cold/Lightning), Physical/Chaos unchanged.
        var hit = DamagePacket.Empty
            .Add(DamageType.Physical, new(100, 100))
            .Add(DamageType.Fire, new(100, 100))
            .Add(DamageType.Cold, new(50, 50));
        var dummy = new SpawnedMonster("dummy", new(100, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
        var scaled = Game.UnboundAvatarOutgoingDamage(player, unboundSources, dummy, hit);
        Assert.Equal(100, scaled[DamageType.Physical].Min, 6);
        Assert.Equal(200, scaled[DamageType.Fire].Min, 6);
        Assert.Equal(100, scaled[DamageType.Cold].Min, 6);

        // 3. Chieftain Tawhoa's Chosen (SummonMirageChieftain): Slam/Strike filter, 1.0x scaling, 1.0s cooldown.
        SetAscendancyNodes(player, TawhoaNode);
        int groundSlam = Program.Skills.EffectRow("GroundSlam");
        int heavyStrike = Program.Skills.EffectRow("HeavyStrike");
        int fireball = Program.Skills.EffectRow("Fireball");
        int vaalGroundSlam = Program.Skills.EffectRow("VaalGroundSlam");
        Assert.True(Game.IsTawhoaEligibleSkill(player, groundSlam));
        Assert.True(Game.IsTawhoaEligibleSkill(player, heavyStrike));
        Assert.False(Game.IsTawhoaEligibleSkill(player, fireball));
        Assert.False(Game.IsTawhoaEligibleSkill(player, vaalGroundSlam));
        Assert.Equal(1.0, Game.TawhoaDamageFactor(new Dictionary<uint, int>(), new Dictionary<uint, int>()), 6);
        Assert.Equal(1.5, Game.TawhoaDamageFactor(
            new Dictionary<uint, int> { [Stat.SkillUsedByMirageChieftainDamagePlusPctFinal] = 50 },
            new Dictionary<uint, int>()), 6);
    }
}
