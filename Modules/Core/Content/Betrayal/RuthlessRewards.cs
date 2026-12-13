using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

// BetrayalTraitorRewards.Description2 and the HardMode* chest rows describe a separate reward table.
internal static class RuthlessRewards
{
    internal static (string Theme, string Family)? Scarab(Member member) => (member.Job, member.Id) switch
    {
        (Job.Intervention, "Haku") => ("Ambush", "StrongboxNew"),
        (Job.Intervention, "Elreon") => ("Unique", "UniquesNew"),
        (Job.Intervention, "Tora") => ("Cartography", "MapsNew"),
        (Job.Intervention, "Vagan") => ("Legion", "LegionNew"),
        (Job.Intervention, "Vorici") => ("Delirium", "Delirium"),
        (Job.Intervention, "Hillock") => ("Abyss", "AbyssNew"),
        (Job.Intervention, "Leo") => ("Ultimatum", "Ultimatum"),
        (Job.Intervention, "Guff") => ("Incursion", "Incursion"),
        (Job.Intervention, "Janus") => ("Expedition", "Expedition"),
        (Job.Intervention, "ItThatFled") => ("Breach", "BreachNew"),
        (Job.Intervention, "Gravicius") => ("Ritual", "Ritual"),
        (Job.Intervention, "Jorgin") => ("Bestiary", "BeastsNew"),
        (Job.Intervention, "Korell") => ("Influence", "InfluenceNew"),
        (Job.Intervention, "Rin") => ("Map", "MapsNew"),
        (Job.Intervention, "Cameria") => ("Delve", "SulphiteNew"),
        (Job.Intervention, "Aisling") => ("Torment", "TormentNew"),
        (Job.Intervention, "Riker") => ("Blight", "BlightNew"),
        (Job.Research, "Haku") => ("Anarchy", "Anarchy"),
        (Job.Research, "Janus") => ("Essence", "Essence"),
        (Job.Research, "Leo") => ("Harvest", "Harvest"),
        (Job.Research, "Rin") => ("Beyond", "Beyond"),
        (Job.Research, "Tora") => ("Domination", "Domination"),
        _ => null,
    };

    internal static string Theme(Member member) => Scarab(member) is { } scarab ? scarab.Theme + "Scarab" : member.Id switch
    {
        "Aisling" => "Boots", "Cameria" => "Rings", "Elreon" => "Shield", "Gravicius" => "BodyArmour",
        "Guff" => "Gloves", "Hillock" => "Belts", "ItThatFled" => "Jewel", "Jorgin" => "Amulets",
        "Korell" => "Helmet", "Leo" => "Flasks", "Rin" => "Maps", "Tora" => "SkillGem", "Vagan" => "Weapons",
        "Janus" => member.Job == Job.Fortification ? "QualityCurrency" : "Currency",
        "Haku" => member.Job == Job.Transportation ? "HighRarity" : "Generic",
        "Riker" => member.Job == Job.Research ? "Fractured" : "Quiver",
        _ => "Generic",
    };

    static readonly string[] Quality = [CurrencyEffects.ArmourersScrap, CurrencyEffects.BlacksmithsWhetstone,
        CurrencyEffects.GlassblowersBauble, CurrencyEffects.GemcuttersPrism];

    public static Item? Roll(ItemCatalog items, ItemRolls rolls, ItemDrops drops, Member member, int level, Random rng)
    {
        Item? ById(string id) => items.ById(id) is { Supported: true } type ? ItemCatalog.Create(type) : null;
        if (Scarab(member) is { } scarab) return BetrayalRewards.FamilyScarab(drops, rng, level, scarab.Family);
        string theme = Theme(member);
        if (theme == "QualityCurrency") return ById(Quality[rng.Next(Quality.Length)]);
        if (theme == "Currency") return drops.CurrencyDrop(level, rng, excludeScrolls: true)?.Item;
        if (theme == "SkillGem") return drops.GemDrop(level, rng, supportsOnly: rng.Next(2) == 0)?.Item;
        if (theme == "Maps") return ById("Metadata/Items/Maps/MapKeyTier" + Math.Clamp(level - 67, 1, 16));
        if (member.Id == "Vorici") return ById(member.Job switch
        {
            Job.Fortification => CurrencyEffects.JewellersOrb,
            Job.Transportation => CurrencyEffects.ChromaticOrb,
            _ => CurrencyEffects.OrbOfFusing,
        });
        var bases = items.All.Where(t => t.Supported && t.DropLevel <= level && !t.Unmodifiable && ItemDrops.Droppable(t)
            && (theme switch
            {
                "Generic" or "HighRarity" => t.CanHaveVeiledMods,
                "Fractured" => t.CanBeFractured && t.CanHaveVeiledMods,
                "Weapons" => t.Components.Contains("Weapon"),
                "Flasks" => t.Components.Contains("Flask"),
                "BodyArmour" => t.Class == "Body Armour",
                "Belts" or "Rings" or "Amulets" => t.Class == theme[..^1],
                _ => t.Class == theme,
            })).ToArray();
        for (int i = 0; i < 8 && bases.Length > 0; i++)
        {
            var type = bases[rng.Next(bases.Length)];
            var (sockets, links) = items.DropSockets(type, level, rng);
            var blank = ItemCatalog.Create(type, sockets, links, rng) with { ItemLevel = (byte)level };
            if (rolls.Pool(type, blank).Count == 0) continue;
            var item = rolls.Roll(blank, theme == "Flasks" ? ItemRarity.Magic : ItemRarity.Rare, rng);
            return theme == "Fractured" ? ItemRolls.FractureDropped(item, type, rng) : item;
        }
        return null;
    }
}
