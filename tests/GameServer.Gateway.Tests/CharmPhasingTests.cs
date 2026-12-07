using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class CharmPhasingTests
{
    [Fact]
    public void Phasing_on_kill_preserves_gameplay_and_tracks_valid_world_edits()
    {
        CheckRollsRefreshAndSurvival();
        CheckWorldEdits();
    }

    static void CheckRollsRefreshAndSurvival()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        var kill = new ChargeEvent.Kill(MonsterRarity.Normal);
        double now = Game.AreaTime(player);
        var expected = new AreaSeededRandom(player.Seed);
        foreach (int chance in new[] { -1, 0, 1, 37, 99, 100, 125 })
        {
            battle.StatOverrides[Stat.PhasingFor4SecondsOnKillPct] = chance;
            EffectRules.Configure(player, battle.StatOverrides.GetValueOrDefault);
            for (int i = 0; i < 12; i++)
            {
                // A fresh grant or a refresh with one second remaining. The stopped area clock stays fixed.
                double before = i % 2 == 0 ? 0 : now + 1;
                player.PhasingUntil = before;
                bool gained = chance > 0 && expected.Next(100) < Math.Min(100, chance);
                Game.GainAfterKillRecovery(player, kill);
                Assert.Equal(gained ? now + 4 : before, player.PhasingUntil);
                Assert.Equal(expected.Next(), Game.AreaRng(player).Next());
            }
        }
        Assert.True(player.IsPhasing);
        Assert.True(Game.ItemConditionFlags(player, now)["_while_phasing"]);

        // A projectile already in flight can kill before the stat frame notices a weapon change.
        battle.StatOverrides.Remove(Stat.PhasingFor4SecondsOnKillPct);
        EffectRules.Configure(player, battle.StatOverrides.GetValueOrDefault);
        var items = Game.ItemsOf(player);
        var bow = Assert.Single(items.Items(PlayerInventories.Weapon1));
        var phasing = Program.Items.Mods.ById("PhasingOnKillWeaponInfluence3")!.Roll(ModSection.Explicit, new Random(1855));
        items.Change(PlayerInventories.Weapon1, bow.Id, item => item with { Mods = [phasing] });
        int equippedChance = Game.StatSourceValues(player).GetValueOrDefault(Stat.PhasingFor4SecondsOnKillPct);
        Assert.InRange(equippedChance, 23, 25);
        player.PhasingUntil = 0;
        bool expectedFromWeapon = expected.Next(100) < equippedChance;
        Game.GainAfterKillRecovery(player, kill);
        Assert.Equal(expectedFromWeapon ? now + 4 : 0, player.PhasingUntil);
        Assert.Equal(expected.Next(), Game.AreaRng(player).Next());
        items.Change(PlayerInventories.Weapon1, bow.Id, _ => bow.Item);
        player.PhasingUntil = 0;
        Game.GainAfterKillRecovery(player, kill);
        Assert.Equal(0, player.PhasingUntil);
        Assert.Equal(expected.Next(), Game.AreaRng(player).Next());

        // Both player and projectile kills use this sequence. Losing all remaining life skips the roll itself.
        battle.StatOverrides[Stat.PhasingFor4SecondsOnKillPct] = 100;
        EffectRules.Configure(player, battle.StatOverrides.GetValueOrDefault);
        player.PhasingUntil = 0;
        Game.LeechOf(player).OnKill = new() { LifeLossPct = 100 };
        Assert.NotNull(Game.ApplyKillChargesAndRecovery(player, battle.Enemy, null, null));
        Assert.Equal(0u, player.PlayerLife);
        Assert.Equal(0, player.PhasingUntil);
        Assert.Equal(expected.Next(), Game.AreaRng(player).Next());
    }

    static void CheckWorldEdits()
    {
        ChargeWorldRuleTests.InTestWorld(edit =>
        {
            using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
            var player = battle.Player;
            var kill = new ChargeEvent.Kill(MonsterRarity.Normal);
            battle.StatOverrides[Stat.PhasingFor4SecondsOnKillPct] = 100;
            void Check(double duration)
            {
                player.PhasingUntil = 0;
                EffectRules.Configure(player, battle.StatOverrides.GetValueOrDefault);
                EffectRules.Run(player, kill);
                Assert.Equal(0, player.PhasingUntil);
                Game.GainAfterKillRecovery(player, kill);
                Assert.Equal(duration == 0 ? 0 : Game.AreaTime(player) + duration, player.PhasingUntil);
            }
            Check(4);
            edit("""UPDATE fx_rule_do SET timers = '[{"timer":"duration","seconds":{"fixed":6}}]' WHERE rule = 'phasing_on_kill'""");
            Check(EffectRules.Enabled ? 6 : 4);
            using var validating = GameData.Validating.Add("Game", EffectRules.Validate);
            var accepted = GameData.Current;
            Assert.Throws<InvalidDataException>(() => edit("""
                UPDATE fx_rule_if SET args = json_set(args, '$.roll', 'unknown')
                WHERE rule = 'phasing_on_kill' AND condition = 'chance'
                """));
            Assert.Same(accepted, GameData.Current);
            Check(EffectRules.Enabled ? 6 : 4);
            edit("UPDATE fx_rules SET enabled = 0 WHERE id = 'phasing_on_kill'");
            Check(EffectRules.Enabled ? 0 : 4);
        });
    }
}
