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
        // 1. Original Sin (convert_all_elemental_damage_to_chaos) & Glimpse of Chaos (zero_chaos_resistance).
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

        // ResistanceOvercap: Glimpse of Chaos ZeroChaosResistance zeroes Chaos->ES scaling and is registered as input.
        Assert.True(ResistanceOvercap.IsInput(Stat.ZeroChaosResistance));
        var esByChaosBonus = new CharacterStats.Bonus(ChaosResistance: 75);
        var esByChaosSources = new Dictionary<uint, int>
        {
            [Stat.EnergyShieldIncreasedByChaosResistance] = 1,
        };
        Assert.Equal(75, ResistanceOvercap.Applied(esByChaosBonus, esByChaosSources, 0, Program.Stats).EnergyShieldPct);
        esByChaosSources[Stat.ZeroChaosResistance] = 1;
        Assert.Equal(0, ResistanceOvercap.Applied(esByChaosBonus, esByChaosSources, 0, Program.Stats).EnergyShieldPct);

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

        // Quill Rain -30% less damage applies to hits, ailments, and non-ailment DoT skills (SkillDotMore).
        var quillRainStats = new Dictionary<uint, int> { [Stat.UniqueQuillRainDamagePlusPctFinal] = -30 };
        Assert.Equal(0.7, DamageStats.QuillRainMore(quillRainStats.GetValueOrDefault), 6);
        Assert.Equal(0.7, DamageStats.SkillDotMore(DamageType.Chaos, quillRainStats.GetValueOrDefault), 6);
        Assert.Equal(0.7, DamageStats.SkillDotMore(DamageType.Fire, quillRainStats.GetValueOrDefault), 6);
        Assert.Equal(1.0, DamageStats.SkillDotMore(DamageType.Chaos, _ => 0), 6);
        var baselineAilment = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 100), new(), _ => 0).ToDictionary(r => r.Stat, r => r.Value);
        var quillAilment = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 100), new(), quillRainStats.GetValueOrDefault).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal((int)Math.Round(baselineAilment[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalMainHandDamage] * 0.7),
            quillAilment[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalMainHandDamage]);

        // Ryslatha's Coil scales physical attack bleed/ailment min & max in AilmentPanelStats (and ignores spells).
        var ryslathaStats = new Dictionary<uint, int>
        {
            [Stat.UniqueRyuslathasClutchesMinimumPhysicalAttackDamagePlusPctFinal] = -40,
            [Stat.UniqueRyuslathasClutchesMaximumPhysicalAttackDamagePlusPctFinal] = 40,
        };
        var baseBleed = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true),
            DamagePacket.Of(DamageType.Physical, 100, 200), new(), _ => 0).ToDictionary(r => r.Stat, r => r.Value);
        var ryslathaBleed = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true),
            DamagePacket.Of(DamageType.Physical, 100, 200), new(), ryslathaStats.GetValueOrDefault).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal((int)Math.Round(baseBleed[Stat.MinimumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage] * 0.6),
            ryslathaBleed[Stat.MinimumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage]);
        Assert.Equal((int)Math.Round(baseBleed[Stat.MaximumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage] * 1.4),
            ryslathaBleed[Stat.MaximumBleedingDamageToDealPerMinuteFromNonCriticalMainHandDamage]);
        var baseSpellPoison = AilmentPanelStats.Compute(new("spell", Spell: true, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 200), new(), _ => 0).ToDictionary(r => r.Stat, r => r.Value);
        var ryslathaSpellPoison = AilmentPanelStats.Compute(new("spell", Spell: true, Melee: false),
            DamagePacket.Of(DamageType.Physical, 100, 200), new(), ryslathaStats.GetValueOrDefault).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal(baseSpellPoison[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalSpellDamage],
            ryslathaSpellPoison[Stat.MinimumPoisonDamageToDealPerMinuteFromNonCriticalSpellDamage]);
        Assert.Equal(baseSpellPoison[Stat.MaximumPoisonDamageToDealPerMinuteFromNonCriticalSpellDamage],
            ryslathaSpellPoison[Stat.MaximumPoisonDamageToDealPerMinuteFromNonCriticalSpellDamage]);

        // 4. Ryslatha's Coil and Quill Rain through DamageStats.Conversion + PlayerHitDamage.Resolve.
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
        }

        // 5. Voidforge: single random element at full 700% per hit (gated on armed weapon attacks, preserving conversion order).
        var voidforgeStats = new Dictionary<uint, int>
        {
            [Stat.WeaponPhysicalDamagePctToAddAsRandomElement] = 700,
            [Stat.DealNoNonElementalDamage] = 1,
        };
        var voidforgeWeapon = new SkillCatalog.Unarmed(1000, 100, 100, 13)
        {
            ItemClass = "Two Hand Sword",
            LocalSources = new Dictionary<uint, int> { [Stat.WeaponPhysicalDamagePctToAddAsRandomElement] = 700 },
        };
        var unarmedWeapon = new SkillCatalog.Unarmed(1000, 100, 100, 6);
        var vfConv = SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(voidforgeStats, Program.Stats, attack: true), voidforgeWeapon, voidforgeStats.GetValueOrDefault);
        Assert.True(vfConv.HasRandomElementGain);
        Assert.Equal(700, vfConv.PhysicalRandomElementGain);
        // Unarmed attacks and spells do not receive Voidforge's weapon-scoped gain.
        var unarmedConv = SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(voidforgeStats, Program.Stats, attack: true), unarmedWeapon, voidforgeStats.GetValueOrDefault);
        Assert.False(unarmedConv.HasRandomElementGain);
        var vfSpellConv = DamageStats.Conversion(voidforgeStats, Program.Stats, attack: false);
        Assert.False(vfSpellConv.HasRandomElementGain);
        // Unresolved panel/tooltip average preserves exact 700% total (no integer 233x3=699 rounding loss).
        var vfPanel = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100),
            voidforgeStats.GetValueOrDefault, vfConv, spell: false);
        Assert.Equal(0, vfPanel[DamageType.Physical].Min, 6);
        Assert.Equal(700, vfPanel[DamageType.Fire].Min + vfPanel[DamageType.Cold].Min + vfPanel[DamageType.Lightning].Min, 6);
        // Real hits roll ONE element at full 700% with the other two elements at 0.
        var seenElements = new HashSet<DamageType>();
        var rng = new Random(42);
        for (int i = 0; i < 30; i++)
        {
            var hitConv = vfConv.ResolveRandomElement(rng);
            Assert.False(hitConv.HasRandomElementGain);
            var hit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100),
                voidforgeStats.GetValueOrDefault, hitConv, spell: false);
            Assert.Equal(0, hit[DamageType.Physical].Min, 6);
            var nonZero = new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning }
                .Where(t => hit[t].Min > 0).ToArray();
            Assert.Single(nonZero);
            Assert.Equal(700, hit[nonZero[0]].Min, 6);
            seenElements.Add(nonZero[0]);
        }
        Assert.Equal(3, seenElements.Count);
        // Conversion order preserved: Original Sin converts the rolled element to Chaos, which DealNoNonElementalDamage prohibits.
        var vfSinStats = new Dictionary<uint, int>(voidforgeStats) { [Stat.ConvertAllElementalDamageToChaos] = 1 };
        var vfSinConv = SupportedAttackDamage.WithWeaponGains(
            DamageStats.Conversion(vfSinStats, Program.Stats, attack: true), voidforgeWeapon, vfSinStats.GetValueOrDefault)
            .WithRandomElement(DamageType.Fire);
        var vfSinHit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100),
            vfSinStats.GetValueOrDefault, vfSinConv, spell: false);
        Assert.Equal(0, vfSinHit.MaxTotal, 6);
    }

    [Fact]
    public void Incoming_dot_observations_preserve_ground_fractions_and_report_shifted_bleeding_before_shield_loss()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 5000;
        player.EnergyShield.SetMaximum(500, refill: true);
        double now = Math.Ceiling(Game.AreaTime(player)) + 1;
        var events = new List<(DamageType Type, int Amount, uint Shield)>();
        using var observer = GameEvents.PlayerDamageOverTime.Add("Game", (target, type, amount, _) =>
        {
            if (ReferenceEquals(player, target)) events.Add((type, amount, target.EnergyShield.Current));
        });

        // Fractional elemental and chaos ground losses keep separate resource carries and typed observations.
        player.Degens.Set(new object(), DamageType.Cold, .25);
        player.Degens.Set(new object(), DamageType.Lightning, .25);
        player.Degens.Set(new object(), DamageType.Chaos, .25);
        player.Degens[new object()] = .25; // legacy source with no damage type
        double carry = 0, physicalCarry = 0, chaosCarry = 0;
        int lifeLoss = 0;
        var stats = new Dictionary<uint, int>();
        for (int tick = 0; tick < 4; tick++)
            lifeLoss += Game.ApplyGroundDegenOverTime(player, now + tick, now + tick + 1, 1, 1, default,
                false, stats.GetValueOrDefault, ref carry, ref physicalCarry, ref chaosCarry, out _, out _, stats);
        Assert.Equal(2, lifeLoss);
        Assert.Equal(498u, player.EnergyShield.Current);
        Assert.Equal(3, events.Count);
        foreach (var type in new[] { DamageType.Cold, DamageType.Lightning, DamageType.Chaos })
            Assert.Equal(1, Assert.Single(events, e => e.Type == type).Amount);

        events.Clear();
        player.IncomingAilments.ApplyBleed(now + 4, 100, 5, source: 1);
        Game.AdvancePlayerAilmentsLocked(player, now + 4, now + 5,
            new Dictionary<uint, int> { [Stat.PhysicalDamageOverTimePctTakenAsCold] = 100 });
        var bleed = Assert.Single(events);
        Assert.Equal(DamageType.Cold, bleed.Type);
        Assert.Equal(498u, bleed.Shield);
        Assert.Equal(bleed.Shield - (uint)bleed.Amount, player.EnergyShield.Current);
    }

    [Fact]
    public async Task Ground_and_incoming_damage_over_time_use_current_resistance_and_resource_defences()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        double at = Math.Ceiling(Game.AreaTime(player)) + 1;
        var stats = new Dictionary<uint, int>();
        player.Pools = player.Pools with { ChaosResistance = 0, EnergyShield = 500 };
        player.EnergyShield.SetMaximum(500, refill: true);
        double groundCarry = 0, physicalCarry = 0, chaosCarry = 0;
        var ground = new object();
        player.Degens.SetRawChaos(ground, 100);
        int GroundDamage(double from, DamageTakenWindow lethe = default) =>
            Game.ApplyGroundDegenOverTime(player, from, from + 1, 1, 1, default,
                false, stats.GetValueOrDefault, ref groundCarry, ref physicalCarry, ref chaosCarry, out _, out _, stats, lethe);
        Assert.Equal(100, GroundDamage(at));
        stats[Stat.AdditionalChaosResistanceAgainstDamageOverTimePct] = 30;
        Assert.Equal(70, GroundDamage(at + 1));
        player.Pools = player.Pools with { ChaosResistance = 20 };
        Assert.Equal(50, GroundDamage(at + 2));
        Assert.Equal(500u, player.EnergyShield.Current);

        player.Degens.SetRawChaos(ground, 0);
        stats.Clear();
        stats[Stat.KeystoneEldritchBattery] = 1;
        Assert.Equal(100, Game.DamagePlayerNonChaosOverTime(player, DamageType.Physical, 100, at + 3, stats.GetValueOrDefault));
        Assert.Equal(500u, player.EnergyShield.Current);

        stats.Clear();
        stats[Stat.KeystoneManaShield] = 1;
        player.EnergyShield.SetMaximum(0, refill: true);
        player.PlayerMana = 100;
        Assert.Equal(60, Game.DamagePlayerNonChaosOverTime(player, DamageType.Fire, 100, at + 4, stats.GetValueOrDefault));
        Assert.Equal(60u, player.PlayerMana);

        stats.Clear();
        player.Degens.Set(ground, DamageType.Fire, 100);
        Assert.Equal(50, GroundDamage(at + 5, new(at + 5, at + 6, .5)));
        Assert.Equal(100, GroundDamage(at + 6));

        player.EnergyShield.SetMaximum(500, refill: true);
        stats[Stat.KeystoneEldritchBattery] = 1;
        Assert.Equal(100, GroundDamage(at + 7));
        Assert.Equal(500u, player.EnergyShield.Current);
        stats[Stat.KeystoneManaShield] = 1;
        player.PlayerMana = 100;
        Assert.Equal(60, GroundDamage(at + 8));
        Assert.Equal(460u, player.EnergyShield.Current);
        Assert.Equal(100u, player.PlayerMana);

        stats.Remove(Stat.KeystoneEldritchBattery);
        stats[Stat.KeystoneDivineFlesh] = 1;
        Assert.Equal(60, GroundDamage(at + 9));
        Assert.Equal(460u, player.EnergyShield.Current);
        Assert.Equal(60u, player.PlayerMana);

        stats.Clear();
        player.Degens[ground] = 100;
        Assert.Equal(100, GroundDamage(at + 10));
        Assert.Equal(460u, player.EnergyShield.Current);
        stats[Stat.BaseChaosDamageDamagesEnergyShieldPct] = 50;
        Assert.Equal(50, GroundDamage(at + 11));
        Assert.Equal(410u, player.EnergyShield.Current);

        stats.Clear();
        stats[Stat.KeystoneEldritchBattery] = 1;
        stats[Stat.LightningDamagePctTakenFromManaBeforeLife] = 50;
        player.Degens.Set(ground, 0, fire: 20, cold: 0, lightning: 40, chaos: 0);
        Assert.Equal(40, GroundDamage(at + 12));
        Assert.Equal(390u, player.EnergyShield.Current);
        player.Degens.Set(ground, 0, 0, 0);

        // A held hostile ground buff supplies raw damage. Its converted share uses the destination resistance.
        using var sources = GameEvents.PlayerStatSources.Add("Game", (owner, result) =>
        {
            if (ReferenceEquals(owner, player))
            {
                result[Stat.FireDamageOverTimePctTakenAsChaos] = 50;
                result[Stat.BaseChaosDamageResistancePct] = 60;
            }
            return result;
        });
        var holder = new object();
        await Game.HoldPlayerDebuff(player, holder, Game.GroundKindOf("Fire")!.BuffRow, 1,
            new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = 6000 });
        Span<double> rates = stackalloc double[5];
        player.Degens.GetTypedRates(rates);
        Assert.Equal(50, rates[(int)DamageType.Fire], 6);
        Assert.Equal(20, rates[(int)DamageType.Chaos], 6);
        await Game.ReleasePlayerDebuff(player, holder);
        Assert.Equal(0, player.Degens.Total);
    }

    [Fact]
    public async Task Defence_kill_debuff_and_flask_meta_uniques_enforce_real_player_paths()
    {
        using var f = new MinionUtilityTests.Fixture();
        var player = f.Player;
        double now = Math.Ceiling(Game.AreaTime(player)) + 1.0;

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
        // The Fourth Vow real Physical DoT paths: Bleed, Corrupted Blood, and Physical Degen.
        player.EnergyShield.SetMaximum(500, refill: true);
        player.NonChaosDotBypassCarry = player.ChaosDotBypassCarry = 0;
        player.IncomingAilments.Clear();
        var fourthVow50 = new Dictionary<uint, int> { [Stat.PctPhysicalDamageBypassesEnergyShield] = 50 };
        player.IncomingAilments.ApplyBleed(now, 100, 5, source: 1);
        int bleedLife = player.IncomingAilments.Advance(now, now + 1.0, player.Pools, player.EnergyShield,
            fourthVow50.GetValueOrDefault, bleedResistance: 0, bleedMaxResistance: 75,
            poisonResistance: 0, poisonMaxResistance: 75, immune: false, physicalImmune: false, chaosImmune: false,
            movingSeconds: (_, _) => 0, ref player.NonChaosDotBypassCarry, ref player.ChaosDotBypassCarry);
        Assert.Equal(50, bleedLife);
        Assert.Equal(450u, player.EnergyShield.Current);
        player.IncomingAilments.Clear();

        // Corrupted Blood routed through DamagePlayerNonChaosOverTime(Physical).
        var piety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find("Metadata/Monsters/Axis/PietyBeastBoss"));
        var cbBeam = Assert.Single(BossKits.Kit(player, piety, 39), entry => entry.Effect == BossKits.PietyBeamEffect).Attack;
        player.PlayerLife = 5000;
        player.EnergyShield.SetMaximum(500, refill: true);
        player.NonChaosDotBypassCarry = 0;
        Game.ClearCorruptedBlood(player);
        Game.ApplyCorruptedBloodOnHit(player, cbBeam, cbBeam.Damage, blocked: false, now, fourthVow50);
        Game.AdvancePlayerAilmentsLocked(player, now, now + 1.0, fourthVow50);
        // 3 stacks * 2800/60 = 140 physical damage over 1s -> 50% bypasses ES: 70 to Life, 70 to ES.
        Assert.Equal(4930u, player.PlayerLife);
        Assert.Equal(430u, player.EnergyShield.Current);
        Game.ClearCorruptedBlood(player);

        // Physical ground damage partially bypasses ES (50%); elemental ground damage stays on ES.
        player.EnergyShield.SetMaximum(500, refill: true);
        player.NonChaosDotBypassCarry = 0;
        var physDegenSource = new object();
        var fireDegenSource = new object();
        player.Degens.Set(physDegenSource, 100, 0, 0);
        player.Degens.Set(fireDegenSource, DamageType.Fire, 100);
        double trapCarry = 0, physTrapCarry = 0;
        int degenLife = Game.ApplyGroundDegenOverTime(player, now, now + 1.0, 1.0, 1.0, default, false,
            fourthVow50.GetValueOrDefault, ref trapCarry, ref physTrapCarry, out _);
        Assert.Equal(50, degenLife);
        Assert.Equal(350u, player.EnergyShield.Current);
        player.Degens.Set(physDegenSource, 0, 0, 0);
        player.Degens.Set(fireDegenSource, DamageType.Fire, 0);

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

        // Polaric Devastation + Kalandra's Touch reflection: Polaric in Ring1 reflected into Ring2 grants both Ash and Frost.
        var reflectMod = FindModWithStat(Stat.LocalRingDuplicateOtherRing)!;
        var kalandraRing = ItemCatalog.Create(ringBase) with
        {
            Rarity = ItemRarity.Unique,
            Mods = [MakeMod(reflectMod, Stat.LocalRingDuplicateOtherRing, 1)],
        };
        inv.Put(PlayerInventories.Ring1, new(905, 0, 0, polaricRing));
        inv.Put(PlayerInventories.Ring2, new(906, 0, 0, kalandraRing));
        var monsterReflected = new SpawnedMonster("polaric-kalandra", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        Assert.True(Game.ApplyPolaricAshOnIgniteLocked(player, monsterReflected, now));
        Assert.True(Game.ApplyPolaricFrostOnFreezeLocked(player, monsterReflected, now));
        Assert.Equal(now + 5.0, monsterReflected.CoveredInAshUntil, 6);
        Assert.Equal(now + 5.0, monsterReflected.CoveredInFrostUntil, 6);
        // Trap/mine ignite (playerIgnite: false) does not trigger Polaric Ash.
        var monsterTrap = new SpawnedMonster("polaric-trap", new(105, 100, 0), 0, 0, 1000) { Hostile = true };
        var trapIgnite = new MonsterIgnites.Settings(100, 100, 100, 100, 4, 100);
        Game.IgniteOnHitLocked(player, 999, monsterTrap, trapIgnite, critical: false, now, playerIgnite: false);
        Assert.True(double.IsNegativeInfinity(monsterTrap.CoveredInAshUntil));
        inv.Remove(PlayerInventories.Ring1, 905);
        inv.Remove(PlayerInventories.Ring2, 906);

        // 4. Mageblood: unified Game.MagebloodBlocksFlaskUse & EndFlaskEffectsOnMonsterHitLocked / EndOnWardBreakLocked.
        var graniteType = Program.Items.Find("Granite Flask")!;
        var graniteUtility = Program.Items.UtilityFlaskOf(graniteType)!;
        var magicGranite = ItemCatalog.Create(graniteType) with { Rarity = ItemRarity.Magic, Charges = 60 };
        var normalGranite = ItemCatalog.Create(graniteType) with { Rarity = ItemRarity.Normal, Charges = 60 };
        var magebloodStats = new Dictionary<uint, int>
        {
            [Stat.MagicUtilityFlasksCannotBeUsed] = 1,
            [Stat.MagicUtilityFlasksCannotBeRemoved] = 1,
        };
        Assert.True(Game.MagebloodBlocksFlaskUse(player, magicGranite, magebloodStats.GetValueOrDefault));
        Assert.False(Game.MagebloodBlocksFlaskUse(player, normalGranite, magebloodStats.GetValueOrDefault));

        var mageblood = new UniqueCatalog(Program.Items).Create("Mageblood", new Random(5))!;
        inv.Put(PlayerInventories.Belt, new(903, 0, 0, mageblood));
        inv.Put(PlayerInventories.Flask, new(904, 0, 0, magicGranite));
        inv.Put(PlayerInventories.Flask, new(907, 1, 0, normalGranite));
        var storedMagic = inv.Items(PlayerInventories.Flask).Single(i => i.Id == 904);
        Assert.False(await Game.UseUtilityFlaskCore(player, 0, storedMagic, graniteType, graniteUtility));
        Assert.Null(await Game.SpendFlask(player, storedMagic,
            FlaskCharges.Of(Program.Items.FlaskChargesOf(graniteType)!, new Dictionary<uint, int>()), 0));

        // Magic utility flask effect is protected from monster-hit removal and ward-break removal; normal flask is removed.
        var ironRingBase = Program.Items.Find("Iron Ring")!;
        var noRemoveMod = FindModWithStat(Stat.MagicUtilityFlasksCannotBeRemoved)!;
        var noRemoveRing = ItemCatalog.Create(ironRingBase) with
        {
            Rarity = ItemRarity.Unique,
            Mods = [MakeMod(noRemoveMod, Stat.MagicUtilityFlasksCannotBeRemoved, 1)],
        };
        inv.Put(PlayerInventories.Ring1, new(908, 0, 0, noRemoveRing));
        var wardBreakLocal = new Dictionary<uint, int> { [Stat.LocalFlaskRemoveEffectWhenWardBreaks] = 1 };
        player.UtilityFlaskEffects.Start(new(904, 0, "Granite Flask", graniteUtility, player.NextBuff++, null, [], now, now + 10)
        {
            LocalStats = wardBreakLocal,
        });
        player.UtilityFlaskEffects.Start(new(907, 1, "Granite Flask", graniteUtility, player.NextBuff++, null, [], now, now + 10)
        {
            LocalStats = wardBreakLocal,
        });
        Game.EndFlaskEffectsOnMonsterHitLocked(player, now + 1);
        Assert.NotNull(player.UtilityFlaskEffects.Of(904));
        Assert.Null(player.UtilityFlaskEffects.Of(907));

        player.UtilityFlaskEffects.Start(new(907, 1, "Granite Flask", graniteUtility, player.NextBuff++, null, [], now, now + 10)
        {
            LocalStats = wardBreakLocal,
        });
        Game.EndOnWardBreakLocked(player, now + 2);
        Assert.NotNull(player.UtilityFlaskEffects.Of(904));
        Assert.Null(player.UtilityFlaskEffects.Of(907));
        player.UtilityFlaskEffects.End(now + 100, all: true, out _);
        inv.Remove(PlayerInventories.Ring1, 908);
        inv.Remove(PlayerInventories.Belt, 903);
        inv.Remove(PlayerInventories.Flask, 904);
        inv.Remove(PlayerInventories.Flask, 907);

        // 5. Glimpse of Chaos ZeroChaosResistance & Doryani's Prototype IgnoreLightningResistance via BuildPoolsFor.
        var zeroChaosMod = FindModWithStat(Stat.ZeroChaosResistance)!;
        var ignoreLightMod = FindModWithStat(Stat.LightningResistanceDoesNotApplyToLightingDamage)!;
        var resRing = ItemCatalog.Create(ironRingBase) with
        {
            Rarity = ItemRarity.Unique,
            Mods =
            [
                MakeMod(zeroChaosMod, Stat.ZeroChaosResistance, 1),
                MakeMod(ignoreLightMod, Stat.LightningResistanceDoesNotApplyToLightingDamage, 1),
            ],
        };
        inv.Put(PlayerInventories.Ring1, new(909, 0, 0, resRing));
        var builtPools = Game.BuildPoolsFor(player, player.Pools.Level);
        Assert.True(builtPools.ZeroChaosResistance);
        Assert.True(builtPools.IgnoreLightningResistance);
        inv.Remove(PlayerInventories.Ring1, 909);
        player.Pools = builtPools with
        {
            ChaosResistance = 75,
            LightningResistance = -200,
        };
        Assert.Equal(0, Game.Resistance(player, DamageType.Chaos));
        Assert.Equal(-200, Game.Resistance(player, DamageType.Lightning));
        Assert.Equal(0, Game.DamageTakenResistance(player, DamageType.Lightning));
    }
}
