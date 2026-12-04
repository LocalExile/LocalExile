using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class KeystoneAndUniqueGoalTests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    static Player MakePlayer(uint id, int x, int y, uint maxLife = 1000, uint maxMana = 500)
    {
        var instance = new InstanceState();
        var layout = new AreaLayout(1, "goal1-test", 400, 400, x, y, null, []);
        var player = new Player(layout, id, 1)
        {
            Pools = new(1, maxLife, maxMana, 2, 0),
            PlayerLife = maxLife,
            PlayerMana = maxMana,
            Instance = instance,
        };
        player.Connection.PlayerSent = true;
        instance.Presence.AddPlayer(player);
        return player;
    }

    static SpawnedMonster AddMonster(Player player, uint id, int x, int y, Dictionary<uint, int>? stats = null, uint life = 1000)
    {
        var m = new SpawnedMonster($"mob-{id}", new(x, y, 0), 0, 0, life)
        {
            ObjectId = id,
            Hostile = true,
            Mods = stats is null ? MonsterModSet.None : new([], [], new(stats)),
        };
        player.Area.Monsters[id] = m;
        return m;
    }

    [Fact]
    public void Sql93_rules_compile_with_zero_refusals()
    {
        OpenWorld();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = FxRules.Compile(GameData.FxRules, (rule, why) => refused[rule] = why);

        foreach (string id in new[] { "fell_fen_nearby_zero_chaos_res", "self_crushed_penalty" })
        {
            Assert.False(refused.TryGetValue(id, out string? why), $"Rule '{id}' refused: {why}");
            Assert.Contains(compiled, c => c.Rule == id);
        }
    }

    [Fact]
    public void Hollow_palm_and_phase_acrobatics_keystones_work()
    {
        OpenWorld();
        var unarmed = new WeaponProfile(Shield: false, DualWield: false, Staff: false, Bow: false, DualClaws: false,
            Unarmed: true, OneHand: false, TwoHand: false, Melee: true, OneHandMelee: false, TwoHandMelee: false,
            Axe: false, Sword: false, Mace: false, Claw: false, Dagger: false, Wand: false, Critical: 0, LocalAttackSpeedPct: 0, LocalAccuracy: 0);

        var stats = new Dictionary<uint, int>
        {
            [Stat.KeystoneHollowPalmTechnique] = 1,
            [Stat.KeystonePhaseAcrobatics] = 1,
        };

        // Unencumbered (no gloves): counts as Dual Wielding (+20% block, +10% inherent DW attack speed) * 1.40 = +54% more AS
        var activeBonus = Game.PassiveBonus(stats, unarmed, default, hasGloves: false);
        Assert.Equal(20, activeBonus.BlockChance);
        Assert.Equal(54, activeBonus.AttackSpeedMorePct);
        Assert.Equal(30, activeBonus.BaseSpellDodgeChance);

        // Wearing gloves disables Hollow Palm Technique (no DW block, only normal unarmed 10% inherent speed)
        var glovesBonus = Game.PassiveBonus(stats, unarmed, default, hasGloves: true);
        Assert.Equal(0, glovesBonus.BlockChance);
        Assert.Equal(10, glovesBonus.AttackSpeedMorePct);

        // Added physical damage per 10 Dexterity: 14 to 20 per 10 Dex (e.g., 350 Dex = 35 steps -> 490..700)
        var (minPhys, maxPhys) = Game.HollowPalmAddedPhysical(350);
        Assert.Equal(490, minPhys);
        Assert.Equal(700, maxPhys);
    }

    [Fact]
    public void Lone_messenger_blocks_auras_caps_heralds_and_scales_effects()
    {
        OpenWorld();
        var stats = new Dictionary<uint, int> { [Stat.KeystoneHeraldOfDoom] = 1 };
        var existingHerald = new AuraCatalog.Aura(1, 1, "HeraldOfIce", "Herald of Ice", 1, 1, 0, 25, IsHerald: true);

        // Blocks aura skills, allows first Herald, blocks second Herald
        Assert.True(Game.LoneMessengerBlocksToggle(stats, [], "Hatred", isAuraSkill: true));
        Assert.False(Game.LoneMessengerBlocksToggle(stats, [], "HeraldOfIce", isAuraSkill: false));
        Assert.True(Game.LoneMessengerBlocksToggle(stats, [existingHerald], "HeraldOfAsh", isAuraSkill: false));

        // 50% more Effect of Herald Buffs (20% increased -> (100+20)*1.5 - 100 = 80%)
        Assert.Equal(80, Game.LoneMessengerHeraldEffectPct(stats, 20));
        Assert.Equal(2.0, Game.LoneMessengerHeraldHitFactor(stats, isHerald: true));
        Assert.Equal(1.5, Game.LoneMessengerHeraldDotFactor(stats, isHerald: true));
        Assert.Equal(1.25, Game.LoneMessengerHeraldMinionFactor(stats, isHerald: true));
        Assert.Equal(1.0, Game.LoneMessengerHeraldHitFactor(stats, isHerald: false));
    }

    [Fact]
    public void Veterans_awareness_disciple_of_kitava_natures_patience_and_arsenal_of_vengeance_work()
    {
        OpenWorld();
        var player = MakePlayer(50, 100, 100, maxLife: 1000, maxMana: 500);
        player.PlayerLife = 500;
        player.PlayerMana = 200;

        // 1. Veteran's Awareness: 20% more damage taken after losing a non-Vaal guard recently
        var vetStats = new Dictionary<uint, int> { [Stat.KeystoneVeteransAwareness] = 1 };
        Assert.Equal(1.0, Game.KeystoneDamageTakenFactor(player, 10.0, vetStats), 3);
        player.RecentEvents.Record(Game.GuardBuffLostEvent, 10.0);
        Assert.Equal(1.20, Game.KeystoneDamageTakenFactor(player, 11.0, vetStats), 3);
        Assert.Equal(1.0, Game.KeystoneDamageTakenFactor(player, 15.0, vetStats), 3);

        // 2. Disciple of Kitava: 10% more damage taken without recent corpse consume; consumes nearby corpse every 1s for 5% life & mana
        var kitavaStats = new Dictionary<uint, int> { [Stat.KeystoneDiscipleOfKitava] = 1 };
        Assert.Equal(1.10, Game.KeystoneDamageTakenFactor(player, 20.0, kitavaStats), 3);
        var corpse = AddMonster(player, 60, 110, 100, life: 1000);
        corpse.Dead = true;
        corpse.Life = 0;
        Assert.True(Game.StepDiscipleOfKitavaLocked(player, kitavaStats, 20.0));
        Assert.True(corpse.CorpseConsumed);
        Assert.Equal(550u, player.PlayerLife);
        Assert.Equal(225u, player.PlayerMana);
        Assert.Equal(1.0, Game.KeystoneDamageTakenFactor(player, 21.0, kitavaStats), 3);

        // 3. Nature's Patience: 2 Grasping Vines per second while stationary (cap 10), 2% double damage & 1% less damage taken per vine
        var natureStats = new Dictionary<uint, int> { [Stat.KeystoneNaturesPresence] = 1 };
        player.StationarySince = 30.0;
        Assert.Equal(6, Game.NaturesPatienceVines(player, 33.5, natureStats));
        Assert.Equal(12, Game.NaturesPatienceDoubleDamagePct(player, 33.5, natureStats));
        Assert.Equal(0.94, Game.KeystoneDamageTakenFactor(player, 33.5, natureStats), 3);
        Assert.Equal(10, Game.NaturesPatienceVines(player, 38.0, natureStats));
        Assert.Equal(20, Game.NaturesPatienceDoubleDamagePct(player, 38.0, natureStats));
        Assert.Equal(0.90, Game.KeystoneDamageTakenFactor(player, 38.0, natureStats), 3);

        // 4. Arsenal of Vengeance: opens retaliation window on every 6th incoming hit
        var arsenalStats = new Dictionary<uint, int> { [Stat.KeystoneRetaliationHits] = 1 };
        for (int i = 1; i <= 5; i++)
            Assert.False(Game.RecordArsenalOfVengeanceHit(player, arsenalStats, 40.0 + i));
        Assert.True(Game.RecordArsenalOfVengeanceHit(player, arsenalStats, 46.0));
    }

    [Fact]
    public void Supercharge_detect_evil_fell_fen_replenishing_presence_and_roots_of_the_grove_work()
    {
        OpenWorld();
        var player = MakePlayer(51, 100, 100);

        // 1. Supercharge: non-crit Lightning damage is Lucky
        var superStats = new Dictionary<uint, int> { [Stat.ExtraDamageRollsWithLightningDamageOnNonCriticalHits] = 1 };
        var rollMod = HitRollModifiers.From(superStats.GetValueOrDefault);
        Assert.True(rollMod.NonCritLightningLucky);
        var raw = DamagePacket.Of(DamageType.Lightning, 1, 1000);
        var rng = new Random(42);
        long nonCritSum = 0, critSum = 0;
        for (int i = 0; i < 500; i++)
        {
            var first = raw.Roll(rng);
            nonCritSum += (long)rollMod.ApplyNonCritLightningLucky(raw, first, rng, critical: false)[DamageType.Lightning].Min;
            critSum += (long)rollMod.ApplyNonCritLightningLucky(raw, first, rng, critical: true)[DamageType.Lightning].Min;
        }
        Assert.True(nonCritSum > critSum + 40_000, $"Expected lucky non-crit sum ({nonCritSum}) >> crit sum ({critSum})");

        // 2. Detect Evil: Marked enemy cannot block hits
        var blocker = AddMonster(player, 61, 110, 100, new Dictionary<uint, int> { [Stat.MonsterBaseBlockPct] = 100 });
        var detectEvil = new Dictionary<uint, int> { [Stat.HitsAgainstMarkedEnemyCannotBeBlockedOrSuppressed] = 1 };
        Assert.True(Game.MonsterBlocks(blocker, new Random(1), spell: false, now: 10.0, attacker: detectEvil));
        blocker.Curses.Put(new MonsterCurses.Curse(player.Id, "AssassinsMark", 1, 1, 1, 10.0, double.PositiveInfinity, false, true, new Dictionary<uint, int>()), 1);
        Assert.False(Game.MonsterBlocks(blocker, new Random(1), spell: false, now: 11.0, attacker: detectEvil));

        // 3. Necromancer Fell Fen: nearby monster gets zero_chaos_resistance via standing fx_rules grant -> 0 Chaos Resistance
        var chaosMob = AddMonster(player, 62, 115, 100, new Dictionary<uint, int>
        {
            [Stat.BaseChaosDamageResistancePct] = 50,
        });
        Assert.Equal(50, Game.MonsterHitResistance(chaosMob, DamageType.Chaos, default, 10.0).Value);
        EffectRules.Configure(player, k => k == Stat.LocalDisplayNearbyEnemyNoChaosDamageResistance ? 1 : 0);
        Game.StepGrantsLocked(player, 10.0);
        Assert.Equal(0, Game.MonsterHitResistance(chaosMob, DamageType.Chaos, default, 10.0).Value);

        // 4. Replenishing Presence: non-curse aura duration increase
        var auraDurStats = new Dictionary<uint, int> { [Stat.SkillEffectDurationPlusPctWithNonCurseAuraSkills] = 50 };
        Assert.Equal(6.0, SkillDurationModifiers.Seconds(4000, auraDurStats.GetValueOrDefault, _ => 0, SkillDurationModifiers.Kinds.NonCurseAura), 3);
        Assert.Equal(4.0, SkillDurationModifiers.Seconds(4000, auraDurStats.GetValueOrDefault, _ => 0, SkillDurationModifiers.Kinds.None), 3);

        // 5. Pathfinder Roots of the Grove: additional poison chance applies an extra poison stack
        var poisonTarget = AddMonster(player, 63, 120, 100);
        var poisonSettings = new MonsterPoisons.Settings(Chance: 100, Min: 10, Max: 10, CriticalMin: 10, CriticalMax: 10, Seconds: 4.0);
        var poisonStats = new Dictionary<uint, int>
        {
            [Stat.BaseChanceToPoisonOnHitPct] = 100,
            [Stat.AdditionalPoisonChancePctWhenInflictingPoison] = 100,
        };
        Assert.True(Game.TryPoisonOnHitLocked(player, poisonTarget, DamagePacket.Of(DamageType.Chaos, 100, 100),
            spell: false, critical: false, poisonStats, null, poisonSettings, 10.0, new Random(1), out _, out _));
        Assert.Equal(2, poisonTarget.Poisons.Stacks(10.5));
    }

    [Fact]
    public void Gloomfang_chaos_ignite_and_weapon_quality_and_mainhand_fire_work()
    {
        OpenWorld();

        // 1. Gloomfang: 35% of Non-Chaos damage added as extra Chaos
        var packet = DamagePacket.Of(DamageType.Physical, 100, 100)
            .Add(DamagePacket.Of(DamageType.Cold, 100, 100))
            .Add(DamagePacket.Of(DamageType.Chaos, 50, 50));
        var chained = Game.WithGloomfangChainedChaos(packet, 35);
        // Non-chaos = 200 -> +70 chaos -> total chaos = 120
        Assert.Equal(120, chained[DamageType.Chaos].Min);

        // 2. Chaos Damage can Ignite
        var ctx = new AilmentPanelStats.Context("spell", Spell: true);
        var chaosHit = DamagePacket.Of(DamageType.Chaos, 100, 100);
        uint igniteMin = Stat.Of("minimum_ignite_damage_to_deal_per_minute_from_non_critical_spell_damage");
        var withoutChaosIgnite = AilmentPanelStats.Compute(ctx, chaosHit, new DamageConversion(), _ => 0)
            .ToDictionary(r => r.Stat, r => r.Value);
        var withChaosIgnite = AilmentPanelStats.Compute(ctx, chaosHit, new DamageConversion(),
            k => k == Stat.BaseChaosDamageCanIgnite ? 1 : 0).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal(0, withoutChaosIgnite[igniteMin]);
        Assert.True(withChaosIgnite[igniteMin] > 0);

        // 3. Weapon alternate quality attack speed + main-hand-only added fire
        var localStats = new Dictionary<uint, long>
        {
            [Stat.LocalAttackSpeedPlusPctPer8PctQuality] = 1,
            [Stat.UniqueLocalMinimumAddedFireDamageWhenInMainHand] = 150,
            [Stat.UniqueLocalMaximumAddedFireDamageWhenInMainHand] = 200,
        };
        var mainHand = ItemWeaponStats.Calculate((1000, 50, 100, 11), k => localStats.GetValueOrDefault(k), itemQuality: 24, mainHand: true);
        var offHand = ItemWeaponStats.Calculate((1000, 50, 100, 11), k => localStats.GetValueOrDefault(k), itemQuality: 24, mainHand: false);
        // 24 quality / 8 = +3% attack speed -> 1000 * 100 / 103 = 971 ms
        Assert.Equal(971, mainHand.AttackMs);
        Assert.Equal(150, mainHand.Damage[DamageType.Fire].Min);
        Assert.Equal(200, mainHand.Damage[DamageType.Fire].Max);
        Assert.Equal(0, offHand.Damage[DamageType.Fire].Min);
    }
}
