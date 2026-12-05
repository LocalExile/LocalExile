using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class HitAndKillRecoveryTests
{
    static Dictionary<uint, int> With(params (string Name, int Value)[] stats) =>
        stats.ToDictionary(s => Stat.Of(s.Name), s => s.Value);

    static readonly Dictionary<uint, int> GainRaw = new()
    {
        [Stat.BaseLifeGainPerTarget] = 44, [Stat.ManaGainPerTarget] = 3, [Stat.EnergyShieldGainPerTarget] = 2,
    };
    static readonly Dictionary<uint, int> GainWeapon = new()
    {
        [Stat.LocalLifeGainPerTarget] = 5, [Stat.LocalManaGainPerTarget] = 1, [Stat.LocalLifeAndManaGainPerTarget] = 10,
    };

    // Culling Strike, gain on hit and Life Recoup: what each source gives, and the hit that applies it.
    [Fact]
    public void Hits_cull_gain_and_recoup_by_their_stats()
    {
        // Culling Strike: the threshold comes from the character and the skill.
        Assert.Equal(default, Game.Cull.Of(null, null, critical: true, spell: true));
        // The support: its implicit stat and its quality's life recovery.
        Assert.Equal(new Game.Cull(10, 2), Game.Cull.Of(null,
            With(("kill_enemy_on_hit_if_under_10%_life", 1), ("recover_%_maximum_life_on_cull", 2)), false, false));
        var crits = With(("crits_have_culling_strike", 1));
        Assert.Equal(0, Game.Cull.Of(crits, null, critical: false, spell: false).Threshold);
        Assert.Equal(10, Game.Cull.Of(crits, null, critical: true, spell: false).Threshold);
        var spells = With(("spells_have_culling_strike", 1));
        Assert.Equal(0, Game.Cull.Of(spells, null, critical: false, spell: false).Threshold);
        Assert.Equal(10, Game.Cull.Of(spells, null, critical: false, spell: true).Threshold);
        var tincture = With(("culling_strike_with_tinctured_weapons", 1), ("tincture_applied", 1));
        Assert.Equal(10, Game.Cull.Of(tincture, null, critical: false, spell: false).Threshold);
        Assert.Equal(0, Game.Cull.Of(tincture, null, critical: false, spell: false, weaponHit: false).Threshold);
        Assert.Equal(20, Game.Cull.Of(With(("kill_enemy_on_hit_if_under_20%_life", 1)),
            With(("kill_enemy_on_hit_if_under_10%_life", 1)), false, false).Threshold);

        // A hit that leaves the enemy at the threshold kills it.
        {
            var player = new Player(new(1, "cull", 300, 300, 100, 100, null, []), 1, 1)
            {
                Pools = new(1, 1000, 100, 2, 0), PlayerLife = 500,
            };
            var cull = new Game.Cull(10, 2);
            SpawnedMonster Monster(MonsterModSet? mods = null) => new("cull target", new(100, 100, 0), 0, 0, 1000)
                { Mods = mods ?? MonsterModSet.None };

            var above = Monster();
            Assert.Equal(101u, Game.TakeOwnerHitLocked(player, above, 899, cull).Life);
            Assert.Equal(500u, player.PlayerLife);

            var at = Monster();
            Assert.Equal(0u, Game.TakeOwnerHitLocked(player, at, 900, cull).Life);
            Assert.Equal(520u, player.PlayerLife);   // 2% of 1000 maximum Life

            var immune = Monster(new([], [], new(new Dictionary<uint, int> { [Stat.ImmuneToCullingStrike] = 1 })));
            Assert.Equal(100u, Game.TakeOwnerHitLocked(player, immune, 900, cull).Life);
            Assert.Equal(100u, Game.TakeOwnerHitLocked(player, Monster(), 900, default).Life);

            // The default melee producer calls this shared hit commit directly; generic area/projectile consumers
            // additionally call ApplyMonsterHitLocked. Both must record only the direct hit's excess Life damage.
            var genericOverkill = Monster();
            Assert.NotNull(Game.ApplyMonsterHitLocked(player, genericOverkill, 1500));
            Assert.Equal(500, genericOverkill.Overkill);
            var meleeOverkill = Monster();
            Assert.Equal(0u, Game.TakeOwnerHitLocked(player, meleeOverkill, 1500, default).Life);
            Console.WriteLine($"#504 shared hit overkill generic={genericOverkill.Overkill} defaultMelee={meleeOverkill.Overkill} expected=500");
            Assert.Equal(500, meleeOverkill.Overkill);
            var exactKill = Monster();
            Assert.Equal(0u, Game.TakeOwnerHitLocked(player, exactKill, 1000, default).Life);
            Assert.Equal(0, exactKill.Overkill);
            var culled = Monster();
            Assert.Equal(0u, Game.TakeOwnerHitLocked(player, culled, 900, cull).Life);
            Assert.Equal(0, culled.Overkill);
            var pacifist = Monster();
            Assert.Equal(1u, Game.TakeOwnerHitLocked(player, pacifist, 5000, new(0, 0, CannotKill: true)).Life);
            Assert.Equal(0, pacifist.Overkill);
            var protectedTarget = Monster();
            protectedTarget.KingGrace = true;
            Assert.Equal(1000u, Game.TakeOwnerHitLocked(player, protectedTarget, 5000, default).Life);
            Assert.Equal(0, protectedTarget.Overkill);
        }

        var explosionStats = new Dictionary<uint, int> { [Stat.EnfeebleDamagePlusPctFinal] = -20 };
        var explosionHit = Game.CorpseExplosionHit(1000, 10, explosionStats.GetValueOrDefault, new());
        Assert.Equal(80d, Game.CorpseExplosionRolls(explosionStats).RollOutgoingHit(explosionHit, new Random(2)).MinTotal);
        explosionStats[Stat.PctChanceToDeal150PctAreaDamagePlusPctFinal] = 100;
        Assert.Equal(120d, Game.CorpseExplosionRolls(explosionStats).RollOutgoingHit(explosionHit, new Random(2)).MinTotal);

        // Corpse life and a marked target's added physical range vary within the same cast. Both also
        // contribute to pending chaos gain. Only the originating physical share should change.
        var corpseStats = With(("global_minimum_added_physical_damage", 3), ("global_maximum_added_physical_damage", 5),
            ("global_minimum_added_fire_damage", 7), ("global_maximum_added_fire_damage", 11),
            ("physical_damage_+%", 35), ("fire_damage_+%", 43), ("area_damage_+%", 17),
            ("%_chance_to_gain_100%_non_chaos_damage_to_add_as_chaos_damage", 55));
        var conversion = new DamageConversion().Add(DamageType.Physical, DamageType.Cold, 60)
            .Add(DamageType.Cold, DamageType.Fire, 50).AddGain(DamageType.Physical, DamageType.Chaos, 15);
        var cast = new Game.WarcryCorpseDamage(corpseStats.GetValueOrDefault, conversion);
        foreach (var physical in new DamageRange[] { new(50, 50), new(183.25, 190.5), new(0, 0) })
        {
            var raw = DamageStats.AddGlobalBaseDamage(DamagePacket.Of(DamageType.Physical, physical), corpseStats.GetValueOrDefault);
            var expected = PlayerHitDamage.Resolve(raw, corpseStats.GetValueOrDefault, conversion, spell: false, area: true, secondary: true);
            var actual = cast.Hit(physical);
            foreach (var type in DamageTypes.ConversionOrder)
            {
                Assert.Equal(raw[type], cast.PoisonBase(physical)[type]);
                Assert.Equal(expected[type].Min, actual[type].Min, 9);
                Assert.Equal(expected[type].Max, actual[type].Max, 9);
            }
            Assert.True(expected.PendingChaosGain.Min > 0);
            Assert.Equal(expected.PendingChaosGain.Min, actual.PendingChaosGain.Min, 9);
            Assert.Equal(expected.PendingChaosGain.Max, actual.PendingChaosGain.Max, 9);
        }

        var bifurcated = new Dictionary<uint, int> { [Stat.SpellCriticalStrikesBifurcate] = 1 };
        static Player CriticalSource() => new(new(1, "secondary crit", 300, 300, 100, 100, null, []), 1, 1)
            { CriticalRandom = new Random(1) };
        // At 20%, the first roll (2486) misses and the second (1107) succeeds. Only the spell gets both.
        Assert.True(Game.RollCriticalStrike(CriticalSource(), 2000, attack: false, playerStats: bifurcated));
        Assert.False(Game.RollSecondaryCriticalStrike(CriticalSource(), 2000, bifurcated));

        var explosionLeech = Game.SecondaryHitLeechSources(new Dictionary<uint, int>
        {
            [Stat.BaseManaLeechFromFireDamagePermyriad] = 200, [Stat.EnergyShieldLeechFromAnyDamagePermyriad] = 300,
            [Stat.BaseEnergyShieldLeechFromSpellDamagePermyriad] = 1000, [Stat.BaseLifeLeechFromAttackDamagePermyriad] = 1000,
        });
        Assert.NotNull(explosionLeech);
        Assert.Equal((0d, 2d, 3d), explosionLeech.Amounts(DamagePacket.Of(DamageType.Fire, 100, 100), 100));
        Assert.Equal(100, Game.SecondaryHitLeechSources(With(("life_leech_permyriad_vs_cursed_enemies", 100)))?.LifeLeechVsCursed);

        // Gain per enemy hit comes from attacks and their weapon.
        Assert.Equal((59, 14, 2), LeechSources.From(GainRaw.GetValueOrDefault, attack: true, GainWeapon.GetValueOrDefault).GainOnHit);
        Assert.Equal((44, 3, 2), LeechSources.From(GainRaw.GetValueOrDefault, attack: true).GainOnHit);
        Assert.Equal(default, LeechSources.From(GainRaw.GetValueOrDefault, attack: false, GainWeapon.GetValueOrDefault).GainOnHit);

        // Every enemy hit grants its gain at once.
        {
            var player = new Player(new(1, "gain", 300, 300, 100, 100, null, []), 1, 1)
            {
                Pools = new(1, 1000, 100, 2, 0), PlayerLife = 900, PlayerMana = 50,
            };
            var sources = LeechSources.From(GainRaw.GetValueOrDefault, attack: true, GainWeapon.GetValueOrDefault);
            var first = new SpawnedMonster("first", new(100, 100, 0), 0, 0, 100);
            var second = new SpawnedMonster("second", new(100, 100, 0), 0, 0, 100);
            // A hit that deals no damage still hits: the gain does not scale with damage.
            Game.LeechOnHitLocked(player, first, DamagePacket.Empty, 0, sources);
            Game.LeechOnHitLocked(player, second, DamagePacket.Empty, 0, sources);
            Assert.Equal(1000u, player.PlayerLife);   // 900 + 2 × 59, capped at maximum Life
            Assert.Equal(78u, player.PlayerMana);
            Assert.True(Game.LeechOf(player).InstantLifeChanged && Game.LeechOf(player).InstantManaChanged);
            Game.LeechOnHitLocked(player, new("dead", new(100, 100, 0), 0, 0, 100) { Dead = true }, DamagePacket.Empty, 0, sources);
            Assert.Equal(78u, player.PlayerMana);
        }

        // Life Recoup: a share of each hit's damage taken, raised by the Life recovery rate, recovered evenly over the
        // 4 s after the hit (3 s with Nine Lives); overlapping hits keep their own ends.
        {
            static Func<uint, int> Get(params (string Name, int Value)[] stats) =>
                name => stats.FirstOrDefault(s => Stat.Of(s.Name) == name).Value;
            var hit = DamagePacket.Of(DamageType.Fire, 100, 100).Add(DamageType.Physical, new(50, 50));
            const string All = "damage_taken_goes_to_life_over_4_seconds_%";
            Assert.Equal(40, Game.LifeRecoupOf(Get((All, 10), ("fire_damage_taken_goes_to_life_over_4_seconds_%", 20),
                ("physical_damage_taken_recouped_as_life_%", 10)), hit), 9);
            Assert.Equal(0, Game.LifeRecoupOf(Get(), hit), 9);
            Assert.Equal(22.5, Game.LifeRecoupOf(Get((All, 10), ("life_recovery_rate_+%", 50)), hit), 9);
            Assert.Equal(0, Game.LifeRecoupOf(Get((All, 10), ("cannot_recover_life", 1)), hit), 9);
            Assert.Equal(4, Game.LifeRecoupSeconds(Get()));
            Assert.Equal(3, Game.LifeRecoupSeconds(Get(("recoup_effects_apply_over_3_seconds_instead", 1))));
            Assert.Equal(3, Game.LifeRecoupSeconds(Get(("recoup_life_effects_apply_over_3_seconds_instead", 1))));

            var life = new RecoupRecovery();
            life.Add(10, 40, 4);
            life.Add(12, 20, 4);
            Assert.Equal(10, life.Take(11), 9);
            Assert.Equal(25, life.Take(13), 9);
            Assert.Equal(25, life.Take(20), 9);
            Assert.Equal(0, life.Take(21), 9);
            life.Add(30, 8, 4);
            Assert.Equal(0, life.Take(29), 9);
            Assert.Equal(8, life.Take(34), 9);
        }
    }

    // Recovery on kill (with the corpse's ailments) and Onslaught on kill: what each source gives, and the kill that
    // applies it.
    [Fact]
    public void Kills_recover_and_grant_onslaught_by_their_stats()
    {
        // Kill recovery comes from flat, per-level and percent stats, and from the corpse's ailments.
        var raw = new Dictionary<uint, int>
        {
            [Stat.BaseLifeGainedOnEnemyDeath] = 10, [Stat.LifeGainedOnEnemyDeathPerLevel] = 1,
            [Stat.RecoverPctMaximumLifeOnKill] = 3, [Stat.BaseManaGainedOnEnemyDeath] = 4,
            [Stat.ManaGainedOnEnemyDeathPerLevel] = 2, [Stat.EnergyShieldGainedOnEnemyDeathPerLevel] = 3,
            [Stat.RecoverPctMaximumManaOnKill] = 2, [Stat.MaximumManaPctGainedOnKill] = 1,
            [Stat.BaseEnergyShieldGainedOnEnemyDeath] = 7, [Stat.RecoverEnergyShieldPctOnKill] = 5,
            [Stat.LifeGainedOnKillingIgnitedEnemies] = 20, [Stat.RecoverPctMaximumLifeOnKillingChilledEnemy] = 1,
            [Stat.GainXEnergyShieldOnKillingShockedEnemy] = 9, [Stat.RecoverXManaOnKillingFrozenEnemy] = 6,
        };
        KillRecovery RecoveryAtLevel20()
        {
            var recovery = KillRecovery.From(raw.GetValueOrDefault, 20, ItemEffectRules.Current);
            Assert.Equal(KillRecovery.From(raw.GetValueOrDefault, 20), recovery);
            return recovery;
        }
        var k = RecoveryAtLevel20();
        var plain = new KillRecovery(30, 3, 44, 3, 67, 5);
        Assert.Equal(plain, k.For(false, false, false, false));
        Assert.Equal(plain with { Life = 50 }, k.For(true, false, false, false));
        Assert.Equal(plain with { LifePct = 4 }, k.For(false, true, false, false));
        Assert.Equal(plain with { EnergyShield = 76 }, k.For(false, false, true, false));
        Assert.Equal(plain with { Mana = 50 }, k.For(false, false, false, true));
        Assert.Equal(new KillRecovery(50, 4, 50, 3, 76, 5), k.For(true, true, true, true));
        raw[Stat.CannotRecoverLife] = 1;
        raw[Stat.CannotRecoverEnergyShield] = 1;
        Assert.Equal(new KillRecovery(0, 0, 50, 3, 0, 0), RecoveryAtLevel20().For(true, true, true, true));
        raw[Stat.LifeGainedOnEnemyDeathPerLevel] = -2;
        Assert.Equal(-30, RecoveryAtLevel20().Life); // A recovery block still permits a net Life loss.

        // A kill recovers at once by the corpse's ailments, and a dead player gains nothing.
        {
            var player = new Player(new(1, "kill", 300, 300, 100, 100, null, []), 1, 1)
            {
                Pools = new(10, 1049, 150, 2, 0, EnergyShield: 101), PlayerLife = 500, PlayerMana = 50,
            };
            player.EnergyShield.SetMaximum(101, refill: false);
            var stats = new Dictionary<uint, int>
            {
                [Stat.BaseLifeGainedOnEnemyDeath] = 10, [Stat.RecoverPctMaximumLifeOnKill] = 2,
                [Stat.RecoverPctMaximumManaOnKill] = 1, [Stat.MaximumManaPctGainedOnKill] = 1,
                [Stat.BaseEnergyShieldGainedOnEnemyDeath] = 7, [Stat.RecoverEnergyShieldPctOnKill] = 5,
                [Stat.LifeGainedOnKillingIgnitedEnemies] = 7, [Stat.RecoverPctMaximumLifeOnKillingChilledEnemy] = 1,
                [Stat.GainXEnergyShieldOnKillingShockedEnemy] = 9, [Stat.RecoverXManaOnKillingFrozenEnemy] = 4,
            };
            Game.ConfigureLeech(player, stats.GetValueOrDefault, onLowLife: false);
            Assert.Equal(KillRecovery.From(stats.GetValueOrDefault, 10), Game.LeechOf(player).OnKill);
            var corpse = new SpawnedMonster("kill", new(100, 100, 0), 0, 0, 100);
            double now = Game.ProjectileWorldTime(player);
            corpse.Ailments.ShockOnKill(now, _ => 0, _ => 0);
            Assert.True(corpse.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0);
            Assert.False(corpse.Ailments.ShockedAtDeath(now));
            Game.RecoverOnKill(player, corpse);
            Assert.Equal(530u, player.PlayerLife);   // floor(10 + 2% of 1049)
            Assert.Equal(53u, player.PlayerMana);    // Two 1% sources recover 3 from 150 maximum Mana.
            Assert.Equal(12u, player.EnergyShield.Current); // A shock first applied to the corpse grants no extra ES.
            Assert.True(Game.LeechOf(player).InstantLifeChanged && Game.LeechOf(player).InstantManaChanged);
            corpse.Ailments.Shatter();             // a shattered kill was of a frozen enemy
            corpse.Ignites.Clear(burnt: true);     // and its ignite's last tick killed it
            Game.RecoverOnKill(player, corpse);
            Assert.Equal(567u, player.PlayerLife);   // 530 + floor(10 + 7 + 2% of 1049)
            Assert.Equal(60u, player.PlayerMana);    // 53 + 4 for the frozen enemy + 3 from maximum Mana
            Assert.Equal(24u, player.EnergyShield.Current);

            var chilledAndShocked = new SpawnedMonster("elemental kill", new(100, 100, 0), 0, 0, 100);
            chilledAndShocked.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 4, now, _ => 0, _ => 0);
            chilledAndShocked.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now, _ => 0, _ => 0);
            Game.RecoverOnKill(player, chilledAndShocked);
            Assert.Equal(608u, player.PlayerLife);   // 567 + 10 + floor(3% of 1049), rounding the two percentages together.
            Assert.Equal(63u, player.PlayerMana);
            Assert.Equal(45u, player.EnergyShield.Current); // 24 + 12 + 9 for shock present at death.

            stats[Stat.MaximumLifePctLostOnKill] = 1;
            stats[Stat.MaximumEnergyShieldPctLostOnKill] = 20;
            Game.ConfigureLeech(player, stats.GetValueOrDefault, onLowLife: false);
            player.PlayerLife = player.PlayerMaxLife;
            player.EnergyShield.SetMaximum(101, refill: true);
            Game.RecoverOnKill(player, corpse);
            Assert.Equal(1039u, player.PlayerLife);        // Life recovery caps at 1049 before the loss of 10.
            Assert.Equal(93u, player.EnergyShield.Current); // ES loses 20 before recovering 12.

            player.PetrifiedBlood.Activate(1, 2, 81, 40, 40, manaPercent: 4000, lowLifeThresholdPct: 50, buff: 7, now: 0);
            player.PlayerMana = 89;
            Game.RecoverOnKill(player, corpse);
            Assert.Equal(90u, player.PlayerMana);    // 40% of maximum Mana is reserved.
            player.PlayerLife = 0;
            Game.RecoverOnKill(player, corpse);
            Assert.Equal(0u, player.PlayerLife);
            Assert.Equal(90u, player.PlayerMana);
        }

        // Each Onslaught-on-kill stat rolls its own duration, and a gain never shortens a longer one.
        {
            var rolls = new Dictionary<uint, int>
            {
                [Stat.ChanceToGainOnslaughtOnKillPct] = 10, [Stat.ChanceToGainOnslaughtOnKillFor10SecondsPct] = 100,
            };
            Assert.Equal([(10, 4.0), (100, 10.0)], KillOnslaught.From(rolls.GetValueOrDefault));
            rolls[Stat.OnslaughtTimeGrantedOnKillMs] = 6000;
            rolls[Stat.OnslaughtBuffDurationOnKillMs] = 8000;       // Maraketh: always, for 8 s
            Assert.Equal([(10, 6.0), (100, 8.0), (100, 10.0)], KillOnslaught.From(rolls.GetValueOrDefault));

            var o = new KillOnslaught { Rolls = [(100, 4.0)] };
            Assert.True(o.Kill(0, new Random(1)));
            Assert.Equal(4, o.Until);
            Assert.True(o.Kill(3, new Random(1)));       // 1 s left: a new 4 s gain lengthens it
            Assert.Equal(7, o.Until);
            o.Rolls = [(100, 4.0)];
            o.Until = 20;
            Assert.False(o.Kill(10, new Random(1)));     // 10 s left: a 4 s gain does not shorten it
            Assert.Equal(20, o.Until);
            Assert.False(new KillOnslaught { Rolls = [] }.Kill(0, new Random(1)));
        }

        // A kill's Onslaught applies once the client is told, and counts once with a flask's.
        {
            var player = new Player(new(1, "onslaught", 300, 300, 100, 100, null, []), 1, 1)
            {
                Pools = new(10, 1000, 200, 2, 0), PlayerLife = 500,
            };
            Game.KillOnslaughtOf(player).Rolls = [(100, 4.0)];
            Assert.True(Game.OnslaughtOnKill(player));
            Assert.Empty(Game.KillOnslaughtSources(player, _ => 0));    // not until the client has the buff
            var o = Game.KillOnslaughtOf(player);
            double now = o.Until - 4;                                // granted for 4 s at the kill
            Assert.Equal(((ushort)0, (double?)4, true), o.Present(now, alive: true, hidden: false));
            o.Buff = 9;
            Assert.Null(o.Present(now + 1, alive: true, hidden: false));               // nothing new to send
            Assert.Equal(((ushort)9, (double?)null, false), o.Present(now + 1, alive: true, hidden: true)); // a flask's shows
            var kill = Game.KillOnslaughtSources(player, name => name == Stat.OnslaughtEffectPlusPct ? 50 : 0).ToList();
            Assert.Equal(["attack_speed_+%", "base_cast_speed_+%", "base_movement_velocity_+%"], kill.Select(s => Program.Stats.Name(s.Stat)));
            Assert.All(kill, s => Assert.Equal(30, s.Value));      // 20% at 50% increased effect
            // A Silver Flask's Onslaught at 80% more flask effect is the same buff: the stronger counts, once.
            var flask = UtilityFlasks.OnslaughtSources(Program.Items.Onslaught!, 1.8);
            Assert.All(UtilityFlasks.Strongest(kill.Concat(flask)), s => Assert.Equal(36, s.Value));
            Assert.Equal(3, UtilityFlasks.Strongest(kill.Concat(flask)).Count);
            Assert.Equal(((ushort)0, (double?)null, true), o.Present(now + 2, alive: false, hidden: true)); // death ends it
            Assert.False(o.Applied);
            Assert.Empty(Game.KillOnslaughtSources(player, _ => 0));
        }
    }
}
