using GameServer.Core.Protocol.Instance;
using GameServer.Core;


sealed partial class VendorRecipes
{
    // A gem's element: SkillGems.GemVariants → GemEffects.GemTags → GemTags.Id (fire, cold, lightning, chaos, physical).
    // Every skill gem's base type carries only ["default", "gem"] (item_types.tags), so the element cannot come from the type.
    static object? gemTagRevision;
    static Dictionary<int, string[][]> gemVariantTags = [];
    static readonly object gemTagGate = new();

    /// <summary>Whether this gem item's variant carries a GemTags tag (its element, "fire" …), by the gem's own variant.</summary>
    static bool GemHasTag(ItemCatalog.BaseType type, int variant, string tag)
    {
        lock (gemTagGate)
        {
            if (!Equals(gemTagRevision, ClientTables.CacheKey))
            {
                var next = new Dictionary<int, string[][]>();
                if (ClientTables.Has("SkillGems") && ClientTables.Has("GemEffects") && ClientTables.Has("GemTags"))
                {
                    string[] ids = [.. ClientTables.Table("GemTags").Select(r => r.Text("Id") ?? "")];
                    var effects = ClientTables.Table("GemEffects");
                    foreach (var gem in ClientTables.Table("SkillGems"))
                        if (gem.IntOrNull("BaseItemTypesKey") is int baseRow && baseRow >= 0)
                            next.TryAdd(baseRow, [.. gem.Ints("GemVariants").Select(v => v >= 0 && v < effects.Count
                                ? effects[v].Ints("GemTags").Where(t => t >= 0 && t < ids.Length).Select(t => ids[t]).ToArray()
                                : Array.Empty<string>())]);
                }
                gemVariantTags = next; gemTagRevision = ClientTables.CacheKey;
            }
        }
        // The variant the client uses: an index outside the list is the normal gem (ItemCatalog.GemType.Variant).
        return gemVariantTags.TryGetValue(type.Row, out var variants) && variants.Length > 0
            && variants[variant > 0 && variant < variants.Length ? variant : 0].Contains(tag, StringComparer.Ordinal);
    }

    void CraftEquipment(List<Ingredient> pool, List<Item> rewards, List<string> recipes, Random rng,
        Func<string, int, bool> has, Func<string, int, bool> spend)
    {
        Ingredient? Find(Func<Ingredient, bool> predicate) => pool.FirstOrDefault(i => i.Left > 0 && predicate(i));
        bool Craftable(Ingredient i) => !i.Item.Corrupted && !i.Item.Mirrored && i.Item.FracturedCount == 0
            && i.Item.Rarity != ItemRarity.Unique && Empty(i.Item);
        void Consume(string recipe, params Ingredient[] entries)
        { foreach (var i in entries) i.Left--; recipes.Add(recipe); }
        Item NewBase(Ingredient i, ItemCatalog.BaseType type, ItemRarity rarity = ItemRarity.Normal) =>
            _rolls.Roll(ItemCatalog.Create(type) with { ItemLevel = i.Item.ItemLevel }, rarity, rng);
        Item WithMod(Ingredient i, ModCatalog.Mod mod) => i.Item with
        {
            Rarity = ItemRarity.Magic, Identified = true, NameWords = [], FracturedCount = 0, Price = [],
            Mods = [.. ItemCatalog.Create(i.Type).Mods, mod.Roll(ModSection.Explicit, rng)],
        };

        // Iron ring + coloured gem; preserve the ring's ilvl, not the gem's fixed ilvl 1.
        foreach (var ring in pool.Where(i => i.Type.Name == "Iron Ring").ToList())
            if (ring.Left > 0 && Find(i => _catalog.Gem(i.Type) is { Colour: >= 1 and <= 3 }) is { } gem)
            {
                string name = _catalog.Gem(gem.Type)!.Colour switch { 1 => "Ruby Ring", 2 => "Topaz Ring", _ => "Sapphire Ring" };
                rewards.Add(NewBase(ring, Exact(name)!)); Consume("resistance ring", ring, gem);
            }
        foreach (var amulet in pool.Where(i => i.Type.Class == "Amulet").ToList())
        {
            var gems = new[] { 1, 2, 3 }.Select(c => Find(i => _catalog.Gem(i.Type)?.Colour == c)).ToArray();
            if (amulet.Left == 0 || gems.Any(i => i is null)) continue;
            rewards.Add(NewBase(amulet, Exact("Onyx Amulet")!)); Consume("Onyx Amulet", [amulet, .. gems.Select(i => i!)]);
        }
        foreach (var (a, b, output) in new[] { ("Amber Amulet", "Lapis Amulet", "Agate Amulet"),
                     ("Jade Amulet", "Lapis Amulet", "Turquoise Amulet"), ("Amber Amulet", "Jade Amulet", "Citrine Amulet") })
            while (Find(i => i.Type.Name == a && i.Item.Rarity != ItemRarity.Unique) is { } first
                && Find(i => i.Type.Name == b && i.Item.Rarity != ItemRarity.Unique) is { } second
                && has("Orb of Transmutation", 1))
            {
                spend("Orb of Transmutation", 1);
                var source = first.Item.ItemLevel <= second.Item.ItemLevel ? first : second;
                rewards.Add(NewBase(source, Exact(output)!, (ItemRarity)Math.Min((int)first.Item.Rarity, (int)second.Item.Rarity)));
                Consume("hybrid attribute amulet", first, second);
            }
        while (true)
        {
            var rings = pool.Where(i => i.Left > 0 && i.Type.Name == "Two-Stone Ring").DistinctBy(i => i.Type.Hash).Take(3).ToArray();
            if (rings.Length != 3) break;
            rewards.Add(NewBase(rings.OrderBy(i => i.Item.ItemLevel).First(), Exact("Prismatic Ring")!)); Consume("Prismatic Ring", rings);
        }

        foreach (var boots in pool.Where(i => i.Type.Class == "Boots" && Craftable(i)))
        {
            if (boots.Left == 0 || !has("Orb of Augmentation", 1) || Find(i => i.Type.Name == "Quicksilver Flask") is not { } flask) continue;
            int old = boots.Item.Mods.Where(m => m.Section == ModSection.Explicit)
                .Select(m => (_catalog.Mods.ByHash(m.Hash), m)).Where(p => p.Item1 is not null)
                .SelectMany(p => p.Item1!.Stats.Select((s, n) => (s.Id, Value: p.m.Values[n])))
                .Where(s => s.Id == Stat.BaseMovementVelocityPlusPct).Select(s => s.Value).DefaultIfEmpty(0).Max();
            int target = boots.Item.Rarity == ItemRarity.Normal ? 10 : old > 0 && old < 30 ? old + 5 : 0;
            if (target == 0 || _catalog.Mods.All.FirstOrDefault(m =>
            {
                var range = m.RangeAt(0);
                return m.Id.StartsWith("MovementVelocity") && m.Stats.Count == 1
                    && range.Min == target && range.Max == target && m.Domain == 1;
            }) is not { } mod) continue;
            rewards.Add(WithMod(boots, mod)); spend("Orb of Augmentation", 1); Consume("movement speed boots", boots, flask);
        }

        foreach (var weapon in pool.Where(i => Weapon(i.Type) && Craftable(i)))
        {
            if (weapon.Left == 0) continue;
            bool caster = weapon.Type.Class is "Wand" or "Sceptre" or "Staff" or "Rune Dagger";
            bool oneHandCaster = weapon.Type.Class is "Wand" or "Sceptre" or "Rune Dagger";
            if (weapon.Item.Rarity == ItemRarity.Normal && oneHandCaster)
                foreach (var (tag, name) in new[] { ("physical", "Lithomancer's"), ("fire", "Flame Shaper's"), ("cold", "Frost Singer's"),
                             ("lightning", "Thunderhand's"), ("chaos", "Mad Lord's") })
                {
                    // At least two skill gems must contribute to the shared damage tag and quality total.
                    var gems = QualitySubset(pool.Where(i => i.Left > 0 && i.Item.Quality > 0 && _catalog.Gem(i.Type) is { IsSupport: false }
                        && _gemFamilies.HasTag(i.Type.Row, i.Item.GemVariant, tag)).ToList());
                    var mod = _catalog.Mods.All.FirstOrDefault(m => m.Name == name && m.Domain == 1 && m.WeightFor(weapon.Type.Tags) > 0
                        && m.Stats.Count > 0);
                    if (gems is not { Count: >= 2 } || mod is null) continue;
                    var rolled = WithMod(weapon, mod);
                    rolled = rolled with { Mods = rolled.Mods.Select(m => m.Hash == mod.Hash ? m with { Values = m.Values.Select(_ => 1).ToArray() } : m).ToArray() };
                    rewards.Add(rolled); Consume("+1 spell gem weapon", [weapon, .. gems]); break;
                }
            if (weapon.Left == 0) continue;
            if (has("Blacksmith's Whetstone", 1))
            {
                var sash = Find(i => i.Type.Name == "Rustic Sash" && i.Item.Rarity >= ItemRarity.Magic);
                bool spell = false;
                if (sash is null && (caster || weapon.Type.Class == "Dagger"))
                { sash = Find(i => i.Type.Name == "Chain Belt" && i.Item.Rarity >= ItemRarity.Magic); spell = true; }
                if (sash is not null)
                {
                    string id = (spell ? TwoHanded(weapon.Type) ? "SpellDamageOnTwoHandWeapon" : "SpellDamageOnWeapon" : "LocalIncreasedPhysicalDamagePercent") + (int)sash.Item.Rarity;
                    if (_catalog.Mods.ById(id) is { } mod)
                    {
                        rewards.Add(WithMod(weapon, mod)); spend("Blacksmith's Whetstone", 1);
                        Consume(spell ? "spell damage weapon" : "physical damage weapon", weapon, sash); continue;
                    }
                }
            }
            if (!has("Orb of Augmentation", 1)) continue;
            foreach (var (flaskName, stat) in new[] { ("Granite Flask", Stat.LocalMinimumAddedPhysicalDamage), ("Ruby Flask", Stat.LocalMinimumAddedFireDamage),
                         ("Sapphire Flask", Stat.LocalMinimumAddedColdDamage), ("Topaz Flask", Stat.LocalMinimumAddedLightningDamage) })
            {
                var flask = Find(i => i.Type.Name == flaskName);
                if (flask is null) continue;
                var tiers = _catalog.Mods.All.Where(m => m.Domain == 1 && m.GenerationType == 1 && m.Stats.Count == 2
                    && m.Stats[0].Id == stat && m.WeightFor(weapon.Type.Tags) > 0 && !m.EssenceOnly).OrderBy(m => m.Level).ToList();
                if (tiers.Count < 2) continue;
                var current = weapon.Item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => _catalog.Mods.ByHash(m.Hash))
                    .FirstOrDefault(m => m is not null && tiers.Contains(m));
                if (current is null && weapon.Item.Rarity != ItemRarity.Normal) continue;
                int index = current is null ? -1 : tiers.IndexOf(current);
                int maxIndex = stat == Stat.LocalMinimumAddedPhysicalDamage ? tiers.Count - 2 : tiers.Count - 3;
                if (index >= maxIndex) continue; // physical caps at T2 (Flaring excluded); elemental caps at T3 (T1–T2 excluded)
                var next = tiers[index + 1];
                if (next.Level > weapon.Item.ItemLevel) continue;
                rewards.Add(WithMod(weapon, next)); spend("Orb of Augmentation", 1); Consume("flat attack damage weapon", weapon, flask); break;
            }
        }

        foreach (var jewel in pool.Where(i => i.Left > 0 && i.Type.Class is "Ring" or "Amulet" && Craftable(i)))
        {
            if (jewel.Item.Rarity is not (ItemRarity.Magic or ItemRarity.Rare) || !has("Orb of Augmentation", 1)
                || Find(i => i.Type.Name == "Amethyst Flask") is not { } flask) continue;
            var current = jewel.Item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => _catalog.Mods.ByHash(m.Hash))
                .FirstOrDefault(m => m?.Id.StartsWith("ChaosResist") == true && m.Stats.Count == 1);
            if (current is null) continue;
            var tiers = _rolls.Pool(jewel.Type, 100, jewel.Item.Influences).Select(p => p.Mod).Where(m => m.Stats.Count == 1 && m.Stats[0].Id == current.Stats[0].Id)
                .OrderBy(m => m.Level).ToList();
            var next = tiers.SkipWhile(m => m.Hash != current.Hash).Skip(1).FirstOrDefault();
            if (next is null) continue;
            rewards.Add(WithMod(jewel, next)); spend("Orb of Augmentation", 1); Consume("chaos resistance jewellery", jewel, flask);
        }
    }

    void FlaskRecipes(List<Ingredient> pool, List<Item> rewards, List<string> recipes, Random rng,
        Func<string, int, bool> has, Func<string, int, bool> spend)
    {
        foreach (var group in pool.Where(i => i.Left > 0 && i.Item.Rarity != ItemRarity.Unique && i.Type.Class is "LifeFlask" or "ManaFlask" or "HybridFlask")
                     .GroupBy(i => i.Item.TypeHash))
        {
            var list = group.ToList();
            var source = list[0].Type;
            var next = _types.Where(t => t.Supported && t.Class == source.Class && t.DropLevel > source.DropLevel)
                .OrderBy(t => t.DropLevel).FirstOrDefault();
            // The upgrade chain ends at Sanctified: Divine and Eternal flasks cannot be made by combining.
            if (next is null || next.Name.StartsWith("Divine ", StringComparison.Ordinal) || next.Name.StartsWith("Eternal ", StringComparison.Ordinal)) continue;
            while (list.Count >= 3)
            {
                var used = list.Take(3).ToArray();
                var rarity = (ItemRarity)used.Min(i => (int)i.Item.Rarity);
                rewards.Add(_rolls.Roll(ItemCatalog.Create(next) with { ItemLevel = used.Min(i => i.Item.ItemLevel),
                    Quality = used.Min(i => i.Item.Quality) }, rarity, rng) with { Identified = rarity == ItemRarity.Normal });
                foreach (var i in used) i.Left--;
                recipes.Add("flask base upgrade"); list.RemoveRange(0, 3);
            }
        }
        while (has("Orb of Fusing", 1))
        {
            var life = pool.FirstOrDefault(i => i.Left > 0 && i.Type.Class == "LifeFlask");
            var mana = pool.FirstOrDefault(i => i.Left > 0 && i.Type.Class == "ManaFlask");
            if (life is null || mana is null) break;
            int level = Math.Min(life.Item.ItemLevel, mana.Item.ItemLevel);
            var hybrid = _types.Where(t => t.Supported && t.Class == "HybridFlask" && t.DropLevel <= Math.Max(10, Math.Min(life.Type.DropLevel, mana.Type.DropLevel)))
                .OrderByDescending(t => t.DropLevel).FirstOrDefault();
            if (hybrid is null) break;
            life.Left--; mana.Left--; spend("Orb of Fusing", 1);
            rewards.Add(ItemCatalog.Create(hybrid) with { ItemLevel = (byte)level }); recipes.Add("hybrid flask");
        }
    }
}
