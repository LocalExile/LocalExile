using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal static class BetrayalRewards
{
    // Some veils use a member's old name. Match the mod, including its side, rather than inventing a prefix.
    internal static Item? Veiled(ItemCatalog items, ItemRolls rolls, Member member, int level, bool fractured, Random rng)
    {
        string name = member.Id switch
        {
            "Guff" => "Brinerot", "Korell" => "Keema", "ItThatFled" => "It", "Aisling" => "Aislin", _ => member.Id,
        };
        var veil = items.Mods.All.FirstOrDefault(m => m.Domain == VeiledOrbs.VeiledDomain
            && m.Id.StartsWith(name + "Veiled", StringComparison.Ordinal));
        if (veil == null) return null;
        var bases = items.All.Where(t => t.CanHaveVeiledMods && t.DropLevel <= level && ItemDrops.Droppable(t)
            && (!fractured || t.CanBeFractured) && !t.Unmodifiable).ToArray();
        if (bases.Length == 0) return null;
        for (int i = 0; i < 8; i++)
        {
            var type = bases[rng.Next(bases.Length)];
            var (sockets, links) = items.DropSockets(type, level, rng);
            var item = ItemCatalog.Create(type, sockets, links, rng) with { ItemLevel = (byte)level };
            if (rolls.Pool(type, item).Count == 0) continue;
            item = rolls.Roll(item, ItemRarity.Rare, rng, guaranteed: veil) with { Identified = true };
            // ItemRolls sorts prefixes before suffixes. A guaranteed suffix can follow several prefixes.
            var mods = item.Mods.ToList();
            int at = mods.FindIndex(m => m.Section == ModSection.Explicit && m.Hash == veil.Hash);
            if (at < 0) continue;
            if (!fractured) return item;
            // FracturedCount counts from the first explicit, so only fractured drops need the veil moved forward.
            int first = mods.FindIndex(m => m.Section == ModSection.Explicit);
            var veiled = mods[at];
            mods.RemoveAt(at);
            mods.Insert(first, veiled);
            return item with { Mods = mods, FracturedCount = 1 };
        }
        return null;
    }

    // BetrayalTraitorRewards names these scarab families for the corresponding division and member.
    internal static string? Scarab(Member member) => (member.Job, member.Id) switch
    {
        (Job.Fortification, "Haku") => "Domination",
        (Job.Fortification, "Janus") => "Settlers",
        (Job.Intervention, var id) => id switch
        {
            "Haku" => "StrongboxNew", "Elreon" => "Beyond", "Tora" => "Ritual", "Vagan" => "LegionNew",
            "Vorici" => "Harvest", "Hillock" => "InfluenceNew", "Leo" => "Ultimatum", "Guff" => "BlightNew",
            "Janus" => "Expedition", "ItThatFled" => "BreachNew", "Gravicius" => "DivinationCardsNew",
            "Jorgin" => "BeastsNew", "Korell" => "Essence", "Rin" => "MapsNew", "Cameria" => "Delirium",
            "Aisling" => "TormentNew", "Riker" => "UniquesNew", _ => null,
        },
        _ => null,
    };

    internal const string Key = "Metadata/Items/MapFragments/CurrencyMastermindsLair";

    // MapDeviceRecipes.MastermindsLair consumes a single Syndicate Medallion. The rate is server calibration.
    public static async Task Medallion(Player player, BetrayalRun run)
    {
        if (ItemsFor(player).ById(Key) is not { Supported: true } type) return;
        var cell = run.ChoiceCell ?? run.Plan.MemberCell;
        var ground = new WorldItemObject(cell.X, cell.Y, ItemCatalog.Create(type));
        uint id = player.Instance.Ground.Add(ground, player);
        await SendGroundItem(player, id, ground, $"0x02bb Syndicate Medallion 0x{id:x}", justDropped: true);
    }

    public static async Task Drop(Player player, BetrayalRun run, int count)
    {
        var rng = AreaRng(player);
        var cell = run.ChoiceCell ?? run.Plan.MemberCell;
        int chance = MapModsOf(player)?.Get(Stat.MapBetrayalPctChanceVeiledItemsToDropWithFracturedVeiledMod) ?? 0;
        var items = ItemsFor(player);
        var scarab = run.Plan.Raid != null && Scarab(run.Plan.Member) is { } family
            ? items.ById($"Metadata/Items/Scarabs/Scarab{family}1") : null;
        for (int i = 0; i < count; i++)
        {
            var item = scarab is { Supported: true } ? ItemCatalog.Create(scarab)
                : Veiled(items, RollsFor(player), run.Plan.Member, run.Level, rng.Next(100) < chance, rng);
            if (item == null)
            {
                Console.WriteLine($"[betrayal] no eligible veiled base for {run.Plan.Member.Id} at level {run.Level}");
                continue;
            }
            var at = player.Layout.Near((cell.X + rng.Next(-5, 6), cell.Y + rng.Next(-5, 6)));
            var ground = new WorldItemObject(at.X, at.Y, item);
            uint id = player.Instance.Ground.Add(ground, player);
            string label = $"{run.Plan.Member.Id} rewards {items.ByHash(item.TypeHash)?.Name} 0x{id:x} at ({at.X}, {at.Y})";
            Console.WriteLine($"[betrayal] {label}");
            await SendGroundItem(player, id, ground, $"0x02bb {label}", justDropped: true);
        }
    }
}
