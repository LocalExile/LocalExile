using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// GEPL CooldownBypassType names the charge a cooling skill spends (the client's 0x141ea4290): 1 Endurance, 2 Frenzy,
// 3 Power, 0 and 4 none; the power override (Flicker Strike of Power) wins over the type.
public sealed class CooldownBypassTests
{
    [Fact]
    public void Vigilant_Strike_spends_its_discounted_cost_and_bypass_charge_together()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        ushort skillId = Assert.Single(fixture.Equip(("Vigilant Strike", 20)));
        var gloves = Assert.IsType<Item>(new UniqueCatalog(Program.Items).Create("Wyrmsign", new Random(1)));
        Game.ItemsOf(player).Add(PlayerInventories.Gloves, 0, 0, gloves);
        var charge = Game.ChargesOf(player);
        var limits = charge.Limits(ChargeType.Endurance);
        var skill = Game.SupportedSkill(player, skillId);
        var plan = Game.CooldownForSkill(player, skillId);
        Assert.NotNull(plan);

        Assert.True(Game.PayMana(player, skillId, out uint normalCost, out _));
        charge.State.Set(ChargeType.Endurance, limits.Minimum + 1, Game.AreaTime(player), limits);
        Assert.True(Game.PayMana(player, skillId, out uint discountedCost, out _));
        Assert.True(discountedCost < normalCost);

        int acceptedActions = 0;
        bool Admit() => Game.TryBeginSkillCooldownUse(player, skillId, skill.Effect, plan,
            false, () => acceptedActions++, out _);

        Assert.True(Admit());
        var state = Game.SingleUseState(player, skill.Effect, skillId)!;
        Assert.Equal(1, state.SpentUses);
        player.PlayerMana = discountedCost - 1;
        Assert.False(Admit());
        Assert.Equal(discountedCost - 1, player.PlayerMana);
        Assert.Equal(limits.Minimum + 1, charge.Effective(ChargeType.Endurance));
        Assert.Equal(1, acceptedActions);

        player.PlayerMana = discountedCost;
        Assert.True(Admit());
        Assert.Equal(0u, player.PlayerMana);
        Assert.Equal(limits.Minimum, charge.Effective(ChargeType.Endurance));
        Assert.Equal(2, acceptedActions);
        Assert.Equal(1, state.SpentUses);
    }

    [Fact]
    public void Bypass_types_name_their_charge()
    {
        Assert.Equal(ChargeType.Endurance, CooldownBypass.Charge(1, false));
        Assert.Equal(ChargeType.Frenzy, CooldownBypass.Charge(2, false));
        Assert.Equal(ChargeType.Power, CooldownBypass.Charge(3, false));
        Assert.Null(CooldownBypass.Charge(4, false));
        Assert.Null(CooldownBypass.Charge(0, false));
        Assert.Equal(ChargeType.Power, CooldownBypass.Charge(2, true));
        // The Crucible override reaches Flicker Strike and Vigilant Strike (transfigured too) when they bypass at all.
        Assert.True(CooldownBypass.FlickerVigilantOverride("FlickerStrike", 2));
        Assert.True(CooldownBypass.FlickerVigilantOverride("FlickerStrikeAltX", 2));
        Assert.True(CooldownBypass.FlickerVigilantOverride("VigilantStrike", 1));
        Assert.False(CooldownBypass.FlickerVigilantOverride("VaalFlickerStrike", 4));
        Assert.False(CooldownBypass.FlickerVigilantOverride("FlickerStrikeProphecy", 4));
        Assert.False(CooldownBypass.FlickerVigilantOverride("VigilantStrikeMercenary", 1));
        Assert.False(CooldownBypass.FlickerVigilantOverride("ColdSnap", 2));
    }

    [Fact]
    public async Task Flicker_Strike_of_Power_and_Flicker_Strike_bypass_cooldown_and_defer_charge_presentation()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        ushort powerFlicker = Assert.Single(fixture.Equip(("Flicker Strike of Power", 20)));
        var skill = Game.SupportedSkill(player, powerFlicker);
        var plan = Game.CooldownForSkill(player, powerFlicker);
        Assert.NotNull(plan);
        Assert.Equal(1, skill.Stats.GetValueOrDefault(CooldownBypass.PowerOverride));

        var charges = Game.ChargesOf(player);
        double now = Game.AreaTime(player);
        var powerLimits = charges.Limits(ChargeType.Power);
        var frenzyLimits = charges.Limits(ChargeType.Frenzy);
        // Set initial presentation baseline with 2 Power Charges and 2 Frenzy Charges.
        charges.State.Set(ChargeType.Power, 2, now, powerLimits);
        charges.State.Set(ChargeType.Frenzy, 2, now, frenzyLimits);
        Assert.NotEmpty(charges.Presentation(now, () => 1));

        // First cast consumes the stored cooldown use (not a charge).
        Assert.True(Game.TryBeginSkillCooldownUse(player, powerFlicker, skill.Effect, plan, false, () => { }, out _));
        Assert.Equal(2, charges.Effective(ChargeType.Power));
        Assert.Equal(2, charges.Effective(ChargeType.Frenzy));

        // Second cast while cooling down spends a Power Charge (not Frenzy) and holds presentation until 0x01ab completes.
        Assert.True(Game.TryBeginSkillCooldownUse(player, powerFlicker, skill.Effect, plan, false, () => { }, out _));
        Assert.Equal(1, charges.Effective(ChargeType.Power));
        Assert.Equal(2, charges.Effective(ChargeType.Frenzy));
        Assert.True(charges.PresentationHeld(ChargeType.Power, now));
        Assert.Empty(charges.Presentation(now, () => 1));

        // Releasing after action acknowledgement (SendNativeCooldownRefresh) allows the charge buff update to publish.
        await Game.SendNativeCooldownRefresh(player);
        Assert.False(charges.PresentationHeld(ChargeType.Power, now));
        var published = charges.Presentation(now, () => 1);
        Assert.Contains(published, c => c.Type == ChargeType.Power && c.Count == 1);

        // Predictive resync forces re-presentation even when server charge count did not change.
        charges.ResyncPresentation(ChargeType.Power);
        var resynced = charges.Presentation(now, () => 1);
        Assert.Contains(resynced, c => c.Type == ChargeType.Power && c.Count == 1);

        // Regular Flicker Strike bypasses with Frenzy Charges.
        ushort frenzyFlicker = Assert.Single(fixture.Equip(("Flicker Strike", 20)));
        var frenzySkill = Game.SupportedSkill(player, frenzyFlicker);
        var frenzyPlan = Game.CooldownForSkill(player, frenzyFlicker);
        Assert.NotNull(frenzyPlan);
        Assert.True(Game.TryBeginSkillCooldownUse(player, frenzyFlicker, frenzySkill.Effect, frenzyPlan, false, () => { }, out _));
        Assert.True(Game.TryBeginSkillCooldownUse(player, frenzyFlicker, frenzySkill.Effect, frenzyPlan, false, () => { }, out _));
        Assert.Equal(1, charges.Effective(ChargeType.Frenzy));
        Assert.True(charges.PresentationHeld(ChargeType.Frenzy, now));
        await Game.SendNativeCooldownRefresh(player);
        Assert.False(charges.PresentationHeld(ChargeType.Frenzy, now));
    }
}
