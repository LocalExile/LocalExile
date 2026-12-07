using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>
/// Tempering Orb (CurrencyItems Action heist_weapon_enchant) and Tailoring Orb (heist_armour_enchant): add a Heist
/// enchantment to a weapon / body armour, or replace the enchantment it has. The pool is the client's Mods rows
/// WeaponEnchantmentHeist* / ArmourEnchantmentHeist* (Domain 1, GenerationType 3): they carry no spawn weights, so every
/// row whose Level is at most the item level is equally likely. 3.29: the White-socket enchants (local_has_X_white_sockets)
/// and the "all sockets one colour" enchants (local_all_sockets_are_red/green/blue) are never rolled. Offered through
/// <see cref="GameEvents.ItemCurrencyEffect"/>, so the orbs work only where Heist is loaded.
/// </summary>
static class HeistEnchantments
{
    const string WeaponAction = "heist_weapon_enchant", ArmourAction = "heist_armour_enchant";

    /// <summary>The effect for one of the two orbs, or null for any other currency.</summary>
    public static Func<Item, Random, Item?>? Effect(Player player, ItemCatalog.BaseType currency)
    {
        var catalog = global::Game.ItemsFor(player);
        string? action = catalog.CurrencyAction(currency);
        if (action is not (WeaponAction or ArmourAction)) return null;
        return (target, random) => catalog.ByHash(target.TypeHash) is { } type ? Apply(catalog, action, target, type, random) : null;
    }

    /// <summary>The enchant is applied; null when the target is refused (corrupted, mirrored, not a weapon / body armour,
    /// or no enchant fits the item level and the gems in its sockets), so no orb is spent.</summary>
    static Item? Apply(ItemCatalog catalog, string action, Item item, ItemCatalog.BaseType type, Random random)
    {
        var mods = catalog.Mods;
        bool weapon = action == WeaponAction;
        if (ItemModStats.IsLockedByCorruption(item, mods) || item.Mirrored) return null;
        if (weapon ? !type.Components.Contains("Weapon") || type.Class == "Fishing Rod" : type.Class != "Body Armour") return null;

        string prefix = weapon ? "WeaponEnchantmentHeist" : "ArmourEnchantmentHeist";
        var pool = new List<ModCatalog.Mod>();
        foreach (var mod in mods.All)
            if (mod.Domain == 1 && mod.GenerationType == 3 && mod.Level <= item.ItemLevel
                && mod.Id.StartsWith(prefix, StringComparison.Ordinal) && !IsExcluded(mod))
                pool.Add(mod);
        var kept = item.Mods.Where(m => m.Section != ModSection.Enchant).ToList();
        while (pool.Count > 0)
        {
            int at = random.Next(pool.Count);
            var picked = pool[at];
            pool.RemoveAt(at);
            var candidate = item with { Mods = [.. kept, picked.Roll(ModSection.Enchant, random)] };
            if (ApplySockets(catalog, item, candidate, type, random) is { } result) return result;
        }
        return null;
    }

    /// <summary>3.29: no White-socket enchant and no "all sockets one colour" enchant.</summary>
    static bool IsExcluded(ModCatalog.Mod mod)
    {
        foreach (var stat in mod.Stats)
            if (stat.Id is Stat.LocalHasXWhiteSockets or Stat.LocalAllSocketsAreRed or Stat.LocalAllSocketsAreGreen
                or Stat.LocalAllSocketsAreBlue or Stat.LocalAllSocketsAreWhite) return true;
        return false;
    }

    static bool EnchantHas(ModCatalog mods, Item item, uint stat)
    {
        foreach (var mod in item.Mods)
            if (mod.Section == ModSection.Enchant && mods.ByHash(mod.Hash) is { } row)
                foreach (var s in row.Stats) if (s.Id == stat) return true;
        return false;
    }

    /// <summary>The sockets the new enchant changes, now: -3 maximum sockets drops the ordinary sockets above the new limit
    /// (null when one of them holds a gem), "All Sockets Linked" joins the ordinary sockets, "no red/green/blue sockets"
    /// recolours a socket of that colour. Abyssal sockets, which sit at the end of the list, are never touched. A replaced
    /// "All Sockets Linked" enchant leaves the links as a Jeweller's Orb would roll them; other replaced effects are not
    /// undone (dropped sockets stay gone, recoloured ones keep their colour).</summary>
    static Item? ApplySockets(ItemCatalog catalog, Item old, Item item, ItemCatalog.BaseType type, Random random)
    {
        var mods = catalog.Mods;
        var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss).ToList();
        var abyss = item.Sockets.Where(s => s.Colour == SocketColour.Abyss).ToList();
        // Only a new maximum-sockets enchant cuts sockets; other enchants leave the item's sockets alone (the item-level
        // limit must not trim a six-socket base or a bench-crafted socket).
        int limit = EnchantHas(mods, item, Stat.LocalMaximumSocketsPlus)
            ? Math.Max(ordinary.Count > 0 ? 1 : 0, CurrencyEffects.MaximumSockets(item, type) - abyss.Count) : ordinary.Count;
        int before = ordinary.Count;
        if (ordinary.Count > limit)
        {
            if (ordinary.Skip(limit).Any(s => s.Gem is not null)) return null;
            ordinary.RemoveRange(limit, ordinary.Count - limit);
        }
        var requirements = catalog.Requirements(type);
        foreach (var (stat, banned) in new[] { (Stat.LocalCannotHaveRedSockets, SocketColour.Red),
                     (Stat.LocalCannotHaveGreenSockets, SocketColour.Green), (Stat.LocalCannotHaveBlueSockets, SocketColour.Blue) })
        {
            if (ItemModStats.LocalValue(item, mods, stat) == 0) continue;
            for (int i = 0; i < ordinary.Count; i++)
                if (ordinary[i].Colour == banned) ordinary[i] = ordinary[i] with { Colour = Recolour(item, mods, requirements, random) };
        }

        IReadOnlyList<byte>? links = old.Links;
        if (EnchantHas(mods, item, Stat.LocalAllSocketsLinked))
            links = ordinary.Count > 1 || old.Links is not null ? Tail(ordinary.Count > 0 ? [(byte)ordinary.Count] : [], abyss.Count) : null;
        else if (EnchantHas(mods, old, Stat.LocalAllSocketsLinked))
            links = Tail(ItemCatalog.RollSocketLinks(ordinary.Count, random), abyss.Count);
        else if (ordinary.Count != before && old.Links is not null)
        {
            var groups = new List<byte>();
            int left = ordinary.Count;
            foreach (byte size in old.Links)
            {
                if (left <= 0) break;
                groups.Add((byte)Math.Min(size, left));
                left -= size;
            }
            links = Tail(groups, abyss.Count);
        }
        return item with { Sockets = [.. ordinary, .. abyss], Links = links };
    }

    static IReadOnlyList<byte> Tail(IEnumerable<byte> ordinaryGroups, int abyssal) =>
        [.. ordinaryGroups, .. Enumerable.Repeat((byte)1, abyssal)];

    /// <summary>3.29 colour from the base's attribute requirements, rerolled until the item allows it.</summary>
    static SocketColour Recolour(Item item, ModCatalog mods, (int Str, int Dex, int Int) requirements, Random random)
    {
        var colour = SocketColours.Colour(requirements, random);
        for (int tries = 0; tries < 64 && Banned(item, mods, colour); tries++) colour = SocketColours.Colour(requirements, random);
        return colour;
    }

    static bool Banned(Item item, ModCatalog mods, SocketColour colour) => colour switch
    {
        SocketColour.Red => ItemModStats.LocalValue(item, mods, Stat.LocalCannotHaveRedSockets) != 0,
        SocketColour.Green => ItemModStats.LocalValue(item, mods, Stat.LocalCannotHaveGreenSockets) != 0,
        SocketColour.Blue => ItemModStats.LocalValue(item, mods, Stat.LocalCannotHaveBlueSockets) != 0,
        _ => false,
    };
}
