using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Breach;

/// <summary>
/// Flesh of Xesht (<c>CurrencyBreachUpgradeUniqueGeneral</c>, CurrencyItems action <c>upgrade_unique</c>): turns a
/// Breach unique into its alternate version, in both directions (3.28.0 patch notes). The target keeps its item level,
/// quality, identified state, skin transfer, enchantments, sockets and links (with their gems); the unique's own mods are
/// rolled afresh. Like the Ancient Orb (UniqueCatalog.Reforge), it refuses a form of another size or that cannot hold
/// the sockets.
/// </summary>
public static class BreachFlesh
{
    public const string FleshId = "Metadata/Items/Currency/CurrencyBreachUpgradeUniqueGeneral";

    // The pairs come from the client's UniqueUpgradesClient row for the Flesh of Xesht: its ItemVisualIdentity list holds
    // the first forms followed by the alternate forms in the same order (entry i pairs with entry i + half). A visual
    // identity names its unique through UniqueStashLayout (WordsKey -> Words). Empty when the tables cannot be read.
    sealed record PartnerCache(object Key, IReadOnlyDictionary<string, string> Map);
    static volatile PartnerCache? partnerCache;

    public static void LoadGameData() => partnerCache = new(ClientTables.CacheKey, BuildPartners());

    static IReadOnlyDictionary<string, string> Partner
    {
        get
        {
            object key = ClientTables.CacheKey;
            var current = partnerCache;
            if (current is not null && ReferenceEquals(current.Key, key)) return current.Map;
            var built = BuildPartners();
            partnerCache = new(key, built);
            return built;
        }
    }

    static Dictionary<string, string> BuildPartners()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!ClientTables.Has("UniqueUpgradesClient") || !ClientTables.Has("UniqueStashLayout") || !ClientTables.Has("Words")
            || !ClientTables.Has("BaseItemTypes")) return map;
        var bases = ClientTables.Table("BaseItemTypes");
        var words = ClientTables.Table("Words");
        var nameOfVisual = new Dictionary<int, string>();
        foreach (var r in ClientTables.Table("UniqueStashLayout"))
        {
            int word = r.Int("WordsKey"), visual = r.Int("ItemVisualIdentityKey");
            if (word < 0 || word >= words.Count || words[word].Text("Text") is not { Length: > 0 } text) continue;
            if (r.BoolOrNull("IsAlternateArt") == true && nameOfVisual.ContainsKey(visual)) continue;
            nameOfVisual[visual] = text;
        }
        foreach (var row in ClientTables.Table("UniqueUpgradesClient"))
        {
            int baseType = row.Int("BaseItemType");
            if (baseType < 0 || baseType >= bases.Count || bases[baseType].Text("Id") != FleshId) continue;
            var visuals = row.Ints("ItemVisualIdentity");
            int half = visuals.Length / 2;
            for (int i = 0; i < half; i++)
            {
                if (!nameOfVisual.TryGetValue(visuals[i], out var a) || !nameOfVisual.TryGetValue(visuals[i + half], out var b)) continue;
                map[UniqueCatalog.NameKey(a)] = b;
                map[UniqueCatalog.NameKey(b)] = a;
            }
        }
        return map;
    }

    public static void Register(string owner) => GameEvents.CurrencyUse.Add(owner, Use);

    static Task Use(CurrencyUseContext context)
    {
        var player = context.Player;
        if (ItemsFor(player).ByHash(context.Currency.TypeHash) is not { Id: FleshId }) return Task.CompletedTask;
        var target = context.Target;
        var uniques = UniquesFor(player);
        if (target.Corrupted)
        {
            context.Refusal = "Flesh of Xesht cannot change a corrupted item";
            context.ErrorCode = InstanceItems.ItemErrorTargetCorrupted;
            return Task.CompletedTask;
        }
        if (target.Vestigial)
        {
            context.Refusal = "Flesh of Xesht cannot change a Vestigial item";
            context.ErrorCode = 4560 + 1; // ClientStrings ItemErrorCannotApplyToVestigialItem
            return Task.CompletedTask;
        }
        if (target.Rarity != ItemRarity.Unique || uniques.DefinitionOf(target) is not { } definition
            || !Partner.TryGetValue(UniqueCatalog.NameKey(definition.Name), out var other))
        {
            context.Refusal = "Flesh of Xesht needs a Breach unique with an alternate form";
            return Task.CompletedTask;
        }
        if (uniques.Create(other, context.Random) is not { } created)
        {
            context.Refusal = $"{other} is not in the unique catalog";
            return Task.CompletedTask;
        }
        // As UniqueCatalog.Reforge: the new base must be the same size and hold the sockets, so no socketed gem is lost.
        var items = ItemsFor(player);
        if (items.ByHash(target.TypeHash) is not { } oldBase || items.ByHash(created.TypeHash) is not { } newBase
            || newBase.Width != oldBase.Width || newBase.Height != oldBase.Height
            || target.Sockets.Count > CurrencyEffects.SocketCapacity(created, newBase))
        {
            context.Refusal = $"{other} cannot take this item's size or sockets";
            return Task.CompletedTask;
        }
        if (target.Foulborn)
        {
            var mods = items.Mods;
            var sourceMods = MutatedUniqueCatalog.MutatedModsFor(definition.Name, mods).Select(m => m.Hash).ToHashSet();
            int mutations = target.Mods.Count(m => m.Section == ModSection.Explicit && sourceMods.Contains(m.Hash));
            // A new form rolls its own replacements, not the old form's modifier IDs. Refuse an unsupported
            // mapping rather than consuming the currency and silently losing a mutation.
            if (mutations == 0 || MutatedUniqueCatalog.FoulbornSlots(created, other, mods).Count < mutations)
            {
                context.Refusal = $"{other} cannot preserve this item's Foulborn mutations";
                return Task.CompletedTask;
            }
            if (MutatedUniqueCatalog.Mutate(created, other, mutations, mods, context.Random) is not { } mutated)
            {
                context.Refusal = $"{other} has no available Foulborn mutation";
                return Task.CompletedTask;
            }
            created = mutated;
        }
        context.Result = created with
        {
            ItemLevel = target.ItemLevel, Quality = target.Quality, AlternateQualityType = target.AlternateQualityType,
            Identified = target.Identified, SkinTransferSource = target.SkinTransferSource, Sockets = target.Sockets, Links = target.Links,
            // Enchantments and anoints are not the unique's own mods.
            Mods = [.. created.Mods.Where(m => m.Section != ModSection.Enchant), .. target.Mods.Where(m => m.Section == ModSection.Enchant)],
        };
        return Task.CompletedTask;
    }
}
