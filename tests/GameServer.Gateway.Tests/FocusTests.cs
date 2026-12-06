using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

// Focus: the "while Focused" conditions of worn items hold only while its buff runs, and its on-Focus effects (mana and
// Energy Shield restored, nearby enemies shocked and chilled, Fortification maximum) apply once per use.
[Collection("Gateway")]
public sealed class FocusTests
{
    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 100.0;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    static ModCatalog.Mod FindModWithStats(params uint[] statIds) =>
        Program.Items.Mods.All.First(m => statIds.All(id => m.Stats.Any(s => s.Id == id)));

    static ItemMod MakeMod(ModCatalog.Mod mod, params (uint StatId, int Value)[] entries)
    {
        int[] values = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            uint statId = mod.Stats[i].Id;
            for (int j = 0; j < entries.Length; j++)
                if (entries[j].StatId == statId)
                {
                    values[i] = entries[j].Value;
                    break;
                }
        }
        return new(ModSection.Explicit, mod.Hash, values);
    }

    [Fact]
    public async Task Focus_applies_its_conditions_and_on_focus_effects_for_its_duration()
    {
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Connection.PlayerSent = true;
        player.God = true;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var inv = Game.ItemsOf(player);
            var helmBase = Program.Items.Find("Iron Hat")!;
            var amuletBase = Program.Items.Find("Amber Amulet")!;
            var shieldBase = Program.Items.Find("Twig Spirit Shield")!;
            var ringBase = Program.Items.Find("Iron Ring")!;

            var noManaFocus = FindModWithStats(Stat.SkillsCostNoManaWhileFocused);
            var immuneFocus = FindModWithStats(Stat.ImmuneToStatusAilmentsWhileFocused);
            var regenFocus = FindModWithStats(Stat.EvasionRatingPctAsLifeRegenerationPerMinuteDuringFocus);
            var fortFocus = FindModWithStats(Stat.MaxFortificationWhileFocusedPlus1Per5);
            var restoreFocus = FindModWithStats(Stat.RestoreEnergyShieldAndManaWhenYouFocusPct);
            var shockNearFocus = Program.Items.Mods.ById("JunMaster2ShockNearbyEnemiesOnFocus1")!;
            var chillNearFocus = FindModWithStats(Stat.ChillNearbyEnemiesWhenYouFocus);
            var shockSelfFocus = FindModWithStats(Stat.ShockSelfForXMsWhenYouFocus);
            var minionHealFocus = FindModWithStats(Stat.MinionsRecoverPctMaximumLifeWhenYouFocus);

            inv.Put(PlayerInventories.Helmet, new(101, 0, 0, ItemCatalog.Create(helmBase) with
            {
                Rarity = ItemRarity.Rare,
                Identified = true,
                Mods = [MakeMod(noManaFocus, (Stat.SkillsCostNoManaWhileFocused, 1))],
            }));
            inv.Put(PlayerInventories.Amulet, new(102, 0, 0, ItemCatalog.Create(amuletBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(immuneFocus, (Stat.ImmuneToStatusAilmentsWhileFocused, 1)),
                    MakeMod(regenFocus, (Stat.EvasionRatingPctAsLifeRegenerationPerMinuteDuringFocus, 60)),
                    MakeMod(fortFocus, (Stat.MaxFortificationWhileFocusedPlus1Per5, 25)),
                ],
            }));
            inv.Put(PlayerInventories.Offhand1, new(103, 0, 0, ItemCatalog.Create(shieldBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(restoreFocus, (Stat.RestoreEnergyShieldAndManaWhenYouFocusPct, 50)),
                    shockNearFocus.Roll(ModSection.Explicit, new Random(1)),
                    MakeMod(chillNearFocus, (Stat.ChillNearbyEnemiesWhenYouFocus, 1)),
                ],
            }));
            inv.Put(PlayerInventories.Ring1, new(104, 0, 0, ItemCatalog.Create(ringBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(shockSelfFocus, (Stat.ShockSelfForXMsWhenYouFocus, 4000)),
                    MakeMod(minionHealFocus, (Stat.MinionsRecoverPctMaximumLifeWhenYouFocus, 50)),
                ],
            }));

            player.Pools = Game.PoolsFor(player, 80);
            Assert.False(Game.FocusActive(player));
            var beforeFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.NoManaCost));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToElementalAilments));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToBleeding));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToPoison));

            var zombie = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!;
            var pos = player.Walk.Position(clock.At);
            var nearbyEnemy = new SpawnedMonster("focus-victim", new(pos.X + 15, pos.Y, 0), 0, 0, 2000)
            {
                ObjectId = 810,
                Hostile = true,
                Life = 2000,
                Variety = zombie,
                Level = 70,
            };
            player.Area.Monsters[nearbyEnemy.ObjectId] = nearbyEnemy;

            var focusSkill = Game.GemSkillEffects(player)
                .First(g => Game.SkillsFor(player).EffectId(g.Effect) == "Focus");
            player.PlayerMana = 10;
            await Game.UseInstantSkill(player, focusSkill.Id, 0, pos);
            Assert.True(Game.FocusActive(player));
            player.Area.Step(1, clock.At); // Area stat buffs apply on the area's next frame.

            var duringFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.NoManaCost));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToElementalAilments));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToBleeding));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToPoison));
            Game.FortificationOf(player).Observe(clock.At, k => duringFocus.GetValueOrDefault(k));
            Assert.Equal(5, Game.FortificationOf(player).AddedMaximum);
            Assert.True(player.PlayerMana > 10);
            Assert.True(nearbyEnemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At) > 0);
            Assert.True(nearbyEnemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At) > 0);

            clock.At += 5.0;
            await Game.TickInstantBuffSkills(player, clock.At);
            Assert.False(Game.FocusActive(player));
            player.Area.Step(2, clock.At); // The removed buff leaves the area's stats on its next frame.
            var afterFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(0, afterFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(0, afterFocus.GetValueOrDefault(Stat.NoManaCost));
        }
        finally
        {
            Game.AreaUpdateContext.Value = default;
        }
    }
}
