using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Incursion;

/// <summary>The present room .arm files place chest markers. Chests.dat supplies each marker's real chest,
/// inherited components and model. Keep the cells authoritative across visitors, re-entry and a module reload.</summary>
static class TempleRewards
{
    const string BombChest = "Metadata/Chests/IncursionChests/IncursionChestBomb";
    const string Keg = "Metadata/Items/Incursion/IncursionBomb";
    const string Door = "Metadata/Terrain/Leagues/Incursion/Objects/ClosedDoorPresent";
    static QuestObjectTypes.Info? Bomb;
    static byte? TempleRules;
    public static (byte Row, byte? PreloadGroup)? Ruleset(Player player) =>
        TempleRules is byte row && TempleRun.IsTemple(player) ? (row, null) : null;
    sealed record Choice(int MinLevel, int MaxLevel, int Weight, QuestObjectTypes.Info? Chest = null, string? Box = null, string? Unique = null);
    sealed record Prize(PlacedTileObject Marker, Choice Choice, string Kind);
    sealed record Reward(string Marker, string Kind, int Count, Choice[] Choices);
    sealed record Cache(PlacedTileObject Marker, QuestObjectTypes.Info Chest, string Kind);
    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly ConcurrentDictionary<uint, Cache> Closed = [];
    }
    static readonly ConditionalWeakTable<InstanceState, State> Areas = new();
    static readonly Dictionary<string, (Reward Normal, Reward Hard)> Rewards = new(StringComparer.OrdinalIgnoreCase);

    public static void LoadGameData()
    {
        Rewards.Clear();
        TempleRules = ClientTables.TableOrEmpty("Rulesets").FirstOrDefault(r => r.Text("Id") == "IncursionTempleRules")
            is { Table: not null, Index: >= 0 and <= 255 } rule ? (byte)rule.Index : null;
        var chests = ClientTables.TableOrEmpty("Chests");
        Bomb = null;
        foreach (var row in chests)
            if (row.TextOrNull("Id") == BombChest && row.TextOrNull("InheritsFrom") is { } parent
                && QuestObjectTypes.Find(parent) is { } chest && QuestObject.CanSerialize(chest.Components)
                && row.Texts("AOFiles").FirstOrDefault() is { } model)
                Bomb = chest with { Type = BombChest, Model = model };
        var choices = new Dictionary<int, Choice>();
        foreach (var row in ClientTables.TableOrEmpty("IncursionChests"))
        {
            if (row.Int("Weight") <= 0) continue;
            var choice = new Choice(row.Int("MinLevel"), row.Int("MaxLevel"), row.Int("Weight"));
            if (row.IntOrNull("UniqueChestsKey") is int key && ClientTables.Table("UniqueChests").Row(key)?.TextOrNull("Id") is { } unique)
            {
                choices[row.Index] = choice with { Unique = unique };
                continue;
            }
            if (row.IntOrNull("ChestsKey") is not int index || chests.Row(index)?.TextOrNull("Id") is not { } type) continue;
            if (type.StartsWith("Metadata/Chests/StrongBoxes/", StringComparison.Ordinal))
                choices[row.Index] = choice with { Box = type };
            else if (chests[index].TextOrNull("InheritsFrom") is { } parent
                && QuestObjectTypes.Find(parent) is { } info && QuestObject.CanSerialize(info.Components)
                && chests[index].Texts("AOFiles").FirstOrDefault() is { } model)
                choices[row.Index] = choice with { Chest = info with { Type = type, Model = model } };
        }
        var rooms = ClientTables.TableOrEmpty("IncursionRooms");
        foreach (var row in ClientTables.TableOrEmpty("IncursionChestRewards"))
        {
            if (row.IntOrNull("IncursionRoomsKey") is not int index || index < 0 || index >= rooms.Count
                || rooms[index].TextOrNull("PresentARMFile") is not { } path || row.TextOrNull("ChestMarkerMetadata") is not { } marker) continue;
            string kind = Path.GetFileName(marker).Replace("ChestMarker", "", StringComparison.Ordinal);
            if (kind is not ("Currency" or "Maps" or "Gems" or "Armour" or "Weapon" or "Trinkets" or "Chests" or "Storm"
                or "Explosives" or "Strongbox")
                && !RoomUniques.ContainsKey(kind)) continue;
            // Both pairs of min/max counts agree in every 3.29.3d row. Rooms with fixed
            // contents have zero random chests and the exact number in their descriptions.
            int fixedCount = kind == "Explosives" ? rooms[index].Int("Tier")
                : RoomUniques.ContainsKey(kind) || kind == "Storm" ? 1 : 0;
            Reward Pool(string column, string count) => new(marker, kind, Math.Max(fixedCount, row.IntOrNull(count) ?? 0),
                [.. row.Ints(column).Select(key => choices.GetValueOrDefault(key)).OfType<Choice>()]);
            Rewards[path] = (Pool("IncursionChestsKeys", "__col5"), Pool("RuthlessIncursionChestsKeys", "__col7"));
        }
    }

    static IEnumerable<PlacedTileObject> Markers(ServerLevels.Level level)
    {
        foreach (var marker in level.RoomObjects)
            if (marker.SourceRoom is not null && marker.Type.EndsWith("ChestMarker", StringComparison.Ordinal))
                yield return marker;
        // Armour and weapon markers are in the individual tiles, not the room's object list.
        // Resolve their owning room before looking up the tier and chest pool.
        foreach (var marker in level.TileChests)
        {
            if (!marker.Type.EndsWith("ChestMarker", StringComparison.Ordinal)) continue;
            int x = marker.X / 23, y = marker.Y / 23;
            var owner = level.Records.SelectMany(r => r.Rooms).FirstOrDefault(room =>
                x >= room.X && x < room.X + room.Width && y >= room.Y && y < room.Y + room.Height
                && Rewards.TryGetValue(room.Room.Path, out var pool) && pool.Normal.Marker == marker.Type);
            if (owner is not null) yield return marker with { SourceRoom = owner };
        }
    }

    static IEnumerable<Prize> Plan(ServerLevels.Level level, int areaLevel, uint seed, bool hardMode)
    {
        var rng = new Random(unchecked((int)seed) ^ 0x43484553);
        foreach (var group in Markers(level).GroupBy(m => m.SourceRoom))
        {
            if (!Rewards.TryGetValue(group.Key!.Room.Path, out var rewards)) continue;
            var reward = hardMode ? rewards.Hard : rewards.Normal;
            var pool = reward.Choices.Where(c => areaLevel >= c.MinLevel && areaLevel <= c.MaxLevel).ToList();
            int weight = pool.Sum(c => c.Weight);
            if (weight <= 0) continue;
            var spots = group.Where(m => m.Type == reward.Marker).ToArray();
            rng.Shuffle(spots);
            foreach (var marker in spots.Take(reward.Count))
            {
                int roll = rng.Next(weight);
                foreach (var choice in pool)
                    if ((roll -= choice.Weight) < 0)
                    {
                        yield return new(marker, choice, reward.Kind);
                        break;
                    }
            }
        }
    }

    public static async Task Entered(Player player)
    {
        if (!TempleRun.IsTemple(player) || player.Layout.Level is not { } level) return;
        var state = Areas.GetOrCreateValue(player.Instance);
        await state.Gate.WaitAsync();
        try
        {
            var run = MapRunOf(player)!;
            foreach (var (spot, choice, kind) in Plan(level, run.Area.Level, player.Seed, LeagueFor(player).HardMode))
            {
                if (choice.Chest is { } chest)
                {
                    await Present(player, state, new(spot, chest, kind));
                    continue;
                }
                // SpawnAt keeps its own guards, opened state and presentation for late joiners.
                string key = $"Incursion.strongbox.{spot.X}.{spot.Y}";
                if (!player.Instance.SetState(key)) continue;
                var request = new MapStrongboxes.SpawnRequest(spot.X, spot.Y, null, run.Area.Level, run.Mods)
                    { TypeId = choice.Box, Unique = choice.Unique };
                if (await MapStrongboxes.SpawnAt(player, [request], AreaRng(player)) == 0) player.Instance.ClearState(key);
            }
            if (Bomb is { } bomb)
                foreach (var at in level.RoomObjects.Where(m => m.Type == BombChest))
                    await Present(player, state, new(at, bomb, "Bomb"));
            if (QuestObjectTypes.Find(Door) is { } door && QuestObject.CanSerialize(door.Components))
                foreach (var at in level.TileQuestObjects.Where(m => m.Type == Door))
                    await Present(player, state, new(at, door with { Model = at.Model }, "Door"));
            foreach (var at in level.RoomObjects.Where(m => TempleSacrifice.Altar(m.Type)))
                await Present(player, state, new(at, new(at.Type, ["Positioned", "BaseEvents", "Animated", "InteractionAction",
                    "Transitionable", "MinimapIcon"], 2, 4, false, null), "Sacrifice"));
            foreach (var (at, info, currency) in TempleDevices.Plan(level))
                if (!player.Instance.ChestOpened(at.X, at.Y)) await Present(player, state, new(at, info, currency));
        }
        finally { state.Gate.Release(); }
    }

    static async Task Present(Player player, State state, Cache cache)
    {
        var at = cache.Marker;
        var info = cache.Chest;
        bool opened = player.Instance.ChestOpened(at.X, at.Y);
        string key = $"Incursion.chest.{at.X}.{at.Y}";
        if (!uint.TryParse(player.Instance.ContentState.GetValueOrDefault(key), out uint id) || !player.Area.Objects.Has(id))
        {
            id = player.TakeObjectId();
            var obj = new QuestObject(at.X, at.Y, info.Components, at.Rotation, float.IsNaN(at.Z) ? null : at.Z,
                info.Model, TransitionState: (byte)(opened ? info.States : 1), Opened: opened, Blocked: cache.Kind == "Door" && !opened)
                { InteractionFlags = (byte)(cache.Kind is "Door" or "Explosives" && !opened ? 1 : 0) };
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(info.Type), obj.Blob()), $"{info.Type} at ({at.X}, {at.Y})", wake: true, awaitBirth: false)) return;
            player.Instance.ContentState[key] = id.ToString();
        }
        if (!opened) state.Closed[id] = cache;
        if (cache.Kind == "Door") BlockDoor(player, id, at, opened);
        else if (info.Blocking) player.SetObjectBlocker(id, at.X, at.Y, info.Size, info.ActorOrChest);
    }

    static void BlockDoor(Player player, uint id, PlacedTileObject at, bool opened)
    {
        if (opened)
        {
            player.RemoveBlocker(id);
            player.DoorBarriers.Remove(id);
            player.SightDoorBarriers.Remove(id);
        }
        else if (ServerLevels.ModelWalkCells(at.Model, at.X, at.Y, at.Rotation) is { Count: > 0 } cells)
        {
            player.DoorBarriers[id] = cells;
            player.SightDoorBarriers[id] = ServerLevels.ModelSightCells(at.Model, at.X, at.Y, at.Rotation);
        }
        else player.SetBlocker(id, at.X, at.Y, 4);
        player.UpdateBarrier();
    }

    // IncursionTempleRules (0x14172ade0, 0x14172afb0) listens to the bag, cursor and expanded
    // inventory for IncursionBomb. The client enables targeting on untransitioned doors only while held.
    static readonly byte[] Bags = [PlayerInventories.MainInventory, PlayerInventories.Cursor, PlayerInventories.ExpandedInventory];
    static IEnumerable<(byte Row, uint Id)> Kegs(Player player)
    {
        if (ItemsFor(player).Find(Keg) is not { Supported: true } keg) yield break;
        var items = ItemsOf(player);
        foreach (byte row in Bags)
            foreach (var entry in items.Items(row))
                if (entry.Item.TypeHash == keg.Hash && !items.IsOffered(entry.Id)) yield return (row, entry.Id);
    }

    // ClientStrings.IncursionBombDescription: unused kegs drop on the ground upon leaving the Temple.
    public static async Task DropKegs(Player player, string reason)
    {
        if (!TempleRun.IsTemple(player)) return;
        var sender = player.Instance.PlayersExcept(player.Id).FirstOrDefault(c => !c.LeavingArea && !c.Closed);
        var at = player.Walk.Position(AreaTime(player));
        foreach (var (row, itemId) in Kegs(player))
        {
            if (ItemsOf(player).Remove(row, itemId) is not { } item) continue;
            var ground = new WorldItemObject(at.X, at.Y, item.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            if (sender != null) await SendGroundItem(sender, id, ground, "Flashpowder Keg dropped on leaving", justDropped: true);
        }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance) return false;
        if (!Areas.TryGetValue(instance, out var state))
        {
            // Hot reload preserves area objects but drops the module's interaction bindings.
            if (!TempleRun.IsTemple(player)) return false;
            await Entered(player);
            if (!Areas.TryGetValue(instance, out state)) return false;
        }
        if (!state.Closed.TryGetValue(use.TargetId, out var cache)) return false;
        var at = cache.Marker;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !await WorldOf(player).WalkUpTo(at.X, at.Y, cache.Chest.Size, requestedAt)) return true;
        await state.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.Instance != instance || player.PlayerLife == 0) return true;
            if (cache.Kind is "Door" or "Explosives")
            {
                uint id = use.TargetId;
                if (!state.Closed.ContainsKey(id) || instance.ChestOpened(at.X, at.Y)) return true;
                var (row, itemId) = Kegs(player).FirstOrDefault();
                var items = ItemsOf(player);
                if (itemId == 0 || items.Remove(row, itemId) is not { } spent)
                {
                    await PlayerOf(player).Tell(cache.Kind == "Door" ? "You need a Flashpowder Keg to destroy this wall."
                        : "You need a Flashpowder Keg to open this Sealed Coffer.");
                    return true;
                }
                if (!instance.OpenChest(at.X, at.Y))
                {
                    items.Put(row, spent);
                    return true;
                }
                state.Closed.TryRemove(id, out _);
                if (cache.Kind == "Door")
                    foreach (var member in instance.PlayersExcept(player.Id).Prepend(player))
                        if (member.Instance == instance) BlockDoor(member, id, at, true);
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    items.NextRevision(row), [itemId], []), "Place Explosives");
                int index = QuestObject.TransitionableIndex(cache.Chest.Components);
                await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)index, 2), "Flashpowder Keg detonates");
                if (cache.Kind == "Door") await SendWorldRecord(player, id, InstanceEntities.BlockageUpdate(id, false), null);
                else
                    foreach (var prize in DropsFor(player).Container(MapRunOf(player)!.Area.Level, 4, 0, AreaRng(player)))
                        await Drop(player, prize.Item, (at.X, at.Y), cache.Chest.Type);
                return true;
            }
            if (cache.Kind == "Sacrifice")
            {
                await TempleSacrifice.Open(player, use.TargetId, at, cache.Chest.Size);
                return true;
            }
            if (cache.Kind is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt)
            {
                await TempleDevices.Open(player, use.TargetId, at, cache.Chest.Size, cache.Kind);
                return true;
            }
            if (!state.Closed.TryRemove(use.TargetId, out _) || !instance.OpenChest(at.X, at.Y)) return true;
            await ChestAnimations.Open(player, use.TargetId);
            if (Roll(player, cache) is { } drop)
                await Drop(player, drop.Item, (at.X, at.Y), cache.Chest.Type);
        }
        finally { state.Gate.Release(); }
        return true;
    }

    // IncursionUniqueUpgradeComponents.BaseUnique -> Words.Text, keyed by the matching Vial family.
    static readonly Dictionary<string, string> RoomUniques = new()
    {
        ["BossMinion"] = "Coward's Chains", ["BossFire"] = "Story of the Vaal", ["BossLightning"] = "Dance of the Offered",
        ["Poison"] = "Apep's Slumber", ["Trap"] = "Architect's Hand", ["Healing"] = "Mask of the Spirit Drinker",
    };

    // [ESTIMATE] One category roll per chest. Special affix, corruption and socket outcomes still need calibration.
    static ItemDrops.Drop? Roll(Player player, Cache cache)
    {
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        int level = MapRunOf(player)!.Area.Level;
        string kind = cache.Kind;
        ItemDrops.Drop? Base(string id) => ItemsFor(player).Find(id) is { Supported: true } type
            ? new(ItemCatalog.Create(type), type) : null;
        if (kind == "Bomb") return Base(Keg);
        if (RoomUniques.TryGetValue(kind, out string? name))
        {
            if (UniquesFor(player).Create(name, rng) is { } item && ItemsFor(player).ByHash(item.TypeHash) is { } unique)
                return new(item with { ItemLevel = (byte)level, Identified = false }, unique);
            return drops.UniqueDrop(level, rng);
        }
        if (kind == "Chests")
        {
            // The Storage Room family rolls other rooms' chests, fragments and essences from its own pool.
            switch (Path.GetFileName(cache.Chest.Type))
            {
                case "IncursionChestAtziriFragments" or "IncursionChestAtziriFragments2":
                    return Base($"Metadata/Items/MapFragments/VaalFragment1_{rng.Next(1, 5)}");
                case "IncursionChestOfferingToTheGoddess":
                    return Base("Metadata/Items/MapFragments/CurrencyOfferingToTheGoddess");
                case "IncursionChestEssences" or "IncursionChestEssences2":
                    var essences = MapEssenceCatalog.Pool(level);
                    if (essences.Count > 0) return Base(essences[rng.Next(essences.Count)].Item);
                    return drops.CurrencyDrop(level, rng);
                case "IncursionChestMapRoom": kind = "Maps"; break;
                case "IncursionChestTrinketsRoom": kind = "Trinkets"; break;
                case "IncursionChestGemsRoom": kind = "Gems"; break;
                case "IncursionChestArmourRoom": kind = "Armour"; break;
                case "IncursionChestWeaponRoom": kind = "Weapon"; break;
                default: kind = "Currency"; break;
            }
        }
        switch (kind)
        {
            case "Storm": return drops.UniqueDrop(level, rng);
            case "Currency": return drops.CurrencyDrop(level, rng);
            case "Maps": return drops.Map(level, MonsterRarity.Rare, Math.Clamp(level - 67, 0, 16), rng, chanceFactor: 1000);
            case "Gems": return drops.GemDrop(level, rng);
            case "Armour": return drops.RollRareArmour(level, MonsterRarity.Rare, rng);
        }
        var pool = ItemsFor(player).All.Where(t => t.DropLevel <= level && ItemDrops.Droppable(t)
            && (kind == "Trinkets" ? t.Class is "Belt" or "Ring" or "Amulet" or "Jewel" : t.Tags.Contains("weapon"))).ToList();
        return pool.Count == 0 ? null : drops.RollBase(ItemDrops.PickLevelWeighted(pool, level, rng), level, MonsterRarity.Rare, rng);
    }

    static readonly (uint Stat, string Suffix)[] Vials =
    [
        (Stat.MapIncursionBossChanceToDropTrapVialPct, "Trap"),
        (Stat.MapIncursionBossChanceToDropHealingVialPct, "Healing"),
        (Stat.MapIncursionBossChanceToDropPoisonVialPct, "Poison"),
        (Stat.MapIncursionBossChanceToDropLightningVialPct, "Lightning"),
        (Stat.MapIncursionBossChanceToDropFireVialPct, "Fire"),
        (Stat.MapIncursionBossChanceToDropMinionVialPct, "Minion"),
        (Stat.MapIncursionBossChanceToDropFlaskVialPct, "BossFlask"),
        (Stat.MapIncursionBossChanceToDropJewelVialPct, "BossJewel"),
        (Stat.MapIncursionBossChanceToDropAmuletVialPct, "BossAmulet"),
    ];

    // WorldAreas assigns the Omnitect to boss_main.arm's mapboss point. Its rooms contribute Vial weights
    // (the nine tier-three values total about 10,000). [ESTIMATE] One roll, with the balance yielding no Vial.
    public static void OmnitectDrops(DropRoll roll)
    {
        if (roll.Monster.VarietyId != Omnitect.Boss || !TempleRun.IsTemple(roll.Player)
            || MapRunOf(roll.Player) is not { } run) return;
        IncursionRares.Omnitect(roll, run);
        int choice = AreaRng(roll.Player).Next(Math.Max(10000, Vials.Sum(v => run.Mods.Get(v.Stat))));
        foreach (var (stat, suffix) in Vials)
            if ((choice -= run.Mods.Get(stat)) < 0)
            {
                roll.Items.Add("Metadata/Items/Currency/CurrencyIncursionVial" + suffix);
                return;
            }
    }

    public static async Task Drop(Player player, Item item, (int X, int Y) cell, string source)
    {
        var at = player.Layout.Near(cell);
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
            viewer => SendGroundItem(viewer, id, ground, source, justDropped: true));
    }
}
