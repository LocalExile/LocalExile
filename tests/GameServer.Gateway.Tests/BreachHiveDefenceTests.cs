using System.Reflection;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Modules.Breach;

namespace GameServer.Gateway.Tests;

/// <summary>
/// The 3.29 Hive and Hive Fortress defence rules: Ailith's 20 segments, the Fortress's 24 waves, waves that advance on
/// kills, the run's Hiveblood and Wombgifts paid only for a completed defence (a failed one keeps its monsters' loot
/// and nothing else), escape route non-trapping, and Fortress Step kill flushing / WholeArea / escape rules.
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
                Phase = BreachHive.PhaseRunning, Wave = 1, TotalWaves = 6, Monsters = ids, NextSpawnAt = 1e9, NextAilithHitAt = 1e9,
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

            // Step advances wave 1 -> wave 2 once the wave's kills are met.
            await hive.Step(area.A, 0.1);
            Assert.Equal(2, state.Wave);
            Assert.Equal(0, state.WaveKills);
            Assert.Equal(0, state.WaveSpawned);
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

            // Fortress Step: flushes skill PendingKills -> OnMonsterKilled -> wave progression, ignores out-of-Fortress
            // party deaths, blocks TP-out escape bypass, and pays WholeArea immediately.
            paid.Clear();
            var fortress = new BreachFortress();
            int fortNeeded = BreachFortress.KillsForWave(1);
            const uint skillVictimId = 0x7901;
            double now = Game.AreaTime(area.A);
            area.A.Walk.Teleport(200, 200, now);
            area.B.Walk.Teleport(500, 500, now);
            area.B.PlayerLife = 0; // dead outside Fortress sub-area must not fail the Fortress
            area.Instance.ContentState["Breach.Fortress"] = JsonSerializer.Serialize(new BreachFortress.FortressState
            {
                WholeArea = false,
                SubX0 = 0, SubY0 = 0, SubX1 = 400, SubY1 = 400,
                CoreX = 200, CoreY = 200, ExitX = 200, ExitY = 350,
                Phase = BreachFortress.PhaseDefense,
                Wave = 1, TotalWaves = 24,
                WaveKills = fortNeeded - 1,
                AuraUntil = now + 30, NextAuraTickAt = 0,
                NextSpawnAt = now + 1e6, NextHitAt = now + 1e6,
                Monsters = [skillVictimId],
            });
            var fortState = fortress.Of(area.Instance)!;
            area.A.Area.Monsters[skillVictimId] = new SpawnedMonster("Hiveborn@70", area.A.NewMonsterWalk(skillVictimId, 205, 200, 10, 1, unique: false), 60, 3, 1)
            {
                ObjectId = skillVictimId,
                Variety = Game.Monsters.Find(BreachTables.WildBossId),
                Hostile = true, Level = area.Level, Rarity = MonsterRarity.Rare, Life = 1,
            };
            using (GameEvents.MonsterKilled.Add("Game", fortress.OnMonsterKilled))
            {
                await fortress.Step(area.A, 0.1);
                Assert.Equal(BreachFortress.PhaseDefense, fortState.Phase);
                Assert.Equal(fortNeeded, fortState.WaveKills);
                Assert.True(fortState.PendingHiveblood > 0);

                await fortress.Step(area.A, 0.1);
                Assert.Equal(2, fortState.Wave);
                Assert.Equal(0, fortState.WaveKills);
            }
            area.B.PlayerLife = 1000;

            // Escape bypass closed: leaving sub-area without reaching exit never completes, and fails at timer expiry.
            area.A.Walk.Teleport(500, 500, Game.AreaTime(area.A));
            fortState.Phase = BreachFortress.PhaseEscaping;
            fortState.EscaperReachedExit = false;
            fortState.EscapeEndsAt = Game.AreaTime(area.A) + 30;
            fortState.NextPulseAt = Game.AreaTime(area.A) + 1e6;
            fortState.NextSpawnAt = Game.AreaTime(area.A) + 1e6;
            await fortress.Step(area.A, 0.1);
            Assert.Equal(BreachFortress.PhaseEscaping, fortState.Phase);
            fortState.EscapeEndsAt = Game.AreaTime(area.A) - 1;
            await fortress.Step(area.A, 0.1);
            Assert.Equal(BreachFortress.PhaseFailed, fortState.Phase);
            Assert.Equal(0, fortState.PendingHiveblood);
            Assert.Empty(paid);

            // Standalone WholeArea Fortress pays completion immediately upon reaching exit (no InSubArea deadlock).
            var wholeFortress = new BreachFortress();
            area.Instance.ContentState["Breach.Fortress"] = JsonSerializer.Serialize(new BreachFortress.FortressState
            {
                WholeArea = true,
                CoreX = 200, CoreY = 200, ExitX = 200, ExitY = 350,
                Phase = BreachFortress.PhaseEscaping,
                Wave = 24, TotalWaves = 24,
                PendingHiveblood = 120,
                EscapeEndsAt = Game.AreaTime(area.A) + 30,
                NextPulseAt = Game.AreaTime(area.A) + 1e6,
                NextSpawnAt = Game.AreaTime(area.A) + 1e6,
            });
            area.A.Walk.Teleport(200, 350, Game.AreaTime(area.A));
            area.B.Walk.Teleport(200, 350, Game.AreaTime(area.B));
            var wholeState = wholeFortress.Of(area.Instance)!;
            await wholeFortress.Step(area.A, 0.1);
            Assert.Equal(BreachFortress.PhaseComplete, wholeState.Phase);
            Assert.False(wholeState.PayoutPending);
            Assert.False(wholeState.RewardsPending);
            Assert.Equal(2, paid.Count);
            Assert.All(paid, p => Assert.True(p.Amount >= 120));

            // EscapeRoute / WayOut: a wide non-core gate whose center is > 14 cells from the path but has hands on the
            // corridor must be opened so closed hands never trap players, while sealing all gates returns null.
            bool CorridorWalkable(int x, int y) =>
                (x is >= 70 and <= 130 && y is >= 20 and <= 70)
                || (x is >= 78 and <= 88 && y is >= 70 and <= 140)
                || (x is >= 112 and <= 122 && y is >= 70 and <= 140)
                || (x is >= 70 and <= 130 && y is >= 140 and <= 170);
            var corridorLayout = new AreaLayout(53973, "ChayulaLeagueTower", 200, 200, 100, 40, CorridorWalkable, []);
            var routeState = new BreachFortress.FortressState
            {
                WholeArea = true,
                CoreX = 100, CoreY = 40,
                ExitX = 100, ExitY = 160,
                Hands =
                [
                    // Left core gate at (83, 80)
                    new() { Id = 1, X = 79, Y = 80, Core = true, GateX = 83, GateY = 80 },
                    new() { Id = 2, X = 83, Y = 80, Core = true, GateX = 83, GateY = 80 },
                    new() { Id = 3, X = 87, Y = 80, Core = true, GateX = 83, GateY = 80 },
                    // Right core gate at (117, 80)
                    new() { Id = 4, X = 113, Y = 80, Core = true, GateX = 117, GateY = 80 },
                    new() { Id = 5, X = 117, Y = 80, Core = true, GateX = 117, GateY = 80 },
                    new() { Id = 6, X = 121, Y = 80, Core = true, GateX = 117, GateY = 80 },
                    // Wide non-core gate across left corridor: GateX=103 is > 14 cells from corridor x=[78..88]
                    new() { Id = 7, X = 79, Y = 110, Core = false, GateX = 103, GateY = 110 },
                    new() { Id = 8, X = 83, Y = 110, Core = false, GateX = 103, GateY = 110 },
                    new() { Id = 9, X = 87, Y = 110, Core = false, GateX = 103, GateY = 110 },
                    // Wide non-core gate across right corridor: GateX=97 is > 14 cells from corridor x=[112..122]
                    new() { Id = 10, X = 113, Y = 110, Core = false, GateX = 97, GateY = 110 },
                    new() { Id = 11, X = 117, Y = 110, Core = false, GateX = 97, GateY = 110 },
                    new() { Id = 12, X = 121, Y = 110, Core = false, GateX = 97, GateY = 110 },
                ],
            };
            var openHands = BreachFortress.EscapeRoute(corridorLayout, routeState, new Random(42));
            var closedHands = routeState.Hands.Where(h => !openHands.Contains(h)).ToList();
            Assert.NotEmpty(closedHands);
            Assert.NotNull(BreachFortress.WayOut(corridorLayout, routeState, closedHands));
            Assert.Null(BreachFortress.WayOut(corridorLayout, routeState, routeState.Hands));

            // Ailith's skills hit for their granted effects' damage at the area level: the meteor's 80-120% chaos and the
            // freeze pulse's 40-60% cold and 40-60% chaos of the effectiveness (the large meteor at level 83: about 91246-136870; the pulse 365-548 each).
            var hitOf = typeof(BreachHive).GetMethod("AilithSkillHit", Any)!;
            var meteor = (GameServer.Core.World.DamagePacket)hitOf.Invoke(null, ["GSChayulaSkillMeteorLarge", 83, BreachAtlas.None])!;
            var pulse = (GameServer.Core.World.DamagePacket)hitOf.Invoke(null, ["GSChayulaSkillFreezePulse", 83, BreachAtlas.None])!;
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
