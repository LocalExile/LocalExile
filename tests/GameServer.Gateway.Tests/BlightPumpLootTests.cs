using GameServer.Core.Protocol.Instance;
using GameServer.Modules.Blight;

namespace GameServer.Gateway.Tests;

// A Blighted monster killed during the defence contributes every drop to the pump's lootsplosion. Nothing is left on
// the corpse, and drops from a defence that is no longer running stay where they fell.
public sealed class BlightPumpLootTests
{
    [Fact]
    public void Defence_drops_all_bank_while_running_and_stay_on_the_ground_otherwise()
    {
        var drops = new List<ItemDrops.Drop>
        {
            new(new Item(1, [], 0) with { StackSize = 2 }, null!),
            new(new Item(1, [], 0) with { StackSize = 5 }, null!),
        };
        var defence = new Defence(1, (0, 0), 0, 68) { Phase = Phase.Running };

        BlightEncounter.BankPumpLoot(defence, drops);

        Assert.Empty(drops);
        Assert.Equal([2, 5], defence.BankedPumpLoot.Select(item => (int)item.StackSize));

        defence.Phase = Phase.Building;
        var afterFail = new List<ItemDrops.Drop> { new(new Item(1, [], 0), null!) };
        BlightEncounter.BankPumpLoot(defence, afterFail);

        Assert.Single(afterFail);
        Assert.Equal(2, defence.BankedPumpLoot.Count);
    }
}
