using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

/// <summary>Commander Kirac's map shop: 18 slots shared by the account, tier-gated by <see cref="KiracProgress"/>.</summary>
public sealed class KiracStock : VendorStock.IProvider
{
    public const string Kind = "Kirac";
    const string Maps = "Metadata/Items/Maps/MapKeyTier", Scarab = "Metadata/Items/Scarabs/ScarabSettlers1";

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
        int roll = random.Next(100);
        int offered = slot < tier ? slot + 1 : random.Next(1, tier + 1);
        // Priced by the client's item costs (ItemCostPerLevel MapKeyTier1..16, the same in Ruthless): Gold by tier, plus one
        // Orb of Chance for a magic and three for a rare map, and what VendorPrices adds for an unidentified one. The 3.30.0
        // patch notes (poewiki) changed those extras to a Transmutation and an Alchemy, so they are the 3.29 ones.
        // ESTIMATED (local guesses): the weights normal 68 / magic unidentified 26 / rare unidentified 4 / rare corrupted 2,
        // corrupted rares only from map tier 11 (lower tiers roll an unidentified rare instead) and selling them identified.
        // Shaper/Elder influenced maps are not offered: the map influence implicits are not modelled.
        bool corrupted = roll < 2 && offered >= 11;
        var rarity = roll < 6 ? ItemRarity.Rare : roll < 32 ? ItemRarity.Magic : ItemRarity.Normal;
        if (VendorStock.Build(context, items.Find($"{Maps}{offered}"), rarity, 82) is not { } map) return null;
        if (rarity == ItemRarity.Magic) map = map with { Identified = false };
        if (corrupted) map = map with { Corrupted = true, Identified = true };
        return context.Price.Price(map);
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
