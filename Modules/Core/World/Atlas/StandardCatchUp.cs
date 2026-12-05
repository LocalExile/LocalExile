using GameServer.Core.Accounts;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Atlas catch-up on the permanent leagues (poewiki, Atlas of Worlds 3.28.0): once the account has acquired any
/// Voidstone, completing a node completes every node of the same tier and lower. Completion only, no bonus objectives.
/// </summary>
public static class StandardCatchUp
{
    // The server keeps no "ever acquired" record: a Voidstone is an item that is socketed or carried. A socketed stone
    // is latched on the account's Standard stash (whichever league it was socketed in, as the rule is account-wide), so
    // unsocketing it later does not forget it.
    public const string AcquiredKey = "atlas.voidstone_acquired";

    /// <summary>A permanent league is one on the Standard base: Standard, Hardcore, SSF and Ruthless. A temporary league
    /// has a base of its own (Allflame).</summary>
    public static bool IsPermanent(string? league) =>
        LeagueCatalog.Startup.FindLoaded(league ?? LeagueCatalog.Standard)
            is { } found && found.Base.Equals(LeagueCatalog.Standard, StringComparison.OrdinalIgnoreCase);

    static AccountStash AccountStashOf(Player player) =>
        AccountStash.For(AccountStash.Key(player.Character.Account ?? CharacterName(player), LeagueCatalog.Standard), ItemsFor(player));

    /// <summary>Remembers, for the whole account, that a Voidstone was acquired.</summary>
    public static void Latch(Player player) => AccountStashOf(player).ChangeModuleData(AcquiredKey, old => old ?? "1");

    public static bool VoidstoneAcquired(Player player)
    {
        if (AccountStashOf(player).ModuleData(AcquiredKey) is not null) return true;
        if (MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player)) == 0) return false;
        Latch(player);
        return true;
    }

    /// <summary>Completes every normal node of a tier at or below the completed node's, on each completion. True when any was new.</summary>
    public static bool Apply(Player player, ISavedData data, AtlasProgress.Node node)
    {
        if (!IsPermanent(player.Character.League)) return false;
        var atlas = global::Game.MapDevices?.Atlas;
        if (atlas?.Find(node.Id) is not { Tier: > 0 } layout || !VoidstoneAcquired(player)) return false;
        var nodes = AtlasProgress.Maps.Where(n => n.IsNormalMap && !n.RequiresSpecificItem
            && atlas.Find(n.Id) is { Tier: > 0 } l && l.Tier <= layout.Tier).ToList();
        return nodes.Count > 0 && AtlasProgress.Complete(data, nodes);
    }
}
