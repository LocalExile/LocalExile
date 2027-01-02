using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Currency used on an item (C→S 0x71, Agents/docs/protocol/13-items.md §4b): what each handled orb does to the target.
/// </summary>
public static class CurrencyEffects
{
    public const string ChromaticOrb = "Metadata/Items/Currency/CurrencyRerollSocketColours";
    public const string JewellersOrb = "Metadata/Items/Currency/CurrencyRerollSocketNumbers";
    public const string OrbOfFusing = "Metadata/Items/Currency/CurrencyRerollSocketLinks";
    public const string OrbOfAlchemy = "Metadata/Items/Currency/CurrencyUpgradeToRare";
    public const string ChaosOrb = "Metadata/Items/Currency/CurrencyRerollRare";
    public const string DivineOrb = "Metadata/Items/Currency/CurrencyModValues";
    public const string BlessedOrb = "Metadata/Items/Currency/CurrencyRerollImplicit";
    public const string OrbOfScouring = "Metadata/Items/Currency/CurrencyConvertToNormal";
    public const string OrbOfTransmutation = "Metadata/Items/Currency/CurrencyUpgradeToMagic";
    public const string OrbOfAlteration = "Metadata/Items/Currency/CurrencyRerollMagic";
    public const string OrbOfAugmentation = "Metadata/Items/Currency/CurrencyAddModToMagic";
    public const string RegalOrb = "Metadata/Items/Currency/CurrencyUpgradeMagicToRare";
    public const string ExaltedOrb = "Metadata/Items/Currency/CurrencyAddModToRare";
    public const string UnravelAction = "consume_zana_influence_upgrade_mods";
    public const string FoulbornOrbOfAugmentation = "Metadata/Items/Currency/CurrencyMutatedAddModToMagic";
    public const string FoulbornRegalOrb = "Metadata/Items/Currency/CurrencyMutatedUpgradeMagicToRare";
    public const string FoulbornExaltedOrb = "Metadata/Items/Currency/CurrencyMutatedAddModToRare";
    public const string OrbOfAnnulment = "Metadata/Items/Currency/CurrencyRemoveMod";
    public const string AncientOrb = "Metadata/Items/Currency/CurrencyRerollUnique";
    public const string LesserEldritchIchor = "Metadata/Items/Currency/CurrencyEldritchIchor1";
    public const string GreaterEldritchIchor = "Metadata/Items/Currency/CurrencyEldritchIchor2";
    public const string GrandEldritchIchor = "Metadata/Items/Currency/CurrencyEldritchIchor3";
    public const string ExceptionalEldritchIchor = "Metadata/Items/Currency/CurrencyEldritchIchor4";
    public const string LesserEldritchEmber = "Metadata/Items/Currency/CurrencyEldritchEmber1";
    public const string GreaterEldritchEmber = "Metadata/Items/Currency/CurrencyEldritchEmber2";
    public const string GrandEldritchEmber = "Metadata/Items/Currency/CurrencyEldritchEmber3";
    public const string ExceptionalEldritchEmber = "Metadata/Items/Currency/CurrencyEldritchEmber4";

    public const string EldritchChaosOrb = "Metadata/Items/Currency/CurrencyEldritchRerollRare";
    public const string EldritchExaltedOrb = "Metadata/Items/Currency/CurrencyEldritchAddModToRare";

    /// <summary>Orb of Unmaking (CurrencyItems Action atlas_skill_point_respec): used from the bag (C→S 0x58), it grants
    /// one Atlas passive respec point (Game.UseOrbOfUnmaking).</summary>
    public const string OrbOfUnmaking = "Metadata/Items/Currency/CurrencyAtlasPassiveRefund";

    /// <summary>Orb of Remembrance (CurrencyItems Action apply_zana_influence): randomises the number of Memory Strands
    /// (10–100) on a normal equipment item.</summary>
    public const string OrbOfRemembrance = "Metadata/Items/Currency/CurrencyAddZanaInfluence";

    /// <summary>Eldritch Chaos Orb, the documented LocalExile rule: a Chaos Orb (all unprotected explicit affixes
    /// rerolled, new tiers and values) on a rare item that carries an Eldritch implicit; the implicit stays. Only the
    /// dominant influence's side is rerolled (Exarch: prefixes, Eater: suffixes; the CurrencyItems text); equal tiers or
    /// no implicit are refused before the orb is spent.</summary>
    public static Item? EldritchChaos(Item item, ItemRolls rolls, Random random) =>
        rolls.EldritchDominantSide(item) is { } side ? rolls.ChaosSide(item, random, side) : null;

    /// <summary>Eldritch Exalted Orb, the documented LocalExile rule: an Exalted Orb (one more explicit affix within the
    /// rare limits) on a rare item that carries an Eldritch implicit; the implicit stays. Only the dominant
    /// influence's side gets the mod; equal tiers, no implicit or a full side are refused before the orb is spent.</summary>
    public static Item? EldritchExalted(Item item, ItemRolls rolls, Random random) =>
        rolls.EldritchDominantSide(item) is { } side ? rolls.ExaltedSide(item, random, side) : null;

    public const string EldritchAnnulmentOrb = "Metadata/Items/Currency/CurrencyEldritchRemoveMod";

    /// <summary>Eldritch Orb of Annulment, the documented LocalExile rule: an Orb of Annulment (one random unprotected
    /// explicit affix leaves, the implicits stay) on a magic or rare item that carries an Eldritch implicit; the implicit
    /// stays. Only a mod of the dominant influence's side leaves; equal tiers or no implicit are refused before the orb is spent.</summary>
    public static Item? EldritchAnnulment(Item item, ItemRolls rolls, Random random) =>
        rolls.EldritchDominantSide(item) is { } side ? rolls.Annul(item, random, side) : null;

    public const string OrbOfConflict = "Metadata/Items/Currency/CurrencyConflictOrb";

    /// <summary>Orb of Conflict (CurrencyItems row 1204, Action conflict_orb): a non-unique item with both Eldritch
    /// implicits has one raised a tier and the other lowered a tier; see ItemRolls.Conflict for the admission and
    /// the local weighting. An item without both implicits, or with no valid move, is refused before the orb is spent.</summary>
    public static Item? Conflict(Item item, ItemRolls rolls, Random random) => rolls.Conflict(item, random);

    /// <summary>Orb of Dominance: its rules are the Core Game module's (OrbOfDominance, through CurrencyResult).</summary>
    public const string OrbOfDominance = "Metadata/Items/Currency/CurrencyUpgradeInfluenceMod";

    public const string OrbOfBinding = "Metadata/Items/Currency/CurrencyUpgradeToRareAndSetSockets";

    // The signature compiled mods call, from before mods.
    public static Item? Binding(Item item, ItemCatalog.BaseType type, ItemRolls rolls,
        (int Str, int Dex, int Int) requirements, Random random) => Binding(item, type, rolls, requirements, random, null);

    /// <summary>Orb of Binding: the checks, then an Orb of Alchemy, then on a weapon or armour piece up to four linked
    /// sockets (live: added sockets are White). Anything else an Alchemy takes (maps, jewellery, belts, jewels, cluster
    /// jewels; not flasks) keeps its sockets as they are (an Unset Ring keeps its one). An item with a socketed gem is
    /// refused (live).</summary>
    public static Item? Binding(Item item, ItemCatalog.BaseType type, ItemRolls rolls,
        (int Str, int Dex, int Int) requirements, Random random, ModCatalog? mods = null)
    {
        bool lockedByCorruption = mods is null ? item.Corrupted : ItemModStats.IsLockedByCorruption(item, mods);
        if (item.Rarity != ItemRarity.Normal || lockedByCorruption || item.Mirrored
            || item.Sockets.Any(s => s.Gem is not null)) return null;
        if (!type.Components.Contains("Weapon") && !type.Components.Contains("Armour"))
            return rolls.Alchemy(item, random);
        // Up to four linked sockets, capped by the base's own maximum; the item-level socket limit does not apply (it works
        // below item level 25), and ordinary sockets beyond the count are lost. Abyssal sockets stay unlinked at the end.
        int count = Math.Min(4, LocalSocketCapacity(item, type, mods));
        if (count == 0) return null;
        var abyss = item.Sockets.Where(s => s.Colour == SocketColour.Abyss).ToArray();
        if (abyss.Length > 0 && ItemModStats.LocalValue(item, mods ?? Program.Items.Mods, Stat.LocalCannotHaveNonAbyssalSockets) != 0)
            return null;
        int ordinaryCount = Math.Max(0, count - abyss.Length);
        var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss)
            .Take(ordinaryCount)
            .Concat(Enumerable.Repeat(new ItemSocket(SocketColour.White), ordinaryCount))
            .Take(ordinaryCount);
        var sockets = ordinary.Concat(abyss).ToArray();
        var links = new List<byte>();
        if (ordinaryCount > 0) links.Add((byte)ordinaryCount);
        for (int i = 0; i < abyss.Length; i++) links.Add(1);
        return rolls.Alchemy(item, random) is { } rare ? rare with { Sockets = sockets, Links = links } : null;
    }

    public const string TaintedChaosOrb = "Metadata/Items/Currency/CurrencyHellscapeRerollRare";
    public const string TaintedExaltedOrb = "Metadata/Items/Currency/CurrencyHellscapeAddModToRare";
    public const string TaintedChromaticOrb = "Metadata/Items/Currency/CurrencyHellscapeRerollSocketColours";
    public const string TaintedOrbOfFusing = "Metadata/Items/Currency/CurrencyHellscapeRerollSocketLinks";
    public const string TaintedJewellersOrb = "Metadata/Items/Currency/CurrencyHellscapeRerollSocketNumbers";
    public const string TaintedArmourersScrap = "Metadata/Items/Currency/CurrencyHellscapeArmourQuality";
    public const string TaintedBlacksmithsWhetstone = "Metadata/Items/Currency/CurrencyHellscapeWeaponQuality";
    public const string TaintedCatalyst = "Metadata/Items/Currency/CurrencyJewelleryQualityVaal";
    public const string TaintedMythicOrb = "Metadata/Items/Currency/CurrencyHellscapeUpgradeToUnique";
    public const string TaintedDivineTeardrop = "Metadata/Items/Currency/CurrencyHellscapeUpgradeModTier";

    /// <summary>The Tainted (Scourge) currencies this class applies: the ordinary effect, but only on a corrupted item.</summary>
    public static readonly IReadOnlySet<string> TaintedIds = new HashSet<string>
    {
        TaintedChaosOrb, TaintedExaltedOrb, TaintedChromaticOrb, TaintedOrbOfFusing, TaintedJewellersOrb,
        TaintedArmourersScrap, TaintedBlacksmithsWhetstone, TaintedCatalyst, TaintedMythicOrb, TaintedDivineTeardrop,
    };

    /// <summary>Tainted currency (the client's CurrencyItems descriptions): only on a corrupted item, which stays
    /// corrupted. Chaos rerolls a rare or removes all its mods (<see cref="ItemRolls.StripExplicits"/>); Exalted adds or
    /// removes one mod, the rarity stays; Jeweller's adds (white) or removes one socket; Fusing adds or removes one link
    /// of the largest linked group; Chromatic rerolls colours ignoring the base's requirements (white is possible);
    /// the Scrap and Whetstone set a random quality of 0-20%. Each either-or is 50/50 (the wiki's tested odds for
    /// Jeweller's and Fusing; Chaos and Exalted have none published), and the one that cannot happen gives way to the
    /// other. Non-corrupted, mirrored or otherwise refused items are refused before the orb is spent.</summary>
    public static Item? Tainted(string id, Item item, ItemCatalog.BaseType type, ItemRolls rolls, Random random)
    {
        if (!item.Corrupted || item.Mirrored) return null;
        var plain = item with { Corrupted = false };
        Item? result = id switch
        {
            TaintedChaosOrb => rolls.Chaos(plain, random) is { } rerolled
                ? random.Next(2) == 0 ? rerolled : rolls.StripExplicits(plain) : null,
            TaintedExaltedOrb => Either(plain.Rarity == ItemRarity.Rare ? rolls.Exalted(plain, random) : null,
                plain.Rarity == ItemRarity.Rare ? rolls.Annul(plain, random) : null, random),
            TaintedChromaticOrb => Chromatic(plain, (0, 0, 0), random),
            TaintedOrbOfFusing => TaintedFusing(plain, type, random),
            TaintedJewellersOrb => TaintedJewellers(plain, type, random),
            TaintedArmourersScrap => RandomQuality(plain, "Armour", random),
            TaintedBlacksmithsWhetstone => RandomQuality(plain, "Weapon", random),
            TaintedCatalyst => RandomJewelleryQuality(plain, type, Program.Items.JewelleryCatalystTypes, random,
                Program.Items.Mods),
            TaintedDivineTeardrop => rolls.ChangeAffixTiers(plain, type, random),
            _ => null,
        };
        return result is { } changed ? changed with { Corrupted = true } : null;
    }

    // Keep the original signature callable by already compiled modules; tainted colours ignore requirements.
    public static Item? Tainted(string id, Item item, ItemCatalog.BaseType type, ItemRolls rolls,
        (int Str, int Dex, int Int) requirements, Random random) => Tainted(id, item, type, rolls, random);

    static Item? Either(Item? first, Item? second, Random random) =>
        first is null ? second : second is null ? first : random.Next(2) == 0 ? first : second;

    static Item? RandomQuality(Item item, string component, Random random) =>
        !item.Components.Contains(component) || !item.Components.Contains("Quality") ? null
            : item with { Quality = (byte)random.Next(MaximumQuality + 1) };

    /// <summary>Whether each socket is linked to the next one, from the link group sizes.</summary>
    static bool[] LinkEdges(Item item)
    {
        var edges = new bool[Math.Max(0, item.Sockets.Count - 1)];
        int at = 0;
        foreach (byte size in item.Links ?? [])
        {
            for (int j = 0; j < size - 1 && at + j < edges.Length; j++) edges[at + j] = true;
            at += size;
        }
        return edges;
    }

    static byte[] LinkGroups(IReadOnlyList<bool> edges, int count)
    {
        if (count == 0) return [];
        var groups = new List<byte> { 1 };
        foreach (bool linked in edges)
            if (linked) groups[^1]++;
            else groups.Add(1);
        return [.. groups];
    }

    /// <summary>Changes the largest linked group by one socket. An adjacent group loses only the socket joined;
    /// joining a four-link and a two-link must produce a five-link, not jump straight to six.</summary>
    static Item? TaintedFusing(Item item, ItemCatalog.BaseType type, Random random)
    {
        int count = item.Sockets.Count;
        if (count < 2 || count > 6 || count > SocketCapacity(item, type)) return null;
        if (ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalAllSocketsLinked) != 0) return null;
        var edges = LinkEdges(item);
        var groups = new List<(int Start, int Size)>();
        for (int start = 0, i = 1; i <= count; i++)
            if (i == count || !edges[i - 1]) { groups.Add((start, i - start)); start = i; }
        if (count >= 5 && groups.Count == 1) return null;
        int largest = groups.Max(g => g.Size);
        var top = groups.Where(g => g.Size == largest).ToArray();
        bool Linkable(int edge) => edge >= 0 && edge < count - 1 && !edges[edge]
            && item.Sockets[edge].Colour != SocketColour.Abyss && item.Sockets[edge + 1].Colour != SocketColour.Abyss;
        var adds = top.SelectMany(g => new[] { (Edge: g.Start - 1, Detach: g.Start - 2),
            (Edge: g.Start + g.Size - 1, Detach: g.Start + g.Size) }).Where(a => Linkable(a.Edge)).ToArray();
        int[] removes = largest < 2 ? [] : [.. top.SelectMany(g => new[] { g.Start, g.Start + g.Size - 2 }).Distinct()];
        if (adds.Length == 0 && removes.Length == 0) return null;
        bool add = removes.Length == 0 || adds.Length > 0 && random.Next(2) == 0;
        if (add)
        {
            var choice = adds[random.Next(adds.Length)];
            edges[choice.Edge] = true;
            if (choice.Detach >= 0 && choice.Detach < edges.Length) edges[choice.Detach] = false;
        }
        else edges[removes[random.Next(removes.Length)]] = false;
        return item with { Links = LinkGroups(edges, count) };
    }

    /// <summary>Tainted Jeweller's Orb: one socket more (white, unlinked, after the last ordinary one) or one less (the
    /// last ordinary one), 50/50, within the item level's socket limit and never below one socket. Abyssal sockets stay;
    /// a gem in a socket refuses it, as the Jeweller's Orb does.</summary>
    static Item? TaintedJewellers(Item item, ItemCatalog.BaseType type, Random random)
    {
        int count = item.Sockets.Count, capacity = SocketCapacity(item, type);
        if (capacity == 0 || count > capacity || item.Sockets.Any(s => s.Gem is not null)) return null;
        if (item.Sockets.Any(s => s.Colour == SocketColour.Abyss)
            && ItemModStats.Local(item, Program.Items.Mods).ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets)) return null;
        int last = -1;
        for (int i = 0; i < count; i++) if (item.Sockets[i].Colour != SocketColour.Abyss) last = i;
        bool canAdd = count < MaximumSockets(item, type), canRemove = count > 1 && last >= 0;
        if (!canAdd && !canRemove) return null;
        bool add = !canRemove || canAdd && random.Next(2) == 0;
        var sockets = item.Sockets.ToList();
        var edges = LinkEdges(item).ToList();
        if (add)
        {
            // The new socket sits after the last ordinary one and links to neither neighbour.
            int at = last + 1;
            sockets.Insert(at, new(NewSocketColour(item, Program.Items, type, random)));
            // "All Sockets Linked" joins it to the ordinary sockets before it.
            bool allLinked = ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalAllSocketsLinked) != 0;
            if (at > 0 && at < count) { edges[at - 1] = allLinked; edges.Insert(at, false); }
            else if (count > 0) edges.Insert(at == 0 ? 0 : edges.Count, allLinked && at > 0);
        }
        else
        {
            sockets.RemoveAt(last);
            if (last == count - 1) edges.RemoveAt(last - 1);
            else { edges.RemoveAt(last); if (last > 0) edges[last - 1] = false; }
        }
        return item with { Sockets = sockets, Links = LinkGroups(edges, sockets.Count) };
    }

    /// <summary>The Eater of Worlds implicit tier an Eldritch Ichor adds (Lesser 1 … Exceptional 4).</summary>
    public static int? EldritchIchorTier(string id) => id switch
    {
        LesserEldritchIchor => 1, GreaterEldritchIchor => 2, GrandEldritchIchor => 3, ExceptionalEldritchIchor => 4,
        _ => null,
    };

    /// <summary>The Searing Exarch implicit tier an Eldritch Ember adds (Lesser 1 … Exceptional 4).</summary>
    public static int? EldritchEmberTier(string id) => id switch
    {
        LesserEldritchEmber => 1, GreaterEldritchEmber => 2, GrandEldritchEmber => 3, ExceptionalEldritchEmber => 4,
        _ => null,
    };

    /// <summary>Eldritch Ichor: adds an Eater of Worlds implicit to body armour, boots, gloves or a helmet, replacing
    /// the other implicit modifiers except Searing Exarch ones. Normal, magic and rare items only.</summary>
    public static Item? EldritchIchor(Item item, ItemCatalog.BaseType type, int tier, ItemRolls rolls, Random random) =>
        rolls.EldritchIchor(item, type, tier, random);

    /// <summary>Eldritch Ember: adds a Searing Exarch implicit to body armour, boots, gloves or a helmet, replacing
    /// the other implicit modifiers except Eater of Worlds ones. Normal, magic and rare items only.</summary>
    public static Item? EldritchEmber(Item item, ItemCatalog.BaseType type, int tier, ItemRolls rolls, Random random) =>
        rolls.EldritchEmber(item, type, tier, random);

    /// <summary>Orb of Annulment: one random unprotected explicit affix leaves a magic or rare item; implicits, the
    /// other affixes, rarity and name stay. Corrupted/mirrored/unsupported/unmodifiable bases and items without an
    /// eligible explicit are refused before the inventory handler spends an orb.</summary>
    public static Item? Annulment(Item item, ItemRolls rolls, Random random) => rolls.Annul(item, random);

    /// <summary>Foulborn Orb of Augmentation (<c>mutated_add_mod_to_magic</c>): augments a magic item with a new
    /// modifier while favoring higher-level tiers.</summary>
    public static Item? FoulbornAugmentation(Item item, ItemRolls rolls, Random random) => rolls.FoulbornAugment(item, random);

    /// <summary>Foulborn Regal Orb (<c>mutated_upgrade_magic_to_rare</c>): upgrades a magic item to rare while
    /// favoring higher-level tiers.</summary>
    public static Item? FoulbornRegal(Item item, ItemRolls rolls, Random random) => rolls.FoulbornRegal(item, random);

    /// <summary>Foulborn Exalted Orb (<c>mutated_add_mod_to_rare</c>): augments a rare item with a new modifier while
    /// favoring higher-level tiers.</summary>
    public static Item? FoulbornExalted(Item item, ItemRolls rolls, Random random) => rolls.FoulbornExalted(item, random);

    /// <summary>Exalted Orb: a modifiable rare item keeps its affixes and name and gets one more within its rare
    /// limits (three per side, two for jewels). Flasks are magic-only; non-rare items, unknown/unmodifiable bases and
    /// full items are refused before the inventory handler spends an orb.</summary>
    public static Item? Exalted(Item item, ItemRolls rolls, Random random) => rolls.Exalted(item, random);

    /// <summary>Regal Orb: a modifiable magic item becomes rare with its affixes kept, one more affix from the rare
    /// pool (at most three of each kind) and a rare name. Flasks are magic-only; anything else, or no affix that
    /// fits, is refused before the inventory handler spends the orb.</summary>
    public static Item? Regal(Item item, ItemRolls rolls, Random random) => rolls.Regal(item, random);

    /// <summary>Orb of Augmentation: a modifiable magic item with a free prefix or suffix (at most one of each) gets
    /// one more affix from the ordinary weighted pool; its affixes and rarity stay. Anything else is refused before
    /// the inventory handler spends an orb.</summary>
    public static Item? Augmentation(Item item, ItemRolls rolls, Random random) => rolls.Augment(item, random);

    /// <summary>Orb of Alteration: a modifiable magic item gets new affixes, 1-2 with at most one prefix and one
    /// suffix, each tier drawn by weight. Unknown/unmodifiable bases, non-magic items and empty pools are refused
    /// before the inventory handler spends an orb.</summary>
    public static Item? Alteration(Item item, ItemRolls rolls, Random random) => rolls.Alter(item, random);

    /// <summary>Orb of Transmutation: a modifiable normal item becomes identified magic, with 1-2 weighted affixes.
    /// Admission and the ordinary pool are validated before the inventory handler spends an orb.</summary>
    public static Item? Transmutation(Item item, ItemRolls rolls, Random random) => rolls.Transmute(item, random);

    /// <summary>Remove unprotected explicit mods, preserving quality, sockets and locked affixes.</summary>
    public static Item? Scouring(Item item, ItemRolls rolls) => rolls.Scour(item);

    public const string ArmourersScrap = "Metadata/Items/Currency/CurrencyArmourQuality";
    public const int MaximumQuality = 20;

    public const string SacredOrb = "Metadata/Items/Currency/CurrencyRerollDefences";

    // The signature compiled mods call, from before mods.
    public static Item? Sacred(Item item, ItemCatalog.BaseDefences? defences, Random random) => Sacred(item, defences, random, null);

    /// <summary>Reroll only the shared base-defence roll of uncorrupted, unmirrored armour with a variable native range.
    /// A successful roll can repeat the old value; all other item state stays intact.</summary>
    public static Item? Sacred(Item item, ItemCatalog.BaseDefences? defences, Random random, ModCatalog? mods = null) =>
        !item.Components.Contains("Armour") || !item.Components.Contains("Mods")
            || (mods is null ? item.Corrupted : ItemModStats.IsLockedByCorruption(item, mods)) || item.Mirrored
            || defences is not { HasVariableRange: true } ? null
            : item with { DefenceBaseRoll = ItemCatalog.RollDefence(random) };

    static int QualityGain(Item item, Random random)
    {
        if (item.Rarity == ItemRarity.Unique) return 1;
        double gain = Math.Clamp(30 * Math.Exp(-item.ItemLevel / 30.0) - 0.3, 1, 20);
        int whole = (int)gain;
        return whole + (random.NextDouble() < gain - whole ? 1 : 0);
    }

    /// <summary>The quality an item can reach with quality currency: 20%, or its "Maximum Quality is #%"
    /// (local_maximum_quality_is_%: Ixchel's Temptation, 200), plus every "+#% to Maximum Quality"
    /// (local_maximum_quality_+: the Foulborn Emperor's Vigilance, 20). Without a mod catalogue, 20%.</summary>
    public static int MaximumQualityOf(Item item, ModCatalog? mods)
    {
        if (mods is null) return MaximumQuality;
        int set = 0, plus = 0;
        foreach (var mod in item.Mods)
            if (mods.ByHash(mod.Hash) is { } row)
                for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                    if (row.Stats[i].Id == Stat.LocalMaximumQualityIsPct) set = Math.Max(set, mod.Values[i]);
                    else if (row.Stats[i].Id == Stat.LocalMaximumQualityPlus) plus += mod.Values[i];
        return Math.Clamp((set > 0 ? set : MaximumQuality) + plus, 0, byte.MaxValue);
    }

    static Item? AddQuality(Item item, string component, int gain, ModCatalog? mods)
    {
        int maximum = MaximumQualityOf(item, mods);
        return !item.Components.Contains(component) || !item.Components.Contains("Quality")
            || item.Quality >= maximum ? null
            : item with { Quality = (byte)Math.Min(maximum, item.Quality + gain) };
    }

    // The signature compiled mods call, from before the item's maximum quality.
    public static Item? ArmourerScrap(Item item, Random? random = null) =>
        ArmourerScrap(item, random, Program.Items?.Mods);

    public static Item? ArmourerScrap(Item item, Random? random, ModCatalog? mods) =>
        AddQuality(item, "Armour", QualityGain(item, random ?? Random.Shared), mods);

    public const string VaalOrb = "Metadata/Items/Currency/CurrencyCorrupt";

    /// <summary>Vaal Orb, the documented LocalExile rule: a modifiable weapon, armour piece or jewellery (ring,
    /// amulet, belt) that is not unique or corrupted/mirrored is always corrupted. Normal/magic become rare; rare
    /// items replace 1-5 affixes or reroll all of them. One white socket is coloured. Missing/empty pools and
    /// unsupported or unmodifiable bases are refused before the inventory handler spends an orb.</summary>
    public static Item? Vaal(Item item, ItemCatalog.BaseType type, (int Str, int Dex, int Int) requirements, ItemRolls rolls, Random random) =>
        rolls.Vaal(item, type, requirements, random);

    public const string CartographersChisel = "Metadata/Items/Currency/CurrencyMapQuality";

    /// <summary>CurrencyItems.Action values this class applies. A new table row with the same action (another Maven
    /// chisel, another Vaal, another quality orb) is picked up without an Id list.</summary>
    public static bool HandlesAction(string? action) =>
        action is { Length: > 0 } && (action.StartsWith("add_cleansing_fire_implicit_", StringComparison.Ordinal)
            || action.StartsWith("add_great_tangle_implicit_", StringComparison.Ordinal)
            || action is "add_map_alt_quality" or "add_jewellery_quality" or "add_random_jewellery_quality"
                or "add_armour_quality" or "add_weapon_quality" or "add_flask_quality"
                or "add_gem_quality" or "reroll_basic_gem" or "corrupt_item" or "special_corrupt_item"
                or "identify" or "reroll" or "transmute_to_magic" or "transmute_to_rare" or "transmute_to_random"
                or "add_mod_to_magic" or "reroll_magic" or "convert_to_normal" or "add_mod_to_rare"
                or "upgrade_magic_to_rare" or "reroll_socket_colours" or "reroll_socket_links" or "reroll_socket_numbers"
                or "reroll_mod_values" or "reroll_implicit_mod" or "reroll_variable_defences"
                or "remove_random_mod" or "fracture_random_mod" or "add_flask_seal" or "add_flask_injector"
                or "conflict_orb" or "apply_zana_influence" or "reroll_rare_eldritch" or "add_mod_to_rare_eldritch"
                or "remove_random_mod_eldritch"
                or "delve_currency_reroll" or "delve_currency_upgrade"
                or "mutated_add_mod_to_magic" or "mutated_upgrade_magic_to_rare" or "mutated_add_mod_to_rare");

    /// <summary>Orb of Remembrance (action apply_zana_influence; client text "Randomises the number of Memory Strands on a
    /// normal equipment item"): a normal weapon, armour piece, amulet, ring, belt or quiver that is not corrupted or
    /// mirrored gets 10-100 strands, whether it had strands before or not. Measured on 3.29 by /u/Macookta, 2255 uses
    /// ("[3.29] Everything you need to know about memory strands" and its raw rolls, tab "remembrance data"; links
    /// in PR #2151's Sources): min 10, max 100, mean 41.6, quartiles 26/39/55. ESTIMATED: the formula, a normal of
    /// mean 35 and deviation 25 rounded and redrawn outside 10-100 (proposed in the post's comments; it matches
    /// every 5-strand bucket of the data within sampling noise).</summary>
    public static Item? Remembrance(Item item, ItemCatalog.BaseType type, Random random) =>
        Remembrance(item, type, random, null);

    public static Item? Remembrance(Item item, ItemCatalog.BaseType type, Random random, ModCatalog? mods) =>
        item.Rarity == ItemRarity.Normal
        && !(mods is null ? item.Corrupted : ItemModStats.IsLockedByCorruption(item, mods))
        && !item.Mirrored && !type.Unmodifiable
        && item.Components.Contains("Mods")
        && (type.Components.Contains("Weapon") || type.Components.Contains("Armour")
            || type.Class is "Amulet" or "Ring" or "Belt" or "Quiver")
            ? item with { MemoryStrands = RollRemembranceStrands(random) } : null;

    internal static bool MemoryStrandEquipment(ItemCatalog.BaseType type) =>
        !type.Unmodifiable && (type.Components.Contains("Weapon") || type.Components.Contains("Armour")
            || type.Class is "Amulet" or "Ring" or "Belt" or "Quiver");

    static byte RollRemembranceStrands(Random random)
    {
        while (true)
        {
            // Box-Muller: a standard normal from two uniforms (1 - NextDouble() is never 0).
            double normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            double strands = Math.Round(35 + 25 * normal);
            if (strands is >= 10 and <= 100) return (byte)strands;
        }
    }

    public static bool IsResonatorAction(string? action) =>
        action is "delve_currency_reroll" or "delve_currency_upgrade";

    public static bool Recognizes(ItemCatalog items, ItemCatalog.BaseType type, bool essence = false) =>
        essence || HandlesAction(items.CurrencyAction(type))
        || type.Id is "Metadata/Items/Currency/CurrencyIdentification" or ChromaticOrb or JewellersOrb or OrbOfFusing
            or OrbOfAlchemy or ChaosOrb or DivineOrb or BlessedOrb or OrbOfScouring or OrbOfTransmutation
            or OrbOfAlteration or OrbOfAugmentation or RegalOrb or ExaltedOrb or OrbOfAnnulment or AncientOrb
            or FoulbornOrbOfAugmentation or FoulbornRegalOrb or FoulbornExaltedOrb
            or ArmourersScrap or SacredOrb or BlacksmithsWhetstone or OrbOfChance or VaalOrb or GlassblowersBauble
            or GemcuttersPrism or FacetorsLens or FracturingOrb or CartographersChisel or EldritchChaosOrb or EldritchExaltedOrb
            or EldritchAnnulmentOrb or OrbOfBinding or OrbOfUnmaking or OrbOfRemembrance or OrbOfConflict or OrbOfDominance
            or TaintedChaosOrb or TaintedExaltedOrb or TaintedChromaticOrb or TaintedOrbOfFusing or TaintedJewellersOrb
            or TaintedArmourersScrap or TaintedBlacksmithsWhetstone or TaintedCatalyst or TaintedMythicOrb or TaintedDivineTeardrop
            or LesserEldritchIchor or GreaterEldritchIchor or GrandEldritchIchor or ExceptionalEldritchIchor
            or LesserEldritchEmber or GreaterEldritchEmber or GrandEldritchEmber or ExceptionalEldritchEmber
            or FlaskEnchantments.Enkindling or FlaskEnchantments.Instilling;

    static int? ActionTier(string action, string prefix) =>
        action.StartsWith(prefix, StringComparison.Ordinal)
        && int.TryParse(action[prefix.Length..], out int n) && n > 0 ? n : null;

    /// <summary>Apply a CurrencyItems.Action. True when this action is implemented (the item may still be null because
    /// the target was refused). Id constants stay only as a fallback when the table has no Action. No league limits;
    /// the overload with <see cref="LeagueRules"/> applies them.</summary>
    public static bool TryAction(ItemCatalog items, ItemRolls rolls, Item target, ItemCatalog.BaseType currency,
        Random random, out Item? result, UniqueCatalog.StatRoll? uniqueRolls = null)
        => TryAction(items, rolls, target, currency, random, out result, uniqueRolls, null);

    /// <summary>The TryAction above with the character's league rules <paramref name="league"/>, for currencies that
    /// create a gem (null: no league limits). A separate overload so mods compiled against the one above keep
    /// binding.</summary>
    public static bool TryAction(ItemCatalog items, ItemRolls rolls, Item target, ItemCatalog.BaseType currency,
        Random random, out Item? result, UniqueCatalog.StatRoll? uniqueRolls, LeagueRules? league)
    {
        result = null;
        if (items.CurrencyAction(currency) is not { } action || !HandlesAction(action)) return false;
        var targetType = items.ByHash(target.TypeHash);
        result = action switch
        {
            "identify" => target.Identified || !target.Components.Contains("Mods") ? null : target with { Identified = true },
            "add_map_alt_quality" => targetType is not null && items.AlternateQualityOf(currency) is byte qualityType
                ? Chisel(target, targetType, qualityType) : null,
            "add_jewellery_quality" => targetType is not null && items.AlternateQualityOf(currency) is byte catalystType
                ? Catalyst(target, targetType, catalystType, items.Mods, random) : null,
            "add_random_jewellery_quality" => targetType is not null && target.Corrupted && !target.Mirrored
                ? RandomJewelleryQuality(target, targetType, items.JewelleryCatalystTypes, random, items.Mods) : null,
            "add_armour_quality" => ArmourerScrap(target, random, items.Mods),
            "add_weapon_quality" => Whetstone(target, random, items.Mods),
            "add_flask_quality" => Glassblower(target, random, items.Mods),
            "add_gem_quality" => Gemcutter(target),
            "reroll_basic_gem" => targetType is not null ? GemcuttersLens(items, target, targetType, random, league) : null,
            "corrupt_item" or "special_corrupt_item" => targetType is not null
                ? Vaal(target, targetType, items.Requirements(targetType), rolls, random) : null,
            "reroll" => Chaos(target, rolls, random),
            "transmute_to_magic" => Transmutation(target, rolls, random),
            "transmute_to_rare" => Alchemy(target, rolls, random),
            "transmute_to_random" => Chance(target, rolls, random),
            "add_mod_to_magic" => Augmentation(target, rolls, random),
            "reroll_magic" => Alteration(target, rolls, random),
            "convert_to_normal" => Scouring(target, rolls),
            "add_mod_to_rare" => Exalted(target, rolls, random),
            "upgrade_magic_to_rare" => Regal(target, rolls, random),
            "mutated_add_mod_to_magic" => FoulbornAugmentation(target, rolls, random),
            "mutated_upgrade_magic_to_rare" => FoulbornRegal(target, rolls, random),
            "mutated_add_mod_to_rare" => FoulbornExalted(target, rolls, random),
            "reroll_socket_colours" => targetType is not null
                ? Chromatic(target, items.Requirements(targetType), random) : null,
            "reroll_socket_links" => targetType is not null ? Fusing(target, targetType, random) : null,
            "reroll_socket_numbers" => targetType is not null ? Jewellers(target, targetType, random) : null,
            "reroll_mod_values" => rolls.Reforge(target, random, uniqueRolls),
            "reroll_implicit_mod" => rolls.Bless(target, random, uniqueRolls),
            "reroll_variable_defences" => targetType is not null
                ? Sacred(target, items.Defences(targetType), random, items.Mods) : null,
            "remove_random_mod" => Annulment(target, rolls, random),
            "conflict_orb" => Conflict(target, rolls, random),
            "apply_zana_influence" => targetType is not null ? Remembrance(target, targetType, random, items.Mods) : null,
            "reroll_rare_eldritch" => EldritchChaos(target, rolls, random),
            "add_mod_to_rare_eldritch" => EldritchExalted(target, rolls, random),
            "remove_random_mod_eldritch" => EldritchAnnulment(target, rolls, random),
            "fracture_random_mod" => Fracture(target, rolls, random),
            "add_flask_seal" or "add_flask_injector" => targetType is not null
                ? FlaskEnchantments.Apply(target, targetType, items.Mods, action == "add_flask_injector", random) : null,
            _ when ActionTier(action, "add_cleansing_fire_implicit_") is int ember && targetType is not null =>
                EldritchEmber(target, targetType, ember, rolls, random),
            _ when ActionTier(action, "add_great_tangle_implicit_") is int ichor && targetType is not null =>
                EldritchIchor(target, targetType, ichor, rolls, random),
            _ => null,
        };
        return true;
    }

    /// <summary>A map item: the Map or MapKey component (and the ItemClasses Id as fallback), so a new generic key
    /// base is admitted without naming each map.</summary>
    public static bool IsMap(ItemCatalog.BaseType type) =>
        type.Components.Contains("Map") || type.Components.Contains("MapKey")
        || type.Class is MapDevice.MapClass or MapDevice.MapKeyClass;

    public static bool IsMap(Item item, ItemCatalog.BaseType type) =>
        item.Components.Contains("Map") || item.Components.Contains("MapKey") || IsMap(type);

    /// <summary>An Expedition Logbook item: the ExpeditionSaga component or ExpeditionLogbook item class.</summary>
    public static bool IsExpeditionLogbook(ItemCatalog.BaseType type) =>
        type.Components.Contains("ExpeditionSaga") || type.Class == "ExpeditionLogbook";

    public static bool IsExpeditionLogbook(Item item, ItemCatalog.BaseType type) =>
        item.Components.Contains("ExpeditionSaga") || IsExpeditionLogbook(type);

    /// <summary>Any map quality chisel (CurrencyItems Action add_map_alt_quality): 20% quality of that
    /// AlternateQualityTypes row, up to 20%. A different type replaces the old one. Refused for non-maps, or at 20% of
    /// the same type.</summary>
    public static Item? Chisel(Item item, ItemCatalog.BaseType type, byte qualityType) =>
        !IsMap(item, type) || item.Corrupted || item.Mirrored ? null
        : item.Quality >= MaximumQuality && item.AlternateQualityType == qualityType ? null
        : item with
        {
            Quality = item.Quality >= MaximumQuality ? item.Quality : (byte)MaximumQuality,
            AlternateQualityType = qualityType,
        };

    /// <summary>Whether the base type is jewellery (ring, amulet or belt) that accepts Catalysts.</summary>
    public static bool IsJewellery(ItemCatalog.BaseType type) =>
        type.Class is "Ring" or "Amulet" or "Belt";

    // The signature compiled mods call, from before mods.
    public static Item? Catalyst(Item item, ItemCatalog.BaseType type, byte qualityType) => Catalyst(item, type, qualityType, null);

    // The signature compiled mods call, from before the item-level gain.
    public static Item? Catalyst(Item item, ItemCatalog.BaseType type, byte qualityType, ModCatalog? mods) =>
        Catalyst(item, type, qualityType, mods, Random.Shared);

    /// <summary>Any jewellery Catalyst (CurrencyItems Action add_jewellery_quality): adds quality to a ring, amulet or
    /// belt by item level, as the other quality currencies since 3.25 (poewiki's Quality "Amount" table; 1% on a
    /// unique), up to the item's maximum quality (<see cref="MaximumQualityOf"/>, 20%). Switching to a different
    /// catalyst type replaces the old quality type and starts from the new gain. Refused on corrupted, mirrored or
    /// non-jewellery items, or when already at the maximum of the same catalyst type.</summary>
    public static Item? Catalyst(Item item, ItemCatalog.BaseType type, byte qualityType, ModCatalog? mods, Random random)
    {
        bool lockedByCorruption = mods is null ? item.Corrupted : ItemModStats.IsLockedByCorruption(item, mods);
        if (!IsJewellery(type) || !item.Components.Contains("Mods") || lockedByCorruption || item.Mirrored) return null;
        int maximum = MaximumQualityOf(item, mods ?? Program.Items?.Mods);
        if (item.AlternateQualityType == qualityType && item.Quality >= maximum) return null;
        int gain = QualityGain(item, random);
        int start = item.AlternateQualityType == qualityType ? item.Quality : 0;
        return item with
        {
            Quality = (byte)Math.Min(maximum, start + gain),
            AlternateQualityType = qualityType,
        };
    }

    // The signature compiled mods call, from before the item's maximum quality.
    public static Item? RandomJewelleryQuality(Item item, ItemCatalog.BaseType type, IReadOnlyList<byte> catalystTypes, Random random) =>
        RandomJewelleryQuality(item, type, catalystTypes, random, Program.Items?.Mods);

    /// <summary>Tainted Catalyst (add_random_jewellery_quality): applies a random catalyst quality type and random
    /// quality, from 1% to the item's maximum quality (<see cref="MaximumQualityOf"/>: 20%, Ixchel's Temptation
    /// 200%), to a corrupted ring, amulet or belt.</summary>
    public static Item? RandomJewelleryQuality(Item item, ItemCatalog.BaseType type, IReadOnlyList<byte> catalystTypes,
        Random random, ModCatalog? mods) =>
        !IsJewellery(type) || !item.Components.Contains("Mods") || item.Mirrored || catalystTypes.Count == 0 ? null
            : item with
            {
                AlternateQualityType = catalystTypes[random.Next(catalystTypes.Count)],
                Quality = (byte)random.Next(1, MaximumQualityOf(item, mods) + 1),
            };

    public const string GlassblowersBauble = "Metadata/Items/Currency/CurrencyFlaskQuality";

    // The signature compiled mods call, from before the item's maximum quality.
    public static Item? Glassblower(Item item, Random? random = null) => Glassblower(item, random, Program.Items?.Mods);

    public static Item? Glassblower(Item item, Random? random, ModCatalog? mods) =>
        AddQuality(item, item.Components.Contains("Tincture") ? "Tincture" : "Flask",
            QualityGain(item, random ?? Random.Shared), mods);

    public const string FracturingOrb = "Metadata/Items/Currency/CurrencyFractureRare";

    /// <summary>Hinekora's Lock: puts an item into the foreseeing state (ItemRolls.ApplyLock).</summary>
    public const string HinekorasLock = "Metadata/Items/Currency/CurrencyHinekorasLock";

    /// <summary>Fracturing Orb (as the official one): a rare item with at least four explicit mods, not corrupted,
    /// mirrored or fractured yet, on a base and class the game allows to fracture, has one random explicit mod
    /// fractured: it moves to the front of the explicits and from then on no currency removes or changes it (Scouring,
    /// Chaos, Annulment, Divine, Vaal …).</summary>
    public static Item? Fracture(Item item, ItemRolls rolls, Random random) => rolls.Fracture(item, random);

    public const string MirrorOfKalandra = "Metadata/Items/Currency/CurrencyDuplicate";

    /// <inheritdoc cref="ItemRolls.Mirror"/>
    public static Item? Mirror(Item item, ItemRolls rolls) => rolls.Mirror(item);

    /// <summary>Reflecting Mist: a rare ring or amulet becomes two mirrored copies with opposite, scaled mods (ItemRolls.Reflect).</summary>
    public const string ReflectingMist = "Metadata/Items/Currency/ReflectiveMist";

    public const string GemcuttersPrism = "Metadata/Items/Currency/CurrencyGemQuality";

    /// <summary>Gemcutter's Prism: +1% quality on a gem (active or support) that is not corrupted, up to 20%. Refused for
    /// other items, corrupted gems or at 20%.</summary>
    public static Item? Gemcutter(Item item) =>
        !item.Components.Contains("SkillGem") || !item.Components.Contains("Quality") || item.Corrupted || item.Quality >= MaximumQuality ? null
            : item with { Quality = (byte)(item.Quality + 1) };

    /// <summary>Gemcutters Lens (CurrencyItems action reroll_basic_gem: "Changes a Support or Skill Gem into another of the
    /// same type / Retains Gem Level, Quality and Experience"): an uncorrupted, unmirrored ordinary gem becomes a random
    /// other ordinary gem of the same kind (support or skill) and colour, as its normal variant. The pool is the gems a
    /// player can obtain (<see cref="GemSources.DropPool"/>: no Graft, item-granted, legacy or placeholder rows) that are
    /// not Vaal, Awakened or exceptional (white gems and gems that stop below level 20 included); quality is kept, the level
    /// too, capped at the new gem's maximum, and the experience when it gives that level in the new gem. The result is never
    /// a gem the character's league does not allow (<see cref="LeagueRules.AllowsGemBase"/>, as its gem drops; null: no
    /// league limits); refused when no gem is left.</summary>
    public static Item? GemcuttersLens(ItemCatalog items, Item item, ItemCatalog.BaseType type, Random random)
        => GemcuttersLens(items, item, type, random, null);

    /// <summary><see cref="GemcuttersLens(ItemCatalog, Item, ItemCatalog.BaseType, Random)"/> with the league's gem
    /// limits (a separate overload so mods compiled against the one without keep binding).</summary>
    public static Item? GemcuttersLens(ItemCatalog items, Item item, ItemCatalog.BaseType type, Random random,
        LeagueRules? league)
    {
        if (item.Corrupted || item.Mirrored || items.Gem(type) is not { } gem) return null;
        var all = GemcuttersLensPool(items, gem.IsSupport);
        if (!all.Any(t => t.Name == type.Name)) return null; // only an ordinary obtainable gem, not a Graft or Vaal one
        // "Of the same type": the wiki's example is a strength skill gem staying a strength skill gem, so same colour too.
        var pool = all.Where(t => t.Name != type.Name && items.Gem(t)!.Colour == gem.Colour
            && league?.AllowsGemBase(t.Id) != false).ToList();
        if (pool.Count == 0) return null;
        var target = pool[random.Next(pool.Count)];
        var targetGem = items.Gem(target)!;
        int level = Math.Min(gem.Level(item.GemExperience), targetGem.MaxLevel);
        return item with
        {
            TypeHash = target.Hash, Components = target.Components, VisualIdentity = target.VisualIdentity, GemVariant = 0,
            GemExperience = targetGem.Level(item.GemExperience) == level ? item.GemExperience : targetGem.ExperienceFor(level),
            // The text keeps only level, quality and experience: the old gem's skin, skill-bar binding and alternate
            // quality belong to the old gem (as the Recombinator drops a skin transfer).
            SkinTransferSource = null, SkillBarGemId = null, AlternateQualityType = null,
        };
    }

    /// <summary>The gems a Gemcutters Lens can turn a support (or skill) gem into, one per name.</summary>
    public static IReadOnlyList<ItemCatalog.BaseType> GemcuttersLensPool(ItemCatalog items, bool support)
    {
        var key = (items, items.Revision, GameData.Current.Revision, GemSources.Revision);
        if (Volatile.Read(ref lensPools) is not { } cached || cached.Key != key)
        {
            var rows = GemSources.DropPool(items);
            List<ItemCatalog.BaseType> Of(bool s) => [.. rows.Select(items.Row).OfType<ItemCatalog.BaseType>()
                .Where(t => t.Supported && t.DropLevel > 0 && !ItemCatalog.IsLegacyGemTwin(t.Id) && items.Gem(t) is { } g && g.IsSupport == s
                    && IsBasicGem(g))
                .OrderBy(t => t.Row).DistinctBy(t => t.Name)];
            Volatile.Write(ref lensPools, cached = new(key, Of(false), Of(true)));
        }
        return support ? cached.Supports : cached.Skills;
    }

    // The Lens pools for one catalog revision, game data revision and gem overlay revision (GemSources.DropPool reads tables).
    sealed record LensPools((ItemCatalog, long, int, long) Key, List<ItemCatalog.BaseType> Skills, List<ItemCatalog.BaseType> Supports);
    static LensPools? lensPools;

    // Exceptional and Awakened: the client refuses them as Lens targets (gem tags exceptional/awakened); Vaal gems are corrupted;
    // a first variant that cannot be created is a placeholder row.
    static bool IsBasicGem(ItemCatalog.GemType g) => !g.IsVaalOrAwakened && !g.IsAwakened && !g.IsExceptional && g.Variants is [{ Creatable: true }, ..];

    public const string FacetorsLens = "Metadata/Items/Currency/CurrencyAddGemExperience";

    /// <summary>Facetor's Lens: adds its stored experience (<paramref name="storedExperience"/>) to a non-corrupted,
    /// non-mirrored skill gem that has not yet reached its maximum level experience cap.</summary>
    public static Item? ApplyFacetorsLens(Item target, ItemCatalog.GemType? gem, int storedExperience)
    {
        if (storedExperience <= 0 || gem is null || !target.Components.Contains("SkillGem") || target.Corrupted || target.Mirrored)
            return null;
        int maxXp = gem.ExperienceFor(gem.MaxLevel);
        if (maxXp <= 0 || target.GemExperience < 0 || target.GemExperience >= maxXp) return null;
        long next = Math.Min((long)maxXp, (long)target.GemExperience + storedExperience);
        return target with { GemExperience = (int)next };
    }

    public const string OrbOfChance = "Metadata/Items/Currency/CurrencyUpgradeRandomly";

    /// <summary>Orb of Chance, the documented LocalExile rule (not the official unique outcome table): a modifiable
    /// normal non-magic-only item becomes rare (30%: 4-6 affixes and a rare name) or magic (2-4 affixes, at most
    /// two of each kind), identified. Flasks/tinctures, corrupted/mirrored/unsupported/unmodifiable targets and empty
    /// pools are refused before the inventory handler spends an orb.</summary>
    public static Item? Chance(Item item, ItemRolls rolls, Random random) => rolls.Chance(item, random);

    public const string BlacksmithsWhetstone = "Metadata/Items/Currency/CurrencyWeaponQuality";

    // The signature compiled mods call, from before the item's maximum quality.
    public static Item? Whetstone(Item item, Random? random = null) => Whetstone(item, random, Program.Items?.Mods);

    public static Item? Whetstone(Item item, Random? random, ModCatalog? mods) =>
        AddQuality(item, "Weapon", QualityGain(item, random ?? Random.Shared), mods);

    /// <summary>Orb of Alchemy: a modifiable normal item becomes an identified rare one with 4-6 new weighted
    /// affixes (CoE's 2/3, 1/4, 1/12) and a rare name. Flasks are magic-only; unknown/unmodifiable bases, non-normal
    /// items and empty pools are refused before the inventory handler spends an orb.</summary>
    public static Item? Alchemy(Item item, ItemRolls rolls, Random random) => rolls.Alchemy(item, random);

    // Kept with its earlier signature for compiled mods. Memory Strands are the caller's wrapper's concern:
    // the crafting entry points wrap the effect in MemoryStrands.Craft.
    public static Item? Chaos(Item item, ItemRolls rolls, Random random) => rolls.Chaos(item, random, false);

    /// <summary>Chaos Orb: a modifiable rare item gets all unprotected explicit affixes rerolled (4-6 new ones, new
    /// tiers and values) and a new rare name; implicits stay. Flasks are magic-only; non-rare items, unknown/
    /// unmodifiable bases and empty pools are refused before the inventory handler spends an orb.</summary>
    public static Item? Chaos(Item item, ItemRolls rolls, Random random, bool ignoreUnmodifiable) =>
        rolls.Chaos(item, random, ignoreUnmodifiable);

    /// <summary>Change only links; socket colours, gems and all other properties stay intact.</summary>
    public static Item? Fusing(Item item, ItemCatalog.BaseType type, Random random)
    {
        int count = item.Sockets.Count;
        if (count < 2 || count > 6 || count > SocketCapacity(item, type)) return null;
        if (ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalAllSocketsLinked) != 0) return null;
        if (item.Sockets.Any(s => s.Gem is not null)) return null;
        IReadOnlyList<byte> old = item.Links ?? [.. Enumerable.Repeat((byte)1, count)];
        int abyssCount = item.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        // Small fully linked items can be unlinked; protect completed five- and six-socket items (accounting for Abyss sockets).
        if (old.Count - abyssCount < 2 && (count >= 5 || count == 1)) return null;

        // At most 32 possible partitions. Weight by the largest linked group, then divide that weight among
        // its layouts. These are initial server weights, not recovered official probabilities.
        double[] weights = [0, 500, 3500, 4500, 1400, 90, 10];
        var layouts = new List<byte[]>();
        int[] sizes = new int[7];
        int blockedEdges = 0;
        for (int edge = 0; edge < count - 1; edge++)
            if (item.Sockets[edge].Colour == SocketColour.Abyss || item.Sockets[edge + 1].Colour == SocketColour.Abyss)
                blockedEdges |= 1 << edge;
        for (int mask = 0; mask < 1 << (count - 1); mask++)
        {
            if ((mask & blockedEdges) != 0) continue;
            var groups = new List<byte> { 1 };
            for (int edge = 0; edge < count - 1; edge++)
                if ((mask & (1 << edge)) != 0) groups[^1]++;
                else groups.Add(1);
            var layout = groups.ToArray();
            layouts.Add(layout);
            sizes[layout.Max()]++;
        }
        double qualityBonus = 1.0 + item.Quality / 100.0;
        int boostedMinLink = Math.Min(count, 5);
        var choices = layouts.Where(g => !g.SequenceEqual(old)).Select(g =>
        {
            byte largest = g.Max();
            double weight = weights[largest] / sizes[largest];
            if (largest >= boostedMinLink) weight *= qualityBonus;
            return (Links: g, Weight: weight);
        }).ToArray();
        if (choices.Length == 0) return null;
        double roll = random.NextDouble() * choices.Sum(c => c.Weight);
        foreach (var choice in choices)
        {
            roll -= choice.Weight;
            if (roll < 0) return item with { Links = choice.Links };
        }
        return item with { Links = choices[^1].Links };
    }

    // Retail item-level socket caps: 2 at ilvl 1, 3 at ilvl 2+, 4 at ilvl 25+, 5 at ilvl 35+, 6 at ilvl 50+.
    public static int MaximumSockets(Item item, ItemCatalog.BaseType type)
    {
        int levelLimit = item.ItemLevel >= 50 ? 6 : item.ItemLevel >= 35 ? 5 : item.ItemLevel >= 25 ? 4 : item.ItemLevel >= 2 ? 3 : 2;
        // The item's own local maximum-sockets modifier (a Heist enchant's -3) lowers the base's capacity, not the
        // item-level limit: a six-socket base at item level 30 with -3 keeps three.
        int capacity = LocalSocketCapacity(item, type);
        return capacity == 0 ? 0 : Math.Min(capacity, levelLimit);
    }

    /// <summary>The base's socket capacity plus the item's own local maximum-sockets modifier (a Heist enchant's -3), never
    /// below one socket; the item-level limit of <see cref="MaximumSockets"/> is left out.</summary>
    public static int LocalSocketCapacity(Item item, ItemCatalog.BaseType type, ModCatalog? mods = null)
    {
        int capacity = SocketCapacity(item, type);
        return capacity == 0 ? 0 : Math.Max(1, capacity + ItemModStats.LocalValue(item, mods ?? Program.Items.Mods, Stat.LocalMaximumSocketsPlus));
    }

    public static int SocketCapacity(Item item, ItemCatalog.BaseType type)
    {
        if (!item.Components.Contains("Sockets") || !type.Components.Contains("Sockets")) return 0;
        // The class setting is the cap, not the inventory cell count: a wand is 1x3 cells but may be given six
        // sockets by the setting, as the old Game_SOCKET_CAPACITY dev flag already allowed. The client accepts it.
        return type.HasOneSocket ? Math.Max(1, item.Sockets.Count) : SystemSettings.Default.SocketMax(type.Class);
    }

    /// <summary>Reroll the socket count and link groups. Refused targets spend no currency. 3.29: only the sockets the
    /// reroll adds are white; sockets that stay keep their colours (13-items.md, "Socket colours (3.29)").</summary>
    public static Item? Jewellers(Item item, ItemCatalog.BaseType type, Random random)
    {
        int max = MaximumSockets(item, type);
        if (max == 0 || item.Sockets.Count >= max || item.Sockets.Any(s => s.Gem is not null)) return null;
        double qualityBonus = 1.0 + item.Quality / 100.0;
        int boostedMinSockets = Math.Min(max, 5);
        (int Count, double Weight)[] choices = [(1, 50), (2, 120), (3, 100), (4, 30), (5, 5), (6, 1)];
        var abyss = item.Sockets.Where(s => s.Colour == SocketColour.Abyss).ToArray();
        if (abyss.Length > 0 && ItemModStats.Local(item, Program.Items.Mods).ContainsKey(Stat.LocalCannotHaveNonAbyssalSockets))
            return null;
        var ordinary = item.Sockets.Where(s => s.Colour != SocketColour.Abyss).ToArray();
        var allowed = choices.Where(c => c.Count >= abyss.Length && c.Count <= max && c.Count != item.Sockets.Count)
            .Select(c => (c.Count, Weight: c.Count >= boostedMinSockets ? c.Weight * qualityBonus : c.Weight)).ToArray();
        if (allowed.Length == 0) return null;
        double roll = random.NextDouble() * allowed.Sum(c => c.Weight);
        int count = allowed[^1].Count;
        foreach (var choice in allowed)
        {
            if (roll < choice.Weight) { count = choice.Count; break; }
            roll -= choice.Weight;
        }
        int ordinaryCount = count - abyss.Length;
        var sockets = new List<ItemSocket>(count);
        for (int i = 0; i < count; i++)
        {
            bool isAbyss = i >= ordinaryCount;
            sockets.Add(isAbyss ? abyss[i - ordinaryCount] : i < ordinary.Length ? ordinary[i]
                : new(NewSocketColour(item, Program.Items, type, random)));
        }
        // An item with "all sockets linked" keeps its ordinary sockets in one group.
        var links = new List<byte>(ItemModStats.LocalValue(item, Program.Items.Mods, Stat.LocalAllSocketsLinked) != 0
            ? ordinaryCount > 0 ? [(byte)ordinaryCount] : [] : ItemCatalog.RollSocketLinks(ordinaryCount, random));
        for (int i = 0; i < abyss.Length; i++) links.Add(1);
        return item with { Sockets = sockets, Links = links };
    }

    public static SocketColour NewSocketColour(Item item, ItemCatalog catalog, ItemCatalog.BaseType type, Random random) =>
        item.Rarity == ItemRarity.Unique && ItemModStats.Local(item, catalog.Mods).GetValueOrDefault(Stat.LocalSocketsCannotBeWhite) > 0
            ? AllowedColour(item, catalog.Mods, catalog.Requirements(type), random) : SocketColour.White;

    /// <summary>Whether the item's local modifiers forbid sockets of this colour (local_cannot_have_red/green/blue_sockets).</summary>
    public static bool ColourBanned(Item item, ModCatalog mods, SocketColour colour)
    {
        uint stat = colour switch
        {
            SocketColour.Red => Stat.LocalCannotHaveRedSockets, SocketColour.Green => Stat.LocalCannotHaveGreenSockets,
            SocketColour.Blue => Stat.LocalCannotHaveBlueSockets, _ => 0,
        };
        return stat != 0 && ItemModStats.LocalValue(item, mods, stat) != 0;
    }

    /// <summary>A forced colour (<see cref="SocketColours.Colour"/>) drawn deterministically from the RGB colours the
    /// item allows; when it bans every colour the draw stands.</summary>
    public static SocketColour AllowedColour(Item item, ModCatalog mods, (int Str, int Dex, int Int) requirements, Random random)
    {
        int r = ColourBanned(item, mods, SocketColour.Red) ? 0 : requirements.Str + SocketColours.AttributeWeight;
        int g = ColourBanned(item, mods, SocketColour.Green) ? 0 : requirements.Dex + SocketColours.AttributeWeight;
        int b = ColourBanned(item, mods, SocketColour.Blue) ? 0 : requirements.Int + SocketColours.AttributeWeight;
        int total = r + g + b;
        if (total <= 0) return SocketColours.Colour(requirements, random);
        int value = random.Next(total);
        return value < r ? SocketColour.Red : value < r + g ? SocketColour.Green : SocketColour.Blue;
    }

    /// <summary>A Chromatic Orb roll for a socket that is not forced to a colour: white, or one of the item's allowed
    /// RGB colours drawn deterministically.</summary>
    public static SocketColour RollAllowed(Item item, ModCatalog mods, (int Str, int Dex, int Int) requirements, Random random)
    {
        bool noWhite = item.Rarity == ItemRarity.Unique
            && ItemModStats.LocalValue(item, mods, Stat.LocalSocketsCannotBeWhite) > 0;
        return noWhite || random.NextDouble() < SocketColours.NonWhiteChance(item.ItemLevel, item.Quality, chromatic: true)
            ? AllowedColour(item, mods, requirements, random) : SocketColour.White;
    }

    /// <summary>
    /// Chromatic Orb (3.29): one socket is forced non-white, the rest roll normally (white, or a colour at the item's
    /// chance, which the item's quality raises). Gems and links stay.
    /// </summary>
    public static Item? Chromatic(Item item, (int Str, int Dex, int Int) requirements, Random random)
    {
        var ordinary = Enumerable.Range(0, item.Sockets.Count).Where(i => item.Sockets[i].Colour != SocketColour.Abyss).ToArray();
        if (ordinary.Length == 0) return null;
        int forced = ordinary[random.Next(ordinary.Length)];
        var mods = Program.Items.Mods;
        var sockets = item.Sockets.Select((socket, i) => socket.Colour == SocketColour.Abyss ? socket : socket with
        {
            Colour = i == forced ? AllowedColour(item, mods, requirements, random)
                : RollAllowed(item, mods, requirements, random),
        }).ToArray();
        return item with { Sockets = sockets };
    }

    sealed record DelveFossilModifier(
        int BaseRow,
        IReadOnlyList<int> AddedModRows,
        IReadOnlyList<int> ForcedModRows,
        IReadOnlyList<int> SellPriceModRows,
        IReadOnlyList<(string Tag, int Percent)> Weights,
        IReadOnlySet<string> AllowedTags,
        IReadOnlySet<string> ForbiddenTags,
        bool HasLuckyRolls,
        bool CorruptWithImplicit,
        bool RandomFossil,
        bool NoTaglessMods,
        bool FractureRandomMod,
        int CorruptedEssenceChance);

    sealed record DelveTableCache(
        Dictionary<int, DelveFossilModifier> ByBaseRow,
        IReadOnlyList<DelveFossilModifier> RandomOutcomes,
        Dictionary<string, List<int>> CorruptedEssenceModsByClass);

    static DelveTableCache _delveTables = new([], [], []);

    /// <summary>Builds the Delve fossil crafting lookup tables once at Gateway startup (<see cref="WorldLoader"/>).</summary>
    public static void LoadGameData() => _delveTables = LoadDelveTables();

    /// <summary>The Essences.dat column that holds the modifier an essence guarantees on each item class (the crafter
    /// catalog reads it too: <see cref="EssenceClasses"/>).</summary>
    internal static readonly IReadOnlyDictionary<string, string> EssenceClassColumns = new Dictionary<string, string>
    {
        ["Helmet"] = "Helmet_ModsKey", ["Body Armour"] = "BodyArmour_ModsKey",
        ["Boots"] = "Boots_ModsKey", ["Gloves"] = "Gloves_ModsKey", ["Bow"] = "Bow_ModsKey",
        ["Wand"] = "Wand_ModsKey", ["Staff"] = "Staff_ModsKey", ["Warstaff"] = "Staff_ModsKey",
        ["Two Hand Sword"] = "TwoHandSword_ModsKey", ["Two Hand Axe"] = "TwoHandAxe_ModsKey",
        ["Two Hand Mace"] = "TwoHandMace_ModsKey", ["Claw"] = "Claw_ModsKey",
        ["Dagger"] = "Dagger_ModsKey", ["Rune Dagger"] = "Dagger_ModsKey",
        ["One Hand Sword"] = "OneHandSword_ModsKey", ["Thrusting One Hand Sword"] = "OneHandThrustingSword_ModsKey",
        ["One Hand Axe"] = "OneHandAxe_ModsKey", ["One Hand Mace"] = "OneHandMace_ModsKey",
        ["Sceptre"] = "Sceptre_ModsKey", ["Belt"] = "Belt_ModsKey", ["Amulet"] = "Amulet_ModsKey",
        ["Ring"] = "Ring_ModsKey", ["Shield"] = "Shield_ModsKey", ["Quiver"] = "Display_Quiver_ModsKey",
    };

    static DelveTableCache LoadDelveTables()
    {
        var byBaseRow = new Dictionary<int, DelveFossilModifier>();
        var randomOutcomes = new List<DelveFossilModifier>();
        var corruptedByClass = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        if (!ClientTables.Has("DelveCraftingModifiers") || !ClientTables.Has("Tags"))
            return new(byBaseRow, randomOutcomes, corruptedByClass);

        string[] tags = [.. ClientTables.Table("Tags").Select(r => r.Text("Id") ?? "")];
        string[] delveTags = ClientTables.Has("DelveCraftingTags")
            ? [.. ClientTables.Table("DelveCraftingTags").Select(r => r.Int("TagsKey") is int k && k >= 0 && k < tags.Length ? tags[k] : "")]
            : [];
        string[] baseIds = ClientTables.Has("BaseItemTypes")
            ? [.. ClientTables.Table("BaseItemTypes").Select(r => r.Text("Id") ?? "")]
            : [];

        HashSet<string> ReadDelveTags(ClientRow row, string col)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (int idx in row.Ints(col))
                if (idx >= 0 && idx < delveTags.Length && delveTags[idx].Length > 0)
                    set.Add(delveTags[idx]);
            return set;
        }

        foreach (var row in ClientTables.Table("DelveCraftingModifiers"))
        {
            int baseRow = row.Int("BaseItemTypesKey");
            var weights = new List<(string Tag, int Percent)>();
            void AddWeights(string keysCol, string valsCol)
            {
                int[] keys = row.Ints(keysCol);
                int[] vals = row.Ints(valsCol);
                int n = Math.Min(keys.Length, vals.Length);
                for (int i = 0; i < n; i++)
                    if (keys[i] >= 0 && keys[i] < tags.Length && tags[keys[i]].Length > 0)
                        weights.Add((tags[keys[i]], vals[i]));
            }
            AddWeights("Weight_TagsKeys", "Weight_Values");
            AddWeights("NegativeWeight_TagsKeys", "NegativeWeight_Values");

            var mod = new DelveFossilModifier(
                baseRow,
                [.. row.Ints("AddedModsKeys")],
                [.. row.Ints("ForcedAddModsKeys")],
                [.. row.Ints("SellPrice_ModsKeys")],
                weights,
                ReadDelveTags(row, "AllowedDelveCraftingTagsKeys"),
                ReadDelveTags(row, "ForbiddenDelveCraftingTagsKeys"),
                HasLuckyRolls: row.Bool("HasLuckyRolls"),
                CorruptWithImplicit: row.BoolOrNull("__col17") == true,
                RandomFossil: row.BoolOrNull("__col18") == true,
                NoTaglessMods: row.BoolOrNull("__col21") == true,
                FractureRandomMod: row.BoolOrNull("__col22") == true,
                CorruptedEssenceChance: row.Int("CorruptedEssenceChance"));
            byBaseRow.TryAdd(baseRow, mod);
            if (baseRow >= 0 && baseRow < baseIds.Length
                && baseIds[baseRow].StartsWith("Metadata/Items/Currency/RandomFossilOutcome", StringComparison.Ordinal))
                randomOutcomes.Add(mod);
        }

        if (ClientTables.Has("Essences"))
        {
            foreach (var row in ClientTables.Table("Essences"))
            {
                if (row.Int("Level") != 8) continue;
                foreach (var (itemClass, col) in EssenceClassColumns)
                {
                    if (row.IntOrNull(col) is not int modRow) continue;
                    if (!corruptedByClass.TryGetValue(itemClass, out var list))
                        corruptedByClass[itemClass] = list = [];
                    list.Add(modRow);
                }
            }
        }
        return new(byBaseRow, randomOutcomes, corruptedByClass);
    }

    // One of these mods by spawn weight for the item's tags; uniform when none has a weight (data without weights).
    static ModCatalog.Mod? PickByWeight(ModCatalog.Mod[] mods, IReadOnlySet<string> itemTags, Random random)
    {
        if (mods.Length == 0) return null;
        long total = 0;
        foreach (var m in mods) total += Math.Max(0, m.WeightFor(itemTags));
        if (total <= 0) return mods[random.Next(mods.Length)];
        long pick = random.NextInt64(total);
        foreach (var m in mods)
        {
            long w = Math.Max(0, m.WeightFor(itemTags));
            if (pick < w) return m;
            pick -= w;
        }
        return mods[^1];
    }

    static ItemMod RollResonatorMod(ModCatalog.Mod mod, ModSection section, Random random, bool lucky)
    {
        var first = mod.Roll(section, random);
        if (!lucky || first.Values.Count == 0) return first;
        var second = mod.Roll(section, random);
        var values = new int[first.Values.Count];
        for (int i = 0; i < values.Length; i++)
            values[i] = Math.Abs(second.Values[i]) > Math.Abs(first.Values[i]) ? second.Values[i] : first.Values[i];
        return first with { Values = values };
    }

    /// <summary>True when <paramref name="resonator"/> carries a Fractured Fossil (<c>FractureRandomMod</c>), which
    /// refuses Vestigial items with <c>ItemErrorCannotApplyToVestigialItem</c>.</summary>
    public static bool ResonatorFractures(Item resonator, ItemCatalog items)
    {
        if (items.ByHash(resonator.TypeHash) is not { } resType || !IsResonatorAction(items.CurrencyAction(resType)))
            return false;
        var tables = _delveTables;
        foreach (var socket in resonator.Sockets)
            if (socket.Colour == SocketColour.Delve && socket.Gem is { } fossil
                && items.ByHash(fossil.TypeHash) is { IsFossil: true } fossilType
                && tables.ByBaseRow.TryGetValue(fossilType.Row, out var modifier) && modifier.FractureRandomMod)
                return true;
        return false;
    }

    /// <summary>Filled Delve Resonator (<c>delve_currency_upgrade</c> on normal items, <c>delve_currency_reroll</c> on rare items):
    /// requires every <see cref="SocketColour.Delve"/> socket to hold a distinct Fossil, validates fossil tag restrictions,
    /// applies DelveCraftingModifiers tag weights/blocks/added/forced/special effects, and rolls a Rare item.</summary>
    public static Item? Resonator(Item resonator, Item target, ItemCatalog items, ItemRolls rolls, Random random)
    {
        if (resonator.StackSize != 1 || resonator.Sockets.Count == 0) return null;
        if (items.ByHash(resonator.TypeHash) is not { } resType) return null;
        string? action = items.CurrencyAction(resType);
        if (!IsResonatorAction(action)) return null;
        if (!rolls.Modifiable(target) || target.Components.Contains("Flask") || target.Components.Contains("Tincture")) return null;
        if (action == "delve_currency_upgrade" && target.Rarity != ItemRarity.Normal) return null;
        if (action == "delve_currency_reroll" && target.Rarity != ItemRarity.Rare) return null;
        if (items.ByHash(target.TypeHash) is not { } targetType) return null;

        var tables = _delveTables;
        var seenFossils = new HashSet<uint>();
        var fossils = new List<DelveFossilModifier>(resonator.Sockets.Count);
        foreach (var socket in resonator.Sockets)
        {
            if (socket.Colour != SocketColour.Delve || socket.Gem is not { } fossil) return null;
            if (!seenFossils.Add(fossil.TypeHash)) return null;
            if (items.ByHash(fossil.TypeHash) is not { IsFossil: true } fossilType) return null;
            if (!tables.ByBaseRow.TryGetValue(fossilType.Row, out var modifier)) return null;
            fossils.Add(modifier);
        }

        // Validate item-tag allowances, prohibitions and fracture admission across all socketed fossils.
        bool lucky = false, corruptImplicit = false, noTagless = false, fracture = false;
        int corruptedEssenceChance = 0;
        var extraModifiers = new List<DelveFossilModifier>();
        foreach (var f in fossils)
        {
            if (f.AllowedTags.Count > 0 && !targetType.Tags.Any(f.AllowedTags.Contains)) return null;
            if (f.ForbiddenTags.Count > 0 && targetType.Tags.Any(f.ForbiddenTags.Contains)) return null;
            lucky |= f.HasLuckyRolls;
            corruptImplicit |= f.CorruptWithImplicit;
            noTagless |= f.NoTaglessMods;
            fracture |= f.FractureRandomMod;
            corruptedEssenceChance = Math.Max(corruptedEssenceChance, f.CorruptedEssenceChance);
            if (f.RandomFossil && tables.RandomOutcomes.Count > 0)
            {
                int picks = random.Next(1, 3);
                for (int p = 0; p < picks; p++)
                    extraModifiers.Add(tables.RandomOutcomes[random.Next(tables.RandomOutcomes.Count)]);
            }
        }
        if (fracture && (target.Vestigial || target.FracturedCount > 0 || target.Influences != ItemInfluence.None || target.Synthesised || !targetType.CanBeFractured))
            return null;

        // Each fossil (and each Tangled outcome) weighs a mod once, even when several of its tags match (poewiki
        // "Fossil"): 0 when any matching tag blocks it, else the first matching tag's factor in the fossil's list, whose
        // "more" multipliers come before its "fewer" ones (so Serrated keeps an attack and caster mod at x10).
        // Different fossils combine multiplicatively; the wiki calls that disputed (additive is the other reading).
        var weighers = fossils.Concat(extraModifiers).Where(f => f.Weights.Count > 0).Select(f => f.Weights).ToArray();
        double FossilFactor(IReadOnlySet<string> modTags)
        {
            double mult = 1.0;
            foreach (var weights in weighers)
            {
                double factor = 1.0;
                bool matched = false;
                foreach (var (tag, pct) in weights)
                {
                    if (!modTags.Contains(tag)) continue;
                    if (pct <= 0) return 0;
                    if (!matched) { factor = pct / 100.0; matched = true; }
                }
                mult *= factor;
            }
            return mult;
        }

        var itemTags = rolls.TagsWith(targetType, target.Influences);
        var fractured = target.FracturedIndexes();
        var kept = target.Mods.Where((m, i) => m.Section != ModSection.Explicit || fractured.Contains(i)).ToList();
        var (maxPrefix, maxSuffix) = rolls.RareMaxAffixes(target);
        bool jewel = targetType.Class is "Jewel" or "AbyssJewel";
        int count = targetType.Tags.Contains("map_force_6_mods")
            ? maxPrefix + maxSuffix
            : ItemRolls.RareAffixCount(
                jewel ? (random.Next(20) < 13 ? 3 : 4) : random.Next(12) switch { < 8 => 4, < 11 => 5, _ => 6 },
                maxPrefix, maxSuffix, jewel ? 4 : 6);

        var chosen = new List<ModCatalog.Mod>(count + 2);
        var usedHashes = new HashSet<uint>();
        var usedFamilies = new HashSet<int>();
        int prefixCount = 0, suffixCount = 0;

        void Track(ModCatalog.Mod mod)
        {
            chosen.Add(mod);
            usedHashes.Add(mod.Hash);
            if (mod.GenerationType == ItemRolls.Prefix) prefixCount++;
            else if (mod.GenerationType == ItemRolls.Suffix) suffixCount++;
            for (int i = 0; i < mod.Families.Count; i++) usedFamilies.Add(mod.Families[i]);
        }

        bool Fits(ModCatalog.Mod mod)
        {
            if (mod.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix)) return false;
            if (mod.GenerationType == ItemRolls.Prefix ? prefixCount >= maxPrefix : suffixCount >= maxSuffix) return false;
            if (usedHashes.Contains(mod.Hash)) return false;
            for (int i = 0; i < mod.Families.Count; i++)
                if (usedFamilies.Contains(mod.Families[i])) return false;
            return mod.CanGenerateWith(itemTags, chosen);
        }

        for (int i = 0; i < kept.Count; i++)
            if (kept[i].Section == ModSection.Explicit && items.Mods.ByHash(kept[i].Hash) is { } km)
                Track(km);
        int keptCount = chosen.Count;

        // Forced mods (e.g. Hollow Fossil's Abyssal socket mod).
        foreach (var f in fossils)
        {
            if (f.ForcedModRows.Count == 0) continue;
            var eligibleForced = new List<(ModCatalog.Mod Mod, int Weight)>();
            foreach (int modRow in f.ForcedModRows)
            {
                if (items.Mods.Row(modRow) is not { } m || !Fits(m)) continue;
                if (m.Level > target.ItemLevel || target.ItemLevel > m.MaxLevel) continue;
                int w = m.WeightFor(itemTags);
                if (w > 0) eligibleForced.Add((m, w));
            }
            if (eligibleForced.Count == 0) return null;
            long totalW = eligibleForced.Sum(e => (long)e.Weight);
            long pick = random.NextInt64(totalW);
            ModCatalog.Mod picked = eligibleForced[^1].Mod;
            foreach (var (m, w) in eligibleForced)
            {
                if (pick < w) { picked = m; break; }
                pick -= w;
            }
            Track(picked);
        }

        // Corrupted Essence mod (Glyphic Fossil 100%, Tangled Fossil 10%).
        if (corruptedEssenceChance > 0 && random.Next(100) < corruptedEssenceChance)
        {
            var eligibleEssence = new List<ModCatalog.Mod>();
            if (tables.CorruptedEssenceModsByClass.TryGetValue(targetType.Class, out var rows))
            {
                foreach (int modRow in rows)
                    if (items.Mods.Row(modRow) is { } m && m.Domain == targetType.ModDomain && Fits(m))
                        eligibleEssence.Add(m);
            }
            if (eligibleEssence.Count == 0)
            {
                if (corruptedEssenceChance >= 100) return null;
            }
            else
            {
                Track(eligibleEssence[random.Next(eligibleEssence.Count)]);
            }
        }

        // Build fossil-weighted roll pool (base pool + Delve AddedModsKeys).
        var basePool = rolls.Pool(targetType, target);
        var weightedPool = new List<(ModCatalog.Mod Mod, double Weight)>(basePool.Count + 16);
        var seenInPool = new HashSet<uint>();

        void Consider(ModCatalog.Mod mod, int baseWeight)
        {
            if (baseWeight <= 0 || !seenInPool.Add(mod.Hash)) return;
            if (noTagless && mod.Tags.Count == 0) return;
            double mult = FossilFactor(mod.Tags);
            if (mult <= 0) return;
            double weight = baseWeight * mult;
            // Sanctified Fossil: weight × (1 + 0.01 × (level − 40)), the community-recorded curve on poewiki "Fossil".
            if (lucky) weight *= Math.Max(0.0, 1.0 + 0.01 * (mod.Level - 40));
            if (weight > 0) weightedPool.Add((mod, weight));
        }

        foreach (var (mod, w) in basePool) Consider(mod, w);
        foreach (var f in fossils)
        {
            foreach (int modRow in f.AddedModRows)
            {
                if (items.Mods.Row(modRow) is not { } m) continue;
                if (m.GenerationType is not (ItemRolls.Prefix or ItemRolls.Suffix)) continue;
                if (m.Level > target.ItemLevel || target.ItemLevel > m.MaxLevel) continue;
                Consider(m, m.WeightFor(itemTags));
            }
        }

        while (chosen.Count < count)
        {
            double total = 0;
            for (int i = 0; i < weightedPool.Count; i++)
                if (Fits(weightedPool[i].Mod)) total += weightedPool[i].Weight;
            if (total <= 0) break;
            double roll = random.NextDouble() * total;
            ModCatalog.Mod? picked = null;
            for (int i = 0; i < weightedPool.Count; i++)
            {
                var (mod, w) = weightedPool[i];
                if (!Fits(mod)) continue;
                picked = mod;
                if (roll < w) break;
                roll -= w;
            }
            if (picked is null) break;
            Track(picked);
        }

        if (chosen.Count == 0) return null;

        var newExplicits = chosen.Skip(keptCount).OrderBy(m => m.GenerationType)
            .Select(m => RollResonatorMod(m, ModSection.Explicit, random, lucky)).ToList();
        var mods = new List<ItemMod>(kept.Count + newExplicits.Count + 2);
        mods.AddRange(kept);
        mods.AddRange(newExplicits);

        // Bloodstained Fossil: corrupt item and roll a corrupted implicit before Gilded Fossil appends its sell-price
        // implicit, honouring LocalItemImplicitModifierLimit and protecting {vestigial} implicits (matching VaalCorruption).
        if (corruptImplicit)
        {
            var implicitIndices = new List<int>();
            for (int i = 0; i < mods.Count; i++)
                if (mods[i].Section == ModSection.Implicit) implicitIndices.Add(i);
            int implicitLimit = ItemModStats.ImplicitModifierLimit(target, items.Mods);
            bool append = implicitLimit > 1 && implicitIndices.Count < implicitLimit;
            bool preserveOthers = !append && (rolls.HasEldritchImplicit(target) || implicitIndices.Count > 1);
            int? replaceAt = null;
            if (preserveOthers && implicitIndices.Count > 0)
            {
                var replaceable = implicitIndices
                    .Where(i => !ItemModStats.IsVestigialImplicit(items.Mods.ByHash(mods[i].Hash)))
                    .ToList();
                if (replaceable.Count == 0) replaceable = implicitIndices;
                replaceAt = replaceable[random.Next(replaceable.Count)];
            }
            var staying = new List<ModCatalog.Mod>();
            if (append || preserveOthers)
                foreach (int i in implicitIndices)
                    if (i != replaceAt && items.Mods.ByHash(mods[i].Hash) is { } existing)
                        staying.Add(existing);
            var pool = rolls.CorruptedImplicitPool(targetType, target.ItemLevel, null, target)
                .Where(p => !staying.Any(m => m.Hash == p.Mod.Hash || m.Families.Intersect(p.Mod.Families).Any()))
                .ToList();
            if (pool.Count > 0)
            {
                long pick = random.NextInt64(pool.Sum(p => (long)p.Weight));
                var chosenMod = pool[^1].Mod;
                foreach (var (candidate, weight) in pool)
                {
                    if (pick < weight) { chosenMod = candidate; break; }
                    pick -= weight;
                }
                var corruptedImp = chosenMod.Roll(ModSection.Implicit, random);
                if (append)
                {
                    int insertAt = implicitIndices.Count > 0
                        ? implicitIndices[^1] + 1
                        : mods.FindLastIndex(m => m.Section == ModSection.Enchant) + 1;
                    mods.Insert(insertAt, corruptedImp);
                }
                else if (replaceAt is int at)
                    mods[at] = corruptedImp;
                else
                {
                    mods.RemoveAll(m => m.Section == ModSection.Implicit);
                    mods.Insert(0, corruptedImp);
                }
            }
        }

        // Gilded Fossil: adds an implicit "Item sells for much more to vendors" mod if not already present, picked by
        // the DoubleModSellPrice mods' spawn weights (6000 for the common payouts down to 1 for the Mirror Shard one).
        // Items with Can be modified while Corrupted / LocalItemImplicitModifierLimit cap at 5 total implicits (retail:
        // 1 vestigial + 4 corrupted).
        int implicitCap = ItemModStats.ImplicitModifierLimit(target, items.Mods) is int lim and > 0
            ? Math.Max(5, lim)
            : ItemModStats.AllowsModificationWhileCorrupted(target, items.Mods) ? 5 : int.MaxValue;
        foreach (var f in fossils)
        {
            if (f.SellPriceModRows.Count == 0) continue;
            if (mods.Count(m => m.Section == ModSection.Implicit) >= implicitCap) break;
            var sellMods = f.SellPriceModRows.Select(items.Mods.Row).OfType<ModCatalog.Mod>().ToArray();
            if (sellMods.Length > 0 && !mods.Any(m => m.Section == ModSection.Implicit && sellMods.Any(s => s.Hash == m.Hash))
                && PickByWeight(sellMods, itemTags, random) is { } sellMod)
            {
                int insertAt = mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
                mods.Insert(insertAt, sellMod.Roll(ModSection.Implicit, random));
            }
        }

        var result = target with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = mods,
            NameWords = rolls.RareName(targetType, random),
        };

        // Synchronize Abyss sockets when Hollow Fossil adds (or a reroll removes) LocalHasXAbyssSockets.
        int abyssBefore = target.Sockets.Count(s => s.Colour == SocketColour.Abyss);
        int wantedAbyss = ItemModStats.Local(result, items.Mods).GetValueOrDefault(Stat.LocalHasXAbyssSockets);
        if (wantedAbyss != abyssBefore)
        {
            if (target.Sockets.Any(s => s.Gem is not null)) return null;
            int capacity = SocketCapacity(result, targetType);
            if (wantedAbyss > capacity) return null;
            var ordinary = target.Sockets.Where(s => s.Colour != SocketColour.Abyss)
                .Take(Math.Max(0, capacity - wantedAbyss)).ToList();
            var oldEdges = LinkEdges(target);
            var newEdges = new bool[Math.Max(0, ordinary.Count - 1)];
            for (int e = 0; e < newEdges.Length && e < oldEdges.Length; e++)
                newEdges[e] = oldEdges[e];
            var newSockets = new List<ItemSocket>(ordinary.Count + wantedAbyss);
            newSockets.AddRange(ordinary);
            for (int i = 0; i < wantedAbyss; i++) newSockets.Add(new(SocketColour.Abyss));
            var newLinks = new List<byte>(ordinary.Count > 0 ? LinkGroups(newEdges, ordinary.Count) : []);
            for (int i = 0; i < wantedAbyss; i++) newLinks.Add(1);
            result = result with { Sockets = newSockets, Links = newLinks };
        }

        // Fractured Fossil: fracture one random explicit modifier.
        if (fracture)
        {
            var explicits = result.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit).ToList();
            if (explicits.Count == 0) return null;
            var (chosenMod, idx) = explicits[random.Next(explicits.Count)];
            var reordered = result.Mods.Where((_, i) => i != idx).ToList();
            reordered.Insert(explicits[0].i, chosenMod);
            result = result with { Mods = reordered, FracturedCount = 1 };
        }

        if (corruptImplicit)
            result = result with { Corrupted = true };

        return result;
    }
}
