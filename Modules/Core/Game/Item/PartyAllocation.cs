using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Party loot allocation (research notes R11/RE1): in Short or Permanent mode a drop worth allocating is held for one random
// living party member near it; nobody else can pick it up until the time is up or the owner leaves the area. The client dims
// the label of an item held for someone else and never blocks the click, so the pickup paths refuse silently
// (InstanceGround.AllocatedToOther) and the client's held button retries.
public static partial class Game
{
    public const byte AllocationFreeForAll = 0, AllocationShort = 1, AllocationPermanent = 2;

    // loot_constants (sql/updates/pending_world/9_q_...): the fallbacks are the values the table ships with.
    static readonly LootConstant AllocationRangeCells = new("party.allocation.range_cells", PartyLootProximityCells);
    static readonly LootConstant AllocationShortBaseMs = new("party.allocation.short.base_ms", 2600);
    static readonly LootConstant AllocationShortRunFactor = new("party.allocation.short.run_factor", 1.1);
    static readonly LootConstant AllocationPermanentMaxMs = new("party.allocation.permanent.max_ms", 300000);

    // ItemClasses.AlwaysAllocate (client.db), by class Id: built on first use, empty when the table is not there.
    static HashSet<string>? allocatedClasses;

    static HashSet<string> AllocatedClasses()
    {
        if (allocatedClasses is { } known) return known;
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (ClientTables.Has("ItemClasses"))
            foreach (var row in ClientTables.Table("ItemClasses"))
                if (row.Bool("AlwaysAllocate") && row.Text("Id") is { Length: > 0 } id) set.Add(id);
        return allocatedClasses = set;
    }

    /// <summary>Whether a drop is worth allocating: a class the client always allocates, a unique, or an item with six sockets
    /// or a link group of four or more.</summary>
    public static bool IsAllocatedKind(WorldItemObject ground)
    {
        var item = ground.Item;
        if (item.Rarity == ItemRarity.Unique) return true;
        if (item.Sockets.Count >= 6) return true;
        if (item.Links is { } links)
            for (int i = 0; i < links.Count; i++)
                if (links[i] >= 4) return true;
        return Items.ByHash(item.TypeHash)?.Class is { } cls && AllocatedClasses().Contains(cls);
    }

    /// <summary>Non-unique map drops are held for the opener while they are in the map. Other drops use the party setting.
    /// Ruthless uses free-for-all.</summary>
    internal static GroundAllocation? AllocateDrop(Player player, WorldItemObject ground)
    {
        if (player.Instance is not { } instance || LeagueFor(player).HardMode) return null;

        var item = ground.Item;
        if (item.Rarity != ItemRarity.Unique && Items.ByHash(item.TypeHash) is { } type && CurrencyEffects.IsMap(item, type)
            && MapOwnerOf(player) is { Length: > 0 } owner)
        {
            var opener = !player.Closed && !player.LeavingArea && player.Connection.PlayerSent
                && string.Equals(player.Character.Name, owner, StringComparison.OrdinalIgnoreCase)
                ? player
                : instance.InGamePlayers().FirstOrDefault(peer =>
                    ReferenceEquals(peer.Instance, instance)
                    && string.Equals(peer.Character.Name, owner, StringComparison.OrdinalIgnoreCase));
            if (opener is not null) return new GroundAllocation(opener, long.MaxValue);
        }

        uint party = player.PartyId;
        if (party == 0 || !IsAllocatedKind(ground)) return null;
        byte mode = instance.CapturePartyAllocationMode(player.PartyAllocationMode);
        if (mode == AllocationFreeForAll) return null;
        double now = AreaTime(player);
        double range2 = AllocationRangeCells.Value * AllocationRangeCells.Value;
        int count = 0;
        Player? chosen = null;
        var rng = AreaRng(player);
        // One pass, reservoir-sampled: the dropper and every living party member in range have the same chance.
        Consider(player);
        foreach (var peer in instance.InGamePlayers()) if (peer.Id != player.Id) Consider(peer);
        if (chosen is null) return null;
        long duration;
        if (mode == AllocationShort)
        {
            var at = chosen.Walk.Position(now);
            double dx = at.X - ground.GridX, dy = at.Y - ground.GridY;
            double speed = chosen.Walk.Speed;
            double runMs = speed > 0 ? Math.Sqrt(dx * dx + dy * dy) / speed * 1000 : 0;
            duration = (long)(AllocationShortBaseMs.Value + AllocationShortRunFactor.Value * runMs);
        }
        else duration = (long)AllocationPermanentMaxMs.Value;
        return GroundAllocation.For(chosen, duration, party);

        void Consider(Player member)
        {
            if (member.PartyId != party || member.Closed || member.LeavingArea || member.PlayerLife == 0) return;
            var pos = member.Walk.Position(now);
            double dx = pos.X - ground.GridX, dy = pos.Y - ground.GridY;
            if (dx * dx + dy * dy > range2) return;
            if (rng.Next(++count) == 0) chosen = member;
        }
    }

    /// <summary>The owner and milliseconds left to write into a WorldItem create for the item <paramref name="id"/> (0, 0: free).</summary>
    public static (uint Owner, uint RemainingMs) AllocationWire(Player player, uint id) =>
        AllocationWire(player.Instance.Ground, id);

    static (uint Owner, uint RemainingMs) AllocationWire(InstanceGround ground, uint id)
    {
        if (ground.AllocationOf(id) is not { } held) return (0, 0);
        // Departure releases the hold on the area frame. Until then a create must show the same hold as pickup.
        long left = held.Remaining(Environment.TickCount64);
        return left <= 0 ? (0, 0) : (held.Owner.Id, (uint)Math.Min(left, 0x7fffffff));
    }

    /// <summary>The 0x02bb blob of a ground item with its allocation as it stands now (what late joiners and remainders get).</summary>
    public static byte[] GroundBlob(Player player, uint id, WorldItemObject item, bool justDropped) =>
        GroundBlob(player.Instance.Ground, id, item, justDropped);

    public static byte[] GroundBlob(InstanceGround ground, uint id, WorldItemObject item, bool justDropped)
    {
        var (owner, remaining) = AllocationWire(ground, id);
        return item.Blob(justDropped, GroundItemTasks(item), owner, remaining);
    }

    /// <summary>GameEvents.AllocatedGroundItemReplay: the item's create rebuilt with the time left, in the recorded header.</summary>
    internal static byte[]? ReplayAllocatedCreate(Player joiner, uint id, byte[] recorded)
    {
        if (joiner.Instance.Ground.Get(id) is not { } item || recorded.Length < 12) return null;
        var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
            GroundBlob(joiner, id, item, justDropped: false));
        recorded.AsSpan(6, 6).CopyTo(create.AsSpan(6));
        return create;
    }

    // S→C 0x02bc on the WorldItem component (index 3): u32 owner 0 frees the item at once, then u8 "has an item" 0.
    static readonly byte[] FreeGroundItemData = [0, 0, 0, 0, 0];

    // The release rule (the time itself is the ground's): the owner left the area or the game, or is no longer in the party the
    // item was allocated for. Retail behaviour for a kicked or departed owner is not known from the client; the conservative
    // choice is to free the item. A switch of the party to free-for-all leaves existing holds to run out (also unknown).
    static readonly Func<InstanceGround, GroundAllocation, bool> OwnerLostHoldRule = OwnerLostHold;

    static bool OwnerLostHold(InstanceGround ground, GroundAllocation held)
    {
        var owner = held.Owner;
        return owner.Closed || owner.LeavingArea || !ReferenceEquals(owner.Instance?.Ground, ground)
            || (held.Group != 0 && owner.PartyId != held.Group);
    }

    /// <summary>GameEvents.AreaTick: frees the area's allocated items whose time is up or whose owner lost the hold, for every client.</summary>
    internal static async Task ReleaseEndedAllocations(Player player)
    {
        if (player.Instance is not { } instance) return;
        if (instance.Ground.ReleaseEnded(Environment.TickCount64, OwnerLostHoldRule) is not { } ended) return;
        foreach (uint id in ended)
        {
            if (player.Instance.Ground.Get(id) is null) continue;
            var update = InstanceEntities.ComponentUpdate(id, 3, FreeGroundItemData);
            await SendToAreaMembers(player.Instance.PlayersExcept(0), member =>
                SendWorldRecord(member, id, update, $"0x02bc world item 0x{id:x} no longer allocated"));
        }
    }
}
