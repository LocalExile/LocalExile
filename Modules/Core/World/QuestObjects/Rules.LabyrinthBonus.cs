using GameServer.Core;

static partial class QuestobjectsRules
{
    // The Eternal Labyrinths a bonus offering opens (LabyrinthBonusItems; the option the plaza chose stays with the run,
    // LabyrinthDay.OptionOf). What each changes is in its CurrencyItems description: Tribute's Labyrinth of Fortune "The
    // Labyrinth's rewards have been enriched", Gift's of Opportunity "The Divine Font can be used additional times",
    // Dedication's of Potential "The Divine Font will offer additional Corrupted Gem crafting options". The amounts are
    // the client's Mods rows of those effects (LabyrinthChestsOverride5, LabyrinthOwnerExtraEnchants_).
    const string TributeToTheGoddess = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddessTribute";
    const string GiftToTheGoddess = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddessGift";
    const string DedicationToTheGoddess = "Metadata/Items/MapFragments/CurrencyOfferingToTheGoddessDedication";

    // The bonus offering the run of this room was opened with (its BaseItemTypes Id), or null.
    static string? LabyrinthBonusOffering(Player player)
    {
        int option = LabyrinthDay.OptionOf(player.Layout.Id, player.Seed);
        if (option <= 0 || !ClientTables.Has("LabyrinthBonusItems") || !ClientTables.Has("BaseItemTypes")) return null;
        var rows = ClientTables.Table("LabyrinthBonusItems");
        var baseItems = ClientTables.Table("BaseItemTypes");
        return option <= rows.Count && rows[option - 1].IntOrNull("BaseItemType") is int b && b >= 0 && b < baseItems.Count
            ? baseItems[b].Text("Id") : null;
    }

    // A Mods row's first stat value (Stat1Min), or the fallback when the client has no such row.
    static int LabyrinthBonusModValue(string modId, int fallback)
    {
        if (!ClientTables.Has("Mods")) return fallback;
        foreach (var row in ClientTables.Table("Mods"))
            if (row.Text("Id") == modId) return row.IntOrNull("Stat1Min") ?? fallback;
        return fallback;
    }

    // Izaro's Treasure in the Labyrinth of Fortune: drawn from the chests of LabyrinthIzaroChests tier 5
    // (labyrinth_override_chest_difficulty, Mods LabyrinthChestsOverride5).
    static int IzaroChestTier(Player player, int tier) =>
        LabyrinthBonusOffering(player) == TributeToTheGoddess ? LabyrinthBonusModValue("LabyrinthChestsOverride5", 5) : tier;

    // The Divine Font's extra uses in the Labyrinth of Opportunity (labyrinth_owner_x_addition_enchants, Mods
    // LabyrinthOwnerExtraEnchants_).
    static int DivineFontExtraUses(Player player) =>
        LabyrinthBonusOffering(player) == GiftToTheGoddess ? LabyrinthBonusModValue("LabyrinthOwnerExtraEnchants_", 6) : 0;

    // The Labyrinth of Potential's font also offers the corrupted gem crafts (LabyrinthCraftOptions with
    // input_is_corrupted).
    static bool DivineFontOffersCorrupted(Player player) => LabyrinthBonusOffering(player) == DedicationToTheGoddess;
}
