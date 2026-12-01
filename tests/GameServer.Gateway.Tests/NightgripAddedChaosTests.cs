using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class NightgripAddedChaosTests
{
    [Fact]
    public void Global_added_chaos_pct_of_ward_and_nightgrip_work_across_panel_attacks_and_spells()
    {
        Global_added_chaos_pct_of_ward_adds_flat_chaos_to_attacks_and_spells();
        Nightgrip_grants_added_chaos_from_maximum_ward_across_panel_attacks_and_spells();
    }

    static void Global_added_chaos_pct_of_ward_adds_flat_chaos_to_attacks_and_spells()
    {
        var stats = new Dictionary<uint, int>
        {
            [Stat.Ward] = 450,
            [Stat.GlobalAddedChaosDamagePctOfWard] = 10,
        };
        int Get(uint key) => stats.GetValueOrDefault(key);

        Assert.Equal(45, DamageStats.WardAddedChaos(Get), 9);

        var attack = DamageStats.RawAdded(DamagePacket.Empty, Get, spell: false);
        Assert.Equal(new DamageRange(45, 45), attack[DamageType.Chaos]);

        // Native 3.29.3c FUN_14260d8d0 / FUN_14260eb30 rounds half away from zero to an integer before effectiveness.
        stats[Stat.Ward] = 454;
        Assert.Equal(45, DamageStats.WardAddedChaos(Get), 9);
        stats[Stat.Ward] = 455;
        Assert.Equal(46, DamageStats.WardAddedChaos(Get), 9);
        var spell = DamageStats.RawAdded(DamagePacket.Empty, Get, spell: true, effectiveness: 1.5);
        Assert.Equal(69, spell[DamageType.Chaos].Min, 9);
        Assert.Equal(69, spell[DamageType.Chaos].Max, 9);

        stats[Stat.Ward] = 0;
        Assert.Equal(0, DamageStats.WardAddedChaos(Get), 9);
        Assert.Equal(new DamageRange(0, 0), DamageStats.RawAdded(DamagePacket.Empty, Get, spell: true)[DamageType.Chaos]);

        // Without Nightgrip, WardAddedChaos must not read Stat.Ward so non-Nightgrip builds avoid spurious Ward subscriptions.
        bool readWard = false;
        Assert.Equal(0, DamageStats.WardAddedChaos(k => { if (k == Stat.Ward) readWard = true; return 0; }), 9);
        Assert.False(readWard);
    }

    static void Nightgrip_grants_added_chaos_from_maximum_ward_across_panel_attacks_and_spells()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var overrides = new Dictionary<uint, int>
        {
            [Stat.BaseWard] = 400,
        };
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (p, s) =>
        {
            if (!ReferenceEquals(p, player)) return s;
            var merged = new Dictionary<uint, int>(s);
            foreach (var (k, v) in overrides) merged[k] = merged.GetValueOrDefault(k) + v;
            return merged;
        });

        var nightgrip = Assert.IsType<Item>(new UniqueCatalog(Program.Items).Create("Nightgrip", new Random(1)));
        Game.ItemsOf(player).Add(PlayerInventories.Gloves, 0, 0, nightgrip);
        Game.RecomputePoolsAndSpeed(player);

        uint ward = player.Ward.Maximum;
        Assert.True(ward >= 400);
        Assert.Equal(ward, player.Pools.Ward);

        var stats = Game.CharacterPlayerStats(player);
        Assert.Equal((int)ward, stats[Stat.Ward]);
        int pct = stats[Stat.GlobalAddedChaosDamagePctOfWard];
        Assert.Equal(10, pct);
        double expectedChaos = ((long)ward * pct + 50) / 100;

        Assert.Equal((int)Math.Floor(expectedChaos), stats[Stat.MainHandMinimumChaosDamage]);
        Assert.Equal((int)Math.Floor(expectedChaos), stats[Stat.MainHandMaximumChaosDamage]);

        var weaponStats = Game.WeaponStats(player, Game.WeaponFor(player), stats).ToDictionary(s => s.Item1, s => s.Item2);
        Assert.Equal((int)Math.Floor(expectedChaos), weaponStats[Stat.MainHandMinimumChaosDamage]);
        Assert.Equal((int)Math.Floor(expectedChaos), weaponStats[Stat.MainHandMaximumChaosDamage]);

        fixture.Equip(("Heavy Strike", 1), ("Fireball", 1));
        var heavy = Game.GemSkillEffects(player).Single(g => g.Name == "Heavy Strike");
        var fireball = Game.GemSkillEffects(player).Single(g => g.Name == "Fireball");
        double heavyEff = Game.SkillsFor(player).DamageCoefficients(heavy.Effect, 1).Added / 10000d;
        double fireballEff = Game.AddedEffectiveness(player, fireball.Effect, 1);
        Assert.True(heavyEff > 0);
        Assert.True(fireballEff > 0);

        var heavyHit = Game.SupportedHitFor(player, heavy.Id, suppress: false)[DamageType.Chaos];
        var fireballHit = Game.SupportedHitFor(player, fireball.Id, suppress: false)[DamageType.Chaos];
        Assert.Equal(expectedChaos * heavyEff, heavyHit.Min, 6);
        Assert.Equal(expectedChaos * heavyEff, heavyHit.Max, 6);
        Assert.Equal(expectedChaos * fireballEff, fireballHit.Min, 6);
        Assert.Equal(expectedChaos * fireballEff, fireballHit.Max, 6);

        var skills = Game.PlayerSkills(player);
        var heavyPanel = skills.Single(s => s.Id == heavy.Id).Stats!.ToDictionary(s => s.Key, s => s.Value);
        var fireballPanel = skills.Single(s => s.Id == fireball.Id).Stats!.ToDictionary(s => s.Key, s => s.Value);
        Assert.Equal((int)Math.Floor(expectedChaos * heavyEff), heavyPanel[Stat.MainHandMinimumChaosDamage]);
        Assert.Equal((int)Math.Floor(expectedChaos * heavyEff), heavyPanel[Stat.MainHandMaximumChaosDamage]);
        Assert.Equal((int)Math.Floor(expectedChaos * fireballEff), fireballPanel[Stat.SpellMinimumChaosDamage]);
        Assert.Equal((int)Math.Floor(expectedChaos * fireballEff), fireballPanel[Stat.SpellMaximumChaosDamage]);

        // Breaking Ward keeps Maximum unchanged, so Nightgrip's added Chaos damage remains active.
        player.Ward.Damage((int)ward + 100, 10, _ => 0);
        Assert.True(player.Ward.Broken);
        var brokenStats = Game.CharacterPlayerStats(player);
        Assert.Equal(1, brokenStats[Stat.WardBroken]);
        Assert.Equal((int)ward, brokenStats[Stat.Ward]);
        Assert.Equal(expectedChaos * heavyEff, Game.SupportedHitFor(player, heavy.Id, suppress: false)[DamageType.Chaos].Min, 6);
        Assert.Equal(expectedChaos * fireballEff, Game.SupportedHitFor(player, fireball.Id, suppress: false)[DamageType.Chaos].Min, 6);
    }
}
