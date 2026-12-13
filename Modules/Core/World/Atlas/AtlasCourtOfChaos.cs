using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using System.Buffers.Binary;
using System.Text.Json;

namespace GameServer.Modules.Atlas;

public static partial class AtlasAnomalies
{
    const byte ChaosBenchRow = 2; // DynamicCraftingBenchTypes.VaalUniqueSacrificeBench, ItemConditions[2] (Unique).
    const string TroveKey = "Atlas/chaosTrove/";
    sealed record Trove(string Chest, CharacterSaves.SavedItem[] Loot);

    // The dynamic bench references the original inventory item. Nothing moves until Offer.
    // 0x140c23b50 → 0x141fa4ce0: reserved, object id, inventory id, item id, bench row.
    static async Task<bool> OfferToChaos(Player p, byte[] bytes)
    {
        if (p.Layout.Id != VaalSacrificeArea) return false;
        var instance = p.Instance;
        if (bytes is not [_, _, 0, .., ChaosBenchRow] || bytes.Length != 16 || instance.HasState(BenchKey)) return true;
        uint target = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(3));
        uint inventory = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(7));
        uint item = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(11));
        if (PlayerInventories.Row(inventory) is not byte row || row is not (PlayerInventories.MainInventory
            or PlayerInventories.ExpandedInventory or PlayerInventories.Cursor)
            || row == PlayerInventories.ExpandedInventory && !ExpandedInventoryGranted(p)) return true;
        var fixtures = Fixtures(p);
        if (fixtures is not [var altar, _, ..] || altar.Id != target || altar.Type != VaalSacrificeDevicePath || !AtBench(p, altar))
            return true;
        var items = ItemsOf(p);
        var input = items.Items(row).FirstOrDefault(i => i.Id == item);
        if (input?.Item is not { Rarity: ItemRarity.Unique, Identified: true, MercenaryLocked: false,
            SkinTransferSource: null, Mirrored: false, Vestigial: false, Stolen: false, Reservation: null, StackSize: 1 } unique
            || unique.Sockets.Any(s => s.Gem != null) || !unique.Components.Contains("Mods"))
        {
            await PlayerOf(p).Tell("Offer an identified Unique Item without socketed gems or a skin transfer.");
            return true;
        }

        // Resolve every reward before spending. If a required pool is unavailable, keep the item and the bench.
        var rng = AreaRng(p);
        var spinners = fixtures[1..];
        int count = Math.Min(spinners.Length, TroveCount(p, unique));
        if (count < spinners.Length) rng.Shuffle(spinners);
        var troves = PlanTroves(p, count, rng);
        if (troves is null)
        {
            await PlayerOf(p).Tell("The troves are unavailable. Your item was not sacrificed.");
            return true;
        }
        if (!AtBench(p, altar) || !instance.SetState(BenchKey)) return true;
        if (!ReferenceEquals(input, items.Items(row).FirstOrDefault(i => i.Id == item)) || items.Remove(row, item) is null)
        {
            instance.ClearState(BenchKey);
            return true;
        }
        for (int i = 0; i < count; i++)
            instance.ContentState[TroveKey + spinners[i].Id] = troves[i];
        await CloseAnomalyBench(p);
        await Send(p, InstanceItems.InventoryChange(inventory, items.NextRevision(row), [item], []), "0x00bf offered to Chaos");
        await UpdateFixture(p, altar, "interacted", 1);
        foreach (var spinner in spinners.Take(count)) await UpdateFixture(p, spinner, "active", 1);
        await GameEvents.RunInventoryChanged(p, row);
        return true;
    }

    // All six spinners are visible. T0 unlocks six. [ESTIMATE] Step down once per drop tier,
    // using the minimum for items without a numbered tier. This is independent of chest quality.
    static int TroveCount(Player p, Item unique)
    {
        if (UniquesFor(p).NameOf(unique) is not { } name
            || !DropDataProvider.Default.Current.UniqueDropLevelsOrEmpty.TryGetValue(name, out var level)) return 1;
        return level.Tier switch { "T0" => 6, "T1" => 5, "T2" => 4, "T3" => 3, "T4" => 2, _ => 1 };
    }

    // Six paired spinner/marker placements, six standard Chests families and a Ruthless family.
    // Server tuning is unknown. Estimate distinct families in random order and equally likely Low/Mid/High
    // tiers of one/two/three rolls, using the league's drop weights within each family.
    static string[]? PlanTroves(Player p, int count, Random rng)
    {
        string[] families = ["Currency", "TaintedCurrency", "Scarabs", "CorruptedGems", "CorruptedUniques", "VaalDivinationCards"];
        string[] tiers = ["Low", "Mid", "High"];
        rng.Shuffle(families);
        var result = new string[count];
        for (int i = 0; i < count; i++)
        {
            string family = LeagueFor(p).HardMode ? "Ruthless" : families[i % families.Length];
            int tier = rng.Next(tiers.Length);
            string chest = "Metadata/Chests/RandomAtlasContent/VaalSacrificeChest" + family + tiers[tier];
            if (ClientTables.Table("Chests").First("Id", chest) is null) return null;
            List<CharacterSaves.SavedItem> loot = [];
            for (int attempt = 0; attempt < 32 && loot.Count <= tier; attempt++)
            {
                if (TroveReward(p, family, rng) is { } reward)
                    loot.Add(CharacterSaves.ToSaved(reward, ItemsFor(p).Mods));
            }
            if (loot.Count <= tier) return null;
            result[i] = JsonSerializer.Serialize(new Trove(chest, [.. loot]), OfferJson);
        }
        return result;
    }

    static Item? TroveReward(Player p, string family, Random rng)
    {
        var drops = DropsFor(p);
        var catalog = ItemsFor(p);
        var league = LeagueFor(p);
        var context = DropContext.Container(areaId: p.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
        switch (family)
        {
            case "Currency": return drops.CurrencyDrop(OfferLevel, rng, excludeScrolls: true, context: context)?.Item;
            case "TaintedCurrency": return drops.RewardPoolDrop("beyond_tainted_currency", OfferLevel, rng)?.Item;
            case "Scarabs": return drops.Scarab(rng, OfferLevel, null, null, context)?.Item;
            case "Ruthless": return drops.RewardPoolDrop("ruthless_currency_weights", OfferLevel, rng)?.Item;
            case "VaalDivinationCards":
                // Restrict the ordinary weighted pool to cards awarding corrupted items.
                var weights = new DropWeights();
                foreach (var t in catalog.All)
                    if (t.Class == "DivinationCard" && !t.Tags.Contains("corrupted_divination")) weights.Items[t.Id] = 0;
                return drops.Card(rng, OfferLevel, weights, context)?.Item;
            case "CorruptedGems":
            case "CorruptedUniques":
                var drop = family == "CorruptedGems" ? drops.GemDrop(OfferLevel, rng, context: context)
                    : drops.UniqueDrop(OfferLevel, rng, t => t.CanBeCorrupted, context: context);
                if (drop is null) return null;
                var result = VaalCorruption.Apply(catalog, RollsFor(p), UniquesFor(p), null, null,
                    drop.Item with { Identified = true }, rng);
                return result is { Corrupted: true } && (family == "CorruptedGems" || result.Rarity == ItemRarity.Unique)
                    ? result : null;
            default: return null;
        }
    }

    static async Task OpenChaosTrove(Player p, Fixture at)
    {
        string key = TroveKey + at.Id;
        if (!p.Instance.ContentState.TryGetValue(key, out var saved)) return;
        var trove = JsonSerializer.Deserialize<Trove>(saved, OfferJson)!;
        var loot = trove.Loot.Select(item => CharacterSaves.FromSaved(item, ItemsFor(p))).ToArray();
        if (!p.Instance.ContentState.TryRemove(key, out _)) return;
        // Put the whole prize in the instance before sending anything. A disconnect cannot lose part of the trove.
        var placed = loot.Select((reward, i) =>
        {
            var (x, y) = p.Layout.Near((at.X, at.Y + i));
            var ground = new WorldItemObject(x, y, reward);
            return (Id: p.Instance.Ground.Add(ground, p), Ground: ground);
        }).ToArray();
        await UpdateFixture(p, at, "active", 2);
        foreach (var drop in placed) await SendGroundItem(p, drop.Id, drop.Ground, trove.Chest, justDropped: true);
    }
}
