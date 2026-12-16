using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Shrines;

namespace GameServer.Modules.Abyss;

/// <summary>A Mirage's Abyss (the wiki's Mirage page, Abyss row): a closed pit can leave a strongbox, a Tormented Spirit
/// or a lesser shrine beside it (<c>map_abyss_faridun_surprise_enabled</c>), and the Stygian Spire can drop a rare
/// Stygian Vise with an Eye Jewel effect prefix (<c>map_abyss_faridun_spire_%_chance_to_drop_special_abyss_belt</c>).</summary>
static class AbyssMirage
{
    enum Surprise { Strongbox, Spirit, Shrine }

    // Neither the chance nor the weights are documented: a third of the pits, one equal-weight surprise each.
    const int ChancePct = 33;

    /// <summary><c>Mods</c> 39519..39526, the Mirage's Stygian Vise prefixes (spawn weight 0: forced on the drop).</summary>
    static readonly string[] ViseMods =
    [
        "MagicSearchingJewelEffect", "MagicMurderousJewelEffect", "MagicHypnoticJewelEffect", "MagicGhastlyJewelEffect",
        "RareSearchingJewelEffect", "RareMurderousJewelEffect", "RareHypnoticJewelEffect", "RareGhastlyJewelEffect",
    ];

    /// <summary><see cref="GameEvents.Drops"/>: the Stygian Spire's extra rare Stygian Vise.</summary>
    public static void Drops(DropRoll roll)
    {
        if (!roll.Monster.VarietyId.Equals(AbyssScarabs.Spire, StringComparison.Ordinal)
            || MapModsOf(roll.Player) is not { } mods) return;
        int chance = mods.Get(Stat.MapAbyssFaridunSpirePctChanceToDropSpecialAbyssBelt);
        var rng = Random.Shared;
        if (chance <= 0 || rng.Next(100) >= chance) return;
        var items = ItemsFor(roll.Player);
        int level = Math.Clamp(roll.Monster.Level, 1, 100);
        if (items.Find(AbyssJewels.StygianVise) is not { Supported: true } vise
            || items.Mods.ById(ViseMods[rng.Next(ViseMods.Length)]) is not { } mod || level < mod.Level) return;
        var item = ItemCatalog.Create(vise) with { ItemLevel = (byte)level };
        roll.Made.Add(RollsFor(roll.Player).Roll(item, ItemRarity.Rare, rng, guaranteed: mod) with { Identified = false });
    }

    public static async Task AtPit(Player player, (int X, int Y) pit, int level)
    {
        if (MapModsOf(player) is not { } mods || mods.Get(Stat.MapAbyssFaridunSurpriseEnabled) <= 0) return;
        var rng = new Random(unchecked((int)player.Seed ^ pit.X * 7919 ^ pit.Y * 104729 ^ 0x4D495241));
        if (rng.Next(100) >= ChancePct) return;
        double angle = rng.NextDouble() * Math.Tau;
        int radius = rng.Next(10, 15);
        var at = player.Layout.Near(((int)(pit.X + radius * Math.Cos(angle)), (int)(pit.Y + radius * Math.Sin(angle))));
        switch ((Surprise)rng.Next(3))
        {
            case Surprise.Strongbox:
                await MapStrongboxes.SpawnAt(player, [new(at.X, at.Y, null, level, mods)], rng);
                break;
            case Surprise.Spirit:
                await MapTorment.SpawnSpiritsAt(player, [at], (byte)level);
                break;
            case Surprise.Shrine:
                var choices = ShrineCatalog.All.Where(s => s.Lesser && !s.PvPOnly).ToArray();
                if (choices.Length != 0) await ShrineManager.SpawnLesser(player, at, 10, choices[rng.Next(choices.Length)].Id);
                break;
        }
    }
}
