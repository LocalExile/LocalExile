using GameServer.Core.Protocol.Instance;

/// <summary>Native utility-flask orb pools and trigger conditions; all rolls use Mods.dat weights and ranges.</summary>
public static class FlaskEnchantments
{
    public const string Enkindling = "Metadata/Items/Currency/CurrencyEnkindlingOrb";
    public const string Instilling = "Metadata/Items/Currency/CurrencyInstillingOrb";
    public const uint CannotGain = Stat.LocalFlaskCannotGainChargesDuringFlaskEffect;
    public enum Trigger { Adjacent, End, Full, Guard, Travel, RareHit, Freeze, Chill, Shock, Ignite, Bleed, Poison, Block, SavageHit, LifeFlask }
    static uint TriggerStat(Trigger trigger) => TriggerStats[(int)trigger];
    static readonly uint[] TriggerStats = [.. Enum.GetValues<Trigger>().Select(trigger => Stat.Of("local_flask_use_on_" + (trigger switch
    {
        Trigger.Adjacent => "adjacent_flask_use", Trigger.End => "flask_effect_ended", Trigger.Full => "full_charges",
        Trigger.Guard => "guard_skill_used", Trigger.Travel => "travel_skill_used",
        Trigger.RareHit => "hitting_rare_unique_enemy_while_inactive", Trigger.Freeze => "affected_by_freeze",
        Trigger.Chill => "affected_by_chill", Trigger.Shock => "affected_by_shock", Trigger.Ignite => "affected_by_ignite",
        Trigger.Bleed => "affected_by_bleed", Trigger.Poison => "affected_by_poison", Trigger.Block => "damage_blocked",
        Trigger.SavageHit => "taking_savage_hit", _ => "using_a_life_flask",
    })))];
    public static bool Matches(IReadOnlyDictionary<uint, int> local, Trigger trigger, byte slot, byte sourceSlot,
        bool active) => local.GetValueOrDefault(TriggerStat(trigger)) > 0
        && (trigger != Trigger.Adjacent || Math.Abs(slot - sourceSlot) == 1)
        && (trigger != Trigger.RareHit || !active);

    public static bool BlocksGain(IReadOnlyDictionary<uint, int> local, bool active) => active && local.GetValueOrDefault(CannotGain) > 0;

    /// <summary>What an Instilling or Enkindling Orb can give a flask of this type, with the weights; none for a type the orbs
    /// refuse.</summary>
    public static IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> Pool(ItemCatalog.BaseType type, ModCatalog mods, bool instilling) =>
        type.Class != "UtilityFlask" || !type.Supported || type.Unmodifiable ? []
            : [.. mods.All.Where(m => m.GenerationType == (instilling ? 22 : 21)).Select(m => (Mod: m, Weight: m.WeightFor(type.Tags))).Where(m => m.Weight > 0)];

    public static Item? Apply(Item item, ItemCatalog.BaseType type, ModCatalog mods, bool instilling, Random random)
    {
        if (!item.Components.Contains("Flask")
            || !item.Components.Contains("Mods") || ItemModStats.IsLockedByCorruption(item, mods) || item.Mirrored) return null;
        var pool = Pool(type, mods, instilling);
        if (pool.Count == 0) return null;
        int roll = random.Next(pool.Sum(m => m.Weight));
        var chosen = pool[^1].Mod;
        foreach (var entry in pool) { roll -= entry.Weight; if (roll < 0) { chosen = entry.Mod; break; } }
        // Either orb replaces the flask's previous enchantments, including old Harvest and bench versions.
        var kept = item.Mods.Where(m =>
        {
            var mod = mods.ByHash(m.Hash);
            if (m.Section == ModSection.Enchant) return false;
            if (mod is not null && mod.ModType.Contains("FlaskEnchantment", StringComparison.Ordinal)) return false;
            return mod is null || !mod.Families.Intersect(chosen.Families).Any();
        });
        var result = item with { Mods = [.. kept, chosen.Roll(ModSection.Enchant, random)] };
        int maximum = Math.Max(1, type.MaxCharges + ItemModStats.Local(result, mods).GetValueOrDefault(Stat.LocalExtraMaxCharges));
        return result with { Charges = Math.Min(result.Charges, maximum) };
    }
}
