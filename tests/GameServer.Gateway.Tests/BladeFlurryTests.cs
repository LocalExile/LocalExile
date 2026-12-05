using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class BladeFlurryTests
{
    [Fact]
    public void Blade_flurry_acquires_in_the_aimed_direction_and_scales_the_distinct_stage_bonuses()
    {
        Assert.Equal((78, 100), Game.BladeFlurrySearchCentre((100, 100), (99, 100), 22, 0x8001, 4));
        Assert.Equal((100, 122), Game.BladeFlurrySearchCentre((100, 100), (100, 200), 22, 0x8001, 4));

        Dictionary<uint, int> normal = new()
        {
            [Stat.DisplayMaxChargedAttackStats] = 6,
            [Stat.ChargedAttackDamagePerStackPlusPctFinal] = 25,
            [Stat.BladeFlurryDamagePlusPctFinalWhileAtMaxStages] = 20,
        };
        Assert.Equal(6, Game.BladeFlurryMaxStages(normal, new Dictionary<uint, int>()));
        Assert.Equal(7, Game.BladeFlurryMaxStages(normal, new Dictionary<uint, int> { [Stat.Plus1MaxChargedAttackStages] = 1 }));
        Assert.Equal(1.25, Game.BladeFlurryStageBonus(normal, 1, 6).Damage);
        Assert.Equal(2.25, Game.BladeFlurryStageBonus(normal, 5, 6).Damage);
        Assert.Equal(3, Game.BladeFlurryStageBonus(normal, 6, 6).Damage, 6);

        Dictionary<uint, int> incision = new()
        {
            [Stat.BladeFlurryCriticalStrikeChancePerStagePlusPctFinal] = 40,
            [Stat.BladeFlurryCriticalStrikeMultiplierPlusWhileAtMaxStages] = 40,
        };
        Assert.Equal(2.2, Game.BladeFlurryStageBonus(incision, 3, 6).CriticalMore, 6);
        Assert.Equal(0, Game.BladeFlurryStageBonus(incision, 5, 6).CriticalMultiplier);
        Assert.Equal(new Game.BladeFlurryBonus(1, 3.4, 40), Game.BladeFlurryStageBonus(incision, 6, 6));
    }

    [Fact]
    public async Task Paid_channel_can_change_target_and_releases_its_stages_once_without_paying_again()
    {
        var clock = new AreaClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "flurry-test", 400, 400, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        uint weaponId = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).Single().Id;
        Game.ItemsOf(player).Change(PlayerInventories.Weapon1, weaponId, _ => ItemCatalog.Create(Program.Items.Find("Rusted Sword")!));
        ushort id = Assert.Single(fixture.Equip(("Blade Flurry", 1)));
        var gem = Assert.Single(Game.GemSkillEffects(player));
        var supported = Game.SupportedSkill(player, id);
        using var mods = GameEvents.PlayerStatSources.Add("Game", (p, source) => !ReferenceEquals(p, player) ? source
            : new Dictionary<uint, int>(source)
            {
                [Stat.GlobalAlwaysHit] = 1, [Stat.GlobalCannotCrit] = 1,
                [Stat.AttackMinimumAddedPhysicalDamage] = 100, [Stat.AttackMaximumAddedPhysicalDamage] = 100,
            });
        player.ProjectileRuntimeState = fixture.Session;
        fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        var updates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var left = Target(234, 74, 100);
            var upper = Target(235, 100, 74);
            const ushort sequence = 0x8001;
            int action = ++player.ActionCount;
            int generation = Game.BeginPaidChannel(player, id, gem.Effect, action, sequence);
            Game.BeginBladeFlurry(player, supported, id, action, generation, sequence, (75, 100));
            uint fullStageHit = 0;
            for (int i = 1; i <= 7; i++)
            {
                clock.At += .4;
                if (i == 3) Game.ChannelAimedAt(player, 100, 75, clock.At);
                uint life = upper.Life;
                await Game.AreaSkillHit(player, id, gem, (100, 100), (75, 100), immediate: true,
                    sequence: sequence, actionToken: action, channelGeneration: generation);
                Assert.True(player.Area.Buffs.Has(player.Id, 640, player.Id));
                player.Area.Stats.Publish();
                Assert.Equal(Math.Min(6, i), player.Area.Stats.WrittenValue(player.Id, Stat.CurrentChargedAttackStacks));
                if (i == 7) fullStageHit = life - upper.Life;
                if (i == 2) { Assert.True(left.Life < 20_000); Assert.Equal(20_000u, upper.Life); }
            }
            Assert.True(upper.Life < 20_000);
            uint before = upper.Life, mana = player.PlayerMana;
            double releaseAt = clock.At;
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task first = ReleaseAfterSignal();
            Task second = ReleaseAfterSignal();
            release.SetResult();
            await Task.WhenAll(first, second);
            Assert.False(player.Area.Buffs.Has(player.Id, 640, player.Id));
            Assert.InRange((double)(before - upper.Life), fullStageHit * 5.6, fullStageHit * 6.4);
            Assert.Equal(mana, player.PlayerMana);
            before = upper.Life;
            await Game.ReleaseBladeFlurry(player, clock.At);
            Assert.Equal(before, upper.Life);

            async Task ReleaseAfterSignal()
            {
                await release.Task;
                await Game.ReleaseBladeFlurry(player, releaseAt);
            }

            SpawnedMonster Target(uint objectId, int x, int y)
            {
                var monster = new SpawnedMonster("Blade Flurry witness", new(x, y, 0), 0, 0, 20_000)
                {
                    NoRewards = true,
                };
                player.Area.Monsters[objectId] = monster;
                return monster;
            }
        }
        finally { Game.AreaUpdateContext.Value = updates; }
    }

    [Fact]
    public async Task Linked_Vaal_Blade_Flurry_spends_thirty_souls_to_widen_blind_and_hit_once_on_release()
    {
        var clock = new ChargedDashTests.HeldClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Use(new(1, "vaal-flurry-test", 350, 350, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, clock.At);
        var items = Game.ItemsOf(player);
        items.Change(PlayerInventories.Weapon1, Assert.Single(items.Items(PlayerInventories.Weapon1)).Id,
            _ => ItemCatalog.Create(Program.Items.Find("Rusted Sword")!, random: new(19)));
        fixture.Equip(("Vaal Blade Flurry", 1), ("Vaal Temptation Support", 1));
        var gem = Assert.Single(Game.GemSkillEffects(player), skill => Program.Skills.EffectId(skill.Effect) == "VaalBladeFlurry");
        var supported = Game.SupportedSkill(player, gem.Id);
        Assert.True(supported.RequirementsMet);
        Assert.Single(supported.Supports);
        var budget = Assert.NotNull(Program.Skills.VaalBudget(gem.Effect, gem.Level));
        Assert.Equal(30, budget.BaseCost);
        player.ProjectileRuntimeState = fixture.Session;
        fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, source) => !ReferenceEquals(owner, player) ? source
            : new Dictionary<uint, int>(source)
            {
                [Stat.GlobalAlwaysHit] = 1, [Stat.GlobalCannotCrit] = 1,
                [Stat.AttackMinimumAddedPhysicalDamage] = 200, [Stat.AttackMaximumAddedPhysicalDamage] = 200,
            });
        var near = Target(241, 108);
        var middle = Target(242, 132);
        var outside = Target(243, 220);
        var updates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            Game.RefreshVaalSouls(player);
            for (int i = 0; i < 29; i++) Assert.True(player.VaalSouls.Gain());
            Assert.False(Admit(out _));
            Assert.Equal(29u, Souls());
            Assert.Equal(0, player.ChannelSkill);
            Assert.True(player.VaalSouls.Gain());
            Assert.True(Admit(out var ticket));
            Assert.True(await Game.CastGemSkill(player, gem.Id, (100, 100), (144, 100), sequence: 0x8001, cooldownUse: ticket));
            Assert.True(player.VaalUse is { Executed: true });
            Assert.Equal(0u, Souls());
            Assert.Equal(gem.Id, player.ChannelSkill);

            for (int i = 0; i < 200 && !Blind(near); i++) clock.Advance(.025);
            Assert.True(Blind(near));
            Assert.False(Blind(middle));
            for (int i = 0; i < 200 && !Blind(middle); i++) clock.Advance(.025);
            Assert.True(Blind(middle));
            Assert.False(Blind(outside));
            Assert.Equal(near.MaxLife, near.Life);
            Assert.Equal(middle.MaxLife, middle.Life);
            Assert.Equal(0u, Souls());

            Game.ChannelReleased(player, clock.At);
            Assert.Equal(0, player.ChannelSkill);
            Assert.False(Blind(near));
            Assert.False(Blind(middle));
            clock.Advance(.3);
            Assert.True(near.Life < near.MaxLife);
            Assert.True(middle.Life < middle.MaxLife);
            Assert.Equal(outside.MaxLife, outside.Life);
            uint releasedLife = middle.Life;
            Game.ChannelReleased(player, clock.At);
            clock.Advance(.3);
            Assert.Equal(releasedLife, middle.Life);
            Assert.Equal(0u, Souls());
        }
        finally { Game.AreaUpdateContext.Value = updates; }

        bool Admit(out CooldownUseTicket? ticket) => Game.TryBeginSkillCooldownUse(player, gem.Id, gem.Effect,
            Game.CooldownForSkill(player, gem.Id), false, () => { }, out ticket);

        uint Souls() => Assert.Single(player.VaalSouls.Read(), row => row.ActiveSkillsRow == budget.ActiveSkillsRow).Current;

        bool Blind(SpawnedMonster target) => Game.Blinded(player, target.ObjectId, clock.At);

        SpawnedMonster Target(uint id, int x)
        {
            var monster = new SpawnedMonster("vaal flurry witness", new(x, 100, 0), 0, 0, 100_000)
                { ObjectId = id, Hostile = true, NoRewards = true };
            player.Area.Monsters.Add(id, monster);
            player.Area.Grid.Set(new(id), (x, 100));
            return monster;
        }
    }

    sealed class AreaClock : IPlayerUpdateSchedule
    {
        internal double At = 3;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000.0;
            return Task.CompletedTask;
        }
    }
}
