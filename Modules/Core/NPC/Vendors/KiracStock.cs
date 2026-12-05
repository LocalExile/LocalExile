using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

/// <summary>Commander Kirac's map shop: 18 slots shared by the account, tier-gated by <see cref="KiracProgress"/>.</summary>
public sealed class KiracStock : VendorStock.IProvider
{
    public const string Kind = "Kirac";
    const string Maps = "Metadata/Items/Maps/MapKeyTier", Scarab = "Metadata/Items/Scarabs/ScarabSettlers1";

    /// <summary>Gold for a map of tier 1 to 16 (poewiki, 3.28-3.29).</summary>
    internal static readonly uint[] GoldPrice =
        [1000, 1250, 1500, 1750, 2000, 3000, 3250, 3500, 3750, 4000, 6000, 6500, 7000, 7500, 8000, 9000];

    public int Slots => 18;

    public int Stamp(AccountStash account) => KiracTiers.For(account).Tier;

    public Item? Generate(int slot, int tier, VendorStock.GenerateContext context)
    {
        var (items, random) = (context.Items, context.Random);
        if (slot == 17)
        {
            var scarab = items.Find(Scarab);
            var chaos = items.Find("Chaos Orb");
            return scarab is { Supported:true } && chaos is not null
                ? ItemCatalog.Create(scarab) with { Price = [(chaos.Hash,4)] } : null;
        }
        // 3.28-3.29: normal, magic unidentified, rare unidentified, rare corrupted (high tiers) and Shaper/Elder influenced maps.
        int roll = random.Next(100);
        int offered = slot < tier ? slot + 1 : random.Next(1, tier + 1);
        var rarity = roll < 6 ? ItemRarity.Rare : roll < 32 ? ItemRarity.Magic : ItemRarity.Normal;
        var influence = roll < 2 ? (random.Next(2) == 0 ? ItemInfluence.Shaper : ItemInfluence.Elder) : ItemInfluence.None;
        bool corrupted = rarity == ItemRarity.Rare && influence == ItemInfluence.None && offered >= 11 && random.Next(2) == 0;
        var type = items.Find($"{Maps}{offered}");
        if (VendorStock.Build(context, type, rarity, 82, influence) is not { } map) return null;
        if (rarity == ItemRarity.Magic) map = map with { Identified = false };
        if (corrupted) map = map with { Corrupted = true, Identified = true };
        var gold = items.Find(ItemDrops.GoldId);
        if (gold is null) return null;
        var price = new List<(uint, uint)> { (gold.Hash, GoldPrice[offered - 1]) };
        // Magic unidentified costs a Scroll of Wisdom more, rare unidentified, rare corrupted and influenced two Orbs of Chance.
        string? extra = rarity == ItemRarity.Magic ? "Scroll of Wisdom" : rarity == ItemRarity.Rare ? "Orb of Chance" : null;
        if (extra is not null && items.Find(extra) is { } currency)
            price.Add((currency.Hash, rarity == ItemRarity.Magic ? 1u : 2u));
        return map with { Price = price };
    }

    public IEnumerable<Item> Offers(ItemCatalog items, VendorPrices price, LeagueRules rules)
    {
        if (items.Find("Orb of Unmaking") is not { Supported: true } type || rules.ShopExcludedClasses.Contains(type.Class)) yield break;
        if (price.Price(ItemCatalog.Create(type)) is { } priced) yield return priced;
    }

    public int Order(Item item, ItemCatalog items)
    {
        string id = items.ByHash(item.TypeHash)!.Id;
        if (id == Scarab) return 1;
        return id.StartsWith(Maps, StringComparison.Ordinal) && int.TryParse(id[Maps.Length..], out int tier) ? tier + 1 : 0;
    }
}
