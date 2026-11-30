using System.Reflection;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Breach;

namespace GameServer.Gateway.Tests;

/// <summary>
/// The 3.29 Hive and Hive Fortress defence rules: Ailith's 20 segments, the Fortress's 24 waves, waves that advance on
/// kills, and the run's Hiveblood and Wombgifts paid only for a completed defence (a failed one keeps its monsters' loot
/// and nothing else).
/// </summary>
public sealed class BreachHiveDefenceTests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static Task Invoke(object? target, Type type, string name, params object[] args) =>
        (Task)type.GetMethod(name, Any)!.Invoke(target, args)!;

    [Fact]
    public async Task Hive_waves_advance_on_kills_its_rewards_need_a_completed_defence_and_Ailiths_skills_use_their_data()
    {
        Assert.Equal(20, BreachHive.MaxAilithHits);
        Assert.Equal(24, BreachFortress.BaseFortressWaves);

        await using var area = await BreachArea.Open();
        var paid = new List<(string Name, int Amount)>();
        var previousAward = BreachTables.AwardHiveblood;
        BreachTables.AwardHiveblood = (player, amount) => { lock (paid) paid.Add((player.Character.Name ?? "", amount)); return Task.CompletedTask; };
        try
        {
            // A Hive in its first wave, with the wave's members alive.
            var hive = new BreachHive();
            int needed = BreachHive.KillsForWave(1);
            var ids = Enumerable.Range(0x7100, needed + 1).Select(i => (uint)i).ToList();
            area.Instance.ContentState["Breach.Hive"] = JsonSerializer.Serialize(new BreachHive.HiveState
            {
                Phase = BreachHive.PhaseRunning, Wave = 1, TotalWaves = 6, Monsters = ids,
            });
            var state = hive.Of(area.Instance)!;

            Task Kill(uint id, MonsterRarity rarity) =>
                hive.OnMonsterKilled(new MonsterKill(area.A, new MonsterInfo("Risen", "Hiveborn", area.Level, rarity, 300, 300) { ObjectId = id }));

            for (int i = 0; i < needed; i++) await Kill(ids[i], i == 0 ? MonsterRarity.Rare : MonsterRarity.Normal);
            // The same death is credited once.
            await Kill(ids[0], MonsterRarity.Rare);
            Assert.Equal(needed, state.WaveKills);
            Assert.Equal(needed, state.Kills);
            // Banked, not paid.
            Assert.True(state.PendingHiveblood > 0);
            Assert.Empty(paid);

            // Ailith falls: the run's Hiveblood and Wombgifts are lost, and nothing is paid.
            state.PendingWombgifts.Add(BreachTables.LavishWombgift);
            await Invoke(hive, typeof(BreachHive), "FailDefense", area.A, new List<Player> { area.A, area.B }, state);
            Assert.Equal(BreachHive.PhaseFailed, state.Phase);
            Assert.Equal(0, state.PendingHiveblood);
            Assert.Empty(state.PendingWombgifts);
            Assert.Empty(paid);

            // A completed defence pays what its kills banked to every member, once.
            var won = new BreachHive.HiveState { PendingHiveblood = 57 };
            var members = new List<Player> { area.A, area.B };
            await Invoke(null, typeof(BreachHive), "PayBankedRewards", area.A, members, won, (300, 300), new Random(1), area.Level);
            await Invoke(null, typeof(BreachHive), "PayBankedRewards", area.A, members, won, (300, 300), new Random(1), area.Level);
            Assert.Equal([("BreachA", 57), ("BreachB", 57)], paid);
            Assert.Equal(0, won.PendingHiveblood);

            // A Fortress that fails, here in its escape, forfeits its banked Hiveblood and stays failed.
            paid.Clear();
            var fortress = new BreachFortress();
            var fort = new BreachFortress.FortressState { Phase = BreachFortress.PhaseEscaping, Wave = 24, PendingHiveblood = 300 };
            await Invoke(fortress, typeof(BreachFortress), "Fail", area.A, members, fort, "test");
            Assert.Equal(BreachFortress.PhaseFailed, fort.Phase);
            Assert.Equal(0, fort.PendingHiveblood);
            Assert.Empty(paid);

            // Ailith's skills hit for their granted effects' damage at the area level: the meteor's 80-120% chaos and the
            // freeze pulse's 40-60% cold and 40-60% chaos of the effectiveness (the large meteor at level 83: about 91246-136870; the pulse 365-548 each).
            var atlas = (BreachAtlas)Activator.CreateInstance(typeof(BreachAtlas), true)!;
            var hitOf = typeof(BreachHive).GetMethod("AilithSkillHit", Any)!;
            var meteor = (GameServer.Core.World.DamagePacket)hitOf.Invoke(null, ["GSChayulaSkillMeteorLarge", 83, atlas])!;
            var pulse = (GameServer.Core.World.DamagePacket)hitOf.Invoke(null, ["GSChayulaSkillFreezePulse", 83, atlas])!;
            var chaos = meteor[GameServer.Core.World.DamageType.Chaos];
            Assert.InRange(chaos.Min, 91_200, 91_300);
            Assert.InRange(chaos.Max, 136_800, 136_950);
            Assert.InRange(pulse[GameServer.Core.World.DamageType.Cold].Min, 360, 370);
            Assert.InRange(pulse[GameServer.Core.World.DamageType.Chaos].Max, 543, 553);
        }
        finally
        {
            BreachTables.AwardHiveblood = previousAward;
        }
    }
}
