using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class RecoveryCeilingTests
{
    // "Cannot Recover Life or Energy Shield above 50%": Valdo's Ritual map mod (map_ritual_..., only while is_in_ritual)
    // and Executioner's Presence (archnemesis_...). Both reach the player's stats, cap every Life recovery that passes
    // no ceiling of its own, cap Energy Shield, and stop the client's Life prediction at the cap.
    [Fact]
    public void Ritual_map_mod_and_Executioners_Presence_cap_life_and_energy_shield_recovery()
    {
        using var f = new TriggeredSummonTests.Fixture();
        using var joining = Game.InstallJoining();
        var player = f.Player;
        var custom = new Dictionary<uint, int>();
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            foreach (var (k, v) in custom) stats[k] = v;
            return stats;
        });
        var mapStats = new Dictionary<uint, int> { [Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct] = 50 };
        player.Instance!.AreaStats(() => mapStats);
        var mapArea = new MapDevice.MapArea(player.Layout.Hash, player.Layout.Id, player.Layout.Id, 16)
            { Level = MapDevice.MapLevel(16), UsesAtlas = true, IsMapArea = true };
        player.Instance.OpenedWith(new MapDevice.Run(player.Character.Name!, mapArea, new MapMods(mapStats)));
        player.Pools = player.Pools with { Life = 2000, EnergyShield = 400 };
        Game.InitializeCharacterVitals(player);
        custom[Stat.BaseLifeRegenerationRatePerMinute] = 600;

        int Ceiling() => PetrifiedBlood.RecoveryCeilingPct(Game.CharacterPlayerStatsCore(player, out _, out _).GetValueOrDefault);

        // The map's stat is the player's, and caps only inside the Ritual.
        Assert.Equal(50, Game.CharacterPlayerStatsCore(player, out _, out _)
            .GetValueOrDefault(Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct));
        Assert.Equal(100, Ceiling());
        custom[Stat.IsInRitual] = 1;
        Assert.Equal(50, Ceiling());
        custom.Remove(Stat.IsInRitual);
        custom[Stat.ArchnemesisCannotRecoverLifeOrEnergyShieldAbovePct] = 50;
        Assert.Equal(50, Ceiling());

        // A recovery that passes no ceiling (leech, on kill, on block, charges...) reads the player's own.
        Assert.Equal(50, PetrifiedBlood.CeilingPctOf!(player));
        double carry = 0;
        Assert.Equal(1000u, PetrifiedBlood.RecoverLife(player, 600, 900, ref carry));
        Assert.Equal(1200u, PetrifiedBlood.RecoverLife(player, 1200, 300, ref carry));
        Assert.Equal(900u, PetrifiedBlood.RecoverLife(player, 1200, -300, ref carry));

        // Energy Shield stops at half its maximum too.
        Assert.Equal(200u, Game.EnergyShieldGainCeiling(player, Game.CharacterPlayerStatsCore(player, out _, out _)));

        // The client's Life step only clamps to the maximum: its rate is 0 at the cap and the real rate below it.
        player.PlayerLife = 600;
        Assert.True(Game.CharacterPlayerStatsCore(player, out _, out _).GetValueOrDefault(Stat.LifeRecoveryPerMinute) > 0);
        player.PlayerLife = 1000;
        Assert.Equal(0, Game.CharacterPlayerStatsCore(player, out _, out _).GetValueOrDefault(Stat.LifeRecoveryPerMinute));
        Assert.True(PetrifiedBlood.LifeCeilingReached(player, 995, 50, 5));
        Assert.False(PetrifiedBlood.LifeCeilingReached(player, 994, 50, 5));
    }
}
