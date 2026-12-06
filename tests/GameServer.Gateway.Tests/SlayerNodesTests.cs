using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class SlayerNodesTests
{
    static Func<uint, int> With(params (uint Name, int Value)[] stats)
    {
        var values = stats.ToDictionary(s => s.Name, s => s.Value);
        return name => values.GetValueOrDefault(name);
    }

    static Dictionary<uint, int> Keyed(params (uint Name, int Value)[] stats) =>
        stats.ToDictionary(s => s.Name, s => s.Value);

    // The Slayer's ordinary nodes with a consumer of their own (Agents/docs/game/slayer.md), by the values PassiveSkills
    // gives them: Overwhelm +10 per nearby enemy up to +100 and the client's -30 aura on monsters, Impact 5% area per kill
    // up to 50%, Bane of Legends' 20% and 10% more, Endless Hunger's 20% overkill leech, attack speed and defences while
    // leeching, Brutal Fervour's 10% reduced damage taken while leeching and Masterful Form.
    [Fact]
    public void Slayer_nodes_follow_their_stats_and_the_clients_caps()
    {
        // Overwhelm: min(100, X x nearby), unbounded below (client 0x14276e1f0).
        Assert.Equal(0, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10))));
        Assert.Equal(70, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 7))));
        Assert.Equal(100, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 15))));
        Assert.Equal(-30, Slayer.CritMultiplierFromNearby(With((Slayer.CritPerNearbyEnemy, -10), (Slayer.NearbyEnemies, 3))));
        // ... and it reaches both the attack and the spell multiplier of the pools.
        var bonus = Game.PassiveBonus(Keyed((Slayer.CritPerNearbyEnemy, 10), (Slayer.NearbyEnemies, 4)), new WeaponProfile(),
            AttributeModifiers.FromWide(_ => 0));
        Assert.Equal(40, bonus.CriticalStrikeMultiplier);
        Assert.Equal(40, bonus.SpellCriticalStrikeMultiplier);

        // Impact: min(50, X x killed recently) (client 0x14274c820).
        Assert.Equal(15, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 5), (Slayer.EnemiesKilledRecently, 3))));
        Assert.Equal(50, Slayer.AreaFromKills(With((Slayer.AreaPerEnemyKilled, 5), (Slayer.EnemiesKilledRecently, 40))));
        // The tick's counts stop where the capped products do, so a count past the cap resends nothing.
        Assert.Equal(10, Slayer.UpToCap(15, 10, 100));
        Assert.Equal(7, Slayer.UpToCap(7, 10, 100));
        Assert.Equal(17, Slayer.UpToCap(40, 3, 50));
        var solaris = Keyed((Stat.PhysicalDamageReductionPctIfOnlyOneEnemyNearby, 6));
        Assert.False(Slayer.NearbyEffectsChanged(0, 12, 0, solaris));
        Assert.True(Slayer.NearbyEffectsChanged(2, 1, 0, solaris));
        Assert.False(Slayer.NearbyEffectsChanged(1, 1, 0, solaris));
        var fivePlus = Keyed((Stat.AdditionalBlockPctWith5OrMoreNearbyEnemies, 6));
        Assert.False(Slayer.NearbyEffectsChanged(0, 4, 0, fivePlus));
        Assert.True(Slayer.NearbyEffectsChanged(4, 5, 0, fivePlus));
        Assert.False(Slayer.NearbyEffectsChanged(20, 5, 0, fivePlus));
        var cappedSpeed = Keyed((Stat.AttackAndCastSpeedPlusPctPerNearbyEnemyUpTo30Pct, 6));
        Assert.False(Slayer.NearbyEffectsChanged(5, 14, 0, cappedSpeed));
        Assert.True(Slayer.NearbyEffectsChanged(5, 4, 0, cappedSpeed));
        foreach (uint stat in new[] { Stat.PhysicalDamageReductionPctPerNearbyEnemy, Stat.MovementSpeedPlusPctPerNearbyEnemy })
        {
            var lunaris = Keyed((stat, 1));
            Assert.True(Slayer.NearbyEffectsChanged(7, 8, 0, lunaris));
            Assert.False(Slayer.NearbyEffectsChanged(8, 13, 0, lunaris));
            Assert.True(Slayer.NearbyEffectsChanged(8, 13, 10, lunaris)); // Overwhelm still changes up to ten enemies.
            Assert.True(Slayer.NearbyEffectsChanged(12, 13, -10, lunaris)); // A negative product has no lower cap.
        }
        var state = new Slayer.State();
        foreach (double at in new[] { 0.0, 1, 3.9 }) state.Kills.Enqueue(at);
        Assert.Equal(3, state.KilledWithin(3.95));
        Assert.Equal(2, state.KilledWithin(4));   // "recently" is four seconds

        // Bane of Legends: 20% more against a unique, 10% more after a kill, each its own multiplier.
        var bane = With((Slayer.MoreVsUnique, 20), (Slayer.MoreIfKilledRecently, 10), (Slayer.HaveKilledRecently, 1));
        Assert.Equal(1.32, Slayer.DamageMore(bane, uniqueTarget: true), 9);
        Assert.Equal(1.1, Slayer.DamageMore(bane, uniqueTarget: false), 9);
        Assert.Equal(1, Slayer.DamageMore(With((Slayer.MoreIfKilledRecently, 10)), uniqueTarget: false));

        // Endless Hunger: 20% of what the hit deals beyond the target's Life, nothing for a hit that does not kill.
        var leech = LeechSources.From(With((Stat.LifeLeechOnOverkillDamagePct, 20)), attack: true);
        Assert.Equal(100, leech.OverkillLife(1000, 500), 9);
        Assert.Equal(0, leech.OverkillLife(400, 500));

        // While leeching: 10% reduced damage taken, cannot be stunned, unaffected by bleeding; nothing otherwise.
        var taken = With((Stat.DamageTakenPlusPctWhileLeeching, -10), (Stat.BaseDamageTakenPlusPct, 5));
        Assert.Equal(5, PlayerDamageTaken.IncreasedPct(DamageType.Physical, false, taken));
        Assert.Equal(-5, PlayerDamageTaken.IncreasedPct(DamageType.Physical, false,
            With((Stat.DamageTakenPlusPctWhileLeeching, -10), (Stat.BaseDamageTakenPlusPct, 5), (Stat.IsLeeching, 1))));
        foreach (bool leeching in new[] { false, true })
        {
            var stats = Keyed((Stat.CannotBeStunnedWhileLeeching, 1), (Stat.UnaffectedByBleedingWhileLeeching, 1),
                (Stat.IsLeeching, leeching ? 1 : 0));
            Game.WithLeechingDefences(new PlainStatMap(stats));
            Assert.Equal(leeching ? 1 : 0, stats.GetValueOrDefault(Stat.CannotBeStunned));
            Assert.Equal(leeching ? 1 : 0, stats[Stat.VirtualUnaffectedByBleeding]);
            // Endless Hunger's flag no longer turns the stun check off: the player is stunned only when not leeching.
            Assert.DoesNotContain(stats, s => s.Value != 0 && PlayerHitRecovery.UnsupportedStat(s.Key));
            double chance = PlayerHitRecovery.Chance(1000, 3000,
                name => stats.GetValueOrDefault(name));
            Assert.Equal(leeching, chance == 0);
        }

        // Masterful Form: the endurance maximum is the frenzy one (3 + 1), whatever its own stats say.
        var charges = ChargePanelStats.Compute(With((Stat.MaxFrenzyCharges, 1), (Stat.MaxEnduranceCharges, 2),
            (ChargePanelStats.EnduranceEqualsFrenzy, 1)));
        Assert.Equal(4, charges.Single(c => c.Stat == Stat.VirtualMaximumEnduranceCharges).Value);
        Assert.Equal(5, ChargePanelStats.Compute(With((Stat.MaxEnduranceCharges, 2)))
            .Single(c => c.Stat == Stat.VirtualMaximumEnduranceCharges).Value);
    }

    [Fact]
    public async Task Attack_mastery_close_range_attack_speed_counts_only_visible_living_hostiles_within_20_cells()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.Connection.PlayerSent = true;
        player.Walk.Teleport(100, 100, Game.AreaTime(player));
        using var slayerHook = GameEvents.PlayerStatSources.Add("Game", Slayer.PlayerStats);
        // Allocate real Attack Mastery (Attack5: node 45372, HASH16 11938 -> 5% increased Attack Speed per Enemy in Close Range).
        player.Character.Passives.Add(45372);
        player.Character.MasteryEffects[45372] = 11938;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Game.StepPlayerStats(player);
        int baseSpeed = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct);
        int baseMainHand = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.MainHandAttackSpeedPlusPct);
        Assert.Equal(5, Game.PlayerStatValues(player).GetValueOrDefault(Slayer.AttackSpeedPerCloseEnemy));

        var m1 = new SpawnedMonster("close-15", new(115, 100, 0), 0, 0, 100) { Hostile = true };
        var m2 = new SpawnedMonster("close-20", new(120, 100, 0), 0, 0, 100) { Hostile = true };
        var far = new SpawnedMonster("far-21", new(121, 100, 0), 0, 0, 100) { Hostile = true };
        var hidden = new SpawnedMonster("hidden-5", new(105, 100, 0), 0, 0, 100) { Hostile = true, WorldHidden = true };
        player.Area.Monsters[0x8101] = m1;
        player.Area.Monsters[0x8102] = m2;
        player.Area.Monsters[0x8103] = far;
        player.Area.Monsters[0x8104] = hidden;

        await Slayer.Tick(player);
        Assert.Equal(2, Slayer.Of(player).Close);
        var stats2 = Game.CharacterPlayerStats(player);
        Assert.Equal(baseSpeed + 10, stats2.GetValueOrDefault(Stat.AttackSpeedPlusPct));
        Assert.Equal(baseMainHand + 10, stats2.GetValueOrDefault(Stat.MainHandAttackSpeedPlusPct));

        m1.Dead = true; m1.Life = 0;
        await Slayer.Tick(player);
        Assert.Equal(1, Slayer.Of(player).Close);
        Assert.Equal(baseSpeed + 5, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct));

        player.PlayerLife = 0;
        await Slayer.Tick(player);
        Assert.Equal(0, Slayer.Of(player).Close);
        Assert.Equal(baseSpeed, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct));

        player.PlayerLife = 1000;
        uint nearbyStat = 0;
        using var nearbySource = GameEvents.PlayerStatSources.Add("Game", (owner, sources) =>
            owner == player && nearbyStat != 0 ? new Dictionary<uint, int>(sources) { [nearbyStat] = 1 } : sources);
        void SetNearbyStat(uint stat)
        {
            nearbyStat = stat;
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Game.StepPlayerStats(player);
        }
        // Losing the last nearby reader clears the published count even while the monsters stay in range.
        SetNearbyStat(Stat.PhysicalDamageReductionPctPerNearbyEnemy);
        await Slayer.Tick(player);
        Assert.Equal(2, Slayer.Of(player).Nearby);
        SetNearbyStat(0);
        await Slayer.Tick(player);
        Assert.Equal(0, Slayer.Of(player).Nearby);
        Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Slayer.NearbyEnemies));

        // Leaving close range publishes two nearby enemies. Death must clear those two even though neither count grants block.
        SetNearbyStat(Stat.AdditionalBlockPctWith5OrMoreNearbyEnemies);
        player.Walk.Teleport(95, 100, Game.AreaTime(player));
        await Slayer.Tick(player);
        Assert.Equal(2, Slayer.Of(player).Nearby);
        Assert.Equal(0, Slayer.Of(player).Close);
        player.PlayerLife = 0;
        await Slayer.Tick(player);
        Assert.Equal(0, Slayer.Of(player).Nearby);
    }
}
