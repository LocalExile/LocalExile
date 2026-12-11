using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The tier 16 Nightmare Map (<c>MapKeyNightmareBoss</c>). Its base is Unmodifiable like a Valdo Map's, but in 3.29 it
/// takes "limited currency" (poewiki, Nightmare Map): Chaos Orbs, Vaal Orbs, Delirium Orbs (incl. the Cartographer's one)
/// and chisels. Chisels and Delirium Orbs already work on it (the Delirium rule names the base itself); this lets the
/// Chaos and Vaal Orbs past the flag and refuses every other currency before it is spent. A corrupted or mirrored map
/// still takes none of them: the normal path's checks stay in force.
/// </summary>
public static class NightmareMaps
{
    public const string MapId = "Metadata/Items/Maps/MapKeyNightmareBoss";
    const string ChaosOrb = "Metadata/Items/Currency/CurrencyRerollRare";
    const string VaalOrb = "Metadata/Items/Currency/CurrencyCorrupt";
    const string Wisdom = "Metadata/Items/Currency/CurrencyIdentification";
    const string DeliriumOrbPrefix = "Metadata/Items/Currency/CurrencyAfflictionOrb";
    const string ChiselPrefix = "Metadata/Items/Currency/CurrencyMapQuality";

    public static void Register(string owner)
    {
        GameEvents.CurrencyRefusal.Add(owner, RefuseCurrency);
        GameEvents.CurrencyUse.Add(owner, UseCurrency);
    }

    static bool IsNightmare(Player player, Item target) => ItemsFor(player).ByHash(target.TypeHash) is { Id: MapId };

    static string? RefuseCurrency(Player player, Item target, uint currency)
    {
        if (!IsNightmare(player, target)) return null;
        string id = ItemsFor(player).ByHash(currency)?.Id ?? "";
        return id is ChaosOrb or VaalOrb or Wisdom || id.StartsWith(DeliriumOrbPrefix, StringComparison.Ordinal)
            || id.StartsWith(ChiselPrefix, StringComparison.Ordinal)
            ? null : "a Nightmare Map takes only Chaos, Vaal and Delirium Orbs and chisels";
    }

    /// <summary>Chaos and Vaal Orbs with the base's Unmodifiable refusal skipped, on the random the normal path would use
    /// (the foresight seed for a preview), so a preview equals the real result. A result of null leaves the use to the
    /// normal path, which refuses it (wrong rarity, corrupted, unidentified, ...) without spending anything.</summary>
    static Task UseCurrency(CurrencyUseContext context)
    {
        var player = context.Player;
        var target = context.Target;
        if (target.Corrupted || target.Mirrored || target.Vestigial || !IsNightmare(player, target)) return Task.CompletedTask;
        var result = ItemsFor(player).ByHash(context.Currency.TypeHash)?.Id switch
        {
            ChaosOrb => CurrencyEffects.Chaos(target, RollsFor(player), context.Random, ignoreUnmodifiable: true),
            VaalOrb => VaalCorruption.Apply(ItemsFor(player), RollsFor(player), UniquesFor(player), MapDevices,
                DropsFor(player).UniqueWeight, target, context.Random, ignoreUnmodifiable: true),
            _ => null,
        };
        if (result is not null) context.Result = result;
        return Task.CompletedTask;
    }
}
