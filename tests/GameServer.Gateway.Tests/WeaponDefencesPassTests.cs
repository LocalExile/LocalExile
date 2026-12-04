using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Deterministic verification of weapon/ailment/Berserker fixes, DoT damage-taken-as shifts,
/// Agnostic/Solipsism/Runebinder/Ghost Dance/Divine Shield keystones, native ES recoup, Life6/ES5 masteries,
/// and totem passive stats.</summary>
internal sealed class WeaponDefencesPassTests
{
    internal void Weapon_ailment_berserker_dot_shift_and_totem_passives_work()
    {
        var player = SpellTotemExecutionTests.PlayerOf("weapon-defences");

        // 1. Sceptre counts as Mace in WeaponProfile (matching WeaponTypeDamage).
        var items = Game.ItemsOf(player);
        var sceptre = ItemCatalog.Create(Program.Items.Find("Driftwood Sceptre")!);
        items.Add(PlayerInventories.Weapon1, 0, 0, sceptre);
        Assert.True(Game.WeaponProfileFor(player, activeSet: true).Mace);

        // 2. Melee & 2H melee ailment damage apply to ALL ailment types (Ignite/Chaos Poison, not only Physical),
        //    plus Arrow Nova less multiplier and Berserker Aspect of Carnage (40% more).
        var ailmentStats = new Dictionary<uint, int>
        {
            [Stat.MainHandWeaponType] = 4, // Two Hand Mace
            [Stat.MeleeWeaponAilmentDamagePlusPct] = 30,
            [Stat.TwoHandedMeleeWeaponAilmentDamagePlusPct] = 40,
            [Stat.BerserkerDamagePlusPctFinal] = 40,
            [Stat.SupportRainProjectileDamagePlusPctFinal] = -20,
        };
        int AilmentGet(uint k) => ailmentStats.GetValueOrDefault(k);
        var (weaponAny, weaponExtra) = WeaponTypeDamage.Ailment(4, AilmentGet);
        Assert.Equal(70, weaponAny);
        Assert.Equal(0, weaponExtra.Physical);

        // 100 Fire -> 90% ignite/s * 60 = 5400 base/min; * (1 + 0.70) * 1.40 (Berserker) * 0.80 (Arrow Nova) = 10281.6 -> 10282.
        var igniteRows = AilmentPanelStats.Compute(
                new AilmentPanelStats.Context("main_hand", Spell: false, Melee: true),
                DamagePacket.Of(DamageType.Fire, 100, 100), new DamageConversion(), AilmentGet)
            .ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal(10282, igniteRows[Stat.MaximumIgniteDamageToDealPerMinuteFromNonCriticalMainHandDamage]);

        // 3. PlayerHitDamage: Aspect of Carnage (40% more) + Totem Spell Damage (only when spell && IsTotem).
        var hitStats = new Dictionary<uint, int>
        {
            [Stat.BerserkerDamagePlusPctFinal] = 40,
            [Stat.TotemSpellsDamagePlusPct] = 25,
            [Stat.IsTotem] = 1,
        };
        var totemSpellHit = PlayerHitDamage.Resolve(
            DamagePacket.Of(DamageType.Fire, 100, 100), hitStats.GetValueOrDefault, new DamageConversion(), spell: true);
        Assert.Equal(175, Math.Round(totemSpellHit[DamageType.Fire].Min)); // 100 * 1.25 * 1.40 = 175
        hitStats[Stat.IsTotem] = 0;
        var selfSpellHit = PlayerHitDamage.Resolve(
            DamagePacket.Of(DamageType.Fire, 100, 100), hitStats.GetValueOrDefault, new DamageConversion(), spell: true);
        Assert.Equal(140, Math.Round(selfSpellHit[DamageType.Fire].Min)); // 100 * 1.40 = 140

        // 4. DoT shift: Cloak of Flame (40% Phys Hit+DoT taken as Fire) mitigates Bleed via Fire Resistance,
        //    and Divine Flesh (50% Fire DoT taken as Chaos) routes shifted Chaos around ES to Life.
        var cloakStats = new Dictionary<uint, int> { [Stat.PhysicalHitAndDotDamagePctTakenAsFire] = 40 };
        var shiftedBleed = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Physical, 100, 100), cloakStats.GetValueOrDefault);
        Assert.Equal(60, Math.Round(shiftedBleed[DamageType.Physical].Min));
        Assert.Equal(40, Math.Round(shiftedBleed[DamageType.Fire].Min));

        player.Pools = player.Pools with { Life = 1000, FireResistance = 75, FireMaxResistance = 75, ChaosResistance = 0, ChaosMaxResistance = 75 };
        player.PlayerLife = 1000;
        player.EnergyShield.SetMaximum(0, refill: true);
        player.IncomingAilments.Clear();
        player.IncomingAilments.ApplyBleed(now: 0, perSecond: 100, seconds: 5);
        // 60% phys (0% PDR) + 40% fire (75% res -> 10) = 70 damage over 1s instead of 100.
        Game.AdvancePlayerAilmentsLocked(player, 0, 1, cloakStats);
        Assert.Equal(930u, player.PlayerLife);

        // Ignite with Divine Flesh (50% Fire DoT taken as Chaos): 75% Fire Res -> 125 to Life, 0% Chaos Res -> 500 to Life.
        player.IncomingAilments.Clear();
        player.ElementalAilments.Clear();
        player.PlayerLife = 1000;
        player.EnergyShield.SetMaximum(500, refill: true);
        var divineFleshStats = new Dictionary<uint, int>
        {
            [Stat.KeystoneDivineFlesh] = 1,
            [Stat.FireDamageOverTimePctTakenAsChaos] = 50,
        };
        player.ElementalAilments.Inflict(PlayerElementalAilments.Kind.Ignite, magnitude: 1000, seconds: 4, now: 0,
            divineFleshStats.GetValueOrDefault, new Random(1));
        Game.AdvancePlayerAilmentsLocked(player, 0, 1, divineFleshStats);
        Assert.Equal(500u, player.EnergyShield.Current); // Divine Flesh bypasses the shield for both types.
        Assert.Equal(375u, player.PlayerLife);           // 1000 - 125 Fire DoT - 500 Chaos DoT

        // 5. Runebinder (-1 max totems) & Totem passive helpers + totem life regen.
        var totemStats = new Dictionary<uint, int>
        {
            [Stat.TotemElementalResistancePct] = 20,
            [Stat.TotemsActionSpeedCannotBeModifiedBelowBase] = 1,
            [Stat.TotemsCannotBeStunned] = 1,
            [Stat.TotemCriticalStrikeMultiplierPlus] = 20,
        };
        Assert.Equal(20, Game.TotemElementalResistanceBonus(totemStats));
        Assert.Equal(1.0, Game.TotemActionSpeedFactor(0.7, totemStats));
        Assert.True(Game.TotemCannotBeStunned(totemStats));
        Assert.Equal(20, Game.TotemCriticalMultiplierBonus(totemStats, new Dictionary<uint, int>()));

        var shockwave = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemShockwaveTotem")!);
        foreach (var prev in items.EquipmentSnapshot().Where(e => e.Row == PlayerInventories.Weapon1))
            items.Remove(PlayerInventories.Weapon1, prev.Item.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, sceptre with { Sockets = [new ItemSocket(SocketColour.Red, shockwave)], Links = [1] });
        ushort skillId = Game.GemSkillEffects(player).Single().Id;
        var extraStats = new Dictionary<uint, int>();
        using var statHook = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (ReferenceEquals(p, player))
                foreach (var (k, v) in extraStats) s[k] = v;
            return s;
        });
        Assert.Equal(1, Game.TotemLimit(player, skillId));
        extraStats[Stat.KeystoneRunebinder] = 1;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(0, Game.TotemLimit(player, skillId));
        extraStats[Stat.KeystoneAncestralBond] = 1;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(1, Game.TotemLimit(player, skillId));

        // Ancestral Guidance totem regeneration: 120%/min = 2%/s -> 20 life/s on a 1000-life totem.
        extraStats[Stat.TotemsRegeneratePctLifePerMinute] = 120;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        var totem = new TotemState.Totem(9001, skillId, (10, 10), maxLife: 1000, until: 100, aura: null) { Life = 500 };
        player.Totems.Place(totem, limit: 1, now: 0);
        Game.TickTotemRegenLocked(player, 10.0);
        Game.TickTotemRegenLocked(player, 12.0);
        Assert.Equal(540u, totem.Life);
    }

    internal void Keystones_recoup_and_life_es_masteries_work()
    {
        var player = SpellTotemExecutionTests.PlayerOf("keystones-masteries");

        // 1. The Agnostic: sacrifices 20% of Max Mana/s while not on Full Life, stops at Full Life or 0 Mana.
        var agnosticStats = new Dictionary<uint, int> { [Stat.KeystoneMiracleOfThaumaturgy] = 1 };
        var (sac1, rec1) = Game.AgnosticStep(currentLife: 500, maxLife: 1000, lifeCap: 1000,
            currentMana: 500, maxMana: 1000, seconds: 1.0, agnosticStats);
        Assert.Equal(200, sac1, 3);
        Assert.Equal(200, rec1, 3);
        var (sacFull, recFull) = Game.AgnosticStep(currentLife: 1000, maxLife: 1000, lifeCap: 1000,
            currentMana: 500, maxMana: 1000, seconds: 1.0, agnosticStats);
        Assert.Equal(0, sacFull);
        Assert.Equal(0, recFull);
        var (sacZeroMana, recZeroMana) = Game.AgnosticStep(currentLife: 500, maxLife: 1000, lifeCap: 1000,
            currentMana: 0, maxMana: 1000, seconds: 1.0, agnosticStats);
        Assert.Equal(0, sacZeroMana);
        Assert.Equal(0, recZeroMana);

        // 2. Solipsism: 2% reduced Elemental Ailment duration per 15 Intelligence (300 Int = 40% reduced -> 2.4s ignite).
        var ailments = new PlayerElementalAilments();
        var solipsismStats = new Dictionary<uint, int>
        {
            [Stat.KeystoneSolipsism] = 1,
            [Stat.Intelligence] = 300,
        };
        ailments.Inflict(PlayerElementalAilments.Kind.Ignite, magnitude: 100, seconds: 4.0, now: 10.0,
            solipsismStats.GetValueOrDefault, new Random(1));
        Assert.Equal(100, ailments.Magnitude(PlayerElementalAilments.Kind.Ignite, 12.3));
        Assert.Equal(0, ailments.Magnitude(PlayerElementalAilments.Kind.Ignite, 12.5));

        // 3. Ghost Dance: gain 1 shroud every 2s up to 3; on hit, lose 1 shroud and recover 3% of Evasion (capped at Evasion).
        player.PlayerLife = 1000;
        player.Pools = player.Pools with { Evasion = 1000, Armour = 400, EnergyShield = 2000 };
        player.EnergyShield.SetMaximum(2000, refill: false);
        var ghostStats = new Dictionary<uint, int> { [Stat.KeystoneGhostDance] = 1 };
        Game.ClearGhostDance(player);
        Game.AdvanceGhostDanceLocked(player, 0.0, ghostStats.GetValueOrDefault);
        Assert.Equal(0, Game.GhostShroudCount(player));
        Game.AdvanceGhostDanceLocked(player, 6.0, ghostStats.GetValueOrDefault);
        Assert.Equal(3, Game.GhostShroudCount(player));
        double recovered = Game.ConsumeGhostShroudOnHitLocked(player, 6.5, ghostStats);
        Assert.Equal(2, Game.GhostShroudCount(player));
        Assert.Equal(30, Math.Round(recovered));
        Assert.Equal(30u, player.EnergyShield.Current);
        Assert.Equal(1000u, Game.EnergyShieldCapForKeystones(player, 2000, ghostStats));

        // 4. Divine Shield: 3% of physical damage prevented in past 4s regenerated as ES/s, capped at Armour (400).
        var divineShieldStats = new Dictionary<uint, int> { [Stat.KeystoneDivineShield] = 1 };
        Game.ClearDivineShield(player);
        Game.RecordDivineShieldPreventedLocked(player, 10.0, 1000, divineShieldStats);
        Assert.Equal(30, Game.TakeDivineShieldPreventedLocked(player, 10.0, 11.0, divineShieldStats.GetValueOrDefault), 3);
        Assert.Equal(0, Game.TakeDivineShieldPreventedLocked(player, 14.0, 15.0, divineShieldStats.GetValueOrDefault), 3);
        Assert.Equal(400u, Game.EnergyShieldCapForKeystones(player, 2000, divineShieldStats));

        // 5. Native ES Recoup (triple-pool, elemental, Absorption Charges, suppressed spell).
        var recoupStats = new Dictionary<uint, int>
        {
            [Stat.DamageTakenGoesToLifeManaEsOver4SecondsPct] = 10,
            [Stat.ElementalDamagePctRecoupedAsEs] = 15,
            [Stat.CurrentAbsorptionCharges] = 3, // 3 * 12% = 36% elemental
            [Stat.SuppressedSpellDamageTakenPctRecoupedAsEs] = 20,
        };
        var hit = DamagePacket.Of(DamageType.Fire, 100, 100).Add(DamageType.Physical, new(100, 100));
        // Total = 200 (10% triple = 20, 20% suppressed = 40) + Fire 100 (15% + 36% = 51) => 111 ES recouped.
        Assert.Equal(111, Math.Round(Game.EnergyShieldRecoupOf(recoupStats.GetValueOrDefault, hit, suppressed: true)));

        // 6. Life6 Mastery: 15% of all skill costs paid as Life instead of Mana (stacks with attack split).
        var costStats = new Dictionary<uint, int>
        {
            [Stat.BaseSkillCostLifeInsteadOfManaPct] = 15,
            [Stat.BaseAttackSkillCostLifeInsteadOfManaPct] = 30,
        };
        Assert.Equal(15, ManaRecoveryRules.LifeCostSplitPct(costStats.GetValueOrDefault, isAttack: false));
        Assert.Equal(45, ManaRecoveryRules.LifeCostSplitPct(costStats.GetValueOrDefault, isAttack: true));
        var (manaCost, _, lifeCost) = ManaRecoveryRules.SplitCostToLife(100, costStats.GetValueOrDefault, channelled: false, more: 1, splitPercent: 15);
        Assert.Equal(85, manaCost);
        Assert.Equal(15, lifeCost);

        // 7. EnergyShield5 Mastery: 30% of Chaos damage does not bypass ES (hits & DoTs).
        using var f = new MinionUtilityTests.Fixture();
        var es5Stats = new Dictionary<uint, int> { [Stat.BaseChaosDamageDamagesEnergyShieldPct] = 30 };
        Assert.Equal(70, Game.ChaosEnergyShieldBypassPct(f.Player, es5Stats));
        f.Player.Pools = f.Player.Pools with { Life = 1000, EnergyShield = 500 };
        f.Player.PlayerLife = 1000;
        f.Player.EnergyShield.SetMaximum(500, refill: true);
        int lifeHit = Game.DamagePlayerHitTyped(f.Player, physical: 0, other: 0, chaos: 100, at: 20.0, es5Stats,
            DamagePacket.Of(DamageType.Chaos, 100, 100));
        Assert.Equal(70, lifeHit);
        Assert.Equal(470u, f.Player.EnergyShield.Current);
        int lifeDot = Game.DamagePlayerChaosOverTime(f.Player, chaosDamage: 100, at: 21.0, es5Stats);
        Assert.Equal(70, lifeDot);
        Assert.Equal(440u, f.Player.EnergyShield.Current);
    }
}
