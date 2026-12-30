using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Atlas;

/// <summary>
/// The Reliquary areas a Reliquary Key opens through its MapDeviceRecipes row: no monsters and one Relic Vault, the
/// area's own chest. The reliquary chests stay out of the ordinary chests (CampaignChests), so this places it where the
/// area's room does, else at the area's far end from the arrival (where the vault stands; the room file reliquary.arm
/// names no chest point). A click opens it and drops one foil unique.
/// The Voidborn Reliquary (<c>ClassicTreasury_Cosmic</c>) rolls world.db's <c>voidborn_reliquary_outcomes</c> by weight
/// (the unique's rarity times its supporter entries), in its foil colour (RelicItemEffectVariations 1–6: Amethyst,
/// Verdant, Ruby, Cobalt, Sunset, Aureate), at item level 75.
/// A pinnacle boss's reliquary rolls the uniques world.db's <c>drop_boss_pools</c> and <c>drop_boss_items</c> give that
/// boss, normal and Uber, by rarity, in the default foil (poewiki, Foil item), at item level 87, the area's level.
/// </summary>
public static class ReliquaryVaults
{
    const string ChestFolder = "Metadata/Chests/Legacy/ForgottenReliquary";
    const byte VoidbornItemLevel = 75, PinnacleItemLevel = 87;

    /// <summary>One area's vault: the chest's suffix, its unique name (Words Text2), which shows the unique nameplate
    /// over the Chests row's "Relic Vault" and the client's own FlavourText line, and the bosses whose uniques it holds
    /// (none for the Voidborn vault).</summary>
    sealed record Vault(string Chest, string Name, params string[] Bosses)
    {
        public string ChestPath => ChestFolder + Chest;
    }

    const string Monsters = "Metadata/Monsters/", Memory = Monsters + "AtlasMemory/",
        Invaders = Monsters + "AtlasInvaders/", Venarius = Monsters + "LeagueSynthesis/SynthesisVenariusBoss";

    static readonly Dictionary<string, Vault> Vaults = new(StringComparer.Ordinal)
    {
        ["ClassicTreasury_Cosmic"] = new("Cosmic", "Voidborn Chest"),
        ["UberVenariusVault"] = new("Venarius", "Forgotten Guilt", Venarius, Venarius + "Standalone"),
        ["UberEaterOfWorldsVault"] = new("EaterOfWorlds", "Visceral Remnant", Invaders + "ConsumeMonsters/ConsumeBoss"),
        ["UberMavenVault"] = new("Maven", "Shiny Toy Box", Monsters + "MavenBoss/MavenBrainBoss"),
        ["UberSearingExarchVault"] = new("SearingExarch", "Archive Cache",
            Invaders + "CleansingMonsters/CleansingBoss"),
        ["UberSirusVault"] = new("Sirus", "What Little Remains", Monsters + "AtlasExiles/AtlasExile5"),
        ["UberShaperVault"] = new("Shaper", "A Father's Love", Monsters + "AtlasBosses/TheShaperBoss"),
        ["UberUberElderVault"] = new("UberElder", "Silent Legacy", Monsters + "AtlasBosses/TheElder/TheElderUber"),
        ["UberNeglectVault"] = new("Neglect", "Moment of Peace",
            Memory + "IgnoranceBoss/IgnoranceBoss", Memory + "IgnoranceBoss/IgnoranceBossUBER"),
        ["UberIgnoranceVault"] = new("Ignorance", "Moment of Forgiveness",
            Memory + "AngerBoss", Memory + "AngerBossUBER"),
        ["UberBenevolenceVault_"] = new("Benevolence", "Moment of Truth",
            Memory + "BenevolenceBoss", Memory + "BenevolenceBossUBER"),
    };

    sealed record Outcome(string Reward, byte Foil, double Weight);
    static IReadOnlyList<Outcome> _voidborn = [];

    /// <summary>Words HASH32 by the vault's unique name.</summary>
    static IReadOnlyDictionary<string, uint> _nameWords = new Dictionary<string, uint>();

    sealed record ChestState(uint Id, int X, int Y, bool Opened)
    {
        public string Saved => $"{Id} {X} {Y} {(Opened ? 1 : 0)}";
    }

    const string SavedKey = "Reliquary/vault";

    /// <summary>The instance's vault. The instance's state is its only copy (a hot reload keeps it), written once when
    /// placed and swapped once when opened, so clicks that waited across a reload open it once.</summary>
    static ChestState? ChestOf(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(SavedKey, out var saved)) return null;
        string[] f = saved.Split(' ');
        return new(uint.Parse(f[0]), int.Parse(f[1]), int.Parse(f[2]), f[3] == "1");
    }

    public static void LoadData()
    {
        var names = Vaults.Values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var words = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var row in ClientTables.TableOrEmpty("Words"))
            if (row.Text("Text2") is { } text && names.Contains(text))
                words.TryAdd(text, row.UInt("HASH32"));
        _nameWords = words;
        if (GameData.Store is not { } store) return;
        _voidborn = [.. store.LoadRows("voidborn_reliquary_outcomes", "reward, foil").Select(r => new Outcome(
            (string)r["reward"]!, (byte)Convert.ToInt64(r["foil"]), Convert.ToDouble(r["weight"])))];
    }

    // The three classic key recipes also lead to monster-free areas. Only Vaults drives chest placement.
    internal static bool IsVault(string areaId) => Vaults.ContainsKey(areaId)
        || areaId is "3_ClassicTreasury" or "ClassicTreasury_2" or "ClassicTreasury_Vaal";

    public static void Register(string owner)
    {
        GameEvents.AreaGenerated.Add(owner, PlaceChest);
        GameEvents.ObjectUse.Add(owner, OpenChest);
    }

    static async Task PlaceChest(Player player)
    {
        if (!Vaults.TryGetValue(player.Layout.Id, out var vault) || player.Instance is not { } instance) return;
        var area = player.Area;
        string chestPath = vault.ChestPath;
        if (QuestObjectTypes.Find(chestPath) is not { } info || !QuestObject.CanSerialize(info.Components))
        {
            Console.WriteLine($"[reliquary] {player.Connection.Remote} no {chestPath} object type: "
                + "the reliquary stays empty");
            return;
        }
        if (ChestOf(instance) is not { } chest)
        {
            // The room's own chest placement when the level data has one; else, as the vault stands in the area, at its
            // far end: the open cell farthest (by walk) from the arrival and its portal.
            var placed = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects
                .FirstOrDefault(o => o.Type.StartsWith(ChestFolder, StringComparison.Ordinal));
            var (x, y) = placed is { } o ? player.Layout.Near((o.X, o.Y))
                : FarthestOpenCell(player.Layout) ?? player.Layout.Near(
                    (player.Layout.SpawnX + 20, player.Layout.SpawnY));
            chest = new(player.TakeObjectId(), x, y, false);
            if (!instance.ContentState.TryAdd(SavedKey, chest.Saved)) return;
            Console.WriteLine($"[reliquary] {player.Connection.Remote} {player.Layout.Id}: "
                + $"Relic Vault 0x{chest.Id:x} at ({x}, {y})"
                + (placed is null ? " (the far end from the arrival)" : " (room placement)"));
        }
        else return;
        var create = ChestCreate(vault, info, chest);
        string log = $"0x02bb Relic Vault 0x{chest.Id:x} placed at ({chest.X}, {chest.Y})";
        try { await SendWorldCreate(player, chest.Id, () => create, log); }
        finally
        {
            // The generating player can leave during the load, and the send then reaches no one: a vault not on the
            // area's record a frame later is put there, for those present and those who come.
            CommitAfter(area, 0, here =>
            {
                if (!here.Objects.Has(chest.Id) && ChestOf(instance)?.Id == chest.Id)
                    here.Delta.Add(chest.Id, create, log, AreaDelta.Kind.Create);
            });
        }
    }

    /// <summary>The walkable cell with room around it (clearance 3) the longest walk from the arrival:
    /// a flood fill over the area's walkable cells. Null when the layout has no walk data.</summary>
    static (int X, int Y)? FarthestOpenCell(AreaLayout layout)
    {
        int w = layout.GridW, h = layout.GridH;
        if (w <= 0 || h <= 0 || !layout.WalkableFor(layout.SpawnX, layout.SpawnY, 0)) return null;
        var distance = new int[w * h];
        Array.Fill(distance, -1);
        var queue = new Queue<(int X, int Y)>();
        distance[layout.SpawnY * w + layout.SpawnX] = 0;
        queue.Enqueue((layout.SpawnX, layout.SpawnY));
        (int X, int Y)? best = null;
        int bestDistance = -1;
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            int d = distance[cy * w + cx];
            if (d > bestDistance && layout.WalkableFor(cx, cy, 3)) (best, bestDistance) = ((cx, cy), d);
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                if (nx >= 0 && ny >= 0 && nx < w && ny < h && distance[ny * w + nx] < 0
                    && layout.WalkableFor(nx, ny, 0))
                {
                    distance[ny * w + nx] = d + 1;
                    queue.Enqueue((nx, ny));
                }
        }
        return best;
    }

    static byte[] ChestCreate(Vault vault, QuestObjectTypes.Info info, ChestState chest)
    {
        var obj = new QuestObject(chest.X, chest.Y, info.Components, Opened: chest.Opened)
        {
            // The vaults' .ot name no model: their Chests row's AOFiles is it (docs/protocol/03).
            Model = info.AnimatedModel ?? QuestChestModel(vault.ChestPath),
            Rarity = (byte)ItemRarity.Unique,
            NameWords = _nameWords.TryGetValue(vault.Name, out uint word) ? [word] : [],
        };
        var create = InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(vault.ChestPath),
            obj.Blob());
        create[18] |= 0x02; // awake
        return create;
    }

    const int ChestReach = 4;

    static async Task<bool> OpenChest(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!Vaults.TryGetValue(player.Layout.Id, out var vault) || player.Instance is not { } instance
            || ChestOf(instance) is not { } chest || use.TargetId != chest.Id) return false;
        if (chest.Opened) return true;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, ChestReach, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)),
                (chest.X, chest.Y), ChestReach))
            return true;
        // The opened chest goes out as a new object: the old id is removed and a fresh one created. Only the click that
        // swaps the saved state goes on.
        var opened = chest with { Id = player.TakeObjectId(), Opened = true };
        if (!instance.ContentState.TryUpdate(SavedKey, opened.Saved, chest.Saved)) return true;
        uint oldId = chest.Id;
        var targetInstance = player.Instance;
        var targetArea = player.Area;
        // The swap belongs to the area, not to this script: it runs on the area's timers after the opening, or at once
        // when they are dropped (a rules reload), for those present and those who come back.
        if (QuestObjectTypes.Find(vault.ChestPath) is { } info)
        {
            var create = ChestCreate(vault, info, opened);
            CommitAfter(targetArea, 0.8, here =>
            {
                here.Delta.RemoveSharedObject(oldId, InstanceProtocol.RemoveObject(oldId));
                here.Delta.Add(opened.Id, create, $"0x02bb Relic Vault 0x{opened.Id:x} opened", AreaDelta.Kind.Create);
            });
        }
        // Rolled and put on the ground before anything is awaited: an opener who leaves meanwhile loses nothing.
        // As for other chests, with drops off or refused to the opener the vault still opens, and gives nothing.
        bool loot = Environment.GetEnvironmentVariable("Game_DROPS") != "0" && GameEvents.AllowsLoot(player);
        List<(uint Id, WorldItemObject Item, string Log)> drops = [];
        Outcome? outcome = null;
        if (loot)
        {
            var random = AreaRng(player);
            bool voidborn = vault.Bosses.Length == 0;
            var outcomes = voidborn ? _voidborn : BossOutcomes(player, vault);
            byte level = voidborn ? VoidbornItemLevel : PinnacleItemLevel;
            outcome = Roll(outcomes, random);
            if (outcome is not null && Create(player, outcome, level, naturalDropSockets: !voidborn, random)
                is { } item)
            {
                var at = player.Layout.Near((chest.X + 1, chest.Y + 1));
                var ground = new WorldItemObject(at.X, at.Y, item);
                drops.Add((targetInstance.Ground.Add(ground, player), ground,
                    $"Reliquary reward {outcome.Reward} (foil {outcome.Foil})"));
                Console.WriteLine($"[reliquary] {player.Connection.Remote} {player.Layout.Id}: Relic Vault opened: "
                    + $"{outcome.Reward} (foil {outcome.Foil}) at ({at.X}, {at.Y})");
            }
            else
                Console.WriteLine($"[reliquary] {player.Connection.Remote} {player.Layout.Id}: Relic Vault opened: "
                    + (outcome is null ? $"no reward ({outcomes.Count} outcomes)"
                        : $"{outcome.Reward} could not be created"));
        }
        // The opening is PresentDrops' send, as for other chests: the reward is published even when it fails.
        var presented = PresentDrops(player, drops, ChestAnimations.ChestDropDelaySeconds,
            () => SendWorldRecord(player, oldId, InstanceProtocol.AnimationUpdate(oldId, 0, 0, 1),
                $"0x02bc Relic Vault 0x{oldId:x} opens"));
        bool stillHere = !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, targetInstance);
        if (loot && stillHere && drops.Count == 0)
            await PlayerOf(player).Tell(outcome is null
                ? "The Relic Vault is empty: world.db has no enabled outcome for it."
                : $"The Relic Vault is empty: its reward ({outcome.Reward}) is not available.");
        await presented;
        return true;
    }

    /// <summary>The bosses' uniques, each once, weighted by rarity, from the rows <c>ItemDrops.BossDrops</c> would drop
    /// from; the Curios are left out, as the wiki's reliquary lists leave them out. A unique whose pool rows name
    /// variants ("Impresence (Uber Cold)") splits its weight across them, and a Forbidden jewel with an Uber row splits
    /// it between the class and the Uber variant.</summary>
    static IReadOnlyList<Outcome> BossOutcomes(Player player, Vault vault)
    {
        var data = DropDataProvider.Default.Current;
        var bosses = vault.Bosses.Where(boss => !data.Bosses.TryGetValue(boss, out var row) || row.Enabled).ToHashSet();
        var pools = bosses.SelectMany(boss => data.BossPoolsOrEmpty.TryGetValue(boss, out var rows) ? rows : [])
            .Where(r => r.Enabled && r.WeightOrChance > 0).ToArray();
        // A boss with a unique pool drops its plain drop_boss_items uniques only through that pool; a row with its own
        // chance drops by itself, and chance 0 switches it off.
        var pooled = pools.Where(r => r.PoolGroup is "guaranteed_unique" or "uber_unique")
            .Select(r => r.BossId).ToHashSet();
        // As there, an enabled pool row owns its item whatever its weight: at weight 0 the boss drops it from neither.
        bool Listed(string boss, string item) => data.BossPoolsOrEmpty.TryGetValue(boss, out var rows)
            && rows.Any(r => r.Enabled && r.ItemId.Equals(item, StringComparison.OrdinalIgnoreCase));
        var items = data.BossItems.Values.Where(r => r.ItemKind == "unique" && bosses.Contains(r.BossId)
            && ((r.OverrideChance ?? r.Chance) is { } chance ? chance is > 0 and <= 1
                : !pooled.Contains(r.BossId) && !Listed(r.BossId, r.ItemId)));
        // Uber Sirus's row of Thread of Hope is the Massive ring, which the plain name never rolls.
        static bool RingJewel(string name) => name.Equals("Thread of Hope", StringComparison.OrdinalIgnoreCase);
        var names = pools.Where(r => r.ItemKind == "unique")
            .Select(r => ForbiddenJewels.Is(r.ItemId) && r.PoolGroup == "uber_independent" ? r.ItemId + " (Uber)"
                : RingJewel(r.ItemId) && r.PoolGroup == "uber_unique" ? r.ItemId + " (Massive)" : r.ItemId)
            .Concat(items.Select(r => r.ItemId))
            .Where(name => !name.StartsWith("Curio of ", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
        var drops = DropsFor(player);
        var enabled = UniquesFor(player).All.Select(d => UniqueCatalog.NameKey(d.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Outcome> outcomes = [];
        foreach (var unique in names.GroupBy(name => name.Split(" (")[0], StringComparer.OrdinalIgnoreCase))
        {
            if (!enabled.Contains(UniqueCatalog.NameKey(unique.Key))) continue;
            string[] rewards = [.. unique];
            // A plain row beside named variants adds no variant of its own, except the Forbidden jewels' class roll and
            // Thread of Hope's smaller rings.
            if (!ForbiddenJewels.Is(unique.Key) && !RingJewel(unique.Key) && rewards.Any(r => r != unique.Key))
                rewards = [.. rewards.Where(r => r != unique.Key)];
            double weight = drops.UniqueRarityWeight(unique.Key) / rewards.Length;
            outcomes.AddRange(rewards.Select(reward => new Outcome(reward, 0, weight)));
        }
        return outcomes;
    }

    static Outcome? Roll(IReadOnlyList<Outcome> outcomes, Random random)
    {
        double total = outcomes.Sum(o => o.Weight);
        if (total <= 0) return null;
        double pick = random.NextDouble() * total;
        foreach (var outcome in outcomes)
            if ((pick -= outcome.Weight) < 0) return outcome;
        return outcomes[^1];
    }

    /// <summary>The outcome's unique (a unique map by its name when it is one) in its foil, rolled at the vault's item
    /// level; <paramref name="naturalDropSockets"/> rolls its sockets as a boss's drop does.</summary>
    static Item? Create(Player player, Outcome outcome, byte level, bool naturalDropSockets, Random random)
    {
        if (FoilRewards.Create(player, outcome.Reward, random, level) is not { } created) return null;
        var item = created with { RelicStyle = outcome.Foil, ItemLevel = level };
        var items = ItemsFor(player);
        return naturalDropSockets && items.ByHash(item.TypeHash) is { } type
            ? UniqueCatalog.WithUniqueSockets(item, type, items, random, naturalDropSockets: true)
            : item;
    }
}
