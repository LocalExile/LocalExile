using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // BaseItemTypes 3651–3654, Words.Text2 1415–1418. The three upright pieces
    // are two cells tall; Curiosity spans all three columns underneath them.
    const string AspectBase = "Metadata/Items/UniqueFragments/FragmentUniqueMap26_";
    static readonly (string Name, int X, int Y)[] VaalAspects =
        [("Beauty", 0, 0), ("Curiosity", 0, 2), ("Ambition", 1, 0), ("Cooperation", 2, 0)];

    internal static ItemDrops.Drop? VaalAspectDrop(ItemCatalog items, UniqueCatalog uniques, int level, Random random)
    {
        int index = random.Next(VaalAspects.Length);
        return items.ById(AspectBase + (index + 1)) is { Supported: true } type
            && uniques.Create(VaalAspects[index].Name, random) is { } item && item.TypeHash == type.Hash
            ? new(item with { ItemLevel = (byte)level, Identified = false }, type) : null;
    }

    // WorldAreas 762 and 1256 use different varieties from the ordinary Apex,
    // its trio, Incursion Atziri, standalone copies and the side-area bosses.
    internal static void VaalAspectBossDrops(DropRoll roll)
    {
        if (roll.Monster.Rarity != MonsterRarity.Unique) return;
        string area = roll.Player.Layout.Id;
        switch (roll.Monster.VarietyId)
        {
            case "Metadata/Monsters/Atziri/Atziri2" when area == "MapAtziri2":
            case "Metadata/Monsters/DemonBosses/DemonBoss3/DemonBoss3Map" when area == "MapWorldsVaalTemple":
                RollBossAspect(roll, roll.Monster.Level);
                break;
            // The mine derives its level from depth, not the static WorldAreas row.
            case "Metadata/Monsters/LeagueDelve/VaalCityBoss" when area is "Delve_Main" or "DelveBossVaal"
                && roll.Monster.Level >= 80:
                RollBossAspect(roll, roll.Monster.Level);
                break;
        }
    }

    // Independent of the primary boss roll. Incursion also calls this after checking
    // its own live Temple plan and area level. Only one piece can roll per kill.
    public static void RollBossAspect(DropRoll roll, int level)
    {
        var data = DropDataProvider.Default.Current;
        string id = roll.Monster.VarietyId;
        if (roll.Cancel || roll.Monster.Rarity != MonsterRarity.Unique
            || !data.Bosses.TryGetValue(id, out var boss) || !boss.Enabled
            || !data.BossPoolsOrEmpty.TryGetValue(id, out var pool)) return;
        foreach (var row in pool)
        {
            if (!row.Enabled || row.PoolGroup != "vaal_aspect" || row.ItemKind != "unique" || row.WeightOrChance <= 0) continue;
            var rng = AreaRng(roll.Player);
            if (rng.NextDouble() < row.WeightOrChance && UniquesFor(roll.Player).Create(row.ItemId, rng) is { } piece
                && ItemsFor(roll.Player).ByHash(piece.TypeHash)?.Class == "UniqueFragment")
                roll.Made.Add(piece with { ItemLevel = (byte)Math.Clamp(level + 2, 1, 100), Identified = false });
            return;
        }
    }

    static int AspectIndex(Item item, ItemCatalog items, UniqueCatalog uniques)
    {
        if (items.ByHash(item.TypeHash) is not { Class: "UniqueFragment" } type
            || item.VisualIdentity != type.VisualIdentity || item.CustomName is not null
            || item.Mods.Count != 0 || item.Mirrored || item.Corrupted || item.Foulborn || item.Vestigial
            || item.Synthesised || item.Split || item.Quality != 0 || item.Influences != ItemInfluence.None
            || item.SkinTransferSource is not null || item.OriginalItem is not null || item.Sockets.Count != 0
            || item.RelicStyle is not null || item.AlternateQualityType is not null || item.FracturedCount != 0
            || item.MemoryStrands != 0 || item.Intangibility != 0 || item.Foreseeing || item.HeaderFlags != 0
            || item.StackSize != 1 || item.ContentData is { Count: > 0 }) return -1;

        for (int i = 0; i < VaalAspects.Length; i++)
        {
            if (type.Id != AspectBase + (i + 1)) continue;
            // Old vessels gave a normal base, The Mad King an unnamed unique of that exact type.
            if (item.NameWords.Count == 0 && item.Rarity is ItemRarity.Normal or ItemRarity.Unique) return i;
            if (item.Rarity == ItemRarity.Unique && item.NameWords.Count == 1
                && uniques.NameOf(item) == VaalAspects[i].Name) return i;
        }
        return -1;
    }

    static InventoryItem? AssembleVaalAspects(Player player, InventoryItem placed, ref uint[] removed,
        byte row = PlayerInventories.MainInventory, AccountStash? stash = null, int tab = 0)
    {
        if (row is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return null;
        var items = ItemsFor(player);
        if (items.ByHash(placed.Item.TypeHash)?.Class != "UniqueFragment") return null;
        if (stash is not null && (!ReferenceEquals(stash, PersonalStashOf(player)) || stash.TabType(tab) is not byte kind
            || !StashRules.IsGrid(kind) || kind == StashRules.Trade)) return null;
        var uniques = UniquesFor(player);
        int index = AspectIndex(placed.Item, items, uniques);
        if (index < 0) return null;
        int x = placed.X - VaalAspects[index].X, y = placed.Y - VaalAspects[index].Y;
        if (x < 0 || y < 0) return null;
        var grid = stash is null ? ItemsOf(player).Items(row) : stash.Inventory(tab).Items;
        InventoryItem[] pieces = new InventoryItem[VaalAspects.Length];
        foreach (var item in grid)
        {
            int dx = item.X - x, dy = item.Y - y;
            if ((uint)dx >= 3 || (uint)dy >= 3) continue;
            int i = AspectIndex(item.Item, items, uniques);
            if (i < 0 || dx != VaalAspects[i].X || dy != VaalAspects[i].Y || pieces[i] is not null) return null;
            pieces[i] = item;
        }
        if (!ReferenceEquals(placed, pieces[index]) || pieces.Any(i => i is null)
            || uniques.Create("The Adorned", AreaRng(player)) is not { Corrupted: true } jewel
            || items.ByHash(jewel.TypeHash)?.Id != "Metadata/Items/Jewels/JewelStr") return null;
        var result = stash is null
            ? ItemsOf(player).ExchangeGridItems(row, pieces, jewel, ShapeOf)
            : stash.ExchangeGridItems(tab, pieces, jewel, ShapeOf);
        if (result is not null)
            removed = [.. removed, .. pieces.Where(i => i.Id != placed.Id).Select(i => i.Id)];
        return result;
    }
}
