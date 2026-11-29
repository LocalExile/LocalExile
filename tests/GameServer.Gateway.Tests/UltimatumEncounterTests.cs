using System.Text.Json;
using GameServer.Core.Protocol.Instance;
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
    }

    [Fact]
    public void The_native_codec_keeps_choice_confirmation_and_mixed_modifier_endianness()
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
    }
}
