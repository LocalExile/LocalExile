using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatEngineL2MetaUniquesTests
{
    static ModCatalog.Mod? FindModWithStat(uint statId) =>
        Program.Items.Mods.All.FirstOrDefault(m => m.Stats.Any(s => s.Id == statId));

    static ItemMod MakeMod(ModCatalog.Mod mod, uint statId, int value)
    {
        int[] values = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
            values[i] = mod.Stats[i].Id == statId ? value : 0;
        return new(ModSection.Explicit, mod.Hash, values);
    }

    [Fact]
    public void Offence_and_hit_policy_meta_uniques_resolve_conversion_bounds_and_resistances()
    {
        // 1. Original Sin: convert_all_elemental_damage_to_chaos + zero_chaos_resistance (panel + incoming hit).
        var originalSinStats = new Dictionary<uint, int>
        {
            [Stat.ConvertAllElementalDamageToChaos] = 1,
            [Stat.BaseColdDamagePctToConvertToFire] = 50,
            [Stat.ZeroChaosResistance] = 1,
        };
        var rawEle = DamagePacket.Of(DamageType.Fire, 100, 100)
            .Add(DamageType.Cold, new(100, 100))
            .Add(DamageType.Lightning, new(100, 100));
        var sinConv = DamageStats.Conversion(originalSinStats, Program.Stats, attack: true);
        var sinResolved = PlayerHitDamage.Resolve(rawEle, originalSinStats.GetValueOrDefault, sinConv, spell: false);
        Assert.Equal(300, sinResolved[DamageType.Chaos].Min, 6);
        Assert.Equal(0, sinResolved[DamageType.Fire].Min, 6);
        Assert.Equal(0, sinResolved[DamageType.Cold].Min, 6);
        Assert.Equal(0, sinResolved[DamageType.Lightning].Min, 6);

        var chaosResCases = new (int PoolChaos, int DotBonus, bool ZeroChaos, int ExpectedPanel, int ExpectedDot, double ExpectedIncomingHit)[]
        {
            (75, 0, true, 0, 0, 100),
            (-60, 0, true, 0, 0, 100),
            (75, 30, true, 0, 30, 100),
            (75, 0, false, 75, 0, 25),
        };
        foreach (var c in chaosResCases)
        {
            var stats = new Dictionary<uint, int>();
            if (c.ZeroChaos) stats[Stat.ZeroChaosResistance] = 1;
            if (c.DotBonus != 0) stats[Stat.AdditionalChaosResistanceAgainstDamageOverTimePct] = c.DotBonus;
            var pools = new CharacterStats.Pools(80, 1000, 500, 100, 0, ChaosResistance: c.PoolChaos);
            var panel = PanelStats.FromPools(stats.GetValueOrDefault, pools).ToDictionary(x => x.Stat, x => x.Value);
            if (c.ZeroChaos)
            {
                Assert.Equal(c.ExpectedPanel, panel[Stat.ChaosDamageResistancePct]);
                Assert.Equal(c.ExpectedPanel, panel[Stat.UncappedChaosDamageResistancePct]);
                Assert.Equal(c.ExpectedPanel, panel[Stat.BaseChaosDamageResistancePct]);
            }
            if (c.DotBonus != 0)
                Assert.Equal(c.ExpectedDot, panel[Stat.ChaosDamageOverTimeResistancePct]);

            var incoming = HitRollModifiers.From(stats.GetValueOrDefault).MitigateIncomingHit(
                DamagePacket.Of(DamageType.Chaos, 100, 100),
                _ => new DamageModel.ResistanceValue(c.PoolChaos, 75),
                new Random(1));
            Assert.Equal(c.ExpectedIncomingHit, incoming[DamageType.Chaos].Min, 6);
        }

        // 2. Doryani's Prototype: lightning_resistance_does_not_apply_to_lighting_damage (including 90% roll override).
        var doryaniCases = new (int LightRes, int NinetyChance, bool IgnoreLightRes, double ExpectedDamage)[]
        {
            (75, 0, true, 100),
            (-60, 0, true, 100),
            (75, 100, true, 100),
            (75, 0, false, 25),
        };
        foreach (var c in doryaniCases)
        {
            var stats = new Dictionary<uint, int>
            {
                [Stat.EnemyHitsPctChanceToTreatElementalResistancesAs90Pct] = c.NinetyChance,
            };
            if (c.IgnoreLightRes) stats[Stat.LightningResistanceDoesNotApplyToLightingDamage] = 1;
            var mitigated = HitRollModifiers.From(stats.GetValueOrDefault).MitigateIncomingHit(
                DamagePacket.Of(DamageType.Lightning, 100, 100),
                _ => new DamageModel.ResistanceValue(c.LightRes, 75),
                new Random(1));
            Assert.Equal(c.ExpectedDamage, mitigated[DamageType.Lightning].Min, 6);
        }

        // 3. Rakiata's Dance: local_treat_enemy_resistances_as_negated_on_elemental_damage_hit (weapon-scoped).
        var rakiataLocal = new Dictionary<uint, int>
        {
            [Stat.LocalTreatEnemyResistancesAsNegatedOnElementalDamageHit] = 1,
        };
        var withRakiata = HitRollModifiers.From(_ => 0).ForWeapon(rakiataLocal);
        var withoutRakiata = HitRollModifiers.From(_ => 0).ForWeapon(null);
        Assert.Equal(100, withRakiata.InvertElementalResistanceChance);
        Assert.True(withRakiata.InvertsResistance(new Random(1)));
        Assert.False(withoutRakiata.InvertsResistance(new Random(1)));
        var rakiataOut = withRakiata.MitigateOutgoingHit(
            DamagePacket.Of(DamageType.Lightning, 100, 100),
            _ => new DamageModel.ResistanceValue(75, 75),
            new Random(1));
        Assert.Equal(175, rakiataOut[DamageType.Lightning].Min, 6);

        var rakiataTarget = new SpawnedMonster("rakiata-target", new(110, 100, 0), 0, 0, 1000)
        {
            Hostile = true,
            EncounterStats = new Dictionary<uint, int> { [Stat.BaseLightningDamageResistancePct] = 75 },
        };
        var weaponedRoll = Game.HitRollsFor(new Dictionary<uint, int>()).ForWeapon(rakiataLocal);
        var (rakiataHitDmg, _, _) = Game.MonsterHitDamage(rakiataTarget, DamagePacket.Of(DamageType.Lightning, 100, 100),
            critical: false, attack: true, now: 100.0, mods: default, pen: default,
            invertElemental: weaponedRoll.InvertsResistance(new Random(1)), random: new Random(1));
        Assert.Equal(175, rakiataHitDmg);

        // Quill Rain -30% less damage applies to ailments as well as hits.
        var quillRainStats = new Dictionary<uint, int> { [Stat.UniqueQuillRainDamagePlusPctFinal] = -30 };
        var baselineAilment = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 100), new(), _ => 0).ToDictionary(r => r.Stat, r => r.Value);
        var quillAilment = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 100), new(), quillRainStats.GetValueOrDefault).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal((int)Math.Round(baselineAilment[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalMainHandDamage] * 0.7),
            quillAilment[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalMainHandDamage]);

        // 4. Ryslatha's Coil, Voidforge, and Quill Rain through DamageStats.Conversion + PlayerHitDamage.Resolve.
        var damageCases = new (string Name, Dictionary<uint, int> Stats, DamagePacket Raw, bool Spell, DamageType CheckType,
            double ExpectedMin, double ExpectedMax)[]
        {
            ("Ryslatha's Coil attack phys", new Dictionary<uint, int>
            {
                [Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal] = -40,
                [Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal] = 40,
            }, DamagePacket.Of(DamageType.Physical, 100, 200), false, DamageType.Physical, 60, 280),
            ("Ryslatha's Coil converted phys", new Dictionary<uint, int>
            {
                [Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal] = -30,
                [Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal] = 30,
                [Stat.BasePhysicalDamagePctToConvertToFire] = 100,
            }, DamagePacket.Of(DamageType.Physical, 100, 200), false, DamageType.Fire, 70, 260),
            ("Ryslatha's Coil ignores spell", new Dictionary<uint, int>
            {
                [Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal] = -40,
                [Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal] = 40,
            }, DamagePacket.Of(DamageType.Physical, 100, 200), true, DamageType.Physical, 100, 200),
            ("Voidforge attack random element", new Dictionary<uint, int>
            {
                [Stat.WeaponPhysicalDamagePctToAddAsRandomElement] = 700,
                [Stat.DealNoNonElementalDamage] = 1,
            }, DamagePacket.Of(DamageType.Physical, 100, 100), false, DamageType.Fire, 233, 233),
            ("Voidforge spell unaffected", new Dictionary<uint, int>
            {
                [Stat.WeaponPhysicalDamagePctToAddAsRandomElement] = 700,
            }, DamagePacket.Of(DamageType.Physical, 100, 100), true, DamageType.Fire, 0, 0),
            ("Quill Rain -30% final damage", new Dictionary<uint, int>
            {
                [Stat.UniqueQuillRainDamagePlusPctFinal] = -30,
            }, DamagePacket.Of(DamageType.Physical, 100, 200), false, DamageType.Physical, 70, 140),
        };
        foreach (var dc in damageCases)
        {
            var conv = DamageStats.Conversion(dc.Stats, Program.Stats, attack: !dc.Spell);
            var resolved = PlayerHitDamage.Resolve(dc.Raw, dc.Stats.GetValueOrDefault, conv, spell: dc.Spell);
            Assert.Equal(dc.ExpectedMin, resolved[dc.CheckType].Min, 6);
            Assert.Equal(dc.ExpectedMax, resolved[dc.CheckType].Max, 6);
            if (dc.Name.StartsWith("Voidforge attack", StringComparison.Ordinal))
            {
                Assert.Equal(0, resolved[DamageType.Physical].Min, 6);
                Assert.Equal(233, resolved[DamageType.Cold].Min, 6);
                Assert.Equal(233, resolved[DamageType.Lightning].Min, 6);
            }
        }
    }

    [Fact]
    public async Task Defence_kill_debuff_and_flask_meta_uniques_enforce_real_player_paths()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        double now = Game.AreaTime(player);

        // 1. The Fourth Vow: %_physical_damage_bypasses_energy_shield (hit + DoT).
        var fourthVowCases = new (int BypassPct, int PhysHit, uint ExpectedEsAfterHit, int ExpectedLifeHit,
            int PhysDot, uint ExpectedEsAfterDot, int ExpectedLifeDot)[]
        {
            (0, 100, 400, 0, 100, 400, 0),
            (50, 100, 450, 50, 100, 450, 50),
            (100, 100, 500, 100, 100, 500, 100),
        };
        foreach (var c in fourthVowCases)
        {
            player.EnergyShield.SetMaximum(500, refill: true);
            player.NonChaosDotBypassCarry = 0;
            var stats = new Dictionary<uint, int>
            {
                [Stat.PctPhysicalDamageBypassesEnergyShield] = c.BypassPct,
            };
            int hitLife = Game.DamagePlayerHitTyped(player, c.PhysHit, 0, 0, now, stats,
                DamagePacket.Of(DamageType.Physical, c.PhysHit, c.PhysHit));
            Assert.Equal(c.ExpectedLifeHit, hitLife);
            Assert.Equal(c.ExpectedEsAfterHit, player.EnergyShield.Current);

            player.EnergyShield.SetMaximum(500, refill: true);
            int dotLife = Game.DamagePlayerNonChaosOverTime(player, DamageType.Physical, c.PhysDot, now, stats.GetValueOrDefault);
            Assert.Equal(c.ExpectedLifeDot, dotLife);
            Assert.Equal(c.ExpectedEsAfterDot, player.EnergyShield.Current);
        }

        // 2. Death Rush: gain_adrenaline_for_X_seconds_on_kill.
        var deathRushStats = new Dictionary<uint, int>
        {
            [Stat.GainAdrenalineForXSecondsOnKill] = 3,
        };
        Assert.True(Game.AdrenalineOnKillLocked(player, now, deathRushStats));
        Assert.True(player.WardBreak.Adrenaline(now));
        Assert.True(player.WardBreak.Adrenaline(now + 2.9));
        Assert.False(player.WardBreak.Adrenaline(now + 3.0));
        Assert.Equal(Stat.GainAdrenalineForXSecondsOnKill, player.WardBreak.TimedAdrenalineSource);
        // Adrenaline cannot be gained again while already active.
        Assert.False(Game.AdrenalineOnKillLocked(player, now + 1.0, deathRushStats));
        var sources = Game.WithWardBreak(player, new Dictionary<uint, int>(deathRushStats));
        Assert.NotEmpty(WardBreakEffects.AdrenalineStats);
        foreach (var (key, value) in WardBreakEffects.AdrenalineStats)
            Assert.Equal(value, sources[key]);

        // 2b. Doryani's Prototype: BaseArmourAppliesToLightningDamage -> 100% armour applies to lightning hits.
        var doryaniArmourStats = new Dictionary<uint, int>
        {
            [Stat.BaseArmourAppliesToLightningDamage] = 1,
        };
        var armourPools = new CharacterStats.Pools(80, 1000, 500, 100, 0, Armour: 5000);
        int lightningArmourShare = PlayerHitMitigation.ArmourPercent(armourPools, DamageType.Lightning, doryaniArmourStats.GetValueOrDefault);
        Assert.Equal(100, lightningArmourShare);
        Assert.Equal(0, PlayerHitMitigation.ArmourPercent(armourPools, DamageType.Fire, doryaniArmourStats.GetValueOrDefault));
        Assert.Equal(500, PlayerHitMitigation.AfterResistance(armourPools, DamageType.Lightning, 1000, armourPercent: lightningArmourShare));

        // 3. Polaric Devastation: Ring1 (left) covers in Ash on ignite; Ring2 (right) covers in Frost on freeze.
        var ringBase = Program.Items.Find("Amethyst Ring")!;
        var ashMod = FindModWithStat(Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy)!;
        var frostMod = FindModWithStat(Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy)!;
        var polaricRing = ItemCatalog.Create(ringBase) with
        {
            Rarity = ItemRarity.Unique,
            Mods =
            [
                MakeMod(ashMod, Stat.LocalLeftRingSlotCoverInAshForXSecondsWhenIgnitingEnemy, 5),
                MakeMod(frostMod, Stat.LocalRightRingSlotCoverInFrostForXSecondsWhenFreezingEnemy, 5),
            ],
        };
        var inv = Game.ItemsOf(player);
        var monsterLeft = new SpawnedMonster("polaric-left", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        inv.Put(PlayerInventories.Ring1, new(901, 0, 0, polaricRing));
        Assert.True(Game.ApplyPolaricAshOnIgniteLocked(player, monsterLeft, now));
        Assert.False(Game.ApplyPolaricFrostOnFreezeLocked(player, monsterLeft, now));
        Assert.Equal(now + 5.0, monsterLeft.CoveredInAshUntil, 6);
        Assert.True(double.IsNegativeInfinity(monsterLeft.CoveredInFrostUntil));

        inv.Remove(PlayerInventories.Ring1, 901);
        inv.Put(PlayerInventories.Ring2, new(902, 0, 0, polaricRing));
        var monsterRight = new SpawnedMonster("polaric-right", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        Assert.False(Game.ApplyPolaricAshOnIgniteLocked(player, monsterRight, now));
        Assert.True(Game.ApplyPolaricFrostOnFreezeLocked(player, monsterRight, now));
        Assert.Equal(now + 5.0, monsterRight.CoveredInFrostUntil, 6);
        Assert.True(double.IsNegativeInfinity(monsterRight.CoveredInAshUntil));
        inv.Remove(PlayerInventories.Ring2, 902);

        // 4. Mageblood: magic_utility_flasks_cannot_be_used & magic_utility_flasks_cannot_be_removed.
        var graniteType = Program.Items.Find("Granite Flask")!;
        var graniteUtility = Program.Items.UtilityFlaskOf(graniteType)!;
        var magicGranite = ItemCatalog.Create(graniteType) with { Rarity = ItemRarity.Magic, Charges = 60 };
        var normalGranite = ItemCatalog.Create(graniteType) with { Rarity = ItemRarity.Normal, Charges = 60 };
        var magebloodStats = new Dictionary<uint, int>
        {
            [Stat.MagicUtilityFlasksCannotBeUsed] = 1,
            [Stat.MagicUtilityFlasksCannotBeRemoved] = 1,
        };
        Assert.True(Flasks.MagicUtilityFlaskUseBlocked(magicGranite, Program.Items, magebloodStats.GetValueOrDefault));
        Assert.False(Flasks.MagicUtilityFlaskUseBlocked(normalGranite, Program.Items, magebloodStats.GetValueOrDefault));
        Assert.True(Flasks.MagicUtilityFlaskEffectProtected(magicGranite, Program.Items, magebloodStats.GetValueOrDefault));
        Assert.False(Flasks.MagicUtilityFlaskEffectProtected(normalGranite, Program.Items, magebloodStats.GetValueOrDefault));

        var mageblood = new UniqueCatalog(Program.Items).Create("Mageblood", new Random(5))!;
        inv.Put(PlayerInventories.Belt, new(903, 0, 0, mageblood));
        inv.Put(PlayerInventories.Flask, new(904, 0, 0, magicGranite));
        var storedMagic = inv.Items(PlayerInventories.Flask).Single(i => i.Id == 904);
        Assert.False(await Game.UseUtilityFlaskCore(player, 0, storedMagic, graniteType, graniteUtility));
        Assert.Null(await Game.SpendFlask(player, storedMagic,
            FlaskCharges.Of(Program.Items.FlaskChargesOf(graniteType)!, new Dictionary<uint, int>()), 0));

        // 5. Original Sin ZeroChaosResistance & Doryani DamageTakenResistance on live player Pools.
        player.Pools = player.Pools with
        {
            ZeroChaosResistance = true,
            ChaosResistance = 75,
            IgnoreLightningResistance = true,
            LightningResistance = -200,
        };
        Assert.Equal(0, Game.Resistance(player, DamageType.Chaos));
        Assert.Equal(-200, Game.Resistance(player, DamageType.Lightning));
        Assert.Equal(0, Game.DamageTakenResistance(player, DamageType.Lightning));
    }
}
