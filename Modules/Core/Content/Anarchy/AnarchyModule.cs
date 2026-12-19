using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Anarchy;

/// <summary>
/// Anarchy: wild Rogue Exiles. A new instance rolls CoreLeagues row 0 at its WorldAreaLeagueChances +0x8 chance (5% in
/// the campaign's and the maps' areas; none in The Twilight Strand and The Coast), and each exile it gets stands alone
/// away from the packs, a unique monster with its level's more life (RogueExileLifeScalingPerLevel). A map's stats (its
/// affixes, the Anarchy scarabs, the Atlas tree's Anarchy wheel) add exiles, pair them, gigantify them, make them
/// exceptional, guard the map boss with them and change what they drop. Agents/docs/game/league-encounters.md.
/// </summary>
public sealed class AnarchyModule : IModule
{
    /// <summary>The most exiles one area places, whatever its stats add up to.</summary>
    const int MostExiles = 40;

    /// <summary>An exile placed in this instance, for its drops.</summary>
    sealed record Exile(uint Id, string VarietyId, bool Exceptional, bool Special, bool Bodyguard);

    sealed class Placed { public readonly Dictionary<uint, Exile> Exiles = []; }
    static readonly RuleTable<InstanceState, Placed> PlacedExiles = new();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        GameEvents.AreaPopulated.Add(module.Manifest.Id, area => Place(module, area));
        GameEvents.Drops.Add(module.Manifest.Id, Drops);
        GameEvents.MapOpening.Add(module.Manifest.Id, Opening);
        MapStrongboxes.RogueExiles.Add(module.Manifest.Id, (player, at, count) => StrongboxGuards(module, player, at, count));
        MapTorment.IsMapRogueExile.Add(module.Manifest.Id,
            monster => monster.Variety is { } variety && RogueExiles.Current.IsExile(variety.Id));
    }

    static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening
            || RogueExiles.Current.Pick(opening.Area.Level, new Random(0)) is null) return;
        request.HandledContent.Add("RogueExiles");
        if (opening.Mods.Get(Stat.MapNoExiles) > 0 || global::Game.NativeAreaRule(opening.Area.Hash16, Stat.MapNoExiles) > 0)
            request.ContentWarnings.Add(("RogueExiles.Disabled", $"area={opening.Area.Id}: Rogue Exiles are disabled by map_no_exiles"));
    }

    static async Task<IReadOnlyList<uint>> StrongboxGuards(IModuleContext module, Player player, (int X, int Y) at, int count)
    {
        if (count <= 0 || player.Instance is not { } instance || player.Closed || player.LeavingArea || player.Layout.Walkable is null) return [];
        var stats = AreaLeagueStats(player);
        if (stats.GetValueOrDefault(Stat.MapNoExiles) > 0 || global::Game.NativeAreaRule(player.Layout.Hash, Stat.MapNoExiles) > 0)
            return [];
        var placed = PlacedExiles.GetOrCreateValue(instance);
        var rng = new Random(unchecked((int)player.Seed ^ at.X * 397 ^ at.Y * 7919));
        List<string> used;
        lock (placed) used = placed.Exiles.Values.Select(e => e.VarietyId).ToList();
        byte level = (byte)Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } map ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        var ids = new List<uint>();
        for (int i = 0; i < Math.Clamp(count, 0, MostExiles); i++)
        {
            bool paired = stats.GetValueOrDefault(Stat.MapRogueExilesAreDoubled) > 0;
            for (int n = 0; n < (paired ? 2 : 1); n++)
            {
                if (!module.Lifetime.IsActive || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return ids;
                double angle = (i * 2 + n) * 2.4;
                var spot = player.Layout.Near((at.X + (int)Math.Round(Math.Cos(angle) * 12), at.Y + (int)Math.Round(Math.Sin(angle) * 12)));
                uint? id = await SpawnExile(module, player, level, spot,
                    stats, rng, used, false, placed, "strongbox guard", aggro: true, guardInstance: instance);
                if (id is null or 0) return ids;
                ids.Add(id.Value);
            }
        }
        return ids;
    }

    static async Task Place(IModuleContext module, AreaPopulated area)
    {
        var player = area.Player;
        var layout = player.Layout;
        if (!AllowsRandomLeagueEncounters(player) || player.Instance is null || layout.Walkable is not { } walkable) return;
        var stats = AreaLeagueStats(player);
        int S(uint name) => stats.GetValueOrDefault(name);
        var placed = PlacedExiles.GetOrCreateValue(player.Instance);
        if (S(Stat.MapNoExiles) > 0 || global::Game.NativeAreaRule(layout.Hash, Stat.MapNoExiles) > 0) return;
        // The encounter's own draws, apart from the packs' (the same instance gets the same exiles).
        var rng = new Random(area.Seed ^ 0x416e6172);
        bool Chance(int percent) => percent > 0 && rng.Next(100) < percent;
        int count = S(Stat.MapDisableRogueExilesFromChance) > 0 ? 0
            : LeagueChances.Current.Count(layout.Id, LeagueChances.Anarchy, rng,
                alternate: LeagueFor(player).HardMode,
                increased: S(Stat.MapLeagueBaseChancePlusPctFinal),
                added: S(Stat.MapLeagueContentAdditionalChancePct) + S(Stat.MapRogueExileChancePct));
        // What the map adds: its affixes' and the Anarchy Scarab's exiles, Unexpected Stranger's one.
        count += S(Stat.MapSpawnExtraExiles) + S(Stat.MapHiddenSpawnExtraExiles) + S(Stat.MapLeaguestoneAdditionalRogueExiles);
        count = Math.Max(count, S(Stat.MapLeaguestoneOverrideBaseNumRogueExiles));
        // Additional Exile Spawn Chance: each 100% is one more, the rest a chance of one.
        int additional = S(Stat.MapAdditionalRogueExileChancePct);
        count += additional / 100 + (Chance(additional % 100) ? 1 : 0);
        if (Chance(S(Stat.MapSpawnExilePerAreaPct))) count++;
        // Ruckus: a chance of many at once.
        if (Chance(S(Stat.MapSpawnManyExilesChancePct))) count += S(Stat.MapSpawnManyExilesNum);
        // A module's own (GameEvents.AdditionalRogueExiles), with these same draws.
        if (GameEvents.AdditionalRogueExiles.Any)
            foreach (var run in GameEvents.AdditionalRogueExiles.For(player)) count += run(player, S, rng);
        // Jumbled Abundance: each of its additions is a strongbox, an essence, a shrine or an exile alike.
        for (int i = S(Stat.MapContainsXAdditionalStrongboxesEssencesShrinesOrRogueExiles); i > 0; i--)
            if (rng.Next(4) == 0) count++;
        int exceptional = S(Stat.MapContainsXAdditionalExceptionalRogueExiles);
        // MapSupporterRogueGiants: "Area contains {0} Gigantic Rogue Exiles", each one more, gigantified.
        int giants = S(Stat.MapContainsXRogueGiants);
        count = Math.Min(count + giants + exceptional, MostExiles);
        var taken = area.Taken.ToList();
        List<string> used = [];
        for (int i = 0; i < count; i++)
        {
            if (AreaPopulation.EncounterSpot(area, taken, rng) is not { } at) break;
            taken.Add(at);
            // The exceptional ones come last, so a capped count keeps the ones the scarab promised first; the gigantic
            // ones before them.
            bool isExceptional = i >= count - exceptional;
            bool isGiant = !isExceptional && i >= count - exceptional - giants;
            bool paired = S(Stat.MapRogueExilesAreDoubled) > 0 || Chance(S(Stat.MapRogueExilesAreDoubledChancePct));
            for (int n = 0; n < (paired ? 2 : 1); n++)
            {
                var spot = n == 0 ? at : (at.X + 5, at.Y);
                if (await SpawnExile(module, player, area.Level, spot, stats, rng, used, isExceptional && n == 0, placed, "wild",
                    giant: isGiant && n == 0, bulk: true, wild: true) is null) return;
            }
        }
        await GuardBosses(module, player, area.Level, stats, rng, used, placed);
    }

    /// <summary>Royal Guard and the two-exile map boss: exiles next to each map boss.</summary>
    static async Task GuardBosses(IModuleContext module, Player player, byte level, Dictionary<uint, int> stats, Random rng,
        List<string> used, Placed placed)
    {
        int guards = stats.GetValueOrDefault(Stat.MapBossHasRogueExileBodyguardsChancePct);
        int two = stats.GetValueOrDefault(Stat.MapBossHasTwoRoguesExilesChancePct);
        if (guards <= 0 && two <= 0) return;
        List<(int X, int Y)> bosses = [];
        double now = AreaTime(player);
        foreach (var m in player.Area.Monsters.Values)
            if (m.Hostile && !m.Dead && AtlasKeystoneMechanics.IsMapBoss(player, m))
                bosses.Add(m.Walk.Position(now));
        foreach (var boss in bosses)
        {
            bool guarded = rng.Next(100) < guards, accompanied = rng.Next(100) < two;
            if (!guarded && !accompanied) continue;
            foreach (var offset in new[] { (-6, 3), (6, 3) })
                if (await SpawnExile(module, player, level, (boss.X + offset.Item1, boss.Y + offset.Item2), stats, rng, used, false, placed,
                    guarded ? "map boss bodyguard" : "with the map boss", bodyguard: guarded, bulk: true) is null) return;
        }
    }

    /// <summary>One exile: which (Faridun's, a gigantified one), its stats from the map, and its spawn. Null when none can
    /// spawn here (the caller places no more).</summary>
    static async Task<uint?> SpawnExile(IModuleContext module, Player player, byte level, (int X, int Y) at,
        Dictionary<uint, int> stats, Random rng, List<string> used, bool exceptional, Placed placed, string kind, bool bodyguard = false,
        bool giant = false, bool aggro = false, InstanceState? guardInstance = null, bool bulk = false, bool wild = false)
    {
        int S(uint name) => stats.GetValueOrDefault(name);
        bool anyLevel = S(Stat.MapOverrideRogueExileMinLevel) > 0;
        var exile = rng.Next(100) < S(Stat.MapRogueExilePctChanceToBeFaridun) ? RogueExiles.Current.PickFaridun(rng) : null;
        // A gigantic one is of the exiles that have a gigantified variety (RogueExileGiants).
        exile ??= giant ? RogueExiles.Current.PickWithGiant(level, rng, anyLevel, used) : RogueExiles.Current.Pick(level, rng, anyLevel, used);
        if (exile is null)
        {
            module.Log($"{player.Layout.Id}: no Rogue Exile can spawn at level {level}");
            return null;
        }
        used.Add(exile.Id);
        giant = (giant || rng.Next(100) < S(Stat.MapRogueExileGigantifyChancePct)) && RogueExiles.Current.Giant(exile) is not null;
        if (giant) exile = RogueExiles.Current.Giant(exile)!;
        bool special = rng.Next(100) < S(Stat.MapWildRogueExilesHaveSpecialRewardChancePct);
        // Their more life: the level's (RogueExileLifeScalingPerLevel), times Rogue Trader's on the special ones.
        double more = (1 + RogueExiles.Current.LifeMore(level) / 100.0)
            * (special ? 1 + S(Stat.RogueTraderMapRogueExileMaximumLifePlusPctFinal) / 100.0 : 1);
        Dictionary<uint, int> effects = [];
        void Add(uint name, int value) { if (value != 0) effects[name] = effects.GetValueOrDefault(name) + value; }
        Add(MonsterModCatalog.EncounterLifeStat, (int)Math.Round((more - 1) * 100));
        if (bodyguard) Add(Stat.RogueExileBodyguardDamageTakenPlusPctFinal, -50);
        Add(Stat.MaximumLifePlusPct, S(Stat.MapRogueExilesMaximumLifePlusPct));
        Add(Stat.DamagePlusPct, S(Stat.MapRogueExilesDamagePlusPct));
        int speed = S(Stat.MapRogueExileAttackCastAndMovementSpeedPlusPct);
        Add(Stat.AttackSpeedPlusPct, speed);
        Add(Stat.BaseCastSpeedPlusPct, speed);
        Add(Stat.BaseMovementVelocityPlusPct, speed);
        List<(uint Key, int Value)> extraStats = [];
        void Extra(uint key, int value) { if (value != 0) extraStats.Add((key, value)); }
        if (giant)
            foreach (var (name, value) in ModStats(RogueExiles.GiantMod))
            {
                if (name == Stat.BaseActorScalePlusPct) Extra(name, value);
                else Add(name, value);
            }
        Extra(Stat.IsRogueExile, 1);
        if (exceptional) Extra(Stat.RogueExileIsExceptional, 1);
        var mods = new MonsterModSet([], [], new MonsterModEffects(effects));
        void Keep(uint id)
        {
            lock (placed) placed.Exiles[id] = new(id, exile.Id, exceptional, special, bodyguard);
        }
        uint id = await SpawnMonster(player, exile, level, MonsterRarity.Unique, at.X, at.Y,
            log: true, alone: true, extraMods: mods, extraStats: extraStats, bulk: bulk,
            owned: wild || aggro || guardInstance is not null ? (spawnedId, monster) =>
            {
                monster.IsWildRogueExile = wild;
                if (aggro) monster.Aggro = true;
                if (guardInstance is not null) Keep(spawnedId);
            } : null,
            ownedCurrent: guardInstance is not null ? () => module.Lifetime.IsActive && ReferenceEquals(player.Instance, guardInstance) : null);
        if (id != 0 && guardInstance is null) Keep(id);
        module.Log($"{player.Layout.Id}: Rogue Exile {exile.Name} ({exile.Id}, {kind}{(giant ? ", gigantified" : "")}" +
            $"{(exceptional ? ", exceptional" : "")}{(special ? ", special reward" : "")}{(bodyguard ? ", bodyguard" : "")}) at ({at.X}, {at.Y}), " +
            $"level {level}, {(more - 1) * 100:0}% more life" + (id == 0 ? ": not created" : $", id {id}"));
        return id;
    }

    sealed record CachedMod(object Table, string ModId, (uint Id, int Value)[] Stats);
    static CachedMod? _cachedModStats;

    /// <summary>A Mods row's stats at their lowest values, by stat name.</summary>
    static (uint Id, int Value)[] ModStats(string modId)
    {
        var table = ClientTables.TableOrNull("Mods");
        if (table is null) return [];
        if (_cachedModStats is { } cached && ReferenceEquals(cached.Table, table) && cached.ModId == modId)
            return cached.Stats;
        foreach (var mod in table)
        {
            if (mod.Text("Id") != modId) continue;
            var stats = new List<(uint Id, int Value)>(6);
            for (int i = 1; i <= 6; i++)
                if (mod.IntOrNull($"StatsKey{i}") is int row && row >= 0)
                    stats.Add(((uint)row + 1, mod.IntOrNull($"Stat{i}Min") ?? 0));
            var result = stats.ToArray();
            _cachedModStats = new(table, modId, result);
            return result;
        }
        return [];
    }

    // ---- Drops -----------------------------------------------------------------------------------------------------------

    static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        var stats = player.Instance?.KeptAreaStats is { } kept && MapRunOf(player) is not null
            ? kept : AreaLeagueStats(player);
        int S(uint name) => stats.GetValueOrDefault(name);
        Exile? exile = null;
        Placed? placed = null;
        if (player.Instance is { } instance && PlacedExiles.TryGetValue(instance, out placed))
            lock (placed)
                if (placed.Exiles.TryGetValue(roll.Monster.ObjectId, out var found) && found.VarietyId == roll.Monster.VarietyId)
                    exile = found;
        bool scarabs = S(Stat.MapDisableScarabDrops) <= 0;
        int chance = S(Stat.ChancePctToDropAdditionalScarabAnarchy);
        int bossDrops = roll.Monster.Rarity == MonsterRarity.Unique ? S(Stat.MapBossDropsXAdditionalScarabsAnarchy) : 0;
        if (exile is null && (!scarabs || chance <= 0 && bossDrops <= 0)) return;

        var rng = new Random(HashCode.Combine(roll.Monster.X, roll.Monster.Y, roll.Monster.VarietyId, player.Seed));
        if (scarabs)
        {
            // Even a zero chance consumes this draw before the seeded boss and exile rewards.
            if (rng.Next(100) < chance) roll.Items.Add(AnarchyScarab(rng));
            if (bossDrops > 0 && Monsters.Find(roll.Monster.VarietyId) is { BossHealthBar: true } boss
                && !RogueExiles.Current.IsExile(boss.Id))
                for (int i = bossDrops; i > 0; i--) roll.Items.Add(AnarchyScarab(rng));
        }
        if (exile is null || placed is null) return;
        roll.OnAward(() =>
        {
            lock (placed) placed.Exiles.Remove(exile.Id);
        });
        roll.EquipmentSlots.AddRange(["Body Armour", "Helmet", "Gloves", "Boots", "Belt", "Amulet", "Ring", "Ring"]);
        if (Monsters.Find(exile.VarietyId) is { } variety
            && ClientTables.TableOrNull("MonsterVarieties") is { } varieties && (uint)variety.Row < (uint)varieties.Count
            && ClientTables.TableOrNull("ItemClasses") is { } classes)
        {
            var native = varieties[variety.Row];
            string? main = HandClass("MainHand_ItemClassesKey"), off = HandClass("OffHand_ItemClassesKey");
            if (main is not null && ItemDrops.EquipmentClasses.Contains(main)) roll.EquipmentSlots.Add(main);
            if (off is not null && ItemDrops.EquipmentClasses.Contains(off)) roll.EquipmentSlots.Add(off);
            else if (main == "Bow" && native.IntOrNull("Back_ItemVisualIdentityKey") is int back
                && ClientTables.TableOrNull("ItemVisualIdentity") is { } visuals && (uint)back < (uint)visuals.Count
                && visuals[back].Text("Id")?.Contains("Quiver", StringComparison.OrdinalIgnoreCase) == true)
                roll.EquipmentSlots.Add("Quiver");

            string? HandClass(string key) => native.IntOrNull(key) is int row && (uint)row < (uint)classes.Count
                ? classes[row].Text("Id") : null;
        }
        // An exile drops as a rare monster does, more richly: increased × final rarity multipliers (never summed).
        roll.Rarity *= Math.Max(0, 1 + S(Stat.MapWildRogueExileDroppedItemRarityPlusPct) / 100.0)
            * Math.Max(0, 1 + S(Stat.MapLeaguestoneRogueExilesDroppedItemRarityPlusPctFinal) / 100.0);
        // Exile Currency Chance: each 100% one currency item, subject to over-level drop penalty in low campaign areas.
        int currency = S(Stat.MapRogueExilesChanceToDropAdditionalCurrencyPct);
        int currencies = currency / 100 + (rng.Next(100) < currency % 100 ? 1 : 0) + S(Stat.MapRogueExilesDropAdditionalCurrencyItemsWithQuality);
        double dropPenalty = ItemDrops.DropPenaltyMultiplier(player.Pools.Level, roll.Monster.Level);
        var drops = global::Game.DropsFor(player);
        for (int i = 0; i < currencies; i++)
            if ((dropPenalty >= 1.0 || rng.NextDouble() < dropPenalty)
                && drops.CurrencyDrop(roll.Monster.Level, rng, excludeScrolls: true) is { } cur) roll.Items.Add(cur.Type.Id);
        if (S(Stat.MapRogueExileDropSkillGemWithQuality) > 0 && drops.GemDrop(roll.Monster.Level, rng) is { } qualityGem)
            roll.Made.Add(qualityGem.Item with { Quality = (byte)rng.Next(5, 21) });
        // Rogue Trader's special reward and the Exceptional exile's (what they are is not in the tables): richer drops.
        if (exile.Special) roll.Rarity *= 2;
        // shortcut: bodyguard bonus quantity is estimated until retail reward weights are known.
        if (exile.Bodyguard) roll.Quantity *= 1.5;
        if (exile.Exceptional) { roll.Quantity *= 2; roll.Rarity *= 2; }
        // The Anarchy scarabs' and leaguestones' rewards: additional jewels, rolled as the exile's own drops are.
        var jewels = JewelBases(player);
        for (int i = S(Stat.MapRogueExilesDropXAdditionalJewels); i > 0 && jewels.Count > 0; i--)
            roll.RolledItems.Add(jewels[rng.Next(jewels.Count)]);
        // What the exile's items drop as: fully linked, fractured, corrupted, then duplicated (a mirrored copy as well).
        if (S(Stat.MapRogueExilesDroppedItemsAreFullyLinked) > 0) roll.Changes.Add((d, _) => [FullyLinked(d)]);
        int fractured = S(Stat.MapRogueExilesDroppedItemsAreFracturedChancePct);
        if (fractured > 0)
            roll.Changes.Add((d, r) => [r.Next(100) < fractured && ItemRolls.FractureDropped(d.Item, d.Type, r) is { } f ? d with { Item = f } : d]);
        if (S(Stat.MapRogueExilesDroppedItemsAreCorrupted) > 0) roll.Changes.Add((d, _) => [Modifiable(d) ? d with { Item = d.Item with { Corrupted = true } } : d]);
        if (S(Stat.MapRogueExilesDroppedItemsAreDuplicated) > 0)
            roll.Changes.Add((d, _) => Modifiable(d) ? [d, d with { Item = d.Item with { Mirrored = true } }] : [d]);
    }

    // An item a currency/exile modifier can corrupt or mirror: excludes stacks, gold, mirrored, flasks (Charges),
    // quest items, unmodifiable bases, charts, and blueprints (matching Game.CorruptDrops).
    static bool Modifiable(ItemDrops.Drop d) =>
        !d.Type.Stackable && !d.Type.Unmodifiable && d.Type.Class != ItemDrops.GoldClass && !d.Item.Mirrored && !d.Item.Vestigial
        && !d.Type.Components.Contains("Charges") && !d.Type.Components.Contains("Quest")
        && !d.Type.Components.Contains("DeepwaterChart") && !d.Type.Components.Contains("HeistBlueprint");

    static ItemDrops.Drop FullyLinked(ItemDrops.Drop d) =>
        Modifiable(d) && d.Item.Sockets.Count > 1 ? d with { Item = d.Item with { Links = [(byte)d.Item.Sockets.Count] } } : d;

    // The jewel bases a kill can drop: the general drop table's rule (ItemDrops.Droppable) for the Jewel class (Abyss Jewels drop only from Abyss).
    static readonly ConditionalWeakTable<ItemCatalog, List<string>> Jewels = [];
    static List<string> JewelBases(Player player) => Jewels.GetValue(global::Game.ItemsFor(player), catalog =>
        [.. catalog.All.Where(t => t.Class == "Jewel" && ItemDrops.Droppable(t)).Select(t => t.Id)]);

    static string AnarchyScarab(Random rng) => $"Metadata/Items/Scarabs/ScarabAnarchy{1 + rng.Next(4)}";
}
