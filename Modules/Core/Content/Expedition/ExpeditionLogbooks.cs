using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Expedition;

public static class ExpeditionLogbooks
{
    public const string Type = "Metadata/Items/Expedition/ExpeditionLogbook";
    sealed record Location(ushort Hash, IReadOnlyList<int> Factions, IReadOnlySet<string> Tags);
    static IReadOnlyList<Location> locations = [];
    static IReadOnlyList<ModCatalog.Mod> implicits = [];
    static IReadOnlyList<ModCatalog.Mod> faridunImplicits = [];
    static ModCatalog.Mod?[] bossImplicits = new ModCatalog.Mod?[4];
    static IReadOnlyList<string> factionTags = [];

    public static void LoadData()
    {
        var areas = ClientTables.TableOrEmpty("WorldAreas").ToArray();
        var tags = ClientTables.TableOrEmpty("Tags").Select(t => t.TextOrNull("Id") ?? "").ToArray();
        string Tag(int row) => row >= 0 && row < tags.Length ? tags[row] : "";
        factionTags = [.. ClientTables.TableOrEmpty("ExpeditionFactions").Select(f => Tag(f.IntOrNull("Tags") ?? -1))];
        int[] factions = [.. Enumerable.Range(0, Math.Min(4, factionTags.Count))];
        locations = [.. ClientTables.TableOrEmpty("ExpeditionAreas")
            .Where(r => r.Index > 0 && r.IntOrNull("Area") is > 0 && r.Int("Area") < areas.Length)
            .Select(r => new Location((ushort)areas[r.Int("Area")].Int("HASH16"),
                factions,
                r.Ints("Tags").Select(Tag).Append("default").ToHashSet()))
            .Where(l => l.Factions.Count > 0)];
        implicits = [.. Items.Mods.All.Where(m => m.GenerationType == 23)];
        faridunImplicits = [.. implicits.Where(m => m.Stats.Any(s =>
            s.Id is Stat.MapExpeditionFaridunMonsterMarkerCountPlus or Stat.MapExpeditionFaridunEliteMarkerCountPlus))];
        var bosses = new ModCatalog.Mod?[4];
        foreach (var mod in implicits)
            foreach (var stat in mod.Stats)
                if (stat.Id == Stat.MapExpeditionSagaContainsBoss && stat.Min is >= 1 and <= 4)
                    bosses[stat.Min - 1] = mod;
        bossImplicits = bosses;
    }

    public static bool Ready => locations.Count > 0 && implicits.Count > 0 && Items.Find(Type) is { Supported: true };

    /// <summary>Returns the faction-gated boss implicit mod (<c>Mod[26370..26373]</c>: Medved 68+, Vorana 68+,
    /// Uhtred 75+, Olroth 81+) if eligible at <paramref name="level"/>, else null.</summary>
    public static ModCatalog.Mod? BossImplicitFor(int faction, int level) =>
        (uint)faction < (uint)bossImplicits.Length && bossImplicits[faction] is { } mod
        && level >= mod.Level && level <= mod.MaxLevel ? mod : null;

    /// <summary>Returns the boss id (<c>1..4</c>: Medved, Vorana, Uhtred, Olroth) carried by <paramref name="area"/>'s
    /// implicits, or null when the area has no guaranteed boss implicit.</summary>
    public static int? BossIdOf(ExpeditionSagaArea area)
    {
        foreach (var mod in area.Implicits)
        {
            if (Items.Mods.ByHash(mod.Hash) is not { } def) continue;
            for (int i = 0; i < def.Stats.Count && i < mod.Values.Count; i++)
                if (def.Stats[i].Id == Stat.MapExpeditionSagaContainsBoss && mod.Values[i] is >= 1 and <= 4)
                    return mod.Values[i];
        }
        return null;
    }

    public static Item? Create(int level, Random rng, bool fourImplicits) =>
        Create(level, rng, fourImplicits, rolls: null);

    public static Item? Create(int level, Random rng, bool fourImplicits, ItemRolls? rolls,
        ItemRarity? rarity = null, bool faridunImplicit = false, bool guaranteeBoss = false, bool identified = true)
    {
        if (!Ready || Items.Find(Type) is not { } type) return null;
        level = Math.Clamp(level, 1, 100);
        var choices = locations.OrderBy(_ => rng.Next()).Take(rng.Next(2, 4)).ToArray();
        var areas = new List<ExpeditionSagaArea>(choices.Length);
        int bossSlot = guaranteeBoss && choices.Length > 0 ? rng.Next(choices.Length) : -1;
        for (int idx = 0; idx < choices.Length; idx++)
        {
            var location = choices[idx];
            int faction = location.Factions[rng.Next(location.Factions.Count)];
            var seedImplicits = new List<ItemMod>();
            if (idx == bossSlot)
            {
                // Pick an eligible faction for this level if the randomly chosen one is below its boss gate (75/81).
                var bossMod = BossImplicitFor(faction, level);
                if (bossMod is null)
                {
                    var eligibleFactions = location.Factions.Where(f => BossImplicitFor(f, level) is not null).ToArray();
                    if (eligibleFactions.Length > 0)
                    {
                        faction = eligibleFactions[rng.Next(eligibleFactions.Length)];
                        bossMod = BossImplicitFor(faction, level);
                    }
                }
                if (bossMod is not null) seedImplicits.Add(bossMod.Roll(ModSection.Implicit, rng));
            }
            areas.Add(new(location.Hash, (byte)faction, 0, Roll(location, faction, level, rng, fourImplicits ? 4 : 3, seedImplicits)));
        }
        var saga = new ExpeditionSagaData((byte)level, areas);
        if (faridunImplicit) saga = WithFaridunImplicit(saga, rng);

        var item = ItemCatalog.Create(type, random: rng) with
        {
            ItemLevel = (byte)level,
            Identified = true,
            ExpeditionSaga = saga,
        };
        if (rolls is not null && rarity is ItemRarity.Magic or ItemRarity.Rare)
            item = rolls.Roll(item, rarity.Value, rng) with { Identified = identified };
        return item;
    }

    /// <summary>Retail-like drop rarity distribution for dropped Expedition Logbooks (~55% Normal, ~30% Magic,
    /// ~15% Rare, scaled by <paramref name="rarityMultiplier"/> for leagues such as Ruthless).</summary>
    public static ItemRarity RollDropRarity(Random rng, double rarityMultiplier = 1.0)
    {
        double mult = Math.Clamp(rarityMultiplier, 0.0, 5.0);
        double rareChance = Math.Clamp(0.15 * mult, 0.0, 0.75);
        double magicChance = Math.Clamp(0.30 * mult, 0.0, 1.0 - rareChance);
        double roll = rng.NextDouble();
        if (roll < rareChance) return ItemRarity.Rare;
        if (roll < rareChance + magicChance) return ItemRarity.Magic;
        return ItemRarity.Normal;
    }

    /// <summary>Appends a Faridun Logbook implicit (<c>Mod[26379]</c> monster markers or <c>Mod[26380]</c> elite marker,
    /// gated by area level and family 4937) to each location on <paramref name="saga"/> that does not yet carry one.</summary>
    public static ExpeditionSagaData WithFaridunImplicit(ExpeditionSagaData saga, Random rng)
    {
        var eligible = faridunImplicits.Where(m => m.Level <= saga.AreaLevel && m.MaxLevel >= saga.AreaLevel).ToArray();
        if (eligible.Length == 0) return saga;
        var updated = new List<ExpeditionSagaArea>(saga.Areas.Count);
        foreach (var area in saga.Areas)
        {
            bool hasFaridun = area.Implicits.Any(m => Items.Mods.ByHash(m.Hash) is { } def && def.Stats.Any(s =>
                s.Id is Stat.MapExpeditionFaridunMonsterMarkerCountPlus or Stat.MapExpeditionFaridunEliteMarkerCountPlus));
            if (hasFaridun || area.Implicits.Count >= 7)
            {
                updated.Add(area);
                continue;
            }
            var chosen = eligible[rng.Next(eligible.Length)];
            updated.Add(area with { Implicits = [.. area.Implicits, chosen.Roll(ModSection.Implicit, rng)] });
        }
        return saga with { Areas = updated };
    }

    static byte AreaLevel(Player player) =>
        (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);

    static IReadOnlyList<ItemMod> Roll(Location location, int faction, int level, Random rng, int count, IReadOnlyList<ItemMod> existing)
    {
        var tags = location.Tags.ToHashSet();
        if (faction < factionTags.Count) tags.Add(factionTags[faction]);
        var pool = implicits.Where(m => m.Level <= level && m.MaxLevel >= level && m.WeightFor(tags) > 0).ToList();
        var mods = existing.ToList();
        var families = existing.SelectMany(m => Items.Mods.ByHash(m.Hash)?.Families ?? []).ToHashSet();
        for (int i = mods.Count; i < count; i++)
        {
            var available = pool.Where(m => !m.Families.Any(families.Contains)).ToArray();
            int total = available.Sum(m => m.WeightFor(tags));
            if (total == 0) break;
            int roll = rng.Next(total);
            var chosen = available.First(m => (roll -= m.WeightFor(tags)) < 0);
            mods.Add(chosen.Roll(ModSection.Implicit, rng));
            families.UnionWith(chosen.Families);
            pool.Remove(chosen);
        }
        return mods;
    }

    public static Item Prepare(Player player, Item item)
    {
        var catalog = ItemsFor(player);
        if ((catalog.ByHash(item.TypeHash) ?? Items.ByHash(item.TypeHash))?.Id != Type || !Ready) return item;
        int level = Math.Clamp(item.ItemLevel > 1 ? (int)item.ItemLevel : AreaLevel(player), 1, 100);
        var rng = AreaRng(player);
        var saga = item.ExpeditionSaga;
        if (saga is null || saga.AreaLevel == 0 || saga.Areas.Count == 0)
        {
            saga = Create(level, rng, false)?.ExpeditionSaga;
            if (saga is null) return item;
            item = item with { ItemLevel = (byte)level, Identified = true, ExpeditionSaga = saga };
        }
        else if (item.ItemLevel == 0)
        {
            item = item with { ItemLevel = (byte)level };
        }

        // Retail drop rarity rolling (Normal/Magic/Rare with Domain-5 explicit mods, unidentified when Magic/Rare).
        if (item.Rarity == ItemRarity.Normal && item.Mods.Count == 0 && !item.Corrupted)
        {
            var dropRarity = RollDropRarity(rng, LeagueFor(player).Rules.EquipmentRarityMultiplier);
            if (dropRarity is ItemRarity.Magic or ItemRarity.Rare)
                item = RollsFor(player).Roll(item, dropRarity, rng) with { Identified = false };
        }

        var mapMods = MapModsOf(player);
        // Expedition Scarab of Infusion: 4-implicit Logbook upgrade.
        if (mapMods?.Get(Stat.MapExpeditionPctChanceLogbooksDropWithFourImplicits) is int fourChance
            && fourChance > 0 && (fourChance >= 100 || rng.Next(100) < fourChance))
        {
            saga = saga with
            {
                Areas = [.. saga.Areas.Select(area =>
                    area.Implicits.Count >= 4 || locations.FirstOrDefault(l => l.Hash == area.AreaHash) is not { } location ? area
                        : area with { Implicits = Roll(location, area.Faction, saga.AreaLevel, rng, 4, area.Implicits) })],
            };
            item = item with { ExpeditionSaga = saga };
        }

        // Faridun implicit chance (Stat 22429 -> Mods 26379/26380).
        if (mapMods?.Get(Stat.MapExpeditionPctChanceLogbooksDropWithFaridunImplicit) is int faridunChance
            && faridunChance > 0 && (faridunChance >= 100 || rng.Next(100) < faridunChance))
        {
            saga = WithFaridunImplicit(saga, rng);
            item = item with { ExpeditionSaga = saga };
        }

        return item;
    }
}
