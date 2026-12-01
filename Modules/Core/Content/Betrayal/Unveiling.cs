using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Jun's Unveiling window: Unveil (C→S 0x0243) on an item in the slot with a still-veiled affix (Mods domain 26) rolls
/// three unveiled modifiers of its side (Mods domain 28, <c>JunMasterVeiled…</c>) by their spawn weights for the item's
/// tags and the Syndicate member's tag the veiled affix names (<c>LeoVeiledPrefix</c> opens <c>leo_veiled_prefix</c>);
/// they are sent in S→C 0x0244. The chosen index (C→S 0x0245) replaces the veiled affix in its place. Pressing Unveil
/// again on the same item shows the same options. Not built: unlocking the unveiled modifier at the crafting bench.
/// </summary>
static class Unveiling
{
    /// <summary>The client's BetrayalUnveiling inventory row.</summary>
    public const byte Slot = 33;
    const int VeiledDomain = 26, UnveiledDomain = 28, OptionCount = 3;

    sealed record Session(uint ItemId, int ModIndex, ushort VeiledHash, IReadOnlyList<ItemMod> Options);

    static readonly ConditionalWeakTable<Player, Session> Sessions = new();

    public static void Clear() => Sessions.Clear();

    /// <summary>C→S 0x0243: roll (or show again) the options for the item in the slot.</summary>
    public static async Task<bool> Request(Player player)
    {
        var items = ItemsOf(player);
        if (items.Items(Slot) is not [var slotted])
        {
            await Send(player, InstanceUnveiling.Options([]), "0x0244 unveil options: no item in the slot");
            return true;
        }
        if (!Sessions.TryGetValue(player, out var session) || session.ItemId != slotted.Id)
        {
            var catalog = ItemsFor(player);
            int index = -1;
            for (int i = 0; i < slotted.Item.Mods.Count && index < 0; i++)
                if (slotted.Item.Mods[i].Section == ModSection.Explicit && catalog.Mods.ByHash(slotted.Item.Mods[i].Hash) is { Domain: VeiledDomain })
                    index = i;
            if (index < 0 || catalog.ByHash(slotted.Item.TypeHash) is not { } type)
            {
                await Send(player, InstanceUnveiling.Options([]), $"0x0244 unveil options: item {slotted.Id} has no veiled modifier");
                await PlayerOf(player).Tell("Item has no veiled mods");
                return true;
            }
            var veiled = catalog.Mods.ByHash(slotted.Item.Mods[index].Hash)!;
            var rng = global::Game.AreaRng(player);
            var tags = new HashSet<string>(RollsFor(player).TagsWith(type, slotted.Item.Influences));
            if (MemberTag(veiled.Id) is { } member) tags.Add(member);
            var others = slotted.Item.Mods.Where((m, i) => i != index && m.Section == ModSection.Explicit)
                .Select(m => catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
            var pool = catalog.Mods.All
                .Where(m => m.Domain == UnveiledDomain && m.GenerationType == veiled.GenerationType
                    && !others.Any(o => o.Families.Intersect(m.Families).Any()))
                .Select(m => (Mod: m, Weight: m.WeightFor(tags))).Where(p => p.Weight > 0).ToList();
            var options = new List<ItemMod>();
            while (options.Count < OptionCount && pool.Count > 0)
            {
                var picked = Pick(pool, rng);
                options.Add(picked.Roll(ModSection.Explicit, rng));
                pool.RemoveAll(p => p.Mod.Families.Intersect(picked.Families).Any() || p.Mod.Hash == picked.Hash);
            }
            if (options.Count == 0)
            {
                await Send(player, InstanceUnveiling.Options([]), $"0x0244 unveil options: no unveiled modifier fits item {slotted.Id}");
                return true;
            }
            session = new Session(slotted.Id, index, slotted.Item.Mods[index].Hash, options);
            Sessions.AddOrUpdate(player, session);
        }
        await Send(player, InstanceUnveiling.Options(session.Options),
            $"0x0244 unveil options for item {session.ItemId}: {string.Join(", ", session.Options.Select(o => ItemsFor(player).Mods.ByHash(o.Hash)?.Id))}");
        return true;
    }

    /// <summary>C→S 0x0245: the chosen option replaces the veiled affix. False when no unveiling is pending (the Divine
    /// Font shares the id).</summary>
    public static async Task<bool> Choose(Player player, byte index)
    {
        if (!Sessions.TryGetValue(player, out var session)) return false;
        var items = ItemsOf(player);
        if (items.Items(Slot) is not [var slotted] || slotted.Id != session.ItemId || index >= session.Options.Count
            || session.ModIndex >= slotted.Item.Mods.Count || slotted.Item.Mods[session.ModIndex].Hash != session.VeiledHash)
        {
            Sessions.Remove(player);
            await Send(player, InstanceUnveiling.Options([]), $"0x0245 unveil option {index}: refused (the item changed)");
            return true;
        }
        var chosen = session.Options[index];
        var changed = items.Change(Slot, slotted.Id, item =>
            item with { Mods = [.. item.Mods.Select((m, i) => i == session.ModIndex ? chosen : m)] });
        Sessions.Remove(player);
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
