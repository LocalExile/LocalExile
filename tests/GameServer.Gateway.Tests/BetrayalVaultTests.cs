using GameServer.Modules.Betrayal;
using GameServer.Modules.M_questobjects;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

public class BetrayalVaultTests
{
    const string JunTown = "Metadata/NPC/League/Betrayal/BetrayalNinjaCop";
    const string JunVault = JunTown + "VaultExterior";
    static readonly (string Town, (int X, int Y) At)[] TownJun = [("2_9_town", (197, 480)), ("2_11_endgame_town", (832, 750))];

    [Fact]
    public async Task Jun_stands_in_The_Oasis_Highgate_and_Karui_Shores_and_can_be_invited()
    {
        const string campaign = "campaign-vault-test", betrayal = "betrayal-vault-test";
        using var registration = Quests.Register(campaign, QuestObjectsModule.Acts());
        using var module = new GameEventsTests.TestModuleContext(betrayal);
        using var runtime = new PartyFollowerTests.Runtime();
        using var wire = new PartyFollowerTests.Wire();
        try
        {
            new BetrayalModule().Load(module);
            var league = new League("vault-test", "Standard", false, false);
            foreach (bool enabled in new[] { false, true })
            {
                var modules = new HashSet<string> { campaign };
                if (enabled) modules.Add(betrayal);
                Assert.Equal(enabled, Quests.For(modules).ManagesNpc(Act9Areas.Oasis, JunVault));
                foreach (var (town, at) in TownJun)
                {
                    var player = runtime.PlayerOf(new InstanceState(), wire);
                    player.LeagueModule = new(league, modules);
                    ushort hash = AreaTransitionCatalog.HashOf(town)!.Value;
                    player.Use(player.Layout with { Id = town, Hash = hash });
                    Assert.DoesNotContain(TownNpcs.Of(hash)!.Placements(1), p => p.Id == JunTown);
                    await GameEvents.RunPlayerEntered(player);
                    if (enabled)
                    {
                        var jun = Assert.Single(player.Npcs.Values, n => n.Npc.Id == JunTown);
                        Assert.Equal(at, (jun.X, jun.Y));
                    }
                    else Assert.DoesNotContain(player.Npcs.Values, n => n.Npc.Id == JunTown);
                }
            }
        }
        finally { GameEventOwners.Release(betrayal, GameEventOwners.ModuleRank); }
        Assert.True(Game.Npcs.Find(JunVault)!.Supported);
        Assert.True(Game.Npcs.Find(JunTown)!.Supported);
        var invite = Assert.Single(Game.Npcs.TalksOf(Game.Npcs.Find(JunTown)!), t => t.Row == 1891);
        Assert.Equal("Invite to Hideout", invite.Option);
        // The client shows the invite only with this league flag, which a completed mission sets.
        Assert.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag, invite.LeagueFlagsRequired);
        Assert.Equal("Metadata/NPC/League/Betrayal/BetrayalNinjaCopHideout", NpcCatalog.HideoutInviteTarget(JunTown)?.HideoutNpcId);

        // Jun's talk uses league flags, so the invite and the vault lore follow them.
        var junTown = Game.Npcs.Find(JunTown)!;
        var vault = Game.Npcs.Find(JunVault)!;
        Assert.True(BetrayalModule.UsesLeagueFlags(junTown));
        Assert.True(BetrayalModule.UsesLeagueFlags(vault));
        Assert.False(BetrayalModule.UsesLeagueFlags(Game.Npcs.Find("Metadata/NPC/Act1/Tarkleigh")!));

        var none = new HashSet<string>();
        Assert.False(invite.Available(none, new HashSet<int>()));
        Assert.True(invite.Available(none, new HashSet<int> { BetrayalEncounter.JunTutorialCompleteLeagueFlag }));

        // Jun's Secret sets LQF 595, which shows the vault's other lore rows.
        var secret = Assert.Single(Game.Npcs.TalksOf(vault), t => t.Row == 1946);
        Assert.Contains(595, secret.LeagueFlagsSet);
        foreach (var row in Game.Npcs.TalksOf(vault).Where(t => t.Row is 1947 or 1948 or 1950))
            Assert.True(!row.Available(none, new HashSet<int>()) && row.Available(none, new HashSet<int> { 595 }));
    }

    [GameFilesFact]
    public void The_rooms_place_Jun_where_the_server_does()
    {
        // The vault sub-area's room places her (story_vault.arm).
        var oasis = AreaLayouts.For(AreaTransitionCatalog.HashOf(Act9Areas.Oasis)!.Value, 1);
        Assert.Contains(oasis.Level!.Records, r => r.SubAreaTag == "BetrayalStoryVault");
        Assert.Contains(oasis.Level.RoomObjects, o => o.Type == JunVault);

        // The town placements are the town rooms' own lines, as the generated levels place them.
        foreach (var (town, at) in TownJun)
            Assert.Contains(AreaLayouts.For(AreaTransitionCatalog.HashOf(town)!.Value, 1).Level!.RoomObjects,
                o => o.Type == JunTown && (o.X, o.Y) == at);
    }
}
