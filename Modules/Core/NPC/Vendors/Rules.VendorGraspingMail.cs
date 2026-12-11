using GameServer.Core.Protocol.Instance;


sealed partial class VendorRecipes
{
    const string GraspingMail = "Metadata/Items/Armours/BodyArmours/BodyStrDexInt2";
    const string LegacyBreachRing = "Metadata/Items/Rings/BreachRing";
    const int GraspingMailRings = 60;

    /// <summary>Each Breachlord's ring base and Grasping Mail modifiers with their weights (poewiki "Grasping Mail").
    /// Mods.dat gives these modifiers a spawn weight of 0: only this recipe adds them.</summary>
    static readonly Dictionary<string, (string Mod, int Weight)[]> BreachlordMods = new(StringComparer.Ordinal)
    {
        // Cryonic Ring: Tul
        ["Metadata/Items/Rings/RingB1"] =
        [
            ("BreachBodyEvasionIncreasedByUncappedColdResistance1", 250),
            ("BreachBodyAddedColdDamagePerPowerCharge1", 1000),
            ("BreachBodyOnHitBlindChilledEnemies1", 250),
            ("BreachBodyArcticArmourReservationEfficiency1", 250),
            ("BreachBodyChillEnemiesWhenHit1", 1000),
            ("BreachBodyGainPowerChargeOnKillingFrozenEnemy1", 1000),
        ],
        // Enthalpic Ring: Xoph
        ["Metadata/Items/Rings/RingB2"] =
        [
            ("BreachBodyArmourIncreasedByUncappedFireResistance1____", 250),
            ("BreachBodyCoverInAshWhenHit1__", 1000),
            ("BreachBodyLifeGainedOnHittingIgnitedEnemies1", 1000),
        ],
        // Synaptic Ring: Esh
        ["Metadata/Items/Rings/RingB3"] =
        [
            ("BreachBodyAddedLightningDamagePerShockedEnemyKilled1", 250),
            ("BreachBodyChaosDamageDoesNotBypassESNotLowLifeOrMana1_", 1000),
            ("BreachBodyCriticalChanceIncreasedByUncappedLightningResistance1", 250),
            ("BreachBodyIncreasedAttackSpeedPerDexterity1", 250),
            ("BreachBodyReflectsShocks1", 1000),
        ],
        // Organic Ring: Uul-Netol
        ["Metadata/Items/Rings/RingB4"] =
        [
            ("BreachBodyEnemiesBlockedAreIntimidated1", 1000),
            ("BreachBodyVulnerabilityOnHit1", 250),
            ("BreachBodyNoExtraBleedDamageWhileMoving1_", 1000),
            ("BreachBodyPhysicalDamageReductionWhileNotMoving1", 1000),
        ],
        // Fugitive Ring: Chayula
        ["Metadata/Items/Rings/RingB5"] =
        [
            ("BreachBodyChaosDamageAsPortionOfFireDamage1_", 333),
            ("BreachBodyChaosDamageAsPortionOfColdDamage1", 333),
            ("BreachBodyChaosDamageAsPortionOfLightningDamage1", 333),
            ("BreachBodyMaximumLifeConvertedToEnergyShield1___", 1000),
            ("BreachBodyAllDefences1", 1000),
            ("BreachBodyGrantsEnvy1", 1000),
            ("BreachBodyMinionsPoisonEnemiesOnHit1_", 1000),
        ],
    };

    static readonly (string Mod, int Weight)[] AllBreachlordMods = [.. BreachlordMods.Values.SelectMany(mods => mods)];

    /// <summary>60 Breach rings (any mix of the five Breachlords' rings, or 60 legacy Breach Rings; any rarity, identified
    /// or not, corrupted or split) for a rare, unidentified Grasping Mail (poewiki "Grasping Mail").</summary>
    void GraspingMailRecipe(List<Ingredient> pool, List<Item> rewards, Random rng, Action<string, Ingredient[]> use)
    {
        if (pool.Count < GraspingMailRings || Exact(GraspingMail) is not { Supported: true } mail) return;
        foreach (bool legacy in new[] { false, true })
            while (pool.Where(i => i.Left > 0 && !i.Item.Mirrored && !i.Item.Foulborn && Empty(i.Item)
                           && (legacy ? i.Type.Id == LegacyBreachRing : BreachlordMods.ContainsKey(i.Type.Id)))
                       .Take(GraspingMailRings).ToArray() is { Length: GraspingMailRings } rings)
            {
                rewards.Add(CreateGraspingMail(mail, rings, rng));
                use("Grasping Mail", rings);
            }
    }

    Item CreateGraspingMail(ItemCatalog.BaseType mail, Ingredient[] rings, Random rng)
    {
        // The average item level of the rings, rounded down (the wiki does not say how it rounds).
        byte level = (byte)Math.Max(1, rings.Sum(i => i.Item.ItemLevel) / rings.Length);
        var (sockets, links) = _catalog.DropSockets(mail, level, rng);
        var item = ItemCatalog.Create(mail, sockets, links, rng) with
        {
            ItemLevel = level,
            Rarity = ItemRarity.Rare,
            Identified = false,
        };
        var max = _rolls.RareMaxAffixes(item);

        // One, two or three Breachlord modifiers (50%, 33%, 17%), each of a random ring's Breachlord.
        int special = rng.Next(100) switch { < 50 => 1, < 83 => 2, _ => 3 };
        for (int n = 0; n < special; n++)
        {
            var mods = BreachlordMods.GetValueOrDefault(rings[rng.Next(rings.Length)].Type.Id, AllBreachlordMods);
            if (DrawBreachlordMod(item, mods, max, rng) is { } mod) item = _rolls.AddExplicit(item, mod, rng);
        }

        // The rest of the rare's ordinary affixes.
        int count = _rolls.RareAffixCount(item, rng);
        while (item.Mods.Count(m => m.Section == ModSection.Explicit) < count
            && _rolls.AddAffix(item, max, rng, respectMetamods: false) is { } added)
            item = added;
        return item with { NameWords = _rolls.RareName(mail, rng) };
    }

    ModCatalog.Mod? DrawBreachlordMod(Item item, (string Mod, int Weight)[] mods, (int Prefix, int Suffix) max, Random rng)
    {
        var have = item.Mods.Where(m => m.Section == ModSection.Explicit)
            .Select(m => _catalog.Mods.ByHash(m.Hash)).OfType<ModCatalog.Mod>().ToList();
        var open = mods.Select(p => (Mod: _catalog.Mods.ById(p.Mod), p.Weight))
            .Where(p => p.Mod is { } mod
                && have.Count(h => h.GenerationType == mod.GenerationType)
                    < (mod.GenerationType == ItemRolls.Prefix ? max.Prefix : max.Suffix)
                && !have.Any(h => h.Families.Intersect(mod.Families).Any()))
            .ToList();
        int pick = rng.Next(Math.Max(1, open.Sum(p => p.Weight)));
        foreach (var (mod, weight) in open)
            if ((pick -= weight) < 0) return mod;
        return null;
    }
}
