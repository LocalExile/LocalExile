using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class ShaperOfFlamesTests
{
    static Func<uint, int> With(params (string Stat, int Value)[] stats) =>
        name => stats.Where(s => Stat.Of(s.Stat) == name).Sum(s => s.Value);

    static SpawnedMonster At(int x) => new($"at {x}", new(x, 100, 1), 0, 0, 100)
        { Mods = new([], [], new(new Dictionary<uint, int>())) };

    // Shaper of Flames: "All Damage can Ignite" puts a physical hit's damage into the ignite's base (90% per second) and
    // lets it ignite at all; "Hits always Ignite" needs no chance roll.
    [Fact]
    public void All_damage_can_ignite_and_hits_always_ignite()
    {
        var physical = DamagePacket.Of(DamageType.Physical, 100, 100);
        var shaper = With(("all_damage_can_ignite", 1), ("always_ignite", 1));
        var rows = AilmentPanelStats.Compute(new("spell", Spell: true), physical, new DamageConversion(), shaper);
        Assert.Contains((Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalSpellDamage, 5400), rows);
        var plain = AilmentPanelStats.Compute(new("spell", Spell: true), physical, new DamageConversion(), With());
        Assert.Contains((Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalSpellDamage, 0), plain);

        var settings = MonsterIgnites.Settings.From(rows, "spell", shaper);
        Assert.Equal(100, settings.Chance);
        Assert.True(settings.CanIgnite(physical));
        Assert.False(MonsterIgnites.Settings.From(plain, "spell", With()).CanIgnite(physical));

        var player = new Player(new(1, "shaper", 300, 300, 100, 100, null, []), 1, 1);
        var m = At(100);
        player.Area.Monsters[1] = m;
        Assert.NotNull(Game.IgniteOnHitLocked(player, 1, m, settings, critical: false, now: .25));
        Assert.Equal(90, m.Ignites.PerSecond(.25), 3);
    }

    // "Enemies Ignited by you have 40% of Physical Damage converted to Fire Damage": only while the monster burns.
    [Fact]
    public void Ignited_enemies_convert_physical_damage_to_fire()
    {
        var player = new Player(new(1, "shaper", 300, 300, 100, 100, null, []), 1, 1) { PlayerLife = 300 };
        var m = At(100);
        player.Area.Monsters[1] = m;
        var ally = new Player(new(2, "ally", 300, 300, 100, 100, null, []), 2, 2) { PlayerLife = 300 };
        Assert.True(m.Ignites.Add(0, 20, 8));
        Assert.Null(Game.EnemyAuraConversionLocked(player, m, (100, 100), .25));

        var settings = new MonsterIgnites.Settings(100, 10, 10, 10, 10, 4);
        Assert.True(m.Ignites.TryApply(settings, false, 0, 0, false, new Random(1), 0, out _, player, physicalConversion: 40));
        var conversion = Game.EnemyAuraConversionLocked(ally, m, (100, 100), .25);
        Assert.NotNull(conversion);
        var hit = DamagePacket.Of(DamageType.Physical, 100, 100).Convert(conversion);
        Assert.Equal((60.0, 40.0), (hit[DamageType.Physical].Min, hit[DamageType.Fire].Min));
        Assert.Null(Game.EnemyAuraConversionLocked(ally, m, (100, 100), 4.25));
    }
}
