using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class DescendancyProtocolTests
{
    [Fact]
    public void The_passive_tree_carries_the_descendancy_row_before_its_node_lists()
    {
        byte[] message = InstanceEntities.CharacterPassives(90, 0x01, [0x2a, 0x29], descendancy: 6);
        Assert.Equal(InstanceEntities.CharacterPassivesId, (ushort)(message[0] << 8 | message[1]));
        Assert.Equal(90, message[8]);
        Assert.Equal(0x01, message[9]);
        Assert.Equal(6, message[10]);
        Assert.Equal(0, message[11]);
    }

    [Fact]
    public void The_descendancy_accept_is_fixed_length_and_needs_a_server_offer()
    {
        Assert.Equal(InstanceWaypoints.DescendancyChosenLength,
            InstanceProtocol.KnownClientLength(InstanceWaypoints.DescendancyChosenId));

        // A client cannot select without a selector the server opened in this area, and must pick the offered row.
        var player = new Player(new(1, "descendancy-admission", 100, 100, 50, 50, null, []), 0, 1)
        {
            Character = { Name = "descendancy-admission-" + Guid.NewGuid().ToString("N") },
        };
        Assert.False(Game.CanSelectDescendancy(player, 6, out _));
        player.Character.OfferedDescendancyRow = 6;
        player.Character.OfferedDescendancyArea = player.Layout.Hash;
        Assert.True(Game.CanSelectDescendancy(player, 6, out _));
        Assert.False(Game.CanSelectDescendancy(player, 5, out _));
        player.Character.OfferedDescendancyArea = 2;
        Assert.False(Game.CanSelectDescendancy(player, 6, out _));

        // Switching between Bloodlines at an altar refunds allocated Bloodline points for free and records the unlock.
        CharacterSaves.SetDescendancy(player.Character.Name, 6, [48836]);
        player.Character.OfferedDescendancyArea = player.Layout.Hash;
        player.Character.DescendancyRow = 6;
        player.Character.DescendancyNodes.Add(48836);
        player.Character.OfferedDescendancyRow = 5;
        Assert.True(Game.CanSelectDescendancy(player, 5, out _));
        Game.SelectDescendancy(player, 5);
        Assert.Equal(5, player.Character.DescendancyRow);
        Assert.Empty(player.Character.DescendancyNodes);
        Assert.Contains((byte)5, player.Character.UnlockedDescendancies);

        // Wildwood rows (1..3) still require refunding points first and their quest unlock flag.
        player.Character.DescendancyRow = 2;
        player.Character.DescendancyNodes.Add(63623);
        player.Character.OfferedDescendancyRow = 3;
        Assert.False(Game.CanSelectDescendancy(player, 3, out _));
        player.Character.DescendancyRow = 0;
        player.Character.DescendancyNodes.Clear();
        Assert.False(Game.CanSelectDescendancy(player, 3, out _));
        player.Character.QuestFlags.Add("AzmeriArePrimalist");
        Assert.True(Game.CanSelectDescendancy(player, 3, out _));
    }

    [Fact]
    public async Task Bloodline_altar_requires_party_presence_at_defeat_and_persists_unlocks()
    {
        string suffix = Guid.NewGuid().ToString("N");
        var instance = new InstanceState();
        var present = new Player(new(1, "bloodline-area", 100, 100, 50, 50, null, []), 1, 1)
        {
            Instance = instance,
            Character = { Name = "BloodlinePresent_" + suffix },
        };
        var latecomer = new Player(new(1, "bloodline-area", 100, 100, 50, 50, null, []), 2, 1)
        {
            Instance = instance,
            Character = { Name = "BloodlineLate_" + suffix },
        };
        byte chaosRow = Game.Descendancies.Find("Trialmaster")!.Index;
        byte oshabiRow = Game.Descendancies.Find("Oshabi")!.Index;

        Assert.False(Game.CanUseBloodlineAltar(present, chaosRow));
        Game.RecordBloodlineDefeat(present, chaosRow);
        Assert.True(Game.CanUseBloodlineAltar(present, chaosRow));
        Assert.False(Game.CanUseBloodlineAltar(latecomer, chaosRow));

        Assert.False(await Game.TryOpenBloodlineAltar(latecomer, chaosRow));
        Assert.Empty(latecomer.Character.UnlockedDescendancies);

        Assert.True(await Game.TryOpenBloodlineAltar(present, chaosRow));
        Assert.Equal(chaosRow, present.Character.OfferedDescendancyRow);
        Assert.Contains(chaosRow, present.Character.UnlockedDescendancies);
        Assert.Contains(chaosRow, CharacterSaves.UnlockedDescendanciesOf(CharacterSaves.Load(present.Character.Name)));

        // Switching to a second Bloodline keeps the first unlock in the save.
        Game.RecordBloodlineDefeat(present, oshabiRow);
        Assert.True(await Game.TryOpenBloodlineAltar(present, oshabiRow));
        Game.SelectDescendancy(present, oshabiRow);
        var saved = CharacterSaves.Load(present.Character.Name)!;
        Assert.Equal(oshabiRow, saved.Descendancy);
        var unlocked = CharacterSaves.UnlockedDescendanciesOf(saved);
        Assert.Contains(chaosRow, unlocked);
        Assert.Contains(oshabiRow, unlocked);

        // Trialmaster's NPCTalk row 2634 ("Chaos Bloodline") parses SendOpenDescendancySelectScreen('Trialmaster').
        var trialmasterTalk = Game.Npcs.TalksOf(Game.Npcs.Find("Metadata/NPC/League/Ultimatum/UltimatumNPC")!)
            .Single(t => t.Row == 2634);
        Assert.Equal("Trialmaster", trialmasterTalk.OpenDescendancyScreen);
        Assert.True(Game.EndsWithScript(trialmasterTalk));
    }
}
