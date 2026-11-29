using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class SpectreChargeRoarTests
{
    [Theory]
    [InlineData("MonkeyChiefBloodParasite", 1607, ChargeType.Power)]
    [InlineData("MonkeyChiefBloodEnrage", 1598, ChargeType.Frenzy)]
    public async Task Chieftain_uses_roar_at_enemies_and_grants_timed_charges_to_nearby_minions(string variety, int effect, ChargeType type)
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        ushort skill = Game.GemSkillEffects(f.Player).Single().Id;
        var definition = Game.SummonData.Find("RaiseSpectre")!;
        const string path = "Metadata/Monsters/BloodChieftain/";
        uint spectre = await Game.SummonFighter(f.Player, skill, definition, (100, 100),
            restoredVariety: path + variety);
        uint other = await Game.SummonFighter(f.Player, skill, definition, (185, 100),
            restoredVariety: path + variety);
        var caster = f.Player.Summons.Fighters[spectre];
        var distant = f.Player.Summons.Fighters[other];
        f.Player.Walk.Teleport(100, 100, 0);
        f.Player.Area.Monsters[920] = new("enemy", new(103, 100, 0), 100, 3, 1000) { Hostile = true };

        Game.GolemStepLocked(f.Player, caster, 1);
        var cast = Assert.IsType<GolemState.Action>(caster.Pending);
        Assert.Equal(effect, cast.Ability.Effect);
        Assert.Equal(6, cast.Ability.Cooldown);
        var melee = caster.Abilities.Single(a => a.Id == "MeleeAtAnimationSpeed");
        Game.GolemAbilityContactLocked(f.Player, caster, cast, 2);
        Assert.Equal(1, caster.CombatCharges!.Held(type));
        Assert.Null(distant.CombatCharges);
        Assert.Contains(f.Player.Minions.OutputQueue, output => output.WorldId == caster.Id && output.Packet.Length > 0);
        var attack = Game.GolemAbilities(f.Player, caster.Monster.Variety!, caster.Monster.Level, caster, caster.Player, 2)
            .Single(a => a.Id == melee.Id);
        if (type == ChargeType.Frenzy)
        {
            Assert.Equal(melee.Attack.Damage.MaxTotal * 1.04, attack.Attack.Damage.MaxTotal, 6);
            Assert.Equal(melee.Attack.Seconds / 1.04, attack.Attack.Seconds, 6);
        }
        else
        {
            var stats = Game.GolemModifiers(f.Player, caster, caster.Player, 2);
            Assert.Equal(caster.Monster.Mods.Effects[Stat.CriticalStrikeChancePlusPct] + 50, stats.Effects[Stat.CriticalStrikeChancePlusPct]);
            Assert.Equal(500, Game.GolemCriticalChance(melee, caster.Monster.Mods));
            Assert.Equal(750, Game.GolemCriticalChance(attack, stats));
        }

        Game.GolemAbilityContactLocked(f.Player, caster, cast, 8);
        Assert.Equal(2, caster.CombatCharges.Held(type));
        Assert.Equal(18, caster.CombatCharges.ExpiresAt(type));
        Game.GolemStepLocked(f.Player, caster, 18);
        Assert.Null(caster.CombatCharges);
    }

    [Fact]
    public async Task Unending_hunger_threshold_grants_spectre_soul_eater_on_kill_and_expires()
    {
        using var f = new MinionUtilityTests.Fixture();
        f.Equip(("Raise Spectre", 20));
        var player = f.Player;
        var tree = Program.Passives;
        int intSlot = -1;
        ushort socket = 0;
        for (int slot = 0; slot < 25; slot++)
        {
            if (tree.JewelNodeForSlot(slot) is not ushort cand) continue;
            int intInRadius = 0;
            foreach (ushort node in tree.NodesInRadius(cand, 1200))
                if (node != cand && tree.Find(node) is { IsAscendancy: false, IsStart: false, IsJewelSocket: false, IsMastery: false, IsProxy: false, IsExpansion: false } p)
                    foreach (var st in p.Stats)
                        if (st.Key == Stat.BaseIntelligence) intInRadius += st.Value;
            if (intInRadius >= 40) { intSlot = slot; socket = cand; break; }
        }
        Assert.True(intSlot >= 0);

        var jewel = ItemCatalog.Create(Program.Items.Find("Cobalt Jewel")!);
        var jewelMod = Program.Items.Mods.ById("ChanceForSpectersToGainSoulEaterOnKillUnique__1")!;
        jewel = jewel with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = [new(ModSection.Explicit, jewelMod.Hash, [100])],
        };
        Game.ItemsOf(player).Add(PlayerInventories.PassiveJewels, (byte)intSlot, 0, jewel);
        player.Character.Passives.Add(socket);
        player.MarkStatsDirty(StatInput.Passives);
        var pStats = Game.CharacterPlayerStats(player);
        Assert.Equal(100, pStats.GetValueOrDefault(Stat.SpectresGainSoulEaterFor20SecondsOnKillPctChance));

        ushort skill = Game.GemSkillEffects(player).Single().Id;
        uint sid = await Game.SummonFighter(player, skill, Game.SummonData.Find("RaiseSpectre")!, (100, 100),
            restoredVariety: "Metadata/Monsters/BloodChieftain/MonkeyChiefBloodParasite");
        var spectre = player.Summons.Fighters[sid];
        player.Walk.Teleport(100, 100, 0);

        var enemyVariety = Assert.IsType<MonsterCatalog.Variety>(Game.Monsters.Find("Metadata/Monsters/Zombies/ZombieBite"));
        SpawnedMonster HostileAt(int x, int y) => new("Target", new(x, y, 0), 100, 3, 1) { Hostile = true, Variety = enemyVariety };
        var victim1 = HostileAt(102, 100);
        var victim2 = HostileAt(102, 100);
        player.Area.Monsters[930] = victim1;
        player.Area.Monsters[931] = victim2;
        var melee = spectre.Abilities.Single(a => a.Id == "MeleeAtAnimationSpeed");

        // Kill 1 triggers 20s Soul Eater aura (without feeding a soul from the triggering kill itself).
        Game.GolemAbilityContactLocked(player, spectre, new(melee, 930, victim1, (102, 100), 1.0, 1), 1.0);
        Assert.True(victim1.Dead);
        Assert.True(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterAuraRow));

        // Kill 2 within SoulEaterRadius feeds 1 Soul Eater stack (+5% attack/cast speed).
        Game.GolemAbilityContactLocked(player, spectre, new(melee, 931, victim2, (102, 100), 2.0, 2), 2.0);
        Assert.True(victim2.Dead);
        Assert.True(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterBuffRow));
        var buffed = Game.GolemModifiers(player, spectre, pStats, 2.0);
        var baseline = Game.GolemModifiers(player, spectre, pStats, 22.5);
        Assert.Equal(baseline.Effects[Stat.AttackSpeedPlusPct] + 5, buffed.Effects[Stat.AttackSpeedPlusPct]);
        Game.GolemStepLocked(player, spectre, 22.5);
        Assert.False(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterAuraRow));
        Assert.False(player.Area.Buffs.HasRow(spectre.Id, Game.SoulEaterBuffRow));
    }
}
