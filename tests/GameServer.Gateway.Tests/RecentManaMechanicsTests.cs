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
            Assert.Equal(1, Game.SpellRepeats(player, nova.Id, nova.Effect));
            Assert.Equal(1, Game.PlayerSkills(player).Single(s => s.Id == nova.Id).Stats!
                .Single(s => s.Key == Stat.SpellRepeatCount).Value);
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
        await VerifyNovaContacts();
    }

    static async Task VerifyNovaContacts()
    {
        foreach (string spell in new[] { "Ice Nova", "Ice Nova of Frostbolts" })
        foreach (bool echo in new[] { false, true })
        foreach (bool onBolts in spell == "Ice Nova of Frostbolts" ? new[] { false, true } : new[] { false })
        foreach (bool cancel in spell == "Ice Nova of Frostbolts" && echo ? new[] { false, true } : new[] { false })
        foreach (bool retire in onBolts && echo && !cancel ? new[] { false, true } : new[] { false })
        {
            var clock = new CastClock();
            using var f = new TriggeredSummonTests.Fixture(clock);
            var player = f.Player;
            var previous = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
            using var stats = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (ReferenceEquals(owner, player)) values[Stat.GlobalCannotCrit] = 1;
                return values;
            });
            try
            {
                player.Connection.LockstepClient = false;
                player.Walk.Teleport(100, 100, clock.At);
                player.ProjectileRuntimeState = f.Session;
                var gems = new List<(string Name, int Level)> { (spell, 20) };
                if (echo) gems.Add(("Spell Echo Support", 20));
                if (onBolts) gems.Add(("Frostbolt", 20));
                f.Equip(gems.ToArray());
                Game.ItemsOf(player).Change(PlayerInventories.Weapon1, 1,
                    item => item with { Links = onBolts ? [(byte)(echo ? 2 : 1), 1] : [(byte)(echo ? 2 : 1)] });
                var gem = Game.GemSkillEffects(player).Single(g => g.Name == spell);
                ushort skill = gem.Id;
                var target = new SpawnedMonster("nova target", new(100, 100, clock.At), 0, 0, 1000000)
                    { ObjectId = 200, Hostile = true, NoRewards = true };
                player.Area.Monsters[200] = target; player.Area.Grid.Set(new(200), (100, 100));
                if (onBolts)
                {
                    f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(clock.At));
                    var bolt = Game.GemSkillEffects(player).Single(g => g.Name == "Frostbolt");
                    var use = Game.CaptureGemProjectile(player, f.Session, bolt.Id, bolt, (150, 100), new(0));
                    // Slow, real owned projectiles keep the expansion count independent of cast-clock advancement.
                    f.Session.Runtime.Release(use with { Profile = use.Profile with
                        { Speed = 1, Count = 2, Range = retire ? .4 : 120, DirectDamage = false } });
                }
                var hit = Game.SupportedHit(player, skill);
                double min = hit[GameServer.Core.World.DamageType.Cold].Min;
                double max = hit[GameServer.Core.World.DamageType.Cold].Max;
                Assert.True(min > 0);
                Assert.True(Game.TryBeginSkillCooldownUse(player, skill, gem.Effect,
                    Game.CooldownForSkill(player, skill), false, () => player.ActionCount++, out var ticket));
                bool interrupted = false;
                if (cancel) clock.Advanced = () =>
                {
                    if (!interrupted && clock.At >= 1.4) { player.ActionCount++; interrupted = true; }
                };
                Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (150, 100),
                    actionToken: player.ActionCount, cooldownUse: ticket));
                if (cancel) Assert.True(interrupted);
                int contacts = (echo && !(cancel && !onBolts) && !retire ? 2 : 1) * (onBolts ? 2 : 1);
                double more = onBolts ? 1.5 : 1;
                double loss = target.MaxLife - target.Life;
                Assert.True(loss >= Math.Floor(min * more) * contacts && loss <= Math.Ceiling(max * more) * contacts,
                    $"{spell}, echo={echo}, bolts={onBolts}, cancel={cancel}, retire={retire}: {loss}, expected {contacts} contact(s)");
            }
            finally { Game.AreaUpdateContext.Value = previous; }
        }
    }

    sealed class CastClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public Action? Advanced;
        public double Now(Player player) => At;
        public async Task Wait(int milliseconds, CancellationToken stopping)
        {
            await Task.Yield(); stopping.ThrowIfCancellationRequested(); At += milliseconds / 1000d; Advanced?.Invoke();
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
