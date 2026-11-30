using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Ultimatum;

namespace GameServer.Gateway.Tests;

public sealed class UltimatumEncounterTests
{
    [Fact]
    public void A_trial_requires_confirmed_choices_and_pays_only_completed_rounds_once()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        UltimatumTables.LoadData();
        Assert.NotEmpty(UltimatumTables.Monsters);
        Assert.True(UltimatumTables.MonsterChoices.Count >= 10);
        var reward = CharacterSaves.ToSaved(ItemCatalog.Create(Program.Items.Find("Metadata/Items/Currency/CurrencyRerollRare")!));
        var trial = new UltimatumRun(505, 2, boss: true);
        Assert.Null(trial.Claim());
        Assert.True(trial.Open());
        Assert.False(trial.Open());
        Assert.Equal(3, trial.Offered.Count);
        Assert.Null(trial.Accept(0, false));
        Assert.Null(trial.Accept(3, true));
        Assert.NotNull(trial.Accept(0, true));
        Assert.Null(trial.Accept(0, true));
        Assert.Null(trial.Claim());
        trial.Spawned([41, 42]);
        Assert.False(trial.Killed(99));
        Assert.False(trial.Killed(41));
        Assert.False(trial.Finish(reward));
        var restored = UltimatumRun.Restore(JsonSerializer.Deserialize<UltimatumRun.Snapshot>(JsonSerializer.Serialize(trial.Save()))!)!;
        Assert.Single(restored.Living);
        Assert.True(restored.Killed(42));
        Assert.True(restored.Finish(reward));
        Assert.False(restored.Finish(reward));
        Assert.True(restored.BossRound);
        Assert.Single(restored.Rewards);
        Assert.Single(restored.Claim()!);
        Assert.Null(restored.Claim());
        Assert.Empty(restored.Rewards);
        var failed = new UltimatumRun(505);
        failed.Open(); failed.Accept(0, true); failed.Spawned([51]);
        failed.Killed(51); failed.Finish(reward); failed.Accept(0, true); failed.Spawned([52]);
        failed.Fail();
        Assert.Empty(failed.Rewards);
        Assert.Empty(failed.Living);
        Assert.Null(failed.Claim());
        Assert.Null(UltimatumRun.Restore(trial.Save() with { Living = [0] }));
        Assert.Null(UltimatumRun.Restore(trial.Save() with { Living = [42, 42] }));
        var full = new UltimatumRun(505);
        full.Open();
        for (int i = 0; i < 10; i++)
        {
            Assert.NotEmpty(full.Offered);
            Assert.NotNull(full.Accept(0, true));
            full.Spawned([(uint)(100 + i)]);
            Assert.True(full.Killed((uint)(100 + i)));
            Assert.True(full.Finish(reward));
        }
        Assert.Equal(UltimatumRun.Stage.Complete, full.Current);
        Assert.Equal(10, full.Claim()!.Count);
        Game.LoadMonsterModsData();
        for (int seed = 0; seed < 8; seed++)
        {
            var rare = UltimatumModule.LethalRareModifiers(UltimatumTables.Monsters[0], 83, seed);
            Assert.InRange(rare.Affixes.Count(), 4, 6);
            Assert.All(rare.Affixes, mod => Assert.NotNull(Program.Items.Mods.ByHash(mod.Hash)));
        }

        foreach (var kind in new[] { UltimatumObjective.Kind.Survival, UltimatumObjective.Kind.Conquer })
        {
            var timed = new UltimatumRun(505, 1);
            timed.Open(); timed.Accept(0, true);
            var objective = kind == UltimatumObjective.Kind.Survival ? new UltimatumObjective(kind, 15)
                : new UltimatumObjective(kind, 5, circleRadius: 8, circles: [new(10, 10), new(40, 40)]);
            timed.Spawned([81], objective);
            objective.Advance(2, 10, 10);
            Assert.False(timed.Killed(81));
            Assert.False(timed.Finish(reward));
            var resumed = UltimatumRun.Restore(JsonSerializer.Deserialize<UltimatumRun.Snapshot>(JsonSerializer.Serialize(timed.Save()))!)!;
            Assert.Empty(resumed.Living);
            resumed.Replenished([82, 83]);
            Assert.Null(resumed.Claim());
            if (kind == UltimatumObjective.Kind.Conquer)
            {
                resumed.Objective!.Advance(10, 100, 100);
                Assert.Equal(2, resumed.Objective.State.Circles[0].Seconds);
                resumed.Objective.Advance(3, 10, 10);
                Assert.Equal(1, resumed.Objective.Captured);
                Assert.False(resumed.Finish(reward));
                resumed.Objective.Advance(5, 40, 40);
            }
            else resumed.Objective!.Advance(13, 100, 100);
            Assert.True(resumed.Ready);
            Assert.True(resumed.Finish(reward));
            Assert.Empty(resumed.Living);
            Assert.Single(resumed.Claim()!);
            Assert.Null(resumed.Claim());
        }

        var defence = new UltimatumRun(505, 1);
        defence.Open(); defence.Accept(0, true);
        var altar = new UltimatumObjective(UltimatumObjective.Kind.Defense, 2, altarLife: 100);
        defence.Spawned([91, 92], altar);
        altar.Advance(500, 0, 0);
        Assert.Equal(100u, altar.State.AltarLife);
        var enemy = new SpawnedMonster("attacker", new(0, 0, 1, width: 20, height: 20), 60, 5, 100) { Life = 100 };
        var hit = new MonsterAttack(0x4000, 1, 8, DamagePacket.Of(DamageType.Physical, 20, 20));
        Assert.InRange(UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)), 20u, 26u);
        enemy.SetTemporaryStats("altar immunity", new Dictionary<uint, int> { [Stat.CannotDamageUltimatumAltar] = 1 });
        Assert.Equal(0u, UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)));
        enemy.RemoveTemporaryStats("altar immunity");
        enemy.Dead = true;
        Assert.Equal(0u, UltimatumModule.AltarHit(enemy, hit, altar, 0, new Random(505)));
        Assert.False(defence.Killed(91));
        altar.Damage(1000);
        Assert.True(altar.Destroyed);
        Assert.False(defence.Killed(92));
        Assert.False(defence.Finish(reward));
        defence.Fail(); Assert.Null(defence.Claim());
        Assert.Null(UltimatumObjective.Restore(altar.State with { Target = double.NaN }));
        Assert.Null(UltimatumObjective.Restore(altar.State with { AltarLife = 101 }));

        string[] objectives = ["exterminate", "survival", "defense", "conquer"];
        for (int kind = 0; kind < objectives.Length; kind++)
        {
            int selected = kind;
            var picked = UltimatumTables.PickEncounter(new Random(505), id =>
                id == $"map_ultimatum_{objectives[selected]}_encounter_chance_+%" ? 0 : -100);
            Assert.Equal(kind, picked!.Kind);
        }
    }

    [Fact]
    public void The_native_codec_keeps_choice_confirmation_and_mixed_row_endianness()
    {
        Assert.True(InstanceUltimatum.TryReadChoice([1, 0x6b, 2, 0], out var hover));
        Assert.Equal(new InstanceUltimatum.Choice(2, false), hover);
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 255, 1], out _));
        Assert.True(InstanceUltimatum.IsWithdraw([1, 0x6a]));
        Assert.False(InstanceUltimatum.IsWithdraw([1, 0x6a, 1]));
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 0, 2], out _));
        Assert.False(InstanceUltimatum.TryReadChoice([1, 0x6b, 0, 1, 0], out _));
        Assert.Equal("016F000000013FC0000002000001FF0001341200027856BC9A",
            Convert.ToHexString(InstanceUltimatum.Choices(1, 1.5f, 2, 0, 0, true, 255, [0x1234], [0x5678, 0x9abc])));
        Assert.Equal("016D0000000100000002", Convert.ToHexString(InstanceUltimatum.Progress(1, 2)));
        Assert.Equal("016E00", Convert.ToHexString(InstanceUltimatum.Encounter(0)));
        Assert.Equal("01700178563412FF000000", Convert.ToHexString(InstanceUltimatum.Votes([(0x12345678, 255)])));
        using var fixture = new TriggeredSummonTests.Fixture();
        UltimatumTables.LoadData();
        var precise = UltimatumTables.Modifiers.Single(m => m.Id == "MonsterHitsCantBeEvaded");
        Assert.Equal(75, precise.Row);
        Assert.Equal(new ushort[] { 75 }, UltimatumTables.WireRows([precise.Hash]));
        Assert.Equal("016F000000020000000000000000FF00014B000000",
            Convert.ToHexString(InstanceUltimatum.Choices(2, 0, 0, 0, 0, false, 255, UltimatumTables.WireRows([precise.Hash]), [])));
        var states = ObjectTypes.SharedStates();
        foreach (string type in new[] { "UltimatumChallengeInteractable", "CaptureRune" })
        {
            var row = ObjectTypes.All().Single(e => e.Type == "Metadata/Terrain/Leagues/Ultimatum/Objects/" + type).Row;
            var components = ObjectTypes.Components(row);
            var sm = ObjectTypes.StateMachine(row, states)!;
            byte[] blob = type == "CaptureRune" ? new QuestObject(10, 20, components) { StateMachine = sm }.Blob()
                : new MonsterObject(10, 20, 100, components, StateMachine: sm, Team: 0).Blob();
            Assert.NotEmpty(blob);
        }
    }
}
