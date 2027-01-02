using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// A generic map below the selected Atlas node's tier does not open it (poewiki, Map Device: a map item of an equal or
/// higher tier than the map's tier is needed). A Voidstone socketed to the node's quadrant raises that minimum to 16
/// (poewiki, Voidstone). Unique maps, special keys, fragment-only openings and anything that is not a generic MapKey
/// (invitations, old area-named maps) are left to the device's own checks.
/// </summary>
public static class MapTierGate
{
    const int ElevatedTier = 16;

    public static void Check(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.UsesAtlas: true } opening) return;
        var atlas = global::Game.MapDevices?.Atlas;
        if (atlas?.ByHash16(opening.Area.Hash16) is not { RequiresSpecificItem: false, Tier: > 0 } layout
            || layout.Id != opening.Area.Id) return;
        var maps = request.Slots.Where(s => s.IsMap).ToList();
        // A Memory Line's map opens the line's area, not the selected node.
        if (maps.Count != 1 || maps[0].Rarity == ItemRarity.Unique || MemoryTears.IsMemoryMap(maps[0].SourceItem)
            || atlas.TierOf(maps[0].TypeHash) is not int mapTier || atlas.IsSpecialKey(maps[0].TypeHash)) return;

        int required = TierOf(request.Player, layout);
        if (mapTier >= required) return;
        request.Opening = null;
        // ClientStrings MapDeviceWarningMapTierMismatch; the refusal path only carries chat text.
        request.Reason = $"Map Item tier is too low for this Map. Requires at least tier {required}";
    }

    /// <summary>The node's tier for this player: its own tier, or 16 when a Voidstone elevates its quadrant.</summary>
    public static HashSet<int> VoidstoneSlots(Player player)
    {
        int mask = MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), ItemsFor(player));
        var slots = new HashSet<int>();
        for (int slot = 0; slot < 4; slot++)
            if ((mask & (1 << slot)) != 0) slots.Add(slot);
        return slots;
    }

    public static int TierOf(IReadOnlySet<int> voidstoneSlots, AtlasCatalog.Layout layout) =>
        layout.Region >= 0 && AtlasProgress.IsRegionElevated(layout.Region, voidstoneSlots)
            ? Math.Max(layout.Tier, ElevatedTier) : layout.Tier;

    public static int TierOf(Player player, AtlasCatalog.Layout layout) =>
        layout.Region < 0 ? layout.Tier : TierOf(VoidstoneSlots(player), layout);
}
