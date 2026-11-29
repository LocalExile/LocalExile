using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class AscendancyPassiveBuffsTests
{
    const ushort VoidBeaconNode = 27096;
    const ushort FrigidWakeNode = 47630;
    const ushort WitheringPresenceNode = 25309;
    const ushort AuguryOfPenitenceNode = 40059;
    const ushort RamakoSunsLightNode = 61355;
    const ushort OneStepAheadNode = 23225;
    const ushort LikeClockworkNode = 51462;
    const ushort KaomsBindingNode = 33467;
    const ushort SettlingAshNode = 55194;
    const ushort HeartstopperNode = 28884;
    const ushort GatheringWindsNode = 24848;
    const ushort WindWardNode = 23169;
    const ushort MasterOfMetalNode = 13374;
    const ushort FirstToStrikeNode = 27604;

    static void SetAscendancyNodes(Player player, params ushort[] nodes) =>
        player.Character.MainAscendancy = new(null, nodes);

    [Fact]
    public async Task Enemy_passive_buff_auras_apply_and_clear_accurately()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        var player = runtime.PlayerOf(new(), wire, "EnemyAuras" + Guid.NewGuid().ToString("N"));
        try
        {
            player.PlayerLife = 1000;
            player.Clock.Stop();
            player.Walk.Teleport(100, 100, 0);
            player.StationarySince = -3;

            var skill = new MonsterAttack(100, 1.0, 10, DamagePacket.Empty);
            var near = new SpawnedMonster("near", new(130, 100, 0), 0, 0, 1000)
            {
                Hostile = true,
                Life = 500,
                Kit = [new MonsterKitSkill(999, skill, 9.0)],
            };
            var far = new SpawnedMonster("far", new(180, 100, 0), 0, 0, 1000) { Hostile = true, Life = 500 };
            var baseStats = new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageResistancePct] = 40,
                [Stat.BaseColdDamageResistancePct] = 30,
                [Stat.BaseChaosDamageResistancePct] = 20,
                [Stat.LifeRegenerationRatePerMinutePct] = 600, // 10%/s
            };
            near.SetTemporaryStats("base", baseStats);
            far.SetTemporaryStats("base", baseStats);
            player.Area.Monsters[10] = near;
            player.Area.Monsters[11] = far;
            player.Area.Grid.Set(new(player.Id), (100, 100));
            player.Area.Grid.Set(new(10), (130, 100));
            player.Area.Grid.Set(new(11), (180, 100));
            player.Area.Zones.Update(moved: true);

            SetAscendancyNodes(player,
                VoidBeaconNode, FrigidWakeNode, WitheringPresenceNode, AuguryOfPenitenceNode,
                RamakoSunsLightNode, OneStepAheadNode, LikeClockworkNode, KaomsBindingNode);
            player.Character.Passives.Add(SettlingAshNode);

            // Step enemy debuffs at t = 5 (stationary >= 2s for Settling Ash & Ramako).
            await Game.EnemyDebuffsTick(player, 5);
            player.Area.Zones.Update(moved: true);
            await Game.EnemyDebuffsTick(player, 5);

            // Void Beacon: -20% cold/chaos res and -100% life regeneration rate on nearby only.
            Assert.Equal(10, Game.MonsterHitResistance(near, DamageType.Cold, default).Value);
            Assert.Equal(0, Game.MonsterHitResistance(near, DamageType.Chaos, default).Value);
            Assert.Equal(0.0, near.Effects.LifeRegenPerSecond(near.MaxLife), 6);
            Assert.Equal(30, Game.MonsterHitResistance(far, DamageType.Cold, default).Value);
            Assert.True(far.Effects.LifeRegenPerSecond(far.MaxLife) > 0);

            // Augury of Penitence: +16% elemental damage taken & -8% less elemental damage dealt.
            Assert.Equal(16, near.TakenFromPlayer.Elemental);
            Assert.Equal(0.92, Game.EnemyAuraElementalDamageFactorLocked(player, near, (100, 100), 5), 6);
            Assert.Equal(1.0, Game.EnemyAuraElementalDamageFactorLocked(player, far, (100, 100), 5), 6);

            // Frigid Wake: -10% hit damage while chilled & 4s freeze pulse.
            Assert.Equal(1.0, Game.EnemyAuraHitDamageFactorLocked(player, near, (100, 100), 5), 6);
            near.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, 5, _ => 0, _ => 0);
            Assert.Equal(0.90, Game.EnemyAuraHitDamageFactorLocked(player, near, (100, 100), 5), 6);
            Assert.Equal(1, Game.PulseFrigidWakeLocked(player, 5, 100, new Dictionary<uint, int>()));
            Assert.True(near.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, 5) > 0);
            Assert.Equal(0, Game.PulseFrigidWakeLocked(player, 5, 100, new Dictionary<uint, int>())); // already frozen skipped

            // Withering Presence: 1s wither pulse (15s) & -15% DoT dealt while hindered.
            Assert.Equal(1, Game.PulseWitheringPresenceLocked(player, 5, 15000, new Dictionary<uint, int>()));
            Assert.Equal(6.0, Game.WitheredTaken(near, 19.5), 6);
            Assert.Equal(1.0, Game.EnemyAuraDotDamageFactorLocked(player, near, (100, 100), 5), 6);
            near.HinderedUntil = 9;
            Assert.Equal(0.85, Game.EnemyAuraDotDamageFactorLocked(player, near, (100, 100), 5), 6);

            // Ramako, Sun's Light: Fire DoT resistance overridden to -20% while stationary; Fire Hit resistance stays 40%.
            Assert.Equal(40, Game.MonsterHitResistance(near, DamageType.Fire, default, 5).Value);
            double dotFactor = Game.MonsterDotTaken(near, DamageType.Fire, 5);
            // (1 - (-0.20)) = 1.20 resistance factor × (1 + 0.16 Augury + 0.20 Settling Ash) = 1.20 * 1.36 = 1.632
            Assert.Equal(1.20 * (1 + (16 + 20) / 100.0), dotFactor, 4);

            // Settling Ash: nearby enemy within 40 cells is Covered in Ash (+20% fire taken).
            Assert.Equal(20, Game.CoveredInAshFireTaken(near, 5));
            Assert.Equal(0, Game.CoveredInAshFireTaken(far, 5));

            // Trickster One Step Ahead: nearby enemy action speed cap stat = 1.
            Assert.Equal(1, near.Effects[Stat.ActionSpeedIsAtMost90Pct]);
            Assert.Equal(0, far.Effects[Stat.ActionSpeedIsAtMost90Pct]);

            // Saboteur Like Clockwork: -10% enemy cooldown recovery rate extends monster kit cooldowns.
            Assert.Equal(-10, near.Effects[Stat.BaseCooldownSpeedPlusPct]);
            BossKits.Consume(near, skill, 5.0);
            Assert.Equal(15.0, near.KitReadyAt[999], 4); // 5 + 9 / 0.9 = 15

            // Reliquarian Kaom's Binding: 25% of nearby enemy physical damage converted to fire.
            var conv = Game.EnemyAuraConversionLocked(player, near, (100, 100), 5);
            Assert.NotNull(conv);
            var converted = DamagePacket.Of(DamageType.Physical, 100, 100).Convert(conv!);
            Assert.Equal(75, converted[DamageType.Physical].Min, 4);
            Assert.Equal(25, converted[DamageType.Fire].Min, 4);

            // ForgetSourceValues strips all enemy aura effects cleanly.
            Game.ForgetSourceValues(player);
            Assert.Equal(30, Game.MonsterHitResistance(near, DamageType.Cold, default).Value);
            Assert.Equal(0, near.Effects[Stat.ActionSpeedIsAtMost90Pct]);
            Assert.Equal(0, near.Effects[Stat.BaseCooldownSpeedPlusPct]);
            Assert.Equal(0, Game.CoveredInAshFireTaken(near, 5));
        }
        finally
        {
            player.Closed = true;
        }
    }

    [Fact]
    public void Self_and_ally_ascendancy_passive_buffs_rotate_stack_and_trigger_accurately()
    {
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        using var allyWire = new PartyFollowerTests.Wire();
        using var installed = Game.InstallAscendancyBuffs();
        var instance = new InstanceState();
        var player = runtime.PlayerOf(instance, wire, "AscSelf" + Guid.NewGuid().ToString("N"));
        var ally = runtime.PlayerOf(instance, allyWire, "AscAlly" + Guid.NewGuid().ToString("N"));
        try
        {
            player.PlayerLife = 1000;
            player.Pools = new(60, 1000, 1000, int.MaxValue, 0);
            player.Clock.Stop();
            player.Walk.Teleport(100, 100, 0);
            ally.PlayerLife = 1000;
            ally.Pools = new(60, 1000, 1000, int.MaxValue, 0);
            ally.Clock.Stop();
            ally.Walk.Teleport(140, 100, 0); // 40 cells <= 60-cell aura radius
            instance.Presence.AddPlayer(player);
            instance.Presence.AddPlayer(ally);

            // 1. Trickster Heartstopper: 5s Hit (-50% hit only) / 5s DoT (-50% DoT only).
            SetAscendancyNodes(player, HeartstopperNode);
            var phase0 = Game.HeartstopperPhaseAt(player, 10.0);
            Assert.NotNull(phase0);
            Assert.True(phase0!.Value.HitPhase);
            Assert.Equal(-50, phase0.Value.HitPct);
            Assert.Equal(-50, phase0.Value.DotPct);

            var hitStats = Game.WithAscendancyBuffStats(player, []);
            Assert.Equal(-50, hitStats.GetValueOrDefault(Stat.TricksterHitDamageTakenPlusPctFinal));
            Assert.Equal(0, hitStats.GetValueOrDefault(Stat.TricksterDamageOverTimeTakenPlusPctFinal));
            Assert.Equal(500, IncomingResourceDefences.Taken(1000, hitStats.GetValueOrDefault));
            double carry = 0;
            Assert.Equal(1000, IncomingResourceDefences.TakenOverTime(1000, hitStats.GetValueOrDefault, ref carry));

            var phase1 = Game.HeartstopperPhaseAt(player, 15.5);
            Assert.NotNull(phase1);
            Assert.False(phase1!.Value.HitPhase);
            // Verify DoT phase mitigates DoT only, not Hits.
            var dotStats = new Dictionary<uint, int> { [Stat.TricksterDamageOverTimeTakenPlusPctFinal] = phase1.Value.DotPct };
            Assert.Equal(1000, IncomingResourceDefences.Taken(1000, dotStats.GetValueOrDefault));
            carry = 0;
            Assert.Equal(500, IncomingResourceDefences.TakenOverTime(1000, dotStats.GetValueOrDefault, ref carry));

            // 2. Deadeye Gathering Winds + Wind Ward: Tailwind, 10 Gale Force stacks, -40% less dmg taken, lost on hit.
            SetAscendancyNodes(player, HeartstopperNode, GatheringWindsNode, WindWardNode);
            for (int i = 0; i < 12; i++) Game.RecordGaleForceSkillUse(player, 0.0);
            var deadeyeBase = new Dictionary<uint, int>
            {
                [Stat.TailwindEffectOnSelfPlusPctPerGaleForce] = 10,
                [Stat.DamageTakenPlusPctFinalPerGaleForce] = -4,
                [Stat.LoseAllGaleForceWhenHit] = 1,
            };
            var deadeyeStats = Game.WithAscendancyBuffStats(player, deadeyeBase);
            Assert.Equal(1, deadeyeStats.GetValueOrDefault(Stat.HasTailwind));
            Assert.Equal(-8, deadeyeStats.GetValueOrDefault(Stat.ActionSpeedMinusPct));
            Assert.Equal(10, deadeyeStats.GetValueOrDefault(Stat.GaleForceStacks));
            Assert.Equal(100, deadeyeStats.GetValueOrDefault(Stat.TailwindEffectOnSelfPlusPct));
            Assert.Equal(-40, deadeyeStats.GetValueOrDefault(Game.WindWardDamageTakenFinalStat));
            // Wind Ward applies -40% final damage taken to hits (600) and DoTs (600) independently of Heartstopper.
            var windOnly = new Dictionary<uint, int> { [Game.WindWardDamageTakenFinalStat] = -40 };
            Assert.Equal(600, IncomingResourceDefences.Taken(1000, windOnly.GetValueOrDefault));
            carry = 0;
            Assert.Equal(600, IncomingResourceDefences.TakenOverTime(1000, windOnly.GetValueOrDefault, ref carry));
            // Being hit clears all Gale Force stacks.
            Game.OnPlayerHitAscendancyLocked(player, 0.5, deadeyeStats);
            var afterHit = Game.WithAscendancyBuffStats(player, deadeyeBase);
            Assert.Equal(0, afterHit.GetValueOrDefault(Stat.GaleForceStacks));
            Assert.Equal(0, afterHit.GetValueOrDefault(Game.WindWardDamageTakenFinalStat));

            // 3. Champion Master of Metal + real socketed Cluster Jewel Replenishing Presence: shared to nearby ally too.
            SetAscendancyNodes(player, HeartstopperNode, GatheringWindsNode, WindWardNode, MasterOfMetalNode, FirstToStrikeNode);
            var mediumClusterType = Program.Items.Find("Medium Cluster Jewel")!;
            var auraTheme = ClusterJewels.FindTheme(mediumClusterType.Cluster!, "affliction_aura_effect")!;
            var replenishingMod = Program.Items.Mods.ById("AfflictionNotableReplenishingPresence")!;
            var clusterJewel = ClusterJewels.Create(mediumClusterType, auraTheme, 5, 1, [replenishingMod])!;
            var playerItems = Game.ItemsOf(player);
            playerItems.Add(PlayerInventories.PassiveJewels, 20, 0, clusterJewel);
            player.Character.Passives.Add(Program.Passives.JewelNodeForSlot(20)!.Value);
            var clusterLayout = ClusterJewelLayout.For(20, clusterJewel)!;
            ushort replenishingClusterNode = (ushort)(clusterLayout.Base + Assert.Single(clusterLayout.NotableOrders).Key);
            player.Character.ClusterPassives.Add(replenishingClusterNode);
            player.RecentEvents.Record("impaled", 0.0);
            var champBase = new Dictionary<uint, int> { [Stat.YouAndNearbyAlliesArmourPlusIfHaveImpaledRecently] = 1000 };
            var champStats = Game.WithAscendancyBuffStats(player, champBase);
            Assert.Equal(6, champStats.GetValueOrDefault(Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy));
            Assert.Equal(12, champStats.GetValueOrDefault(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy));
            Assert.Equal(60, champStats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct));
            Assert.Equal(1000, champStats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating));
            var allyStats = Game.WithAscendancyBuffStats(ally, []);
            Assert.Equal(1, allyStats.GetValueOrDefault(Stat.HasTailwind));
            Assert.Equal(6, allyStats.GetValueOrDefault(Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy));
            Assert.Equal(12, allyStats.GetValueOrDefault(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy));
            Assert.Equal(60, allyStats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct));
            Assert.Equal(1000, allyStats.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating));

            var target = new SpawnedMonster("impaled", new(120, 100, 0), 0, 0, 1000) { Hostile = true, Life = 1000 };
            var impaleSettings = new ImpaleStats.Settings(Chance: 100, EffectPercent: 0, Hits: 5, Duration: 8);
            for (int i = 0; i < 3; i++) target.Impale.OnHit(100, 1.0, impaleSettings, new Random(1));
            var added = Game.MasterOfMetalAddedPhysical(champStats, target);
            Assert.Equal(18, added.Min);
            Assert.Equal(36, added.Max);

            // 4. Champion First to Strike, Last to Fall: permanent Intimidate on full life + Low Life Adrenaline.
            var firstStrikeStats = new Dictionary<uint, int>
            {
                [Stat.PermanentlyIntimidateEnemiesYouHitOnFullLife] = 1,
                [Stat.GainAdrenalineForXSecondsOnLowLifeUnlessYouHaveAdrenaline] = 20,
                [Stat.RemoveAilmentsAndBurningOnGainingAdrenaline] = 1,
                [Stat.RecoverPctLifeWhenGainingAdrenaline] = 25,
            };
            Game.HitDebuffsOnHitLocked(target, firstStrikeStats.GetValueOrDefault, spell: false, critical: false,
                now: 1.0, random: new Random(1), targetWasFullLife: true);
            Assert.True(double.IsPositiveInfinity(target.IntimidatedUntil));

            player.PlayerLife = 400; // <= 50% Low Life
            player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Chill, 20, 4, 1.0, _ => 0, new Random(1));
            Assert.True(Game.CheckLowLifeAdrenalineLocked(player, 1.0, firstStrikeStats));
            Assert.True(player.WardBreak.Adrenaline(1.0));
            Assert.Equal(21.0, player.WardBreak.TimedAdrenalineUntil, 4);
            Assert.Equal(650u, player.PlayerLife); // 400 + 25% of 1000
            Assert.Equal(0, player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, 1.0));
            // Does not re-trigger while Adrenaline is active.
            player.PlayerLife = 400;
            Assert.False(Game.CheckLowLifeAdrenalineLocked(player, 2.0, firstStrikeStats));
        }
        finally
        {
            player.Closed = true;
            ally.Closed = true;
        }
    }
}
