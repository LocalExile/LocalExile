using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

// Raulf's Establish Recruitment Reward is a Gold item in the client tables. Claiming it must credit the account's
// gold balance and record the offer's league flag, not put a Gold stack in the inventory.
public sealed class KingsmarchGoldRewardTests
{
    [Fact]
    public void Raulf_gold_reward_credits_gold_and_is_claimed_once()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var stash = Game.PersonalStashOf(player);
        var offer = Assert.IsType<QuestRewardCatalog.Offer>(QuestRewardCatalog.Load().Find(129));
        Assert.Null(offer.TakenFlag);
        Assert.Equal(733, offer.TakenLeagueFlag);
        var choice = Assert.Single(offer.Choices);
        Assert.Equal("Metadata/Items/Currency/GoldCoin", Game.ItemsFor(player).Row(choice.ItemRow)?.Id);

        uint before = stash.Gold;
        uint amount = (uint)choice.Stack;
        uint? total = QuestRewardCatalog.ClaimGold(player.Character.Name!, offer.TakenFlag, quest: null,
            stash, amount, offer.TakenLeagueFlag);
        Assert.Equal(before + amount, total!.Value);
        Assert.Equal(before + amount, stash.Gold);
        Assert.Contains(733, stash.LeagueQuestFlags);

        // The offer is now taken: a second claim adds nothing.
        Assert.Null(QuestRewardCatalog.ClaimGold(player.Character.Name!, offer.TakenFlag, quest: null,
            stash, amount, offer.TakenLeagueFlag));
        Assert.Equal(before + amount, stash.Gold);
    }
}
