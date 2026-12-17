using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Game;

static class HeistModifierMagnitudes
{
    static readonly string[] ScaledValueInputs = ["value", "ordinary_effect", "effect", "more"];

    internal static int ScaleValue(int value, long ordinaryEffect, long effect, int more)
    {
        decimal scaled = (decimal)value * (100 + ordinaryEffect + effect) / 100 * more;
        int code = (int)Math.Clamp(decimal.Truncate(scaled), int.MinValue, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("heist_modifier_scaled_value", code, ScaledValueInputs, [value, ordinaryEffect, effect, more]), int.MinValue, int.MaxValue);
    }

    public static ItemModStats.ModifierValueRule? For(Item item, ModCatalog mods)
    {
        Dictionary<string, long>? effects = null;
        var catalyst = AlternateQuality.RuleOf(item);
        long enchantEffect = 0;
        long implicitEffect = 0;
        int implicitMore = 1;
        bool hasEffectStat = false;
        foreach (var mod in ItemModStats.AllMods(item))
            if (mods.ByHash(mod.Hash) is { } row)
                for (int index = 0; index < row.Stats.Count && index < mod.Values.Count; index++)
                {
                    if (row.Stats[index].Id == Stat.LocalEnchantStatMagnitudePlusPct)
                    { enchantEffect += mod.Values[index]; hasEffectStat = true; continue; }
                    // "X% increased Implicit Modifier magnitudes" raises the values of the same item's implicit-section
                    // mods, the same way the enchant stat beside it in Stats.dat raises enchant mods below. Read raw
                    // here, like the enchant stat: the value itself is never scaled.
                    if (row.Stats[index].Id == Stat.LocalImplicitStatMagnitudePlusPct)
                    { implicitEffect += mod.Values[index]; hasEffectStat = true; continue; }
                    // "Implicit Modifier magnitudes are doubled / tripled" (The Grey Spire, String of Servitude): a more
                    // multiplier on the implicit section, after the increased effects (catalyst quality, the stat above).
                    if (IsImplicitMore(row.Stats[index].Id))
                    {
                        if (mod.Values[index] != 0)
                            implicitMore *= row.Stats[index].Id == Stat.LocalImplicitModifierMagnitudesTripled ? 3 : 2;
                        hasEffectStat = true; continue;
                    }
                    if (Tag(row.Stats[index].Name) is not { } tag) continue;
                    hasEffectStat = true;
                    if (mod.Section != ModSection.Enchant) continue;
                    effects ??= new(StringComparer.Ordinal);
                    effects[tag] = effects.GetValueOrDefault(tag) + mod.Values[index];
                }
        return hasEffectStat || catalyst is not null ? Adjust : null;

        int? Adjust(ItemMod mod, ModCatalog.Mod row, int index, long ordinaryEffect)
        {
            var stat = row.Stats[index];
            int value = mod.Values[index];
            if (Tag(stat.Name) is not null || stat.Id == Stat.LocalEnchantStatMagnitudePlusPct
                || stat.Id == Stat.LocalImplicitStatMagnitudePlusPct || IsImplicitMore(stat.Id)) return value;
            if (row.Unscalable
                || row.GrantedEffects != 0 || !stat.Scalable) return null;

            long effect = 0;
            if (mod.Section == ModSection.Explicit && effects is not null)
                foreach (var (tag, percent) in effects)
                    if (row.Tags.Contains(tag)) effect += percent;
            if (catalyst?.Matches(mod, row) == true) effect += item.Quality;
            if (mod.Section == ModSection.Enchant) effect += enchantEffect;
            if (mod.Section == ModSection.Implicit) effect += implicitEffect;
            int more = mod.Section == ModSection.Implicit ? implicitMore : 1;
            if (effect == 0 && more == 1) return null;

            // Increased first, then the more multiplier, then one rounding toward zero (local rule: the order is not
            // published; the wiki only calls the doubling "more", multiplying with catalyst quality).
            return ScaleValue(value, ordinaryEffect, effect, more);
        }
    }

    static bool IsImplicitMore(uint id) =>
        id == Stat.LocalImplicitModifierMagnitudesDoubled || id == Stat.LocalImplicitModifierMagnitudesTripled;

    // The category in the stat id is also the native modifier tag, with two spelling differences.
    static string? Tag(string id)
    {
        const string prefix = "heist_enchantment_", suffix = "_mod_effect_+%";
        if (id.Length <= prefix.Length + suffix.Length || !id.StartsWith(prefix, StringComparison.Ordinal)
            || !id.EndsWith(suffix, StringComparison.Ordinal)) return null;
        return id[prefix.Length..^suffix.Length] switch
        {
            "defence" => "defences",
            "casterdamage" => "caster_damage",
            var tag => tag,
        };
    }
}
