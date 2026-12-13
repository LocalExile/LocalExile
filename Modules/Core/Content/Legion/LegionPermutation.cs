using System.Buffers.Binary;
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

    static bool Inserted(Item item) => item.ContentData?.ContainsKey(InsertedKey) == true;

    static InventoryItem? CrystalItem(Player player, int slot) =>
        ItemsOf(player).Items(CocoonRow).FirstOrDefault(i => i.X == slot * 2 && i.Y == 0);

    static void RegisterPermutation(string id)
    {
        GameEvents.RowHoldsItems.Add(id, (_, row) => row == CocoonRow);
        GameEvents.PlayerLeaving.Add(id, (p, _) =>
        {
            if (!IsDomainArea(p.Layout.Id)) return Task.CompletedTask;
            if (p.ModuleWindow == CocoonWindow) CloseCrystal(p);
            ReturnStaged(p);
            return Task.CompletedTask;
        });
        GameEvents.InventoryPlacementRefusal.Add(id, place =>
        {
            if (place.Row != CocoonRow) return null;
            if (place.X % 2 != 0 || place.Y != 0 || place.Replaced != null || Inserted(place.Item)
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
        return p.ModuleWindowAnchor == (CocoonWindow, x, y) && p.Area.Objects.Has(id)
            && PlayerWalk.InWalkUpRange(p.Walk.Position(global::Game.AreaTime(p)), (x, y), 6);
    }

    static byte[]? Component(Item item)
    {
        if (item.ContentData?.GetValueOrDefault(Item.CocoonedItemContentKey) is not { } hex
            || hex.Length != 2 * Item.CocoonedItemEmptySize || !hex.All(Uri.IsHexDigit)) return null;
        var data = Convert.FromHexString(hex);
        return data[1] <= MaxVariant && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2)) == EnshroudedItems.VariantsNeeded
            && Tested(data) <= EnshroudedItems.VariantsNeeded * 100 ? data : null;
    }

    static uint Tested(byte[] data) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(6));

    static UniqueCatalog.Definition? Source(Player p, Item item)
    {
        var catalog = ItemsFor(p);
        if (item.ContentData?.GetValueOrDefault(EnshroudedItems.OriginalKey) is not { } name
            || UniquesFor(p).Find(name) is not { } original || original.Name != name || Component(item) is null
            || LegionEnshroud.ClassOf(catalog.ByHash(item.TypeHash)?.Id) is not { } type
            || catalog.ById(original.BaseTypeId)?.Class != type) return null;
        return Implicits(p, original).Any() ? original : null;
    }

    static IEnumerable<ModCatalog.Mod> Implicits(Player p, UniqueCatalog.Definition source)
    {
        if (!GameDataCatalog.VestigialMods.TryGetValue(UniqueCatalog.NameKey(source.Name), out var modIds)) yield break;
        var catalog = ItemsFor(p).Mods;
        foreach (string modId in modIds)
            if (catalog.ById(modId) is { } mod) yield return mod;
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
        if (ItemsOf(p).Change(CocoonRow, stored.Id, item => item with
            { ContentData = new Dictionary<string, string>(item.ContentData!) { [InsertedKey] = "1" } }) is null) return true;
        CloseCrystal(p);
        await Attach(p, slot, id);
        return true;
    }

    static async Task ChargeCrystals(Player player, int power)
    {
        // ESTIMATED: one variant per monster power, scaled by the area's cocoon modifier.
        long gain = (long)power * Math.Max(0, 100 + LegionMonolith.AreaStats(player)
            .GetValueOrDefault(Stat.UberDomainMonsterPowerAddedToCocoonedItemsPlusPct));
        if (gain == 0) return;
        const uint threshold = EnshroudedItems.VariantsNeeded * 100;
        foreach (var p in LegionOutput.Members(player))
        foreach (var stored in ItemsOf(p).Items(CocoonRow))
        {
            if (!Inserted(stored.Item) || Component(stored.Item) is not { } data || data[1] >= MaxVariant) continue;
            long total = gain + Tested(data);
            data[1] = (byte)Math.Min(MaxVariant, data[1] + total / threshold);
            uint tested = data[1] == MaxVariant ? threshold : (uint)(total % threshold);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6), tested);
            if (ItemsOf(p).ChangeUnsaved(CocoonRow, stored.Id, item => item with
                { ContentData = new Dictionary<string, string>(item.ContentData!) {
                    [Item.CocoonedItemContentKey] = Convert.ToHexString(data) } }) is null) continue;
            await CrystalMessage(p, new BlobWriter().U8(11).U32(stored.Id).U32(tested).U8(data[1]),
                $"charge {stored.Id} {tested} rarity {data[1]}");
        }
    }

    static async Task Redeem(Player p, InventoryItem stored, uint id, int x, int y)
    {
        if (Component(stored.Item) is not { } data) return;
        if (data[1] == 0)
        {
            await PlayerOf(p).Send(InstanceChat.ChatLine($"Variants Tested: {Tested(data) / 100}/{EnshroudedItems.VariantsNeeded}"),
                "0x0017 crystal not charged");
            return;
        }
        if (Source(p, stored.Item) is not { } original || Reward(p, original, data[1]) is not { } reward) return;
        var items = ItemsOf(p);
        if (items.Remove(CocoonRow, stored.Id) is null) return;
        var ground = new WorldItemObject(x, y, reward);
        uint drop = p.Instance.Ground.Add(ground, p, shared: false);
        await PlayerOf(p).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(CocoonRow),
            items.NextRevision(CocoonRow), [stored.Id], []), $"0x00bf redeem crystal item {stored.Id}");
        await CrystalMessage(p, new BlobWriter().U8(10).U32(id), $"shatter 0x{id:x}");
        await global::Game.Private(p, () => global::Game.SendGroundItem(p, drop, ground,
            $"Vestigial {UniquesFor(p).NameOf(reward)} from {original.Name}", justDropped: true));
    }

    static Item? Reward(Player p, UniqueCatalog.Definition source, byte rarity)
    {
        var catalog = ItemsFor(p);
        var uniques = UniquesFor(p);
        var drops = global::Game.DropsFor(p);
        var rng = global::Game.AreaRng(p);
        var mods = Implicits(p, source).ToArray();
        if (mods.Length == 0 || catalog.ById(source.BaseTypeId)?.Class is not { } type) return null;
        var pool = uniques.All.Where(u => u.Name != source.Name && !u.EncounterOnly && !u.Corrupted && !u.Mirrored
            && !u.RollCorruptedImplicit && !u.Name.StartsWith("Replica ", StringComparison.Ordinal)
            && !u.Name.StartsWith("Foulborn ", StringComparison.Ordinal) && catalog.ById(u.BaseTypeId) is { Supported: true } candidate && candidate.Class == type)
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
        if (uniques.Create(best.Unique, rng) is not { } result) return null;
        return result with { Vestigial = true, Identified = true,
            Mods = [.. result.Mods, mods[rng.Next(mods.Length)].Roll(ModSection.Implicit, rng)] };
    }
}
