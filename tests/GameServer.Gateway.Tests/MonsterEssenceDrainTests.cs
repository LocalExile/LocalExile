namespace GameServer.Gateway.Tests;

public sealed class MonsterEssenceDrainTests
{
    [Fact]
    public void Essence_drain_strongest_instance_ticks_leeches_and_expires()
    {
        var drain = new MonsterEssenceDrain();
        Assert.True(drain.Idle);

        // 100/s for 4 s, 0.5% leech; half the chaos damage gets through (factor 0.5).
        drain.Apply(0, new(100, 4, 50));
        var (damage, leech) = drain.Advance(1, 0.5);
        Assert.Equal(50, damage);
        Assert.Equal(0.25, leech, 6);

        // A stronger, shorter hit takes over (300/s until t = 2); the first instance resumes after it.
        drain.Apply(1, new(300, 1, 50));
        Assert.Equal(300, drain.Advance(2, 1).Damage);
        Assert.Equal(100, drain.Advance(3, 1).Damage);

        // A weaker hit with a later expiry does not lower the damage, then carries on alone (100/s ends at t = 4).
        drain.Apply(3, new(40, 3, 50));
        Assert.Equal(100 + 40 * 2, drain.Advance(6, 1).Damage);
        Assert.True(drain.Idle);
        Assert.Null(drain.Active);
        Assert.Equal(0, drain.Advance(7, 1).Damage);

        // Leech goes to each dealing instance's own cast (its caster): the stronger one's while it deals, then the other's.
        var owners = new MonsterEssenceDrain();
        var first = new MonsterEssenceDrain.Cast(100, 1, 100);
        var second = new MonsterEssenceDrain.Cast(10, 3, 100);
        owners.Apply(0, first);
        owners.Apply(0, second);
        var credited = new List<(MonsterEssenceDrain.Cast Cast, double Life)>();
        owners.Advance(2, 1, (cast, _, life) => credited.Add((cast, life)));
        Assert.Equal([(first, 1.0), (second, 0.1)], credited);

        // A hit after the old instance expired (no advance between) counts only from when it landed: 100/s for 1 s, then
        // nothing for the 1 s gap, then 10/s for 1 s.
        var late = new MonsterEssenceDrain();
        late.Apply(0, new(100, 1, 0));
        late.Apply(2, new(10, 5, 0));
        Assert.Equal(100 + 10, late.Advance(3, 1).Damage);

        // Contagion spreads the strongest debuff once, for its remaining time, even after the death tick cleared it.
        var caster = new Player(new(1, "caster", 1000, 1000, 100, 100, null, []), 1, 1);
        drain.Apply(10, new(100, 4, 50));
        drain.Apply(10, new(250, 4, 50, Caster: caster));
        drain.Clear();
        var spread = drain.TakeSpread(10.5);
        Assert.Equal(250, spread?.DamagePerSecond);
        Assert.Equal(3.5, spread!.Seconds, 6);
        Assert.Same(caster, spread.Caster);
        Assert.Null(drain.TakeSpread(10.5));
    }

    [Fact]
    public async Task Recovery_mastery_samples_the_strongest_drain_at_the_pulse_before_expiry_cleanup()
    {
        var clock = new AutomationTests.ManualClock(1);
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var monster = new SpawnedMonster("drain-target", new(104, 100, 0), 0, 0, 100_000)
                { Hostile = true, Life = 100_000 };
            player.Area.Monsters[920] = monster;
            monster.EssenceDrain.Apply(1, new(100, 10, 200, Caster: player));
            monster.EssenceDrain.Apply(1, new(400, 4.125, 200, Caster: player));
            Game.ScheduleSiphonPulse(player, 1, next: 1);

            clock.At = 5.25;
            await Game.TickEssenceDrains(player);
            Assert.Equal(100, monster.EssenceDrain.ActiveAt(5)!.DamagePerSecond);
            // A resource step still before the pulse must leave its already recorded value available.
            Game.ScheduleSiphonPulse(player, 1, next: 1);
            Assert.Equal(8, Game.SiphonLifeRegenerationRate(player, 1, 1, 5, _ => 0, 1), 6);

            Game.ScheduleSiphonPulse(player, 1, next: 2);
            Assert.Equal(2, Game.SiphonLifeRegenerationRate(player, 1, 2, 9, _ => 0, 1), 6);
            Assert.Equal(0, Game.SiphonLifeRegenerationRate(player, 1, 3, 13, _ => 0, 1), 6);
        }
        finally
        {
            Game.ScheduleSiphonPulse(player, null);
            Game.AreaUpdateContext.Value = previous;
        }
    }

    static async Task CheckCarnagePillarContact()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var player = fixture.Player;
        var variety = Game.Monsters.Find("Metadata/Monsters/Totems/BellyTotem8")!;
        var id = await Game.SpawnMonster(player, variety, 73, GameServer.Core.Protocol.Instance.MonsterRarity.Normal,
            100, 100, log: false);
        var attack = Assert.IsType<MonsterAttack>(player.Area.Monsters[id].Attack);
        Assert.Equal(5520, attack.ReleaseEffect);
        var projectile = Assert.IsType<SkillCatalog.MonsterProjectileInfo>(attack.Projectile);
        Assert.Equal("Metadata/Projectiles/Siphon", projectile.Metadata);
        Assert.Equal(750, projectile.Speed);
        Assert.False(projectile.Lobbed);
        Assert.Equal(1, projectile.Count);

        var debuff = Assert.Single(attack.Debuffs!, entry => entry.Row == 503);
        Assert.Equal(2.0, debuff.Seconds);
        Assert.True(debuff.Stats[Stat.BaseChaosDamageTakenPerMinute] > 0);
    }

    [Fact]
    public async Task Essence_drain_uses_the_catalog_projectile_and_applies_the_pillar_debuff()
    {
        var skills = new SkillCatalog();
        int effect = skills.EffectRow("EssenceDrain");
        Assert.True(effect >= 0);
        Assert.True(skills.IsProjectile(effect));
        Assert.False(skills.IsAttack(effect));
        // Essence Drain keeps its old name's projectile row (Siphon), at its speed of 750.
        Assert.Equal(("Metadata/Projectiles/Siphon", 750), skills.ProjectileFor(effect));

        await CheckCarnagePillarContact();
    }
}
