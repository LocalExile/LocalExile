using System.Reflection;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class SecondarySkillExecutionTests
{
    static ushort Equip(MinionUtilityTests.Fixture f, params string[] names)
    {
        f.Equip(names.Select(n => (n,4)).ToArray());
        var host=Game.ItemsOf(f.Player).Items(PlayerInventories.Weapon1).Single();
        Game.ItemsOf(f.Player).Change(PlayerInventories.Weapon1,host.Id,i=>i with {Links=[(byte)names.Length]});
        return Game.GemSkillEffects(f.Player).Single().Id;
    }

    static IDisposable OverrideStat(Player player, uint stat, int value) =>
        GameEvents.PlayerStatSources.Add("Game", (p, sources) =>
        {
            if (!ReferenceEquals(p, player)) return sources;
            var copy = new Dictionary<uint, int>(sources) { [stat] = value };
            return copy;
        });

    [Fact]
    public async Task Charged_supports_contribute_their_distinct_critical_stats_to_proxy_projectiles()
    {
        using var f = new MinionUtilityTests.Fixture();
        var session = Game.ProjectilesFor(f.Player);
        try
        {
            using var vsBlinded = OverrideStat(f.Player, Game.VsBlindedCriticalStat, 50);
            Assert.Equal(Capture("Blastchain Mine Support").CriticalChance,
                Capture("Blastchain Mine Support", "Charged Mines Support").CriticalChance);
            Assert.Equal(Capture("Trap Support").CriticalMultiplier,
                Capture("Trap Support", "Charged Traps Support").CriticalMultiplier);
            GrantPowerCharges(f.Player);
            var ordinaryMine = Capture("Blastchain Mine Support");
            var chargedMine = Capture("Blastchain Mine Support", "Charged Mines Support");
            var ordinaryTrap = Capture("Trap Support");
            var chargedTrap = Capture("Trap Support", "Charged Traps Support");
            int baseChance = Program.Skills.SpellCritChance(chargedMine.Effect, chargedMine.Level)!.Value;
            Assert.Equal(ordinaryMine.CriticalChance + baseChance * 40 / 100, chargedMine.CriticalChance);
            Assert.Equal(ordinaryMine.VsBlindedCriticalChance + baseChance * 40 / 100, chargedMine.VsBlindedCriticalChance);
            Assert.Equal(ordinaryMine.CriticalMultiplier, chargedMine.CriticalMultiplier);
            Assert.Equal(ordinaryTrap.CriticalChance, chargedTrap.CriticalChance);
            Assert.Equal(ordinaryTrap.CriticalMultiplier + 30, chargedTrap.CriticalMultiplier);
        }
        finally { session.Invalidate(); await session.OutputCompleted; }

        ProjectileOffense Capture(params string[] supports)
        {
            Equip(f, ["Fireball", .. supports]);
            var gem = Game.GemSkillEffects(f.Player).Single();
            var use = Game.CaptureGemProjectile(f.Player, session, gem.Id, gem, (120, 100), new(0), from: (100, 100));
            return Assert.IsType<ProjectileOffense>(use.Payload);
        }
    }

    [Fact]
    public void Direct_placed_hits_roll_critical_chance_and_apply_the_trap_multiplier()
    {
        var critical = new FixedCriticalRoll();
        using var f = new MinionUtilityTests.Fixture(critical);
        GrantPowerCharges(f.Player);
        Assert.Equal(850u, Detonate("Fire Trap", false));
        Assert.Equal(820u, Detonate("Fire Trap", false, "Charged Traps Support"));

        ushort ordinaryMine = Equip(f, "Stormblast Mine");
        critical.Roll = Game.SupportedCriticalChance(f.Player, ordinaryMine);
        Assert.Equal(900u, Detonate("Stormblast Mine", true));
        Assert.Equal(850u, Detonate("Stormblast Mine", true, "Charged Mines Support"));

        using var noCrit = OverrideStat(f.Player, Stat.GlobalCannotCrit, 1);
        critical.Roll = 0;
        Assert.Equal(900u, Detonate("Fire Trap", false, "Charged Traps Support"));

        // Arc's chain is a separate release path. Its primary hit still belongs to the trap or mine.
        foreach (bool mine in new[] { false, true })
        {
            uint penetration = mine ? Stat.MineDamagePenetratesPctElementalResistance : Stat.TrapDamagePenetratesPctElementalResistance;
            using var penetrates = OverrideStat(f.Player, penetration, 25);
            using var outgoing = GameEvents.OutgoingDamage.Add("Game", (player, _, _, packet) =>
                player == f.Player ? DamagePacket.Of(DamageType.Lightning, 100, 100) : packet);
            ushort skill = Equip(f, "Arc", mine ? "Blastchain Mine Support" : "Trap Support", "Culling Strike Support");
            var arc = Game.SupportedSkill(f.Player, skill);
            var key = Game.CaptureGemSourceRowsLocked(f.Player).Single(s => s.Effect == arc.Effect).Identity;
            var device = new PlacedSkills.Placed(778, skill, arc.Effect, (100, 100), mine, 0, 10,
                DamagePacket.Empty, arc.Stats, 0, 0, false, 0) { Source = f.Player.GemSourceLifetimes.Capture(key) };
            var victim = new SpawnedMonster("victim", new(102, 100, 0), 0, 0, 1000) { Hostile = true };
            f.Player.Area.Monsters[900] = victim;
            PlacedHit(f, device);
            Assert.Equal(875u, victim.Life);
            victim.Life = 220;
            PlacedHit(f, device);
            Assert.Equal(0u, victim.Life);
        }

        uint Detonate(string name, bool mine, params string[] supports)
        {
            // Each comparison starts on fresh ground. Fire Trap adds damage against a burning target.
            foreach (var ground in f.Player.Placed.Grounds) ground.Cancelled = true;
            f.Player.Placed.Grounds.Clear();
            ushort source = Equip(f, [name, .. supports]);
            var gem = Game.SupportedSkill(f.Player, source);
            var placed = new PlacedSkills.Placed(777, source, gem.Effect, (100, 100), mine, 0, 10,
                DamagePacket.Of(DamageType.Fire, 100, 100), gem.Stats, 0, 0, false, 0);
            f.Player.Area.Monsters[900] = new("victim", new(102, 100, 0), 0, 0, 1000) { Hostile = true };
            PlacedHit(f, placed);
            return f.Player.Area.Monsters[900].Life;
        }
    }

    static void GrantPowerCharges(Player player)
    {
        var charges = Game.ChargesOf(player);
        charges.Admit(0, [new ChargeEvent.Grant(ChargeType.Power, 2, "test")], _ => 0, () => default,
            alive: true, new Random(1));
        Assert.Equal(2, charges.Effective(ChargeType.Power));
        player.Pools = Game.PoolsFor(player, 100);
    }

    [Fact]
    public void Conduit_placements_use_shock_for_selection_damage_and_consumption()
    {
        using var f = new MinionUtilityTests.Fixture();
        using var noCrit = OverrideStat(f.Player, Stat.GlobalCannotCrit, 1);
        ushort source = Equip(f, "Lightning Conduit", "Trap Support");
        var gem = Game.SupportedSkill(f.Player, source);
        var placed = new PlacedSkills.Placed(777, source, gem.Effect, (100, 100), false, 0, 10,
            DamagePacket.Of(DamageType.Lightning, 100, 100), gem.Stats, 0, 0, false, 0);

        uint AddTarget(uint id, int x, int shock)
        {
            var m = new SpawnedMonster("victim", new(x, 100, 0), 0, 0, 1000) { Hostile = true };
            if (shock > 0)
                m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 10, 0, _ => 0, _ => 0, stated: shock);
            f.Player.Area.Monsters[id] = m;
            return id;
        }

        uint unshocked = AddTarget(900, 105, 0);
        uint shocked = AddTarget(901, 107, 20);
        uint distant = AddTarget(902, 180, 40);
        PlacedHit(f, placed);
        int morePerFive = gem.Stats.GetValueOrDefault(Stat.EnergyReleaseDamagePlusPctFinalPer5PctIncreasedDamageTakenFromShockOnTarget);
        Assert.True(morePerFive > 0);
        Assert.Equal(1000u, f.Player.Area.Monsters[unshocked].Life);
        Assert.Equal((uint)Math.Round(1000 - (100 + 4 * morePerFive) * 1.2), f.Player.Area.Monsters[shocked].Life);
        Assert.Equal(0, f.Player.Area.Monsters[shocked].Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 1));
        Assert.Equal(1000u, f.Player.Area.Monsters[distant].Life);
        Assert.Equal(40, f.Player.Area.Monsters[distant].Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, 1));
    }

    sealed class FixedCriticalRoll : Random
    {
        public int Roll { get; set; }
        public override int Next(int maxValue) => Roll;
    }

    static void PlacedHit(MinionUtilityTests.Fixture f, PlacedSkills.Placed placed)
    {
        var method = typeof(Game).GetMethod("PlacedDamageLocked", BindingFlags.Static | BindingFlags.NonPublic)!;
        var records = Activator.CreateInstance(method.GetParameters()[^1].ParameterType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [f.Player, null], null);
        method.Invoke(null, [f.Player, placed, 1d, default(KeyValuePair<uint, SpawnedMonster>), records]);
    }

    [Fact]
    public void Bear_trap_hits_one_nearby_enemy_without_splashing_other_enemies_or_allies()
    {
        using var f = new MinionUtilityTests.Fixture(new FixedCriticalRoll { Roll = 9999 });
        ushort source = Equip(f, "Bear Trap"); var gem = Game.SupportedSkill(f.Player, source);
        var placed = new PlacedSkills.Placed(777, source, gem.Effect, (100, 100), false, 0, 10,
            DamagePacket.Of(DamageType.Physical, 100, 100), gem.Stats, 0, 0, false, 0);
        foreach (var (id, x, hostile) in new[] { (900u, 104, true), (901u, 102, true), (902u, 103, false), (903u, 140, true) })
            f.Player.Area.Monsters[id] = new("victim", new(x, 100, 0), 0, 0, 1000) { Hostile = hostile };
        PlacedHit(f, placed);
        Assert.Equal(900u, f.Player.Area.Monsters[901].Life);
        Assert.Equal(1000u, f.Player.Area.Monsters[900].Life); Assert.Equal(1000u, f.Player.Area.Monsters[902].Life);
        Assert.Equal(1000u, f.Player.Area.Monsters[903].Life);
        var victim = f.Player.Area.Monsters[901];
        Assert.True(victim.Walk.MovementBlocked(2.49));
        Assert.False(victim.Walk.MovementBlocked(2.5));
        Assert.Equal(1, Game.MonsterActionFactor(victim, 1.1));
        Assert.False(victim.Invulnerable);
        victim.Walk.Order(120, 100, 1.5);
        Assert.Equal((102, 100), victim.Walk.Destination);
        Assert.Equal(.2, Game.BearTrapWalkFactor(victim, 2.5), 8);
        Assert.Equal(.6, Game.BearTrapWalkFactor(victim, 4), 8);
        Assert.Equal(1, Game.BearTrapWalkFactor(victim, 5.5));
        Assert.Equal(5, Game.BearTrapRootSeconds(1000, 1000));
        Assert.Equal(.15, Game.BearTrapRootSeconds(10, 1000), 8);
        var packet = DamagePacket.Of(DamageType.Fire, 100, 100);
        victim.TakenFromPlayer = (20, 0, 0);
        Assert.Equal(120, Game.MonsterTakesMitigated(victim, packet, false, 2));
        Assert.Equal(145, Game.MonsterTakesTrapOrMineHit(victim, packet, false, 2));
        Assert.Equal(120, Game.MonsterTakesTrapOrMineHit(victim, packet, false, 5.5));
        victim.Ignites.Add(1, 1, 6);
        Game.InflictedLocked(f.Player, victim, Game.AilmentType.Ignite, 7);
        Game.KeepPerAilmentTypeTakenLocked(f.Player, victim, 10);
        Assert.Equal(130, Game.MonsterTakesMitigated(victim, packet, false, 2));
        Assert.Equal(155, Game.MonsterTakesTrapOrMineHit(victim, packet, false, 2));
        Assert.Equal(130, Game.MonsterTakesTrapOrMineHit(victim, packet, false, 5.5));
        var buffs = Game.MonsterAilmentChangesLocked(f.Player, 1.1);
        Assert.Contains(buffs, p => p.Log == "Bear Trap debuff");
        // The client walks by movement_velocity_+%, so the slow is set on Area.Stats and tracked on the monster.
        Assert.True(victim.MaimedMovementShown);
        Assert.Equal(-80, victim.MaimedMovementShownPct);
        Assert.DoesNotContain(Game.MonsterAilmentChangesLocked(f.Player, 1.2), p => p.Log == "Bear Trap debuff");
        Assert.Contains(Game.MonsterAilmentChangesLocked(f.Player, 2.5), p => p.Log == "Bear Trap debuff changes");
        Assert.Contains(Game.MonsterAilmentChangesLocked(f.Player, 5.5), p => p.Log == "Bear Trap debuff changes");
        Assert.Equal(1, victim.Ailments.WalkFactor);
        var immune = new SpawnedMonster("movement floor", new(100, 100, 20), 0, 0, 1000)
            { EncounterStats = new Dictionary<uint, int> { [Stat.MovementSpeedCannotBeReducedBelowBase] = 1 } };
        Game.BearTrapOnHitLocked(immune, 100, 1, _ => 0, Own);
        Assert.False(immune.Walk.MovementBlocked(1.1));
        Assert.Equal(1, Game.BearTrapWalkFactor(immune, 1.1));
        int Own(uint name) => gem.Stats.GetValueOrDefault(name);
    }

    [Fact]
    public void Icicle_mine_aura_scales_critical_chance_stacks_to_500_cap_and_cleans_up_on_removal()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        var area = player.Area;
        var clock = new ChargedDashTests.HeldClock { At = 10.0 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            const uint nearId = 9801, farId = 9802;
            var near = new SpawnedMonster("near", new(115, 100, 0), 0, 0, 1000) { ObjectId = nearId, Hostile = true };
            var far = new SpawnedMonster("far", new(160, 100, 0), 0, 0, 1000) { ObjectId = farId, Hostile = true };
            area.Monsters[nearId] = near;
            area.Monsters[farId] = far;
            area.Grid.Set(new(nearId), (115, 100));
            area.Grid.Set(new(farId), (160, 100));

            ushort fanningSkill = Equip(f, "Icicle Mine of Fanning");
            var fanning = Game.SupportedSkill(player, fanningSkill);
            Assert.Equal(10, fanning.Stats.GetValueOrDefault(Stat.ColdProjectileMineEnemyCriticalStrikeChancePlusPctAgainstSelf));

            var firstMine = new PlacedSkills.Placed(7001, fanningSkill, fanning.Effect, (100, 100), Mine: true,
                Armed: 10.0, Until: 20.0, DamagePacket.Empty, fanning.Stats, 0, 0, false, 0)
            {
                LandAt = 10.2,
                Landed = false,
            };
            player.Placed.All[firstMine.Id] = firstMine;
            Game.KeepEnemyMineAura(player, firstMine, pyroclast: false);

            // A thrown mine still in flight (Armed <= now < LandAt) does not project enemy auras yet.
            area.Step(1, clock.At);
            area.Zones.Update(moved: true);
            Assert.Equal(0, Game.IcicleMineCriticalChance(near, clock.At));
            Assert.False(area.Buffs.Has(nearId, 1400, firstMine.Id));

            // Once landed and armed, the aura activates within 35-cell base radius, excluding enemies outside it.
            clock.At = 11.0;
            area.Step(2, clock.At);
            area.Zones.Update(moved: false);
            Assert.Equal(10, Game.IcicleMineCriticalChance(near, clock.At));
            Assert.Equal(0, Game.IcicleMineCriticalChance(far, clock.At));
            Assert.True(area.Buffs.Has(nearId, 1400, firstMine.Id));
            Assert.False(area.Buffs.Has(farId, 1400, firstMine.Id));

            ushort fireball = Equip(f, "Fireball");
            int baseCrit = Game.SupportedCriticalChanceFor(player, fireball, release: true);
            var vsGround = Game.SupportedCriticalChanceVsGround(player, fireball, release: true);
            int expected10 = Game.SupportedCriticalChanceFor(player, fireball, release: true, extraIncrease: 10);
            Assert.Equal(expected10, Game.CriticalChanceOn(player, nearId, baseCrit, null, vsGround));
            Assert.Equal(baseCrit, Game.CriticalChanceOn(player, farId, baseCrit, null, vsGround));

            // Distance-ramped arrow critical path also includes Icicle Mine's enemy aura.
            var arrowCrit = new Game.ArrowDistanceCritical(0, 0, default, extra => (int)(500 * (100 + extra) / 100));
            Assert.Equal(550, arrowCrit.On(player, nearId, 0));
            Assert.Equal(500, arrowCrit.On(player, farId, 0));

            // Aura effect scales per-mine value (40 * 1.5 = 60%); overlapping mines cap at 500%.
            Game.RemoveEnemyMineAura(area, firstMine.Id);
            player.Placed.All.Remove(firstMine.Id);
            Assert.Equal(0, Game.IcicleMineCriticalChance(near, clock.At));
            Assert.False(area.Buffs.HasRow(nearId, 1400));

            using (OverrideStat(player, Stat.StormblastIciclePyroclastMineAuraEffectPlusPct, 50))
            {
                ushort sabotageSkill = Equip(f, "Icicle Mine of Sabotage");
                var sabotage = Game.SupportedSkill(player, sabotageSkill);
                Assert.Equal(40, sabotage.Stats.GetValueOrDefault(Stat.ColdProjectileMineEnemyCriticalStrikeChancePlusPctAgainstSelf));
                for (uint i = 0; i < 9; i++)
                {
                    var mine = new PlacedSkills.Placed(7100 + i, sabotageSkill, sabotage.Effect, (100, 100), Mine: true,
                        Armed: 10.6, Until: 20.0, DamagePacket.Empty, sabotage.Stats, 0, 0, false, 0);
                    player.Placed.All[mine.Id] = mine;
                    Game.KeepEnemyMineAura(player, mine, pyroclast: false);
                }
                area.Zones.Update(moved: false);
                Assert.Equal(500, Game.IcicleMineCriticalChance(near, clock.At));
            }

            fireball = Equip(f, "Fireball");
            baseCrit = Game.SupportedCriticalChanceFor(player, fireball, release: true);
            vsGround = Game.SupportedCriticalChanceVsGround(player, fireball, release: true);
            int expected500 = Game.SupportedCriticalChanceFor(player, fireball, release: true, extraIncrease: 500);
            Assert.Equal(expected500, Game.CriticalChanceOn(player, nearId, baseCrit, null, vsGround));

            using (OverrideStat(player, Stat.GlobalCannotCrit, 1))
            {
                int zeroCrit = Game.SupportedCriticalChanceFor(player, fireball, release: false);
                var zeroGround = Game.SupportedCriticalChanceVsGround(player, fireball, release: false);
                Assert.Equal(0, Game.CriticalChanceOn(player, nearId, zeroCrit, null, zeroGround));
            }

            Game.ClearEnemyMineAuras(player);
            player.Placed.All.Clear();
            Assert.Equal(0, Game.IcicleMineCriticalChance(near, clock.At));
            Assert.False(area.Buffs.HasRow(nearId, 1400));
        }
        finally
        {
            Game.ClearEnemyMineAuras(player);
            player.Placed.All.Clear();
            area.Monsters.Remove(9801);
            area.Monsters.Remove(9802);
            area.Grid.Remove(new(9801));
            area.Grid.Remove(new(9802));
            Game.AreaUpdateContext.Value = previous;
        }
    }

    [Fact]
    public async Task Thrown_mine_can_detonate_mid_air_and_skitterbot_does_not_steal_player_detonation()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        var clock = new ChargedDashTests.HeldClock { At = 10.0 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        player.Walk.Teleport(100, 100, clock.At);
        var botId = 9850u;
        try
        {
            ushort skill = Equip(f, "Icicle Mine");
            var supported = Game.SupportedSkill(player, skill);

            // 1. Newly thrown mine (Armed = now, LandAt = now + 0.2) is immediately detonatable mid-air.
            var flying = new PlacedSkills.Placed(7201, skill, supported.Effect, (120, 100), Mine: true,
                Armed: 10.0, Until: 15.2, DamagePacket.Empty, supported.Stats, 0, 0, false, 0)
            {
                LandAt = 10.2,
                Landed = false,
            };
            player.Placed.All[flying.Id] = flying;
            Assert.True(Game.CanDetonateMines(player));
            Game.DetonateMinesLocked(player, clock.At);
            Assert.Equal(10.0, flying.DetonateAt);
            await Game.PlayerMinionsTick(player, clock.At);
            Assert.DoesNotContain(flying.Id, player.Placed.All.Keys);
            Assert.False(Game.CanDetonateMines(player));

            // 2. When a player has already scheduled detonation on a landed mine, a nearby Skitterbot must not steal
            //    and rearm it.
            clock.At = 11.0;
            var botDef = new GolemCatalog.Definition(10825, "SummonSkitterbots", "SkitterCold", "", 0, [], false, false, false);
            var botMonster = new SpawnedMonster("skitter", new(110, 100, 0), 0, 0, 100) { ObjectId = botId, Hostile = false };
            botMonster.Walk.Teleport(110, 100, clock.At);
            player.Reservations.Fighters[botId] = new GolemState.Golem(botId, botMonster, botDef, 0)
            {
                NextOrb = 0,
            };
            var landed = new PlacedSkills.Placed(7202, skill, supported.Effect, (110, 100), Mine: true,
                Armed: 10.0, Until: 16.0, DamagePacket.Empty, supported.Stats, 0, 0, false, 0)
            {
                LandAt = 10.2,
                Landed = true,
            };
            player.Placed.All[landed.Id] = landed;
            Game.DetonateMinesLocked(player, clock.At);
            Assert.Equal(11.0, landed.DetonateAt);
            await Game.PlayerMinionsTick(player, clock.At);
            Assert.DoesNotContain(landed.Id, player.Placed.All.Keys);

            // 3. Removing the mine gem's source retires active placements and publishes a HUD roster removal.
            var unequipped = new PlacedSkills.Placed(7203, skill, supported.Effect, (110, 100), Mine: true,
                Armed: 10.0, Until: 20.0, DamagePacket.Empty, supported.Stats, 0, 0, false, 0)
            {
                LandAt = 10.2,
                Landed = true,
            };
            player.Placed.All[unequipped.Id] = unequipped;
            player.Placed.DetonationPublished = true;
            player.Minions.OutputQueue.Clear();
            Game.RetireDirectMinionSourcesLocked(player,
                [new Game.PlayerSkillSource(skill, supported.Effect, "IcicleMine", 1, 0, 0, default, null, null, null, true)]);
            Assert.DoesNotContain(unequipped.Id, player.Placed.All.Keys);
            Assert.False(player.Placed.DetonationPublished);
            byte[] expectedRosterRemoval = InstanceEntities.PlayerMinionsChange(player.Id,
                [new(unequipped.Id, 0, 12)], canDetonateMines: false);
            Assert.Contains(player.Minions.OutputQueue, entry => entry.WorldId == player.Id
                && entry.Packet.SequenceEqual(expectedRosterRemoval));
        }
        finally
        {
            player.Reservations.Fighters.Remove(botId);
            player.Placed.All.Clear();
            player.Placed.Leaving.Clear();
            Game.ClearEnemyMineAuras(player);
            Game.AreaUpdateContext.Value = previous;
        }
    }
}
