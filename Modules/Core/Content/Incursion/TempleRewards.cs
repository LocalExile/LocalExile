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
    sealed record Choice(QuestObjectTypes.Info Chest, int MinLevel, int MaxLevel, int Weight);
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
        var chests = ClientTables.TableOrEmpty("Chests");
        var choices = new Dictionary<int, Choice>();
        foreach (var row in ClientTables.TableOrEmpty("IncursionChests"))
        {
            if (row.IntOrNull("ChestsKey") is not int index || index < 0 || index >= chests.Count
                || chests[index].TextOrNull("Id") is not { } type || chests[index].TextOrNull("InheritsFrom") is not { } parent
                || QuestObjectTypes.Find(parent) is not { } info || !QuestObject.CanSerialize(info.Components)
                || chests[index].Texts("AOFiles").FirstOrDefault() is not { } model || row.IntOrNull("Weight") is not > 0) continue;
            choices[row.Index] = new(info with { Type = type, Model = model }, row.Int("MinLevel"), row.Int("MaxLevel"), row.Int("Weight"));
        }
        var rooms = ClientTables.TableOrEmpty("IncursionRooms");
        foreach (var row in ClientTables.TableOrEmpty("IncursionChestRewards"))
        {
            if (row.IntOrNull("IncursionRoomsKey") is not int index || index < 0 || index >= rooms.Count
                || rooms[index].TextOrNull("PresentARMFile") is not { } path || row.TextOrNull("ChestMarkerMetadata") is not { } marker) continue;
            string kind = Path.GetFileName(marker).Replace("ChestMarker", "", StringComparison.Ordinal);
            if (kind is not ("Currency" or "Maps" or "Gems" or "Armour" or "Weapon" or "Trinkets")) continue;
            // [ESTIMATE] In 3.29.3d both pairs of min/max chest counts agree in every row.
            Reward Pool(string column, string count) => new(marker, kind, row.IntOrNull(count) ?? 0,
                [.. row.Ints(column).Select(key => choices.GetValueOrDefault(key)).OfType<Choice>()]);
            Rewards[path] = (Pool("IncursionChestsKeys", "__col5"), Pool("RuthlessIncursionChestsKeys", "__col7"));
        }
    }

    static IEnumerable<Cache> Plan(ServerLevels.Level level, int areaLevel, uint seed, bool hardMode)
    {
        var rng = new Random(unchecked((int)seed) ^ 0x43484553);
        var markers = level.RoomObjects.Where(m => m.SourceRoom != null && m.Type.EndsWith("ChestMarker", StringComparison.Ordinal));
        foreach (var group in markers.GroupBy(m => m.SourceRoom))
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
                        yield return new(marker, choice.Chest, reward.Kind);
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
            foreach (var cache in Plan(level, MapRunOf(player)!.Area.Level, player.Seed, LeagueFor(player).HardMode))
                await Present(player, state, cache);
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
                info.Model, TransitionState: (byte)(opened ? info.States : 1), Opened: opened);
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(info.Type), obj.Blob()), info.Type, wake: true, awaitBirth: false)) return;
            player.Instance.ContentState[key] = id.ToString();
        }
        if (!opened) state.Closed[id] = cache;
        if (info.Blocking) player.SetObjectBlocker(id, at.X, at.Y, info.Size, info.ActorOrChest);
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Areas.TryGetValue(instance, out var state)
            || !state.Closed.TryGetValue(use.TargetId, out var cache)) return false;
        var at = cache.Marker;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !await WorldOf(player).WalkUpTo(at.X, at.Y, cache.Chest.Size, requestedAt)) return true;
        await state.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.Instance != instance || player.PlayerLife == 0) return true;
            if (cache.Kind is VaalCorruption.TempleCorrupt or VaalCorruption.TempleGemCorrupt)
            {
                await TempleDevices.Open(player, use.TargetId, at, cache.Chest.Size, cache.Kind);
                return true;
            }
            if (!state.Closed.TryRemove(use.TargetId, out _) || !instance.OpenChest(at.X, at.Y)) return true;
            await ChestAnimations.Open(player, use.TargetId);
            if (Roll(player, cache.Kind) is { } drop)
                await Drop(player, drop.Item, (at.X, at.Y), cache.Chest.Type);
        }
        finally { state.Gate.Release(); }
        return true;
    }

    // [ESTIMATE] One category roll per chest. Special affix, corruption and socket outcomes still need calibration.
    static ItemDrops.Drop? Roll(Player player, string kind)
    {
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        int level = MapRunOf(player)!.Area.Level;
        switch (kind)
        {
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
    public static void Omnitect(DropRoll roll)
    {
        if (roll.Monster.VarietyId != "Metadata/Monsters/LeagueIncursion/VaalSaucerBoss" || !TempleRun.IsTemple(roll.Player)
            || MapRunOf(roll.Player) is not { } run) return;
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
