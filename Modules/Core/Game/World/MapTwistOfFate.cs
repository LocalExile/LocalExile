using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

public static partial class Game
{
    public static void TwistOfFate(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area: { UsesAtlas: true, Tier: > 0 } } opening
            || MapDevices.Atlas is not { } atlas
            || atlas.ByHash16(opening.Area.Hash16) is not { RequiresSpecificItem: false }) return;

        var slots = request.Slots.ToArray();
        int index = Array.FindIndex(slots, slot => slot.IsMap);
        if (index < 0 || slots[index] is not { Rarity: ItemRarity.Rare, Corrupted: true, SourceItem: { } item } slot)
            return;

        var player = request.Player;
        string owner = Program.CharacterName(player);
        var passives = LoadMapAtlas(LeagueFor(player).Id, owner, opening.Mods, instanceSeed: 0).Atlas;
        if (passives.GetValueOrDefault(Stat.AtlasKeystoneCorruptionRoulette) <= 0) return;
        var items = ItemsFor(player);
        var rolls = RollsFor(player);
        if (items.ByHash(item.TypeHash) is not { } type || rolls.Pool(type, item).Count == 0) return;

        var rng = AreaRng(player);
        var rerolled = rolls.Roll(item, ItemRarity.Rare, rng, respectMetamods: false);
        int extra = passives.GetValueOrDefault(Stat.CorruptionRouletteHasAdditionalMods) > 0 ? rng.Next(1, 4) : 0;
        for (int i = 0; i < extra; i++)
        {
            if (rolls.AddAffix(rerolled, 5, rng, respectMetamods: false) is not { } added) break;
            rerolled = added;
        }
        slots[index] = slot with { Mods = rerolled.Mods, SourceItem = rerolled, NameWords = rerolled.NameWords };

        var area = opening.Area;
        // A Divine Vessel binds its capture to the boss in the checked area.
        if (opening.PantheonSoul is null)
        {
            var alternatives = atlas.Layouts.Where(layout => !layout.RequiresSpecificItem && layout.Hash16 != area.Hash16).ToArray();
            if (alternatives.Length > 0)
            {
                var layout = alternatives[rng.Next(alternatives.Length)];
                area = area with { Hash16 = layout.Hash16, Id = layout.Id, Name = layout.Name };
            }
        }
        // The device consumes the checked slots. The rolled modifiers belong to this opening only.
        request.Opening = opening with { Area = area, Mods = MapDevices.ModsOf(slots, items.Mods) };
    }
}
