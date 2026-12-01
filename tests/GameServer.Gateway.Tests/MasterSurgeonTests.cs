using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class MasterSurgeonTests
{
    [Fact]
    public async Task Pathfinder_master_surgeon_and_master_distiller_work_end_to_end()
    {
        await Master_surgeon_allows_life_and_hybrid_flasks_at_full_life_applies_50_less_recovery_and_keeps_effect();
        await Without_master_surgeon_life_flask_is_refused_at_full_life_and_removed_at_full_life();
        await MasterDistillerTests.Non_channelled_skill_consumes_qualifying_bismuth_diamond_and_amethyst_charges_and_grants_bonuses();
        await MasterDistillerTests.Channelled_and_insufficient_charge_flasks_are_not_consumed_and_lowest_slot_is_chosen();
        await MasterDistillerTests.Master_distiller_avoids_synchronous_saves_and_cancelled_cast_charges();
        MasterDistillerTests.Master_distiller_stacks_phys_as_chaos_with_existing_character_gain_on_default_and_ranged_attacks();
        await MasterDistillerTests.Master_distiller_propagates_to_scheduled_runtime_skills_and_brands();
    }

    static async Task Master_surgeon_allows_life_and_hybrid_flasks_at_full_life_applies_50_less_recovery_and_keeps_effect()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
            !ReferenceEquals(p, player) ? s : new Dictionary<uint, int>(s)
            {
                [Stat.LifeFlaskEffectsAreNotRemovedAtFullLife] = 1,
                [Stat.PathfinderFlaskLifeToRecoverPlusPctFinal] = -50,
            });
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            var lifeType = Program.Items.Find("Divine Life Flask")!;
            var lifeFlask = Program.Items.FlaskOf(lifeType)!;
            var lifeCharges = Program.Items.FlaskChargesOf(lifeType)!;
            var lifeItem = ItemCatalog.Create(lifeType) with { Charges = lifeCharges.MaxCharges };
            items.Add(PlayerInventories.Flask, 0, 0, lifeItem);

            var hybridType = Program.Items.Find("Hallowed Hybrid Flask")!;
            var hybridFlask = Program.Items.FlaskOf(hybridType)!;
            var hybridCharges = Program.Items.FlaskChargesOf(hybridType)!;
            var hybridItem = ItemCatalog.Create(hybridType) with { Charges = hybridCharges.MaxCharges };
            items.Add(PlayerInventories.Flask, 1, 0, hybridItem);

            Game.RecomputePoolsAndSpeed(player);
            player.PlayerLife = player.PlayerMaxLife;
            player.PlayerMana = player.Pools.Mana;

            // FlaskRecovery.For applies -50% final life recovery while leaving mana recovery unscaled.
            var hybridCalc = FlaskRecovery.For(hybridFlask, hybridItem, new Dictionary<uint, int>(),
                stat => Game.CharacterPlayerStats(player).GetValueOrDefault(stat),
                player.PlayerLife, player.PlayerMaxLife);
            Assert.Equal(hybridFlask.LifePerUse * 0.5, hybridCalc.Life, 6);
            Assert.Equal(hybridFlask.ManaPerUse, hybridCalc.Mana, 6);
            Assert.True(hybridCalc.LifeStaysAtFull);
            Assert.False(hybridCalc.ManaStaysAtFull);

            // Life flask can be used at full life and spends charges.
            await Game.UseFlask(player, 0);
            Assert.Equal(lifeCharges.MaxCharges - lifeCharges.ChargesPerUse,
                items.Items(PlayerInventories.Flask).Single(f => f.X == 0).Item.Charges);
            Assert.True(player.FlaskEffects.Any);
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FlaskEffectLifeBuffRow));

            // Full-pool settlement at full life keeps the life flask effect and its buff running.
            var (lifeTick1, _, ended1) = Game.AdvanceFlaskRecovery(player, 10, 11);
            Assert.Equal(lifeFlask.LifePerUse * 0.5 / lifeFlask.Seconds, lifeTick1, 3);
            ended1.AddRange(player.FlaskEffects.End(e => e.EndsWhenFull(lifeFull: true, manaFull: true)));
            Assert.Empty(ended1);
            Assert.True(player.FlaskEffects.Any);
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FlaskEffectLifeBuffRow));

            // Hybrid flask can also be used when both life and mana are full; its mana effect ends at full mana
            // while its life effect remains active.
            await Game.UseFlask(player, 1);
            Assert.Equal(hybridCharges.MaxCharges - hybridCharges.ChargesPerUse,
                items.Items(PlayerInventories.Flask).Single(f => f.X == 1).Item.Charges);
            Assert.True(player.FlaskEffects.AnyMana);
            var (_, _, endedHybrid) = Game.AdvanceFlaskRecovery(player, 11, 11.5);
            endedHybrid.AddRange(player.FlaskEffects.End(e => e.EndsWhenFull(lifeFull: true, manaFull: true)));
            await Game.EndFlaskEffects(player, endedHybrid, "full pools");
            Assert.False(player.FlaskEffects.AnyMana);
            Assert.True(player.FlaskEffects.Any);
            Assert.True(player.Area.Buffs.HasRow(player.Id, Game.FlaskEffectLifeBuffRow));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    static async Task Without_master_surgeon_life_flask_is_refused_at_full_life_and_removed_at_full_life()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new TestClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            var lifeType = Program.Items.Find("Divine Life Flask")!;
            var lifeCharges = Program.Items.FlaskChargesOf(lifeType)!;
            items.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(lifeType) with { Charges = lifeCharges.MaxCharges });
            Game.RecomputePoolsAndSpeed(player);

            // Refused at full life without Master Surgeon.
            player.PlayerLife = player.PlayerMaxLife;
            await Game.UseFlask(player, 0);
            Assert.Equal(lifeCharges.MaxCharges, items.Items(PlayerInventories.Flask).Single().Item.Charges);
            Assert.False(player.FlaskEffects.Any);

            // Allowed below full life, then removed once life reaches full.
            player.PlayerLife = player.PlayerMaxLife - 100;
            await Game.UseFlask(player, 0);
            Assert.Equal(lifeCharges.MaxCharges - lifeCharges.ChargesPerUse,
                items.Items(PlayerInventories.Flask).Single().Item.Charges);
            Assert.True(player.FlaskEffects.Any);

            var (_, _, ended) = Game.AdvanceFlaskRecovery(player, 10, 10.5);
            ended.AddRange(player.FlaskEffects.End(e => e.EndsWhenFull(lifeFull: true, manaFull: false)));
            await Game.EndFlaskEffects(player, ended, "life full");
            Assert.False(player.FlaskEffects.Any);
            Assert.False(player.Area.Buffs.HasRow(player.Id, Game.FlaskEffectLifeBuffRow));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }
}
