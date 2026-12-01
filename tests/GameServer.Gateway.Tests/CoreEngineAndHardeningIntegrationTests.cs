using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public sealed class CoreEngineAndHardeningIntegrationTests
{
    [Fact]
    public async Task Core_engine_effect_rules_and_framework_hardening_work_together()
    {
        // (a) 14 Harvest alt-quality weapon/armour stats (strictly local per hand, no spell leak).
        VerifyHarvestAltQualityStats();

        // (b) fx_rules Steps 2-4, per-actor active sets, and Disciple of Kitava RemoveObject.
        VerifyEffectRulesAndKitavaCorpseConsume();

        // (c) Expanded StatConditions (ring slot, socket color, arcane surge, tincture, unencumbered, thresholds).
        VerifyExpandedStatConditions();

        // (d) SkillCastContext AoE sweep parity and balanced PlayerStatScope.
        await VerifySkillCastContextSweepParity();

        // (e) Framework hardening: Saves.FlushDirty, ServerLevels LRU, AreaBuffs/AreaStats removal,
        //     co-op pause guard, and late-joiner object snapshot replay.
        VerifyFrameworkHardening();
    }

    static void VerifyHarvestAltQualityStats()
    {
        var mods = Program.Items.Mods;
        ItemCatalog.BaseType plate = Program.Items.Find("Plate Vest")!;
        ItemCatalog.BaseType sword = Program.Items.Find("Rusted Sword")!;
        var rng = new Random(42);

        ModCatalog.Mod FindStatMod(uint statKey) =>
            Assert.Single(mods.All.Where(m => m.Stats.Any(s => s.Id == statKey)).Take(1));

        ItemMod RollFixed(uint statKey, int value)
        {
            var mod = FindStatMod(statKey);
            var rolled = mod.Roll(ModSection.Enchant, rng);
            var values = rolled.Values.ToArray();
            for (int i = 0; i < mod.Stats.Count && i < values.Length; i++)
                if (mod.Stats[i].Id == statKey) values[i] = value;
            return rolled with { Values = values };
        }

        // All 8 armour Harvest alt-quality stats at 20% quality -> 10 steps (q / 2).
        var armour = ItemCatalog.Create(plate) with
        {
            Quality = 20,
            Mods =
            [
                RollFixed(Stat.LocalMaximumLifePer2PctQuality, 1),
                RollFixed(Stat.LocalMaximumManaPer2PctQuality, 2),
                RollFixed(Stat.LocalStrengthPer2PctQuality, 1),
                RollFixed(Stat.LocalDexterityPer2PctQuality, 1),
                RollFixed(Stat.LocalIntelligencePer2PctQuality, 1),
                RollFixed(Stat.LocalFireResistancePctPer2PctQuality, 1),
                RollFixed(Stat.LocalColdResistancePctPer2PctQuality, 1),
                RollFixed(Stat.LocalLightningResistancePctPer2PctQuality, 1),
            ],
        };
        var armourAlt = ItemDefences.AltQuality(armour, mods);
        Assert.True(armourAlt.Any);
        Assert.Equal(10, armourAlt.Life);
        Assert.Equal(20, armourAlt.Mana);
        Assert.Equal(10, armourAlt.Strength);
        Assert.Equal(10, armourAlt.Dexterity);
        Assert.Equal(10, armourAlt.Intelligence);
        Assert.Equal(10, armourAlt.FireResistance);
        Assert.Equal(10, armourAlt.ColdResistance);
        Assert.Equal(10, armourAlt.LightningResistance);

        // All 6 weapon Harvest alt-quality stats at 20% quality -> floor(20/8)=2, floor(20/4)=5, floor(20/10)=2, floor(20/2)=10.
        var enchantedWeapon = ItemCatalog.Create(sword) with
        {
            Quality = 20,
            Mods =
            [
                RollFixed(Stat.LocalAttackSpeedPlusPctPer8PctQuality, 1),
                RollFixed(Stat.LocalCriticalStrikeChancePlusPctPer4PctQuality, 1),
                RollFixed(Stat.LocalWeaponRangePlusPer10PctQuality, 1),
                RollFixed(Stat.LocalAccuracyRatingPlusPctPer2PctQuality, 1),
                RollFixed(Stat.LocalElementalDamagePlusPctPer2PctQuality, 1),
                RollFixed(Stat.LocalAreaOfEffectPlusPctPer4PctQuality, 1),
            ],
        };
        var weaponAlt = ItemWeaponStats.AltQuality(enchantedWeapon, mods);
        Assert.True(weaponAlt.Any);
        Assert.Equal(2, weaponAlt.AttackSpeedPct);
        Assert.Equal(5, weaponAlt.CriticalStrikeChancePct);
        Assert.Equal(2, weaponAlt.WeaponRange);
        Assert.Equal(10, weaponAlt.AccuracyPct);
        Assert.Equal(10, weaponAlt.ElementalDamagePct);
        Assert.Equal(5, weaponAlt.AreaOfEffectPct);

        // Strictly local per hand and zero leak into global/spell critical strike chance.
        var plainWeapon = ItemCatalog.Create(sword) with { Quality = 20 };
        var basis = Program.Skills.WeaponBase(sword.Row)!.Value;
        var plainCalc = ItemWeaponStats.Calculate(plainWeapon, basis, mods);
        var altCalc = ItemWeaponStats.Calculate(enchantedWeapon, basis, mods);
        Assert.True(altCalc.AttackMs < plainCalc.AttackMs);

        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        var items = Game.ItemsOf(player);
        foreach (byte slot in new[] { PlayerInventories.BodyArmour, PlayerInventories.Weapon1, PlayerInventories.Offhand1 })
            foreach (var existing in items.Items(slot).ToList())
                items.Remove(slot, existing.Id);
        var baseStats = Game.CachedPlayerStats(player, out _);

        items.Add(PlayerInventories.BodyArmour, 0, 0, armour);
        items.Add(PlayerInventories.Weapon1, 0, 0, enchantedWeapon);
        items.Add(PlayerInventories.Offhand1, 0, 0, plainWeapon);

        var mainWeapon = Game.WeaponFor(player);
        var offWeapon = Game.OffhandWeaponFor(player);
        Assert.NotNull(offWeapon);
        Assert.Equal(offWeapon!.Range + 2, mainWeapon.Range);

        var (mainLocal, offLocal) = Game.HandLocalStats(player);
        Assert.Equal(5, mainLocal.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct));
        Assert.Equal(0, offLocal.GetValueOrDefault(Stat.LocalCriticalStrikeChancePlusPct));

        var afterStats = Game.CachedPlayerStats(player, out _);
        Assert.Equal(baseStats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct),
            afterStats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct));
        Assert.Equal(baseStats.GetValueOrDefault(Stat.SpellCriticalStrikeChancePlusPct),
            afterStats.GetValueOrDefault(Stat.SpellCriticalStrikeChancePlusPct));
        Assert.Equal(baseStats.GetValueOrDefault(Stat.BaseFireDamageResistancePct) + 10,
            afterStats.GetValueOrDefault(Stat.BaseFireDamageResistancePct));
        Assert.Equal(baseStats.GetValueOrDefault(Stat.BaseColdDamageResistancePct) + 10,
            afterStats.GetValueOrDefault(Stat.BaseColdDamageResistancePct));
        Assert.Equal(baseStats.GetValueOrDefault(Stat.BaseLightningDamageResistancePct) + 10,
            afterStats.GetValueOrDefault(Stat.BaseLightningDamageResistancePct));
    }

    static void VerifyEffectRulesAndKitavaCorpseConsume()
    {
        // fx_rules Steps 2-4 compiled rules and per-actor active-rule sets.
        var rules = ItemEffectRules.Current;
        Assert.True(rules.HasConditionalKillRecovery);
        Assert.True(rules.HasBlockRecoveryRules);
        Assert.NotEmpty(rules.BlockRecoveryRules);
        Assert.NotEmpty(rules.BlockBuffRules);
        Assert.NotEmpty(rules.BlockDebuffRules);
        Assert.NotEmpty(rules.HitDebuffRules);
        Assert.NotEmpty(rules.NearbyEnemyKillBuffRules);

        var empty = new PlainStatMap([]);
        var inactive = rules.CompileActor(ItemEffectRules.Actor.Player, empty);
        Assert.False(inactive.AnyCharge);
        Assert.Same(inactive, rules.CompileActor(ItemEffectRules.Actor.Player, empty));

        var withKillCharge = new PlainStatMap(new Dictionary<uint, int> { [Stat.AddFrenzyChargeOnKillPctChance] = 100 });
        var active = rules.CompileActor(ItemEffectRules.Actor.Player, withKillCharge);
        Assert.True(active.AnyCharge);
        Assert.Single(active.Kill, r => r.Stat == Stat.AddFrenzyChargeOnKillPctChance);
        Assert.True(rules.MatchesPlayer(active, withKillCharge));
        Assert.False(rules.MatchesPlayer(active, empty));

        // Conditional kill recovery + loss-on-kill parity between compiled rules and legacy fallback.
        var killStats = new Dictionary<uint, int>
        {
            [Stat.LifeGainedOnKillingIgnitedEnemies] = 15,
            [Stat.RecoverPctMaximumLifeOnKillingChilledEnemy] = 3,
            [Stat.GainXEnergyShieldOnKillingShockedEnemy] = 25,
            [Stat.RecoverXManaOnKillingFrozenEnemy] = 12,
            [Stat.RecoverPctMaximumLifeOnKillingPoisonedEnemy] = 4,
            [Stat.RecoverPermyriadMaximumLifePerPoisonOnEnemyOnKill] = 50,
            [Stat.RecoverPctMaximumLifeOnKillingCursedEnemy] = 5,
            [Stat.RecoverPctMaximumEnergyShieldOnKillingCursedEnemy] = 6,
            [Stat.LifeGainedOnKillPerWitherStackOnSlainEnemyPct] = 2,
            [Stat.MaximumLifePctLostOnKill] = 7,
            [Stat.MaximumEnergyShieldPctLostOnKill] = 8,
        };
        var viaRules = KillRecovery.From(killStats.GetValueOrDefault, 50, rules);
        var viaFallback = KillRecovery.From(killStats.GetValueOrDefault, 50, null);
        Assert.Equal(viaFallback, viaRules);
        Assert.Equal(4, viaRules.When.PoisonedLifePct);
        Assert.Equal(50, viaRules.When.LifePermyriadPerPoison);
        Assert.Equal(5, viaRules.When.CursedLifePct);
        Assert.Equal(6, viaRules.When.CursedEnergyShieldPct);
        Assert.Equal(2, viaRules.When.LifePctPerWither);
        Assert.Equal(7, viaRules.LifeLossPct);
        Assert.Equal(8, viaRules.EnergyShieldLossPct);

        // Disciple of Kitava consumes a nearby corpse, removes from Area.Monsters/MonsterOrigins, and emits RemoveObject.
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        var prevOwned = GameArea.Own(player.Area);
        try
        {
            player.Pools = player.Pools with { Life = 1000, Mana = 400 };
            player.PlayerLife = 500;
            player.PlayerMana = 100;
            const uint corpseId = 0x08001234;
            var here = player.Walk.Position(1.5);
            var corpsePos = (here.X + 2, here.Y);
            var usableVariety = Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite")!;
            var corpse = new SpawnedMonster(usableVariety.Id, new(corpsePos.Item1, corpsePos.Item2, 0), 0, 0, 200)
            {
                ObjectId = corpseId,
                Variety = usableVariety,
                Hostile = true,
                Life = 0,
                Dead = true,
            };
            corpse.Walk.Teleport(corpsePos.Item1, corpsePos.Item2, 0);
            player.Area.Monsters[corpseId] = corpse;
            player.Area.Grid.Set(new(corpseId), corpsePos);
            player.Area.Delta.Take();
            Assert.False(Game.InTown(player));
            Assert.True(Game.CorpseTypeAllowsUse(corpse));

            var kitavaStats = new Dictionary<uint, int> { [Stat.KeystoneDiscipleOfKitava] = 1 };
            Game.AdvanceKeystoneRecovery(player, from: 0.0, now: 1.5, needsLife: true, kitavaStats.GetValueOrDefault);

            Assert.True(corpse.CorpseConsumed);
            Assert.False(player.Area.Monsters.ContainsKey(corpseId));
            Assert.True(player.RecentEvents.Happened(StatConditions.ConsumedCorpse, 1.5));
            Assert.True(player.PlayerLife > 500);
            Assert.True(player.PlayerMana > 100);
            var removed = Assert.Single(player.Area.Delta.Take(), r => r.Entity == corpseId && r.Kind == AreaDelta.Kind.Remove);
            Assert.Equal(InstanceProtocol.RemoveObject(corpseId)[..6], removed.Bytes[..6]);
        }
        finally
        {
            GameArea.Own(prevOwned);
        }
    }

    static void VerifyExpandedStatConditions()
    {
        // Ring slot condition.
        const string leftRingStat = "base_maximum_life_if_in_left_ring_slot";
        Assert.Equal("base_maximum_life", StatConditions.PlainOf(leftRingStat));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of(leftRingStat,
            new(Value: k => k == "in_left_ring_slot" ? 1 : 0)));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of(leftRingStat,
            new(Value: k => k == "in_left_ring_slot" ? 0 : 0)));

        // Socket color condition.
        const string socketStat = "base_maximum_life_if_red_and_blue_socket_on_body_armour";
        Assert.Equal("base_maximum_life", StatConditions.PlainOf(socketStat));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of(socketStat,
            new(Value: k => k == "socket_body_armour_red_and_blue" ? 1 : 0)));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of(socketStat,
            new(Value: k => k == "socket_body_armour_red_and_blue" ? 0 : 0)));

        // New boolean state conditions (arcane surge, tincture, unencumbered, energy shield, max rage, two weapon types).
        foreach (string suffix in new[]
        {
            "_while_you_have_arcane_surge",
            "_while_tincture_active",
            "_while_unencumbered",
            "_while_you_have_energy_shield",
            "_while_at_max_rage",
            "_while_wielding_two_different_weapon_types",
        })
        {
            string stat = "attack_damage_+%" + suffix;
            Assert.Equal("attack_damage_+%", StatConditions.PlainOf(stat));
            Assert.Equal(StatConditions.State.Holds, StatConditions.Of(stat,
                new(Flags: new Dictionary<string, bool> { [suffix] = true })));
            Assert.Equal(StatConditions.State.Fails, StatConditions.Of(stat,
                new(Flags: new Dictionary<string, bool> { [suffix] = false })));
        }

        // Expanded thresholds: fortification, maximum_life, maximum_mana.
        Assert.True(StatConditions.TryThreshold("armour_+%_if_you_have_at_least_20_fortification", out string attr1, out int min1));
        Assert.Equal(("fortification", 20), (attr1, min1));
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of("armour_+%_if_you_have_at_least_20_fortification",
            new(Value: k => k == "fortification" ? 20 : 0)));
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of("armour_+%_if_you_have_at_least_20_fortification",
            new(Value: k => k == "fortification" ? 19 : 0)));

        Assert.True(StatConditions.TryThreshold("base_chaos_damage_resistance_%_while_you_have_at_least_3000_maximum_life",
            out string attr2, out int min2));
        Assert.Equal(("life", 3000), (attr2, min2));
        Assert.True(StatConditions.TryThreshold("spell_damage_+%_if_you_have_at_least_1500_maximum_mana",
            out string attr3, out int min3));
        Assert.Equal(("mana", 1500), (attr3, min3));
    }

    static async Task VerifySkillCastContextSweepParity()
    {
        var clock = new ViperStrikeMambaTests.AttackClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            stats[Stat.GlobalAlwaysHit] = 1;
            stats[Stat.GlobalCannotCrit] = 1;
            return stats;
        });

        ushort skill = Assert.Single(fixture.Equip(("Ice Nova", 1)));
        var targets = new List<SpawnedMonster>();
        for (uint i = 0; i < 4; i++)
        {
            uint id = 0x08002000 + i;
            var pos = (104 + (int)i, 100);
            var m = new SpawnedMonster($"sweep-target-{i}", new(pos.Item1, pos.Item2, 0), 0, 0, 5000)
            {
                ObjectId = id,
                Hostile = true,
            };
            m.Walk.Teleport(pos.Item1, pos.Item2, 0);
            player.Area.Monsters[id] = m;
            player.Area.Grid.Set(new(id), pos);
            targets.Add(m);
        }

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (100, 100)));
            clock.At += 1.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        }
        finally
        {
            Game.AreaUpdateContext.Value = previous;
        }

        // All 4 in-range victims took damage via the unified SkillCastContext AoE sweep pipeline.
        Assert.All(targets, m => Assert.True(m.Life < m.MaxLife, $"Target 0x{m.ObjectId:x} was not damaged by Ice Nova"));
    }

    static void VerifyFrameworkHardening()
    {
        // 1. Saves.FlushDirty() dirty-only checkpointing.
        string charName = "IntegrDirty_" + Guid.NewGuid().ToString("N")[..8];
        string acctName = "IntegrAcct_" + Guid.NewGuid().ToString("N")[..8];
        Saves.FlushDirty();
        Saves.PinSession(charName, acctName, "Standard");
        try
        {
            var save = new CharacterSaves.Save([]) { Experience = 4200 };
            Saves.PutCharacter(charName, save);
            Assert.True(Saves.FlushDirty() >= 1);
            Assert.Equal(0, Saves.FlushDirty());
            Assert.Equal(4200u, Saves.LoadCharacter(charName)?.Experience);
        }
        finally
        {
            Saves.UnpinAndFlushSession(charName, acctName, "Standard");
            Saves.Db.SetAside(charName);
        }

        // 2. ServerLevels Played* LRU bound (MaxPlayed = 256).
        const int inserted = 300;
        string lruArea = "IntegrLru_" + Guid.NewGuid().ToString("N")[..6];
        for (uint seed = 1; seed <= inserted; seed++)
            ServerLevels.PlayAtLevel(lruArea, seed, 68);
        var playedField = typeof(ServerLevels).GetField("PlayedLevels", BindingFlags.Static | BindingFlags.NonPublic)!;
        var playedLevels = (System.Collections.IDictionary)playedField.GetValue(null)!;
        int lruCount = 0;
        foreach (object key in playedLevels.Keys)
            if (key is ValueTuple<string, uint> pair && pair.Item1 == lruArea) lruCount++;
        Assert.InRange(lruCount, 1, 256);

        // 3. AreaBuffs & AreaStats entity removal cleans per-entity indices.
        var area = new GameArea(1);
        const uint entity = 0x04000077;
        area.Step(1, 1.0);
        area.Buffs.Set(entity, new Buff(Lifetap.BuffRow, entity, U68: Buff.Seconds(4.0)));
        area.Buffs.Publish();
        Assert.True(area.Buffs.HasRow(entity, Lifetap.BuffRow));
        area.Stats.Set(entity, Stat.BaseMaximumLife, 250);
        area.Stats.Publish();
        Assert.True(area.Stats.HasWritten(entity));
        Assert.Equal(250, area.Stats.WrittenValue(entity, Stat.BaseMaximumLife));

        area.Buffs.Removed(entity);
        area.Stats.Removed(entity);
        Assert.False(area.Buffs.HasRow(entity, Lifetap.BuffRow));
        Assert.False(area.Stats.HasWritten(entity));
        Assert.Equal(0, area.Stats.WrittenValue(entity, Stat.BaseMaximumLife));

        // 4. Co-op pause guard: 1 of 2 framed members paused must NOT pause the area; both paused DOES pause.
        var frames = new AreaFrames(() => Stopwatch.StartNew());
        var p1 = new Player(new(1, "coop-pause-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000101 };
        var p2 = new Player(new(1, "coop-pause-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000102 };
        var membersField = typeof(AreaFrames).GetField("members", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var memberType = typeof(AreaFrames).GetNestedType("Member", BindingFlags.NonPublic)!;
        var memberCtor = memberType.GetConstructors()[0];
        var firstField = memberType.GetField("First")!;
        var isPaused = typeof(AreaFrames).GetMethod("IsPaused", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var membersList = (System.Collections.IList)membersField.GetValue(frames)!;
        object m1 = memberCtor.Invoke([p1, null, null, 0]);
        object m2 = memberCtor.Invoke([p2, null, null, 1]);
        firstField.SetValue(m1, 0.0);
        firstField.SetValue(m2, 0.0);
        membersList.Add(m1);
        membersList.Add(m2);

        p1.Clock.Stop();
        p2.Clock.Start();
        Assert.True(p1.Paused);
        Assert.False(p2.Paused);
        Assert.False((bool)isPaused.Invoke(frames, null)!);
        p2.Clock.Stop();
        Assert.True((bool)isPaused.Invoke(frames, null)!);
        p1.Clock.Start();
        Assert.False((bool)isPaused.Invoke(frames, null)!);

        // 5. Late-joiner object snapshot replay (Create + Life + direct Buff + direct Stats).
        var replayArea = new GameArea(1);
        var host = new Player(new(1, "replay-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000201 };
        var lateJoiner = new Player(new(1, "replay-test", 100, 100, 0, 0, null, []), 1, 1) { Id = 0x20000202 };
        const uint objId = 0x04000099;
        var createBytes = InstanceEntities.CreateObject(objId, 77, [0, 0]);
        var lifeBytes = InstanceProtocol.LifeUpdate(objId, current: 321, pool: 0);
        var buffBytes = InstanceEntities.AddBuff(objId, 9, Lifetap.BuffRow, objId, u68: Buff.Seconds(5));
        var statsBytes = InstanceEntities.StatsUpdate(objId, [(Stat.BaseMaximumLife, 777)]);

        replayArea.Objects.RecordDirect(objId, createBytes, AreaDelta.Kind.Create, host);
        replayArea.Objects.RecordDirect(objId, lifeBytes, AreaDelta.Kind.World, host);
        replayArea.Objects.RecordDirect(objId, buffBytes, AreaDelta.Kind.World, host);
        replayArea.Objects.RecordDirect(objId, statsBytes, AreaDelta.Kind.World, host);

        // Host already received direct records -> Join(host) emits nothing.
        replayArea.Objects.Join(host);
        Assert.Empty(replayArea.Delta.Take());

        // Late joiner receives Create, Life, Buff, and Stats replay records scoped Only to lateJoiner.
        replayArea.Objects.Join(lateJoiner);
        var replayed = replayArea.Delta.Take().Concat(replayArea.Delta.Take()).ToArray();
        Assert.All(replayed, r => Assert.Same(lateJoiner, r.Only));
        Assert.Contains(replayed, r => r.Kind == AreaDelta.Kind.Create);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceProtocol.LifeUpdateId);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceEntities.AddBuffId);
        Assert.Contains(replayed, r => BinaryPrimitives.ReadUInt16BigEndian(r.Bytes) == InstanceEntities.StatsUpdateId);
    }
}
