using System.Runtime.CompilerServices;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public static MonsterInfo ModMonster(SpawnedMonster m, (int X, int Y) at) =>
        DescribeMonster(m, at, null);

    static MonsterInfo DescribeMonster(SpawnedMonster m, (int X, int Y) at, IReadOnlyList<Player>? recipients) =>
        new(m.Variety?.Id ?? "", m.Variety?.Name ?? m.Label, m.Level,
            m.Rarity, at.X, at.Y)
        {
            ObjectId = m.ObjectId, SummonerId = m.SummonerId, RecipientsAtDeath = recipients,
        };

    /// <summary>The killed monster's id, then the ids of the monsters whose summoning skills brought it (up to 16
    /// links). Stops when a parent is no longer in the area or when an id repeats.</summary>
    public static IEnumerable<uint> MonsterOwners(Player player, MonsterInfo monster)
    {
        if (monster.ObjectId != 0) yield return monster.ObjectId;
        uint? current = monster.SummonerId;
        if (current is null) yield break;
        var area = player.Area;
        var seen = new HashSet<uint>();
        if (monster.ObjectId != 0) seen.Add(monster.ObjectId);
        for (int depth = 0; depth < 16 && current is uint id && id != 0 && seen.Add(id); depth++)
        {
            yield return id;
            if (!area.Monsters.TryGetValue(id, out var source) && !area.DormantRoster.TryGetValue(id, out source)) yield break;
            current = source.SummonerId;
        }
    }

    /// <summary>Whether <paramref name="monster"/> is one that <paramref name="owns"/> names, or a summon descended from one.</summary>
    public static bool MonsterOwnedBy(Player player, MonsterInfo monster, Func<uint, bool> owns)
    {
        if (monster.ObjectId != 0 && owns(monster.ObjectId)) return true;
        uint? current = monster.SummonerId;
        if (current is not uint first || first == 0) return false;
        if (first != monster.ObjectId && owns(first)) return true;
        var area = player.Area;
        if (!area.Monsters.TryGetValue(first, out var source) && !area.DormantRoster.TryGetValue(first, out source))
            return false;
        current = source.SummonerId;
        if (current is null) return false;
        var seen = new HashSet<uint>();
        if (monster.ObjectId != 0) seen.Add(monster.ObjectId);
        seen.Add(first);
        for (int depth = 1; depth < 16 && current is uint id && id != 0 && seen.Add(id); depth++)
        {
            if (owns(id)) return true;
            if (!area.Monsters.TryGetValue(id, out source) && !area.DormantRoster.TryGetValue(id, out source)) break;
            current = source.SummonerId;
        }
        return false;
    }

    /// <summary>Looks up the first matching owner in <paramref name="owners"/> along <see cref="MonsterOwners"/>,
    /// avoiding iterator and set allocations on direct kills and single-hop summons.</summary>
    public static bool TryGetMonsterOwner<T>(Player player, MonsterInfo monster,
        System.Collections.Concurrent.ConcurrentDictionary<uint, T> owners, out T value)
    {
        if (monster.ObjectId != 0 && owners.TryGetValue(monster.ObjectId, out value!)) return true;
        uint? current = monster.SummonerId;
        if (current is not uint first || first == 0) { value = default!; return false; }
        if (first != monster.ObjectId && owners.TryGetValue(first, out value!)) return true;
        var area = player.Area;
        if (!area.Monsters.TryGetValue(first, out var source) && !area.DormantRoster.TryGetValue(first, out source))
        {
            value = default!;
            return false;
        }
        current = source.SummonerId;
        if (current is null) { value = default!; return false; }
        var seen = new HashSet<uint>();
        if (monster.ObjectId != 0) seen.Add(monster.ObjectId);
        seen.Add(first);
        for (int depth = 1; depth < 16 && current is uint id && id != 0 && seen.Add(id); depth++)
        {
            if (owners.TryGetValue(id, out value!)) return true;
            if (!area.Monsters.TryGetValue(id, out source) && !area.DormantRoster.TryGetValue(id, out source)) break;
            current = source.SummonerId;
        }
        value = default!;
        return false;
    }

    // A mod's stacks (DropRoll.Stacks): each item type with its count, split at the type's stack size (supports
    // non-stackable MaxStack == 1 items such as Legion Timeless Emblems upgraded via Emblematic).
    public static IEnumerable<ItemDrops.Drop> ModStacks(Player player, DropRoll? modded)
    {
        if (modded is null || modded.Stacks.Count == 0) yield break;
        foreach (var (query, count) in modded.Stacks)
        {
            if (count <= 0) continue;
            if (ItemsFor(player).Find(query) is not { Supported: true } type)
            {
                Console.WriteLine($"[mods] a mod's stack \"{query}\" is no item type the server can create");
                continue;
            }
            int step = Math.Max(1, (int)type.MaxStack);
            for (int left = count; left > 0; left -= step)
                yield return new(ItemCatalog.Create(type) with { StackSize = type.Stackable ? (ushort)Math.Min(left, step) : (ushort)1 }, type);
        }
    }

    // A mod's extra drop (DropRoll.Items), named as /item takes it: a unique's name, else a BaseItemTypes id or name.
    public static ItemDrops.Drop? ModDrop(Player player, string query, int itemLevel)
    {
        byte ilvl = (byte)Math.Clamp(itemLevel, 1, 100);
        if (UniquesFor(player).Find(query) is { } unique
            && UniquesFor(player).Create(unique with { ItemLevel = ilvl }, AreaRng(player)) is { } created
            && ItemsFor(player).ByHash(created.TypeHash) is { } uniqueType)
            return new(created with { Identified = false }, uniqueType);
        if (ItemsFor(player).Find(query) is not { Supported: true } type) return null;
        if (type.Stackable) return new(ItemCatalog.Create(type) with { ItemLevel = ilvl }, type);
        var (sockets, links) = ItemsFor(player).DefaultSockets(type, itemLevel);
        return new(ItemCatalog.Create(type, sockets, links) with { ItemLevel = ilvl }, type);
    }

    // A mod's ready-made drops (DropRoll.Made); one whose base type the server does not know is left out.
    public static IEnumerable<ItemDrops.Drop> MadeDrops(Player player, DropRoll? modded)
    {
        foreach (var item in modded?.Made ?? [])
            if (ItemsFor(player).ByHash(item.TypeHash) is { } type) yield return new(item, type);
            else Console.WriteLine($"[mods] a mod's drop 0x{item.TypeHash:x8} is no item type the server knows");
    }

    // Applies full 3.29 Vaal Orb corruption outcomes (Vaal implicits, 3.29 white->coloured sockets, 6-affix 1/36 6L
    // bricks, L21/Vaal gems, flask quality, unique jewel corruptions, 8-mod/Vaal Temple maps) to eligible drops.
    public static void CorruptDrops(List<ItemDrops.Drop> drops) =>
        CorruptDrops(Program.Items, Rolls, Uniques, MapDevices, Drops.UniqueWeight, drops, 100, Random.Shared);

    // The same with the caller's rng: a drop transform rolls its corruption from the kill's roll, not a process-wide one.
    public static void CorruptDrops(List<ItemDrops.Drop> drops, Random rng) =>
        CorruptDrops(Program.Items, Rolls, Uniques, MapDevices, Drops.UniqueWeight, drops, 100, rng);

    public static void CorruptDrops(Player player, List<ItemDrops.Drop> drops, int chance, Random rng) =>
        CorruptDrops(ItemsFor(player), RollsFor(player), UniquesFor(player), MapDevices, DropsFor(player).UniqueWeight, drops, chance, rng);

    public static ItemDrops.Drop CorruptOneDrop(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques,
        MapDevice? maps, Func<string, double>? uniqueWeight, ItemDrops.Drop drop, Random rng)
    {
        var item = drop.Item;
        var type = drop.Type;
        if (item.Corrupted || item.Mirrored || item.Vestigial || type.Stackable || type.Unmodifiable
            || type.Components.Contains("Charges")
            || type.Components.Contains("Quest") || type.Components.Contains("DeepwaterChart")
            || type.Components.Contains("HeistBlueprint"))
            return drop;
        bool wasUnidentified = !item.Identified;
        // VaalCorruption.Apply refuses unidentified items (manual Vaal Orb rule), so temporarily mark identified while
        // rolling the dropped corruption outcome and restore Identified=false unless bricked/8-modded/unidentified-changed.
        var input = wasUnidentified && !item.Components.Contains("SkillGem") ? item with { Identified = true } : item;
        if (VaalCorruption.Apply(catalog, rolls, uniques, maps, uniqueWeight, input, rng) is { } corrupted)
        {
            var outType = catalog.ByHash(corrupted.TypeHash) ?? type;
            bool becameRareBrick = item.Rarity != ItemRarity.Rare && corrupted.Rarity == ItemRarity.Rare;
            bool becameNewUnique = corrupted.Rarity == ItemRarity.Unique && corrupted.TypeHash != item.TypeHash;
            if (wasUnidentified && !becameRareBrick && !becameNewUnique && !CurrencyEffects.IsMap(corrupted, outType))
                corrupted = corrupted with { Identified = false };
            return new(corrupted, outType);
        }
        if (type.CanBeCorrupted || type.Components.Contains("Mods") || type.Components.Contains("SkillGem")
            || type.Components.Contains("Map") || type.Components.Contains("MapKey"))
            return drop with { Item = item with { Corrupted = true } };
        return drop;
    }

    static void CorruptDrops(ItemCatalog catalog, ItemRolls rolls, UniqueCatalog uniques, MapDevice? maps,
        Func<string, double>? uniqueWeight, List<ItemDrops.Drop> drops, int chance, Random rng)
    {
        for (int i = 0; i < drops.Count; i++)
        {
            var d = drops[i];
            if (d.Item.Corrupted || d.Item.Mirrored || d.Item.Vestigial || d.Type.Stackable || d.Type.Unmodifiable
                || d.Type.Components.Contains("Charges")
                || d.Type.Components.Contains("Quest") || d.Type.Components.Contains("DeepwaterChart")
                || d.Type.Components.Contains("HeistBlueprint")) continue;
            if (chance < 100 && rng.Next(100) >= chance) continue;
            drops[i] = CorruptOneDrop(catalog, rolls, uniques, maps, uniqueWeight, d, rng);
        }
    }

    /// <summary>The items the league's and the mods' drop changes add to a kill (DropRoll.Items as /item makes them,
    /// DropRoll.RolledItems as the kill rolls its own), with every DropRoll.Changes applied to all of
    /// <paramref name="drops"/> and them.</summary>
    public static List<ItemDrops.Drop> ModdedDrops(Player player, DropRoll? modded, List<ItemDrops.Drop> drops, int level,
        MonsterRarity rarity, int increasedRarity, double rarityMultiplier, Random rng)
    {
        if (modded is null) return drops;
        foreach (string query in modded.Items)
            if (ModDrop(player, query, level) is { } extra) drops.Add(extra);
            else Console.WriteLine($"[mods] a mod's drop \"{query}\" is no item type or unique the server can create");
        foreach (string query in modded.RolledItems)
            if (ItemsFor(player).Find(query) is { } type
                && DropsFor(player).RollBase(type, level, rarity, rng, increasedRarity, rarityMultiplier * modded.Rarity,
                    modded.Context.GetValueOrDefault(), rollStrands: modded.RollStrands) is { } rolled)
                drops.Add(rolled);
            else Console.WriteLine($"[mods] a rolled drop \"{query}\" is no item type the server can create");
        foreach (string slot in modded.BonusEquipmentSlots)
            if (DropsFor(player).RollEquipmentSlot(slot, level, rarity, rng, MapRunOf(player) is not null,
                increasedRarity, rarityMultiplier * modded.Rarity, null) is { } rolled)
                drops.Add(rolled);
        return [.. modded.Changed(drops, rng)];
    }

    public sealed class ModPlayer(Player player) : IGamePlayer
    {
        public Player Player => player;
        public string Character => CharacterName(player);
        public string? Account => player.Character.Account;
        public string League => player.Character.League ?? "Standard";
        public bool Hardcore => player.Character.Hardcore;
        public bool SoloSelfFound => player.Character.Ssf;
        public string LeagueId => LeagueFor(player).Id;
        public bool Uses(string module) => LeagueFor(player).Modules.Contains(module);
        public int Level => player.Pools.Level;
        public string AreaId => player.Layout.Id;
        public uint Seed => player.Seed;
        public bool Closed => player.Closed;

        public (int X, int Y) Position
        {
            get { return player.Walk.Position(AreaTime(player)); }
        }

        public Task Tell(string text) => player.Commands is { } commands && !player.Closed ? commands.Reply(text) : Task.CompletedTask;

        public Task Send(byte[] message, string? log = null) =>
            player.Connection.Outbox is { } outbox && !player.Closed ? outbox(message, log) : Task.CompletedTask;
    }
}
