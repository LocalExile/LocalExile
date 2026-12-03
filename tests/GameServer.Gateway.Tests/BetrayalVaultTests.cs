using GameServer.Modules.Betrayal;
using GameServer.Modules.M_questobjects;

namespace GameServer.Gateway.Tests;

public class BetrayalVaultTests
{
    const string JunTown = "Metadata/NPC/League/Betrayal/BetrayalNinjaCop";
    static readonly (string Town, (int X, int Y) At)[] TownJun = [("2_9_town", (197, 480)), ("2_11_endgame_town", (832, 750))];

    [Fact]
    public void Jun_stands_in_The_Oasis_Highgate_and_Karui_Shores_and_can_be_invited()
    {
        using var registration = Quests.Register("betrayal-vault-test", QuestObjectsModule.Acts());
        var rules = Quests.For(new HashSet<string> { "betrayal-vault-test" });
        Assert.Contains(Act9Objects.JunVault, rules.PlacedNpcTypes(Act9Areas.Oasis));
        Assert.True(Game.Npcs.Find(Act9Objects.JunVault)!.Supported);

        foreach (var (town, at) in TownJun)
        {
            var placement = Assert.Single(TownNpcs.Of(AreaTransitionCatalog.HashOf(town)!.Value)!.Placements(1), p => p.Id == JunTown);
            Assert.Equal(at, (placement.X, placement.Y));
        }
        Assert.True(Game.Npcs.Find(JunTown)!.Supported);
        var invite = Assert.Single(Game.Npcs.TalksOf(Game.Npcs.Find(JunTown)!), t => t.Row == 1891);
        Assert.Equal("Invite to Hideout", invite.Option);
        // The client shows the invite only with this league flag, which a completed mission sets.
        Assert.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag, invite.LeagueFlagsRequired);
        Assert.Equal("Metadata/NPC/League/Betrayal/BetrayalNinjaCopHideout", NpcCatalog.HideoutInviteTarget(JunTown)?.HideoutNpcId);
    }

    [GameFilesFact]
    public void The_rooms_place_Jun_where_the_server_does()
    {
        // The vault sub-area's room places her (story_vault.arm).
        var oasis = AreaLayouts.For(AreaTransitionCatalog.HashOf(Act9Areas.Oasis)!.Value, 1);
        Assert.Contains(oasis.Level!.Records, r => r.SubAreaTag == "BetrayalStoryVault");
        Assert.Contains(oasis.Level.RoomObjects, o => o.Type == Act9Objects.JunVault);

        // The town placements are the town rooms' own lines, as the generated levels place them.
        foreach (var (town, at) in TownJun)
            Assert.Contains(AreaLayouts.For(AreaTransitionCatalog.HashOf(town)!.Value, 1).Level!.RoomObjects,
                o => o.Type == JunTown && (o.X, o.Y) == at);
    }
}
