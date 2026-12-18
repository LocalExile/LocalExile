using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Jun's Unveiling window (S→C 0x7b kind 0x21, <c>UnveilingWindow</c>), opened by right-clicking a veiled item
/// or from her "Unveil Items" option. While it is open, Unveil (C→S 0x0243) on an item in the slot with a
/// still-veiled affix (Mods domain 26) offers three unveiled modifiers of its side (Mods domain 28,
/// <c>JunMasterVeiled…</c>) by their spawn weights for the item's tags and the Syndicate member's tag the veiled affix
/// names (<c>LeoVeiledPrefix</c> opens <c>leo_veiled_prefix</c>), in S→C 0x0244. The picks and their values come from the
/// veiled affix's own <c>veiled_mod_seed</c>, so an item always offers the same three. The chosen index (C→S 0x0245)
/// replaces the veiled affix in its place and teaches the matching Jun bench crafts.
/// </summary>
static class Unveiling
{
    /// <summary>The client's BetrayalUnveiling inventory row.</summary>
    public const byte Slot = 33;
    public const ushort MoveId = 0x00f2;
    const string Window = "unveiling", Choosing = "unveiling-choice";
    const int UnveiledDomain = 28, OptionCount = 3;

    /// <summary>The offer shown for one item: its id, the veiled affix (index and the whole mod, seed included) and the
    /// options in the order shown.</summary>
    sealed record Offer(uint ItemId, int ModIndex, ItemMod Veiled, IReadOnlyList<ItemMod> Options);

    // Keep only this character's displayed offer, and only for the current area. Rebuilding a module between
    // the request and the click must not lose the choice or reroll an option.
    static readonly JsonSerializerOptions Json = new();
    static string Key(Player player) => "Betrayal.unveiling." + CharacterName(player);

    public static Task Forget(Player player)
    {
        player.Instance.ContentState.TryRemove(Key(player), out _);
        return Task.CompletedTask;
    }

    public static async Task Changed(Player player, byte row)
    {
        if (row != Slot) return;
        bool hadOffer = player.Instance.ContentState.TryRemove(Key(player), out _);
        if (player.ModuleWindow != Choosing) return;
        // Until a choice is confirmed the panel stays in selection mode, even with an empty slot.
        // Repopulate it on a replacement rather than leaving a disabled Confirm button.
        if (ItemsOf(player).Items(Slot).Count != 0) await Request(player);
        else if (hadOffer) await Send(player, InstanceUnveiling.Options([]), "0x0244 unveil options cleared on slot change");
    }

    /// <summary>Jun's "Unveil Items": close her dialogue and open the window.</summary>
    public static async Task<bool> OnNpcOption(NpcOption talk)
    {
        if (!talk.Script.Contains("UnveilingWindow", StringComparison.Ordinal)) return false;
        await Forget(talk.Player);
        var world = WorldOf(talk.Player);
        await world.NpcClose("0x0084 close NPC dialogue for UnveilingWindow");
        await world.OpenWindow(Window, InstanceUnveiling.WindowUi, "0x007b open UnveilingWindow");
        return true;
    }

    static bool Active(Player player) => player.Connection.PlayerSent && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;

    public static string? Refusal(Player player, byte row, Item item)
    {
        if (row != Slot) return null;
        if (ItemModStats.IsLockedByCorruption(item, ItemsFor(player).Mods) || item.Mirrored) return "Corrupted or mirrored items cannot be unveiled";
        return VeiledIndex(ItemsFor(player), item) < 0 ? "Item has no veiled mods" : null;
    }

    // Right-click opens the panel locally and sends the same move as Ctrl + click. There is no Jun conversation.
    public static async Task<bool> Move(Player player, byte[] bytes)
    {
        if (!Active(player) || bytes.Length != InstanceItems.LeagueWindowMoveLength) return false;
        var move = InstanceItems.ReadLeagueWindowMove(bytes);
        var items = ItemsOf(player);
        if (move.Into)
        {
            byte source = move.FromExpanded ? PlayerInventories.ExpandedInventory : PlayerInventories.MainInventory;
            if (items.Items(source).FirstOrDefault(i => i.Id == move.ItemId) is not { } input) return true;
            if (GameEvents.FirstInventoryRefusal(player, Slot, input.Item) is { } reason)
            {
                await PlayerOf(player).Tell(reason);
                return true;
            }
        }
        if (ItemMoves.MoveToSlot(items, Slot, move.ItemId, move.Into, ShapeOf) is not { } moved) return true;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
            items.NextRevision(moved.From), [move.ItemId], []), $"0x00f2 unveil item {move.ItemId} leaves row {moved.From}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
            items.NextRevision(moved.To), [], [moved.Placed]), $"0x00f2 unveil item {move.ItemId} into row {moved.To}");
        await GameEvents.RunInventoryChanged(player, Slot);
        return true;
    }

    /// <summary>C→S 0x0243: Unveil pressed in the locally opened panel or Jun's window.</summary>
    public static async Task<bool> Request(Player player)
    {
        if (!Active(player)) return false;
        await Forget(player);
        if (ItemsOf(player).Items(Slot) is not [var slotted])
        {
            await Send(player, InstanceUnveiling.Options([]), "0x0244 unveil options: no item in the slot");
            return true;
        }
        if (OfferFor(ItemsFor(player), RollsFor(player), slotted.Id, slotted.Item) is not { } offer)
        {
            await Send(player, InstanceUnveiling.Options([]), $"0x0244 unveil options: nothing to unveil on item {slotted.Id}");
            await PlayerOf(player).Tell("Item has no veiled mods");
            return true;
        }
        // Veiled mods on a corrupted or mirrored item cannot be unveiled; refuse before anything is offered or spent.
        if (ItemModStats.IsLockedByCorruption(slotted.Item, ItemsFor(player).Mods) || slotted.Item.Mirrored)
        {
            await Send(player, InstanceUnveiling.Options([]), $"0x0244 unveil options: item {slotted.Id} is corrupted or mirrored");
            await PlayerOf(player).Tell("Corrupted or mirrored items cannot be unveiled");
            return true;
        }
        // Manually placing an item can skip 0x00f2 altogether. The options request unambiguously identifies
        // this panel before the choice (0x0245), which is also used by the Divine Font.
        player.ModuleWindow = Choosing;
        var here = player.Walk.Position(AreaTime(player));
        player.ModuleWindowAnchor = (Choosing, here.X, here.Y);
        player.Instance.ContentState[Key(player)] = JsonSerializer.Serialize(offer, Json);
        await Send(player, InstanceUnveiling.Options(offer.Options),
            $"0x0244 unveil options for item {offer.ItemId}: {string.Join(", ", offer.Options.Select(o => ItemsFor(player).Mods.ByHash(o.Hash)?.Id))}");
        return true;
    }

    static int VeiledIndex(ItemCatalog catalog, Item item)
    {
        for (int i = 0; i < item.Mods.Count; i++)
            if (item.Mods[i].Section == ModSection.Explicit && catalog.Mods.ByHash(item.Mods[i].Hash) is { Domain: VeiledOrbs.VeiledDomain })
                return i;
        return -1;
    }

    /// <summary>The offer for an item, rolled from its veiled affix's seed; null without a veiled affix or a fitting option.</summary>
    static Offer? OfferFor(ItemCatalog catalog, ItemRolls rolls, uint itemId, Item item)
    {
        int index = VeiledIndex(catalog, item);
        if (index < 0 || catalog.ByHash(item.TypeHash) is not { } type) return null;
        var veiled = item.Mods[index];
        var definition = catalog.Mods.ByHash(veiled.Hash)!;
        int seedAt = Enumerable.Range(0, definition.Stats.Count).FirstOrDefault(i => definition.Stats[i].Id == Stat.VeiledModSeed, -1);
        int seed = seedAt >= 0 && seedAt < veiled.Values.Count ? veiled.Values[seedAt] : 0;
        var rng = new Random(seed);
        var tags = new HashSet<string>(rolls.TagsWith(type, item.Influences));
        if (MemberTag(definition.Id) is { } member) tags.Add(member);
        var crafts = MemberCrafts(catalog, definition);
        var others = item.Mods.Where((m, i) => i != index && m.Section == ModSection.Explicit)
            .Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        // Mods.All in row order, so the same seed walks the same pool.
        var pool = catalog.Mods.All
            .Where(m => m.Domain == UnveiledDomain && m.GenerationType == definition.GenerationType
                && (!crafts.TryGetValue(m.Hash, out var classes) || classes.Contains(type.ClassRow))
                && !others.Any(o => o.Families.Intersect(m.Families).Any()))
            .Select(m => (Mod: m, Weight: m.WeightFor(tags))).Where(p => p.Weight > 0).ToList();
        var options = new List<ItemMod>();
        while (options.Count < OptionCount && pool.Count > 0)
        {
            var picked = Pick(pool, rng);
            options.Add(picked.Roll(ModSection.Explicit, rng));
            pool.RemoveAll(p => p.Mod.Families.Intersect(picked.Families).Any() || p.Mod.Hash == picked.Hash);
        }
        return options.Count == 0 ? null : new Offer(itemId, index, veiled, options);
    }

    /// <summary>C→S 0x0245: the chosen option replaces the veiled affix. False when Jun's window is not open or nothing was
    /// offered (the Divine Font shares the id).</summary>
    public static async Task<bool> Choose(Player player, byte index)
    {
        if (!Active(player) || player.ModuleWindow != Choosing
            || !player.Instance.ContentState.TryRemove(Key(player), out string? saved)
            || JsonSerializer.Deserialize<Offer>(saved, Json) is not { } offer) return false;
        var items = ItemsOf(player);
        // The slotted item must still be the one that produced the offer: same id, same veiled affix in the same place.
        if (items.Items(Slot) is not [var slotted] || slotted.Id != offer.ItemId || index >= offer.Options.Count
            || offer.ModIndex >= slotted.Item.Mods.Count || slotted.Item.Mods[offer.ModIndex] is not { } now
            || now.Hash != offer.Veiled.Hash || !now.Values.SequenceEqual(offer.Veiled.Values)
            || ItemModStats.IsLockedByCorruption(slotted.Item, ItemsFor(player).Mods) || slotted.Item.Mirrored)
        {
            await Send(player, InstanceUnveiling.Options([]), $"0x0245 unveil option {index}: refused (the item changed)");
            return true;
        }
        player.ModuleWindow = Window;
        player.ModuleWindowAnchor = null;
        var chosen = offer.Options[index];
        var changed = items.Change(Slot, slotted.Id, item =>
            item with { Mods = [.. item.Mods.Select((m, i) => i == offer.ModIndex ? chosen : m)] });
        if (changed is null) return true;
        uint inventory = PlayerInventories.InventoryId(Slot);
        // Clear and refill the slot in separate changes: the panel watching the slot sees the item replaced.
        await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [changed.Id], []),
            $"unveil: remove item {changed.Id} from the slot");
        await Send(player, InstanceItems.InventoryChange(inventory, items.NextRevision(Slot), [], [changed]),
            $"unveil: item {changed.Id} with {ItemsFor(player).Mods.ByHash(chosen.Hash)?.Id}");
        await Send(player, InstanceUnveiling.Options([]), "0x0244 unveil options cleared");
        if (ItemsFor(player).Mods.ByHash(chosen.Hash) is { } unveiled) await UnlockBenchRecipes(player, unveiled);
        return true;
    }

    /// <summary>Unveiling teaches Jun's bench crafts of that modifier: the CraftingBenchOptions rows whose JunMaster2… mod
    /// has the unveiled mod's ModType or its name (<c>JunMasterVeiledX</c> → <c>JunMaster2X1..3</c>), by their RecipeIds,
    /// which are league quest flags (RecipeUnlockDisplay). 68 of the 258 unveiled mods have no bench craft in 3.29.</summary>
    static async Task UnlockBenchRecipes(Player player, ModCatalog.Mod unveiled)
    {
        if (HardcoreProgressBlocked(player) || Program.Bench is not { } bench) return;
        string name = CraftName(unveiled.Id);
        var recipes = bench.All.Where(r => r.Mod is { } m && m.Id.StartsWith("JunMaster", StringComparison.Ordinal)
            && (m.ModType.Length > 0 && m.ModType == unveiled.ModType || CraftName(m.Id) == name)).ToList();
        var known = PersonalStashOf(player).LeagueQuestFlags.ToHashSet();
        var fresh = recipes.SelectMany(r => r.Unlocks).Where(id => id > 0 && !known.Contains(id)).Distinct().ToList();
        if (fresh.Count == 0) return;
        await global::Game.SetLeagueQuestFlags(player, fresh);
        // Not the bench's Craft Received toast (0x01d6): it shows CraftingBenchOptions.Name, empty on Jun's rows ("{0}").
        var names = fresh.Select(id => bench.UnlockByRecipeId(id)?.Description).OfType<string>().Where(d => d.Length > 0).Distinct();
        await PlayerOf(player).Tell($"Crafting recipe unlocked: {string.Join(", ", names.DefaultIfEmpty(unveiled.Id))}");
    }

    /// <summary><c>JunMasterVeiledFlaskEffect</c> and <c>JunMaster2FlaskEffect3</c> → <c>FlaskEffect</c>.</summary>
    static string CraftName(string id)
    {
        string name = id.StartsWith("JunMasterVeiled", StringComparison.Ordinal) ? id["JunMasterVeiled".Length..]
            : id.StartsWith("JunMaster2", StringComparison.Ordinal) ? id["JunMaster2".Length..] : id;
        return name.TrimEnd('_', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').TrimEnd('_');
    }

    /// <summary>The Syndicate member's spawn tag a veiled affix opens: <c>LeoVeiledPrefix</c> → <c>leo_veiled_prefix</c>,
    /// <c>AbyssVeiledSuffixUnique</c> → <c>abyssal_veiled_suffix</c>; none for the plain <c>VeiledPrefix</c>/<c>VeiledSuffix</c>.</summary>
    static string? MemberTag(string id)
    {
        int at = id.IndexOf("Veiled", StringComparison.Ordinal);
        if (at <= 0) return null;
        string member = id[..at].ToLowerInvariant();
        if (member == "abyss") member = "abyssal";
        return $"{member}_veiled_{(id.Contains("Prefix", StringComparison.Ordinal) ? "prefix" : "suffix")}";
    }

    // A member tag can be the only positive weight (e.g. Vagan's "Hits can't be Evaded").
    // Infer the missing base restriction from Jun's corresponding bench craft. Prefer the
    // exact name to distinguish 1h/2h rolls. Gravicius's BannerEffect shares only ModType.
    static readonly ConditionalWeakTable<ModCatalog.Mod, Dictionary<ushort, HashSet<int>>> Crafts = new();

    internal static IReadOnlyDictionary<ushort, HashSet<int>> MemberCrafts(ItemCatalog catalog, ModCatalog.Mod veil) =>
        Crafts.GetValue(veil, mod =>
        {
            Dictionary<ushort, HashSet<int>> classes = [];
            if (MemberTag(mod.Id) is not { } tag || tag.StartsWith("abyssal_", StringComparison.Ordinal)
                || tag.StartsWith("catarina_", StringComparison.Ordinal) || Program.Bench is not { } bench)
                return classes;
            var recipes = bench.All.Where(r => r.Mod?.Id.StartsWith("JunMaster2", StringComparison.Ordinal) == true).ToArray();
            foreach (var option in catalog.Mods.All)
            {
                if (option.Domain != UnveiledDomain || option.GenerationType != mod.GenerationType
                    || !option.SpawnWeights.Any(w => w.Tag == tag && w.Weight > 0)) continue;
                string name = CraftName(option.Id);
                var allowed = recipes.Where(r => CraftName(r.Mod!.Id) == name).SelectMany(r => r.Classes).ToHashSet();
                if (allowed.Count == 0 && option.ModType.Length > 0)
                    allowed.UnionWith(recipes.Where(r => r.Mod!.ModType == option.ModType).SelectMany(r => r.Classes));
                if (allowed.Count > 0) classes[option.Hash] = allowed;
            }
            return classes;
        });

    static ModCatalog.Mod Pick(List<(ModCatalog.Mod Mod, int Weight)> pool, Random rng)
    {
        long roll = rng.NextInt64(pool.Sum(p => (long)p.Weight));
        foreach (var (mod, weight) in pool)
        {
            if (roll < weight) return mod;
            roll -= weight;
        }
        return pool[^1].Mod;
    }
}
