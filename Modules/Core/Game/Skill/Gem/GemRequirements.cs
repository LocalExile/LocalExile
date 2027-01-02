using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public sealed record GemRequirementSnapshot(int Level, int Strength, int Dexterity, int Intelligence,
        IReadOnlyList<(byte Row, InventoryItem Item)> Equipment, IReadOnlySet<uint> Inactive)
    {
        public bool IgnoreAttributeRequirements { get; init; }

        public IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> Places => PlacesIn(Equipment);

        public static IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> PlacesIn(
            IReadOnlyList<(byte Row, InventoryItem Item)> equipment) =>
            [.. equipment.OrderBy(e => e.Row).SelectMany(e =>
            {
                var host = e.Item.Item;
                bool requiresCorrupted = host.Sockets.Count > 0 && RequiresCorruptedSocketedGems(host);
                return host.Sockets.Select((socket, index) => (Socket: socket, Index: index))
                    .Where(s => s.Socket.Colour != SocketColour.Abyss && s.Socket.Gem is { } gem
                        && (!requiresCorrupted || gem.Corrupted))
                    .Select(s => (e.Row, e.Item.Id, s.Index, s.Socket.Gem!));
            })];
    }

    // Same supported attribute calculation as pool construction, from a single current equipment read.
    // No PoolsFor/SupportedSkill recursion, pool assignment/refill or old-snapshot cache publication.
    public static GemRequirementSnapshot CurrentGemRequirements(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null)
    {
        equipment ??= ItemsOf(player).EquipmentSnapshot();
        var (sources, attributes, inactive, _) = EquipmentStatSources(player, equipment);
        var cls = SkillsFor(player).ClassFor(player.Character.ClassRow);
        int god = player.God ? 1000 : 0;
        var (str, dex, intel) = attributes.Apply(cls.Strength + god, cls.Dexterity + god, cls.Intelligence + god);
        return new(player.Pools.Level, RequirementAttribute(player, Stat.Strength, str),
            RequirementAttribute(player, Stat.Dexterity, dex),
            RequirementAttribute(player, Stat.Intelligence, intel), equipment, inactive)
        {
            IgnoreAttributeRequirements = sources.GetValueOrDefault(Stat.KeystoneSupremeProdigy) != 0
        };
    }

    /// <summary>The character's side of <see cref="GemRequirementsUnmetAt(Player, Item?, GemRequirementSnapshot?, uint?)"/>
    /// (level, attributes, waivers), for the key of a kept answer that depends on which gems are admitted.</summary>
    readonly record struct GemRequirementInputs(int Level, int RequirementLevel, int Strength, int Dexterity, int Intelligence,
        bool IgnoreAttributeRequirements, long ExemptionsRevision)
    {
        public static GemRequirementInputs Of(Player player)
        {
            var pools = player.Pools;
            return new(pools.Level, GameEvents.ResolveRequirementLevel(player, pools.Level),
                RequirementAttribute(player, Stat.Strength, pools.Strength),
                RequirementAttribute(player, Stat.Dexterity, pools.Dexterity),
                RequirementAttribute(player, Stat.Intelligence, pools.Intelligence),
                pools.IgnoreAttributeRequirements, GameEvents.RequirementExemptions.Revision);
        }
    }

    static bool SocketedGemAttributeRequirementsIgnored(ItemCatalog catalog, Item host, SocketColour colour) =>
        ItemModStats.LocalValue(host, catalog.Mods, Stat.LocalGemsSocketedHaveNoAttributeRequirements) != 0
        || colour == SocketColour.Blue && ItemModStats.LocalValue(host, catalog.Mods, Stat.LocalGemsSocketedInBlueSocketsHaveNoAttributeRequirements) != 0;

    internal static (InventoryItem Host, SocketColour Colour)? GemTargetSocket(InventoryItem? host, uint index) =>
        host is not null && index < host.Item.Sockets.Count ? (host, host.Item.Sockets[(int)index].Colour) : null;

    static (InventoryItem Host, SocketColour Colour)? GemRequirementHost(Player player, Item gem,
        GemRequirementSnapshot? snapshot, uint? targetItemId = null)
    {
        var equipment = snapshot?.Equipment ?? ItemsOf(player).EquipmentSnapshot();
        foreach (var (_, host) in equipment)
        {
            if (targetItemId is uint target && target != host.Id) continue;
            foreach (var socket in host.Item.Sockets)
                if (socket.Colour != SocketColour.Abyss && ReferenceEquals(socket.Gem, gem))
                    return (host, socket.Colour);
            // The original public overload knows only the host. Only item-wide exemptions can apply.
            if (targetItemId.HasValue) return (host, SocketColour.White);
        }
        return null;
    }
}
