using GameServer.Core;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class RecentManaMechanicsTests
{
    [Fact]
    public async Task Paid_mana_drives_Indigon_cost_and_capped_damage_with_independent_exact_recent_expiry()
    {
        using var f = new MinionUtilityTests.Fixture();
        using var clock = new ManaClock(f.Lifetime);
        var player = f.Player;
        ushort nova = f.Equip(("Ice Nova", 1), ("Arcane Surge Support", 1)).Single();
        Game.ItemsOf(player).Change(PlayerInventories.Weapon1, 1, item => item with { Links = [2] });
        player.Character.Passives.Add(51108); // Arcane Capacitor, including its capped recent-mana effect coefficient.
        var indigon = new UniqueCatalog(Program.Items).Create("Indigon", new Random(1790))!;
        Game.ItemsOf(player).Put(PlayerInventories.Helmet, new(100, 0, 0, indigon));
        var raw = ItemModStats.Sum([indigon], Program.Items.Mods);
        int perDamage = raw[Stat.SpellDamagePlusPctPer200ManaSpentRecently];
        int perCost = raw[Stat.ManaCostPlusPctPer200ManaSpentRecently];
        Assert.InRange(perDamage, 20, 25);
        Assert.InRange(perCost, 50, 60);
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (ReferenceEquals(owner, player))
            {
                stats[Stat.BaseMaximumMana] = 100000;
                stats[Stat.SkillManaCostPlus] = 20000;
            }
            return stats;
        });
        Game.RecomputePoolsAndSpeed(player);
        player.PlayerMana = player.Pools.Mana;
        int Value(uint key) => Game.CharacterPlayerStats(player).GetValueOrDefault(key);
        int Cost() => Game.PlayerSkills(player).Single(s => s.Id == nova).Stats!.First(s => s.Key == Stat.ManaCost).Value;
        int initialSpell = Value(Stat.SpellDamagePlusPct), initialCost = Cost();
        uint before = player.PlayerMana;
        Assert.True(Game.PayMana(player, nova, out uint paid, out uint life));
        Assert.Equal(0u, life);
        Assert.Equal((uint)initialCost, paid);
        Assert.Equal(before - paid, player.PlayerMana);
        Assert.Equal(paid, player.RecentEvents.Amount(StatConditions.SpentMana, clock.At));
        Assert.Equal(initialSpell + 2000, Value(Stat.SpellDamagePlusPct));
        Assert.Equal((int)(paid / 200) * perCost, Value(Stat.ManaCostPlusPct));
        Assert.Equal(50, Value(Stat.ArcaneSurgeEffectPlusPct));
        Assert.True(Cost() > initialCost);

        var amounts = new Dictionary<string, long> { [StatConditions.SpentMana] = 199 };
        var subject = new StatConditions.Subject(Amounts: amounts);
        const string curse = "curse_effect_+%_if_200_mana_spent_recently";
        Assert.Equal(StatConditions.State.Fails, StatConditions.Of(curse, subject));
        amounts[StatConditions.SpentMana] = 200;
        Assert.Equal(StatConditions.State.Holds, StatConditions.Of(curse, subject));
        Assert.Equal("curse_effect_+%", Assert.Single(StatConditions.FoldAll(curse, n => Program.Stats.Key(n) is not null, subject)));
        amounts[StatConditions.SpentMana] = 10000;
        Assert.Equal(50, StatConditions.ApplyRecentAmount("arcane_surge_effect_+%_per_200_mana_spent_recently_up_to_50%", 10, subject));
        Assert.Equal(150, StatConditions.ApplyRecentAmount("damage_+%_per_200_mana_spent_recently", 3, subject));
        Assert.Equal(-2500, StatConditions.ApplyRecentAmount("spell_damage_+%_per_200_mana_spent_recently", -50, subject));

        clock.At = 2;
        Game.ManaSpentLocked(player, 199, Game.CharacterPlayerStats(player));
        clock.At = 5;
        Assert.Equal(199, player.RecentEvents.Amount(StatConditions.SpentMana, clock.At));
        Assert.Equal(initialSpell, Value(Stat.SpellDamagePlusPct));
        Assert.Equal(0, Value(Stat.ManaCostPlusPct));
        Assert.Equal(0, Value(Stat.ArcaneSurgeEffectPlusPct));
        Assert.Equal(initialCost, Cost());
        clock.At = 6;
        Assert.Equal(0, player.RecentEvents.Amount(StatConditions.SpentMana, clock.At));
        player.RecentEvents.Clear();
        Assert.Equal(initialSpell, Value(Stat.SpellDamagePlusPct));
        await VerifyArchmageBuild();
    }

    static async Task VerifyArchmageBuild()
    {
        using var f = new MinionUtilityTests.Fixture();
        using var clock = new ManaClock(f.Lifetime);
        var player = f.Player;
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (ReferenceEquals(owner, player)) stats[Stat.BaseMaximumMana] = 10000;
            return stats;
        });
        foreach (string spell in new[] { "Ice Nova", "Ice Nova of Frostbolts" })
        foreach (int level in new[] { 1, 20 })
        {
            f.Equip((spell, 20), ("Archmage Support", level), ("Spell Echo Support", 20), ("Clarity", 1));
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1, 1, item => item with { Links = [3, 1] });
            Game.RecomputePoolsAndSpeed(player);
            var nova = Game.GemSkillEffects(player).Single(g => g.Name == spell);
            var clarity = Game.GemSkillEffects(player).Single(g => g.Name == "Clarity");
            var gem = Game.SupportedSkill(player, nova.Id);
            Assert.Contains(gem.Supports, s => s.Effect.Id == "SupportArchmage");
            int percent = gem.Stats[Stat.ArchmageGainLightningDamagePctOfMaxUnreservedMana];
            Assert.Equal(level == 1 ? 8 : 14, percent); // Native 3.29 gem-level rows.
            void Damage()
            {
                var hit = Game.SupportedHitInputsFor(player, nova.Id)!;
                int expected = Game.UnreservedMana(player) * percent / 100;
                Assert.Equal(expected, hit.Get(Stat.SpellMinimumAddedLightningDamage));
                Assert.Equal(expected, hit.Get(Stat.SpellMaximumAddedLightningDamage));
                Assert.True(Game.SupportedHit(player, nova.Id)[GameServer.Core.World.DamageType.Lightning].Min > 0);
            }
            async Task ToggleClarity()
            {
                clock.At += 2;
                Assert.True(Game.TryBeginSkillCooldownUse(player, clarity.Id, clarity.Effect,
                    Game.CooldownForSkill(player, clarity.Id), false, () => player.ActionCount++, out var ticket));
                Assert.True(await Game.CastGemSkill(player, clarity.Id, (100, 100), (100, 100), cooldownUse: ticket));
            }
            Damage();
            player.PlayerMana = player.Pools.Mana / 2;
            Damage(); // Unspent capacity, rather than the current balance, controls added damage.
            await ToggleClarity();
            Assert.True(Game.ReservedMana(player) > 0);
            Damage();
            await ToggleClarity();
            Assert.Equal(0, Game.ReservedMana(player));
            Damage();
            player.PlayerMana = player.Pools.Mana;
            Assert.True(Game.PayMana(player, nova.Id, out uint paid, out uint life));
            Assert.True(paid > 0);
            Assert.Equal(0u, life);
            Assert.Equal(player.Pools.Mana - paid, player.PlayerMana);
            f.Equip((spell, 20), ("Spell Echo Support", 20));
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1, 1, item => item with { Links = [2] });
            Assert.Equal(0, Game.SupportedHitInputsFor(player, Game.GemSkillEffects(player).Single().Id)!
                .Get(Stat.SpellMaximumAddedLightningDamage));
            clock.At += 2;
        }
    }

    sealed class ManaClock : IPlayerUpdateSchedule, IDisposable
    {
        readonly PlayerUpdatesState? previous = Game.AreaUpdateContext.Value;
        public double At { get; set; } = 1;
        public ManaClock(ModuleLifetime lifetime) => Game.AreaUpdateContext.Value = new(lifetime, this);
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
        public void Dispose() => Game.AreaUpdateContext.Value = previous;
    }
}
