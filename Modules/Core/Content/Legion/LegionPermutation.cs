using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Legion;

static partial class LegionDomain
{
    // Each character owns four two-column slices of the cocoon inventory. Placing an item
    // stages it. Only the matching Insert action commits it across Domain runs.
    const string InsertedKey = "Legion.Inserted";
    const byte MaxVariant = 3;
    const int CrystalSize = 6; // LegionCocoonCrystal positioned_object_size

    sealed class CrystalSession
    {
        public uint OpenId;
        public int Power;
    }

    static readonly ConditionalWeakTable<Player, CrystalSession> CrystalSessions = new();

    static bool Inserted(Item item) => item.ContentData?.GetValueOrDefault(InsertedKey) == "1";

    static InventoryItem? CrystalItem(Player player, int slot) =>
        ItemsOf(player).Items(CocoonRow).FirstOrDefault(i => i.X == slot * 2 && i.Y == 0);

    static void RegisterPermutation(IModuleContext module, string id)
    {
        module.Lifetime.Own(new Cleanup(() =>
        {
            foreach (var (p, _) in CrystalSessions)
            {
                CloseCrystal(p);
                ApplyPower(p, null);
            }
            CrystalSessions.Clear();
        }));
        GameEvents.PlayerDied.Add(id, (p, _) =>
        {
            CloseCrystal(p);
            return Task.CompletedTask;
        });
        GameEvents.RowHoldsItems.Add(id, (_, row) => row == CocoonRow);
        GameEvents.PlayerLeaving.Add(id, (p, _) =>
        {
            if (!IsDomainArea(p.Layout.Id)) return Task.CompletedTask;
            // Keep only the UI marker through the handoff. Inventory and power settle here as usual.
            if (p.PendingTransfer is null || p.Closed) CloseCrystal(p);
            ApplyPower(p, null);
            CrystalSessions.Remove(p);
            ReturnStaged(p);
            return Task.CompletedTask;
        });
        GameEvents.TransferResolved.Add(id, async (p, _, result) =>
        {
            if (p.ModuleWindow != CocoonWindow || !IsDomainArea(p.Layout.Id)) return;
            CloseCrystal(p);
            if (!result.Ok || p.Closed) return;
            // 3.29.3d detaches the inventory but leaves the crystal shell on screen (0x140599870).
            // 0x6b has no close mode. The exclusive panel reset (0x140dcb510 -> 0x140dd3ac0)
            // dismisses it immediately before travel, without opening a server-side unveil session.
            try
            {
                await PlayerOf(p).Send(InstanceWaypoints.OpenUi(InstanceUnveiling.WindowUi),
                    "0x007b dismiss Legion crystal on area transfer");
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        });
        GameEvents.InventoryPlacementRefusal.Add(id, place =>
        {
            if (place.Row != CocoonRow) return null;
            if (place.X % 2 != 0 || place.Y != 0 || place.Replaced != null
                || place.Item.ContentData?.ContainsKey(InsertedKey) == true
                || !OpenCrystal(place.Player, place.X / 2, out _)) return "Invalid Crystal of Permutation slot";
            return Source(place.Player, place.Item) is null ? "Requires a supported Enshrouded armour item" : null;
        });
        GameEvents.InventoryPick.Add(id, (p, pick) =>
        {
            if (pick.InventoryId != PlayerInventories.InventoryId(CocoonRow)) return Task.FromResult(false);
            var item = ItemsOf(p).Items(CocoonRow).FirstOrDefault(i => i.Id == pick.ItemId);
            return Task.FromResult(item is null || Inserted(item.Item) || !OpenCrystal(p, item.X / 2, out _, taking: true));
        });
        if (LegionData.Current.RulesetRow is { } row)
            GameEvents.RulesetAction(row).Add(id, InsertCrystal);
    }

    static void CloseCrystal(Player p)
    {
        if (p.ModuleWindow != CocoonWindow) return;
        if (CrystalSessions.TryGetValue(p, out var session)) session.OpenId = 0;
        p.ModuleWindow = null;
        p.ModuleWindowAnchor = null;
    }

    // A direct transfer can skip the native close. Only inserted items belong in the next run.
    // If the bag is full the original slot stays available for pickup, including after the timer expires.
    static void ReturnStaged(Player player)
    {
        var items = ItemsOf(player);
        if (items.Items(CocoonRow).All(i => Inserted(i.Item))) return;
        Saves.Atomically(() =>
        {
            foreach (var staged in items.Items(CocoonRow))
            {
                if (Inserted(staged.Item) || items.IsOffered(staged.Id) || global::Game.ShapeOf(staged.Item) is not { } shape
                    || items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, global::Game.ShapeOf) is not { } at)
                    continue;
                if (items.Remove(CocoonRow, staged.Id) is { } removed)
                    items.Add(PlayerInventories.MainInventory, at.X, at.Y, removed.Item);
            }
        });
    }

    // The client keeps the panel on a direct transfer. Avoid opening it without a usable item.
    static bool CanStage(Player p)
    {
        var items = ItemsOf(p);
        return items.Items(PlayerInventories.MainInventory)
            .Concat(items.Items(PlayerInventories.ExpandedInventory))
            .Concat(items.Items(PlayerInventories.Cursor)).Any(i => Source(p, i.Item) != null);
    }

    static bool OpenCrystal(Player p, int slot, out uint id, bool taking = false)
    {
        id = 0;
        if (p.ModuleWindow != CocoonWindow || p.LeavingArea || p.Closed || p.PlayerLife == 0
            || StateOf(p) is not { } state || (!taking && state.Phase == DomainPhase.Finished)
            || (uint)slot >= state.Permutations.Length) return false;
        var sites = PermutationSites(p);
        if (slot >= sites.Length) return false;
        var (x, y, _) = sites[slot];
        id = state.Permutations[slot];
        return CrystalSessions.TryGetValue(p, out var session) && session.OpenId == id
            && p.ModuleWindowAnchor == (CocoonWindow, x, y) && p.Area.Objects.Has(id)
            && PlayerWalk.InWalkUpRange(p.Walk.Position(global::Game.AreaTime(p)), (x, y), CrystalSize);
    }

    static byte[]? Component(Item item)
    {
        if (item.ContentData?.GetValueOrDefault(Item.CocoonedItemContentKey) is not { } hex
            || hex.Length != 2 * Item.CocoonedItemEmptySize || !hex.All(Uri.IsHexDigit)) return null;
        var data = Convert.FromHexString(hex);
        const uint threshold = EnshroudedItems.VariantsNeeded * 100;
        return data[1] <= MaxVariant && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2)) == EnshroudedItems.VariantsNeeded
            && (data[1] == MaxVariant ? Tested(data) == threshold : Tested(data) < threshold) ? data : null;
    }

    static uint Tested(byte[] data) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(6));

    static UniqueCatalog.Definition? Source(Player p, Item item)
    {
        var catalog = ItemsFor(p);
        if (item.StackSize != 1 || item.Corrupted || item.Mirrored || item.Vestigial || item.Foulborn
            || item.Sockets.Count != 0 || item.Stolen || item.MercenaryLocked
            || item.ContentData?.GetValueOrDefault(EnshroudedItems.OriginalKey) is not { } name
            || LegionEnshroud.ClassOf(catalog.ByHash(item.TypeHash)?.Id) is not { } type
            || UniquesFor(p).Find(name) is not { } original || original.Name != name || Component(item) is not { } data
            || UniquesFor(p).NameWord(original) != BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(10))
            || catalog.ById(original.BaseTypeId)?.Class != type) return null;
        return EnshroudedItems.Implicits(catalog, name).Any() ? original : null;
    }

    static Task CrystalMessage(Player p, BlobWriter w, string log) =>
        LegionData.Current.RulesetRow is { } row
            ? PlayerOf(p).Send(InstanceRulesets.Data(row, w.ToArray()), "0x02c9 Legion crystal " + log)
            : Task.CompletedTask;

    static Task Attach(Player p, byte slot, uint id) =>
        CrystalMessage(p, new BlobWriter().U8(9).U8(slot).U32(id), $"attach {slot} 0x{id:x}");

    static async Task RestoreCrystals(Player p, DomainState state)
    {
        foreach (var i in ItemsOf(p).Items(CocoonRow))
            if (Inserted(i.Item) && i.X / 2 < state.Permutations.Length)
                await Attach(p, (byte)(i.X / 2), state.Permutations[i.X / 2]);
    }

    // LegionRules action 8 (0x1417405c0): slot, object id. The native button closes the panel.
    static async Task<bool> InsertCrystal(Player p, ReadOnlyMemory<byte> payload)
    {
        if (payload.Length != 6 || payload.Span[0] != 8) return false;
        byte slot = payload.Span[1];
        if (!OpenCrystal(p, slot, out var id) || BinaryPrimitives.ReadUInt32LittleEndian(payload.Span[2..]) != id
            || CrystalItem(p, slot) is not { } stored || Inserted(stored.Item) || Source(p, stored.Item) is null) return true;
        // Settle earlier kills before this item starts earning power.
        await ChargeCrystals(p);
        if (!OpenCrystal(p, slot, out var current) || current != id || !ReferenceEquals(CrystalItem(p, slot), stored)) return true;
        if (ItemsOf(p).Change(CocoonRow, stored.Id, item => item with
            { ContentData = new Dictionary<string, string>(item.ContentData!) { [InsertedKey] = "1" } }) is null) return true;
        CloseCrystal(p);
        await Attach(p, slot, id);
        return true;
    }

    // Resolve recipients on the kill, outside the Domain lock. A later joiner or a visitor
    // who is no longer in the killer's party must not inherit an area's pending power.
    static void CreditCrystalPower(Player killer, int power)
    {
        if (power <= 0) return;
        void Credit(Player p)
        {
            if (p.PlayerLife > 0 && !p.Closed && !p.LeavingArea)
                Interlocked.Add(ref CrystalSessions.GetOrCreateValue(p).Power, power);
        }
        Credit(killer);
        var present = killer.Instance.PlayersSnapshot;
        if (present.Length < 2 || killer.Character.Ssf) return;
        var party = GameEvents.ResolvePartyMembers(killer);
        foreach (var member in present)
            if (member != killer && member.Instance == killer.Instance && InstancePresence.IsInGame(member)
                && !member.Character.Ssf && party.Contains(member)) Credit(member);
    }

    static async Task ChargeCrystals(Player p)
    {
        if (!CrystalSessions.TryGetValue(p, out var session) || Volatile.Read(ref session.Power) == 0) return;
        List<(uint Id, uint Tested, byte Rarity)> updates = [];
        ApplyPower(p, updates);
        foreach (var (id, tested, rarity) in updates)
            await CrystalMessage(p, new BlobWriter().U8(11).U32(id).U32(tested).U8(rarity),
                $"charge {id} {tested} rarity {rarity}");
    }

    // Update every slot before the first send can suspend or fail. Leave and unload need no packets.
    static void ApplyPower(Player p, List<(uint Id, uint Tested, byte Rarity)>? updates)
    {
        if (!CrystalSessions.TryGetValue(p, out var session)) return;
        int power = Interlocked.Exchange(ref session.Power, 0);
        if (power <= 0) return;
        // ESTIMATED: one variant per monster power, scaled by the area's cocoon modifier.
        long gain = power * Math.Max(0L, 100L + LegionMonolith.AreaStats(p)
            .GetValueOrDefault(Stat.UberDomainMonsterPowerAddedToCocoonedItemsPlusPct));
        if (gain == 0) return;
        const uint threshold = EnshroudedItems.VariantsNeeded * 100;
        var items = ItemsOf(p);
        foreach (var stored in items.Items(CocoonRow))
        {
            if (!Inserted(stored.Item) || Component(stored.Item) is not { } data || data[1] >= MaxVariant) continue;
            long total = gain + Tested(data);
            data[1] = (byte)Math.Min(MaxVariant, data[1] + total / threshold);
            uint tested = data[1] == MaxVariant ? threshold : (uint)(total % threshold);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6), tested);
            if (items.ChangeUnsaved(CocoonRow, stored.Id, item => item with
                { ContentData = new Dictionary<string, string>(item.ContentData!) {
                    [Item.CocoonedItemContentKey] = Convert.ToHexString(data) } }) is null) continue;
            updates?.Add((stored.Id, tested, data[1]));
        }
    }

    static async Task Redeem(Player p, InventoryItem stored, uint id, int x, int y, int level)
    {
        if (!Inserted(stored.Item) || Component(stored.Item) is not { } data) return;
        if (data[1] == 0)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine($"Variants Tested: {Tested(data) / 100}/{EnshroudedItems.VariantsNeeded}"),
                "0x0017 crystal not charged");
            return;
        }
        if (Source(p, stored.Item) is not { } original || Reward(p, original, data[1], level) is not { } reward) return;
        var items = ItemsOf(p);
        var ground = new WorldItemObject(x, y, reward);
        // Run drop hooks outside the save lock. Add sees a prepared object and skips the hooks.
        ground.Prepare(item => GameEvents.PrepareGroundItem(p, item));
        var drops = p.Instance.Ground;
        uint drop = Saves.Atomically(() =>
        {
            if (!ReferenceEquals(CrystalItem(p, stored.X / 2), stored)
                || items.Remove(CocoonRow, stored.Id) is null) return 0u;
            uint created = drops.Add(ground, p, shared: false);
            Saves.Db.OnRollback(() => drops.Take(created, ground));
            return created;
        });
        if (drop == 0) return;
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(CocoonRow),
            items.NextRevision(CocoonRow), [stored.Id], []), $"0x00bf redeem crystal item {stored.Id}");
        await CrystalMessage(p, new BlobWriter().U8(10).U32(id), $"shatter 0x{id:x}");
        await global::Game.Private(p, () => global::Game.SendGroundItem(p, drop, ground,
            $"Vestigial {UniquesFor(p).NameOf(reward)} from {original.Name}", justDropped: true));
    }

    static Item? Reward(Player p, UniqueCatalog.Definition source, byte rarity, int level)
    {
        var catalog = ItemsFor(p);
        var uniques = UniquesFor(p);
        var drops = global::Game.DropsFor(p);
        var rng = global::Game.AreaRng(p);
        var mods = EnshroudedItems.Implicits(catalog, source.Name).ToArray();
        if (mods.Length == 0 || rarity is 0 or > MaxVariant || level is < 1 or > 100
            || catalog.ById(source.BaseTypeId)?.Class is not { } type) return null;
        var pool = uniques.All.Where(u => u.Name != source.Name && !u.Mirrored
            && !u.RollCorruptedImplicit && !u.Name.StartsWith("Replica ", StringComparison.Ordinal)
            && !u.Name.StartsWith("Foulborn ", StringComparison.Ordinal) && catalog.ById(u.BaseTypeId) is { } candidate
            && candidate.Class == type && ItemDrops.Droppable(candidate) && drops.IsDropEligibleUnique(u, level))
            .Select(u => (Unique: u, Weight: drops.UniqueWeight(u.Name))).Where(u => u.Weight > 0).ToArray();
        if (pool.Length == 0) return null;
        // ESTIMATED: roll once per rarity, keeping the rarest weighted result.
        double sum = pool.Sum(u => u.Weight);
        var best = pool[^1];
        for (int n = 0; n < rarity; n++)
        {
            double roll = rng.NextDouble() * sum;
            foreach (var candidate in pool)
                if ((roll -= candidate.Weight) <= 0)
                {
                    if (n == 0 || candidate.Weight < best.Weight) best = candidate;
                    break;
                }
        }
        if (uniques.Create(best.Unique with { ItemLevel = (byte)level }, rng) is not { } result
            || catalog.ByHash(result.TypeHash) is not { } actual || actual.Class != type) return null;
        var vestigial = result with { Vestigial = true, Identified = true,
            Mods = [.. result.Mods, mods[rng.Next(mods.Length)].Roll(ModSection.Implicit, rng)] };
        // The donor implicit can itself grant Abyssal sockets.
        return UniqueCatalog.WithUniqueSockets(vestigial, actual, catalog, rng, naturalDropSockets: true);
    }
}
