using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class GoalWave6And8Tests
{
    static void OpenWorld()
    {
        GameData.Open(TestEnvironment.ScratchWorld);
        QuantityHooks.Install();
        EffectRules.Enabled = true;
        Game.EnsureEffectKinds();
    }

    [Fact]
    public void Wave8_all_20_new_core_combat_formulas_are_active()
    {
        OpenWorld();
        string[] ids =
        [
            "fortification_maximum", "fortification_hit_damage_factor",
            "fortification_duration_seconds", "fortification_stack_bonus",
            "rage_maximum", "rage_loss_delay_seconds", "rage_loss_per_second", "rage_effective",
            "elusive_avoid_pct", "elusive_movement_pct",
            "blind_less_pct", "blind_applied_rating",
            "charge_duration_ms", "charge_damage_more_factor",
            "recoup_rate_per_second", "taunt_duration_seconds",
            "placed_duration_seconds", "trap_trigger_radius",
            "mana_cost_life_split_pct", "evasion_chance_clamped",
        ];
        foreach (string id in ids)
        {
            Assert.True(Quantities.Active(id), $"Expected active Wave 8 formula for {id}");
            Assert.False(string.IsNullOrWhiteSpace(Quantities.Text(id)), $"Expected expression for {id}");
        }
    }

    [Fact]
    public void Hand_of_Thought_and_Motion_adds_lightning_damage_per_10_dex()
    {
        var added = DamageStats.AttributeAdded(k => k switch
        {
            Stat.Dexterity => 350,
            Stat.AttackMinimumAddedLightningDamagePer10Dex => 1,
            Stat.AttackMaximumAddedLightningDamagePer10Dex => 10,
            _ => 0,
        }, DamageType.Lightning, spell: false);

        Assert.Equal(35, added.Min);
        Assert.Equal(350, added.Max);
    }

    [Fact]
    public void The_Burden_of_Shadows_adds_spell_chaos_damage_from_max_life()
    {
        var packet = DamageStats.RawAdded(DamagePacket.Empty, k => k switch
        {
            Stat.MaximumLife => 5000,
            Stat.AdditionalChaosDamageToSpellsEqualToPctMaximumLife => 20,
            _ => 0,
        }, spell: true);

        Assert.Equal(1000, packet[DamageType.Chaos].Min);
        Assert.Equal(1000, packet[DamageType.Chaos].Max);
    }

    [Fact]
    public void The_Winds_of_Fate_caps_crit_at_50_pct_and_zeroes_non_crits()
    {
        int capped = CriticalChanceFinal.Project(1000, 900,
            k => k == Stat.MaximumCriticalStrikeChanceIs50Pct ? 1 : 0, null);
        Assert.Equal(5_000, capped);

        int uncapped = CriticalChanceFinal.Project(1000, 900, _ => 0, null);
        Assert.Equal(10_000, uncapped);

        var mods = HitRollModifiers.From(k => k == Stat.NonCriticalStrikesDealNoDamage ? 1 : 0);
        Assert.True(mods.NonCritsDealNoDamage);
        var hit = DamagePacket.Of(DamageType.Physical, 500, 500);
        Assert.True(mods.CompleteCriticalMultiplier(hit, new Random(1), critical: false, criticalDoubleDamage: 0).IsZero);
        Assert.Equal(500, mods.CompleteCriticalMultiplier(hit, new Random(1), critical: true, criticalDoubleDamage: 0)[DamageType.Physical].Min);
    }

    [Fact]
    public void Volkuurs_Guidance_lightning_allows_lightning_damage_to_poison()
    {
        var raw = DamagePacket.Of(DamageType.Lightning, 1000, 1000);
        var ctx = new AilmentPanelStats.Context("spell", Spell: true);

        var withoutVolkuur = AilmentPanelStats.Compute(ctx, raw, new DamageConversion(), _ => 0);
        int poisonOff = withoutVolkuur.First(r => r.Stat == Stat.Of("minimum_poison_damage_to_deal_per_minute_from_non_critical_spell_damage")).Value;
        Assert.Equal(0, poisonOff);

        var withVolkuur = AilmentPanelStats.Compute(ctx, raw, new DamageConversion(),
            k => k == Stat.BaseLightningDamageCanPoison ? 1 : 0);
        int poisonOn = withVolkuur.First(r => r.Stat == Stat.Of("minimum_poison_damage_to_deal_per_minute_from_non_critical_spell_damage")).Value;
        Assert.True(poisonOn > 0, $"Expected positive lightning poison DPS with Volkuur's Guidance, got {poisonOn}");
    }

    [Fact]
    public void Rigwalds_Curse_applies_claw_damage_and_crit_to_unarmed_melee()
    {
        var unarmed = new SkillCatalog.Unarmed(1000, 10, 20, 10) { ItemClass = null };
        int noCurse = WeaponTypeDamage.Any(unarmed, k => k == Stat.ClawDamagePlusPct ? 80 : 0);
        int withCurse = WeaponTypeDamage.Any(unarmed, k => k switch
        {
            Stat.ClawDamagePlusPct => 80,
            Stat.ModifiersToClawDamageAlsoAffectUnarmedMeleeDamage => 1,
            _ => 0,
        });
        Assert.Equal(0, noCurse);
        Assert.Equal(80, withCurse);

        var unarmedProfile = new WeaponProfile { Unarmed = true };
        long critOff = AttackBaseCriticalStrike.IncreasedSum(unarmedProfile, k => k == Stat.ClawCriticalStrikeChancePlusPct ? 120 : 0);
        long critOn = AttackBaseCriticalStrike.IncreasedSum(unarmedProfile, k => k switch
        {
            Stat.ClawCriticalStrikeChancePlusPct => 120,
            Stat.ModifiersToClawCriticalStrikeChanceAlsoAffectUnarmedMeleeCriticalStrikeChance => 1,
            _ => 0,
        });
        Assert.Equal(0, critOff);
        Assert.Equal(120, critOn);
    }

    [Fact]
    public void Wings_of_Entropy_adds_off_hand_local_chaos_damage()
    {
        var basis = (AttackMs: 1000, Min: 50, Max: 100, Range: 11);
        long Get(uint k) => k switch
        {
            Stat.UniqueLocalMinimumAddedChaosDamageWhenInOffHand => 75,
            Stat.UniqueLocalMaximumAddedChaosDamageWhenInOffHand => 125,
            _ => 0,
        };
        var main = ItemWeaponStats.Calculate(basis, Get, 0, mainHand: true);
        var off = ItemWeaponStats.Calculate(basis, Get, 0, mainHand: false);
        Assert.Equal(0, main.Damage[DamageType.Chaos].Min);
        Assert.Equal(75, off.Damage[DamageType.Chaos].Min);
        Assert.Equal(125, off.Damage[DamageType.Chaos].Max);
    }

    [Fact]
    public void Blackflame_marks_ignites_as_dealing_chaos_damage()
    {
        var settings = MonsterIgnites.Settings.From([], "spell",
            k => k == Stat.EnemiesYouIgniteTakeChaosDamageFromIgniteInstead ? 1 : 0) with
        {
            Chance = 100, Min = 200, Max = 200, CriticalMin = 200, CriticalMax = 200, Seconds = 4,
        };
        Assert.True(settings.DealsChaos);

        var ignites = new MonsterIgnites();
        Assert.True(ignites.TryApply(settings, critical: false, now: 1.0, avoid: 0, immune: false, new Random(7)));
        Assert.True(ignites.ActiveDealsChaos(1.5));
        Assert.False(ignites.ActiveDealsChaos(6.0));
    }

    [Fact]
    public void Kaoms_Spirit_blocks_life_regen_and_preserves_gross_life_regen()
    {
        int Get(uint k) => k switch
        {
            Stat.BaseLifeRegenerationRatePerMinute => 12_000, // 200/s
            Stat.LifeRecoveryFromRegenerationIsNotApplied => 1,
            _ => 0,
        };
        var (life, es) = PanelStats.LifeRegeneration(Get, 4000, 0);
        Assert.Equal(0, life);
        Assert.Equal(0, es);
        Assert.Equal(12_000, PanelStats.GrossLifeRegenerationPerMinute(Get, 4000), 6);
    }

    [Fact]
    public void Minimum_Rage_notable_floors_rage_against_decay()
    {
        var rage = new RageState();
        var inputs = new RageState.Inputs(MaximumBonus: 20) { Minimum = 10 };
        Assert.Equal(10, rage.Read(0, inputs).Current);
        rage.Gain(15, 0, inputs);
        Assert.Equal(25, rage.Read(0, inputs).Current);
        // After long decay delay, Rage drops to 10 (Minimum), never 0.
        Assert.Equal(10, rage.Read(100, inputs).Current);
    }

    [Fact]
    public void Woespike_preserves_strongest_impale_stack_on_trigger()
    {
        var impale = new ImpaleState();
        impale.Apply(100, now: 0, hits: 1);
        impale.Apply(500, now: 0, hits: 1);
        Assert.Equal(2, impale.Stacks);

        var reflected = new List<ImpaleState.ReflectedStack>();
        impale.Trigger(now: 0.5, consumeAll: false, consumeHit: true, reflected, preserveStrongest: true);
        Assert.Equal(2, reflected.Count);
        Assert.Equal(1, impale.Stacks); // weakest (100) consumed; strongest (500) preserved!
        Assert.Equal(50.0, impale.Bonus, 6);
    }

    [Fact]
    public void Tanu_Ahi_fires_LifeRemovedAtFull_when_active_life_leech_ends_at_full()
    {
        var leech = new LeechSession();
        double? firedAt = null;
        leech.LifeRemovedAtFull = t => firedAt = t;

        var limits = LeechLimits.Resolve(_ => 0, 1000, 500, 0);
        leech.Configure(0, limits, _ => 0);
        leech.Hit(0, (200, 0, 0), lifeFull: false, manaFull: false, shieldFull: false);
        Assert.True(leech.Life.Active(0.1));

        leech.ClearFull(0.2, life: true, mana: false, shield: false);
        Assert.Equal(0.2, firedAt);
        Assert.False(leech.Life.Active(0.2));
    }

    [Fact]
    public void Gluttonous_Tide_converts_frenzy_charges_into_additional_arrows()
    {
        var baseProfile = new ProjectileProfile("Bow") { Speed = 80, Range = 100, Count = 1 };
        var resolved = GatewayProjectileModifiers.Resolve(baseProfile, k => k switch
        {
            Stat.BowAttacksTurnFrenzyChargesIntoAdditionalArrows => 1,
            Stat.CurrentFrenzyCharges => 4,
            _ => 0,
        }, attack: true, arrows: true);
        Assert.Equal(5, resolved.Count);
    }

    [Fact]
    public void Goblinedge_extends_held_frenzy_and_power_charge_duration()
    {
        var state = new Charges.State();
        var limits = new Charges.Limits(Maximum: 3, Minimum: 0, DurationMs: 10_000);
        state.Gain(ChargeType.Frenzy, 1, now: 10.0, limits);
        Assert.Equal(20.0, state.ExpiresAt(ChargeType.Frenzy), 6);

        state.Extend(ChargeType.Frenzy, 3.0, now: 12.0);
        Assert.Equal(23.0, state.ExpiresAt(ChargeType.Frenzy), 6);
    }

    [Fact]
    public void Wave6_notables_and_SelfFlagellation_QueenOfTheForest_work_as_expected()
    {
        Assert.Equal(2, Game.PlayerSelfCurseLimit(k => k == Stat.NumberOfAdditionalCursesAllowedOnSelf ? 1 : 0));

        var weapon = new SkillCatalog.Unarmed(1000, 100, 100, 10) { ItemClass = "Two Hand Sword" };
        var hitNoNotable = SupportedAttackDamage.Hit(weapon, _ => 0, new HashSet<int> { 19, 7 }, new AttackAccuracyProfile(1000));
        var hitNotable = SupportedAttackDamage.Hit(weapon, k => k == Stat.TwoHandedMeleeAreaDamagePlusPct ? 50 : 0,
            new HashSet<int> { 19, 7 }, new AttackAccuracyProfile(1000));
        Assert.Equal(100, hitNoNotable[DamageType.Physical].Min, 6);
        Assert.Equal(150, hitNotable[DamageType.Physical].Min, 6);
    }

    [Fact]
    public void All_fx_rules_compile_cleanly_after_Wave6_and_Wave8()
    {
        OpenWorld();
        Assert.NotNull(GameData.Current);
        ItemEffectRules.Validate(GameData.Current);
        Assert.True(ItemEffectRules.Current.HasBlockRules);
    }
}
