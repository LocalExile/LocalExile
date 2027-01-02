using GameServer.Core;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Abyss;

/// <summary>
/// The Abyssal Lich fights of the Depths (Ulaman in AbyssLeagueBoss, Amanamu in AbyssLeagueBoss2), as 3.29.1 changed them
/// (patch notes): the Lich has 25% more life, the Stygian Spire immunity phases are gone, and after the kill three
/// "Lightless Abyssal" chests grant the rewards. The server adds no immunity phase of its own (nothing in code or data here
/// creates one; the bosses play their client skills), so there is nothing to remove. The Stygian Spires' channel
/// (<c>fight_timer</c>) belonged to the removed phases; the 3.29.1 spire beams are <see cref="AbyssCrystalSpires"/>.
/// </summary>
static class AbyssLich
{
    const string Ulaman = "Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1", Amanamu = "Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2";
    const string Consort = "Metadata/Monsters/AbyssTwoLeague/MonolithicSlugDepths";
    const string ChestsKey = "Abyss.LichChests";
    const string ChestPath = "Metadata/Chests/LeagueAbyss/DepthsLargeChest";
    /// <summary>The rows' .ot files are not in the client's object types: the family's base type (as AbyssEncounter.ChestInfo does).</summary>
    const string ChestParent = "Metadata/Chests/Abyss/AbyssFinalChestBase";
    /// <summary>The five reward categories of the DepthsLargeChest rows (2512-2516), by the suffix of their Id.</summary>
    static readonly string[] Kinds = ["Scarabs", "Currency", "Armour", "Weapon", "Jewellery"];
    /// <summary>3.29.1: "boss life +25%". A more multiplier (MonsterModCatalog.EncounterLifeStat).</summary>
    static readonly LootConstant MoreLife = new("abyss.lich.more_life_pct", 25);
    const string SpawnerLarge = "Metadata/MiscellaneousObjects/Abyss/Chests/AbyssSpawnerDepthsChestLarge",
        SpawnerSmall = "Metadata/MiscellaneousObjects/Abyss/Chests/AbyssSpawnerDepthsChestSmall";
    /// <summary>Three, as boss.arm's chest spawners. ESTIMATE: which three of the five chests the Lich leaves, and which
    /// one stands on the large spawner, is not in the data; three different ones at random.</summary>
    static readonly LootConstant ChestCount = new("abyss.lich.chest_count", 3);

    static readonly string[] ArmourClasses = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield"];
    static readonly string[] WeaponClasses = ["One Hand Sword", "Thrusting One Hand Sword", "Two Hand Sword", "One Hand Axe", "Two Hand Axe",
        "One Hand Mace", "Two Hand Mace", "Sceptre", "Bow", "Staff", "Warstaff", "Claw", "Dagger", "Rune Dagger", "Wand"];
    static readonly string[] JewelleryClasses = ["Ring", "Amulet", "Belt", "Jewel", "AbyssJewel"];

    sealed record Chest(string Kind, int X, int Y, bool Opened, uint Id);

    sealed class Arena
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    static readonly ConditionalWeakTable<GameArea, Arena> Arenas = new();

    static bool InArena(Player player) => player.Layout.Id is "AbyssLeagueBoss" or "AbyssLeagueBoss2";

    /// <summary>GameEvents.MonsterSpawnStats: the two Liches have 25% more life. Per spawn: one string compare.</summary>
    public static IReadOnlyDictionary<uint, int>? SpawnStats(Player player, string variety, MonsterRarity rarity) =>
        rarity == MonsterRarity.Unique && (variety == Ulaman || variety == Amanamu) && InArena(player)
            ? new Dictionary<uint, int> { [MonsterModCatalog.EncounterLifeStat] = (int)MoreLife.Value } : null;

    /// <summary>GameEvents.Kill: the Lich's death plans the chests once for the instance and shows them.</summary>
    public static void Killed(KillContext kill)
    {
        var player = kill.Player;
        if (kill.VarietyId == Consort && player.Layout.Id == "AbyssLeagueBoss" && kill.Monster.Rarity == MonsterRarity.Unique)
        {
            ConsortKilled(kill);
            return;
        }
        if (!InArena(player) || kill.Monster.Rarity != MonsterRarity.Unique || kill.VarietyId is not (Ulaman or Amanamu)) return;
        var rng = AreaRng(player);
        var kinds = Kinds.OrderBy(_ => rng.Next()).Take(Math.Clamp((int)ChestCount.Value, 1, Kinds.Length)).ToArray();
        // boss.arm (both arenas) places one large and two small chest spawners in the room behind the arena; the
        // kill spot is the fallback for a level without them.
        var spawners = player.Layout.Level?.RoomObjects.Where(o => o.Type is SpawnerLarge or SpawnerSmall)
            .OrderBy(o => o.Type == SpawnerLarge ? 0 : 1).ThenBy(o => o.X).ThenBy(o => o.Y).ToList() ?? [];
        var chests = new List<Chest>();
        for (int i = 0; i < kinds.Length; i++)
        {
            double angle = i * 2 * Math.PI / kinds.Length + 0.5;
            var at = i < spawners.Count ? (spawners[i].X, spawners[i].Y)
                : player.Layout.Near(((int)Math.Round(kill.At.X + Math.Cos(angle) * 9), (int)Math.Round(kill.At.Y + Math.Sin(angle) * 9)));
            chests.Add(new Chest(kinds[i], at.X, at.Y, false, player.TakeObjectId()));
        }
        if (!player.Instance.ContentState.TryAdd(ChestsKey, JsonSerializer.Serialize(chests))) return;
        // Every player in the area sees them, not only the killer.
        var instance = player.Instance;
        kill.Later(() => Task.WhenAll(instance.PlayersExcept(0).Select(PublishRewards)));

        static async Task PublishRewards(Player member)
        {
            // A failed viewer must not cancel later kill callbacks or the killer's rewards.
            try { await Entered(member); }
            catch (Exception ex) when (AbyssEncounter.IsOutputFailure(member, ex)) { }
        }
    }

    /// <summary>The Consort of the Depths guarding Ulaman's pit chamber (Monsters.Population places it) drops 2-3 Abyss
    /// jewels (poewiki), unidentified at the area's level; rare is ESTIMATED.</summary>
    static void ConsortKilled(KillContext kill)
    {
        var player = kill.Player;
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return;
        int level = Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.PlayedLevel(player.Layout.Id, player.Seed), 1, 100);
        var rng = AreaRng(player);
        var jewels = ItemsFor(player).All
            .Where(t => t.Supported && t.DropLevel <= level && AbyssJewels.CanRollAffixes(t)).ToArray();
        if (jewels.Length == 0) return;
        var rolls = RollsFor(player);
        var placed = new List<(uint, WorldItemObject, string)>();
        for (int i = 0, n = rng.Next(2, 4); i < n; i++)
        {
            var type = jewels[rng.Next(jewels.Length)];
            var item = rolls.Roll(ItemCatalog.Create(type, random: rng) with { ItemLevel = (byte)level }, ItemRarity.Rare, rng) with { Identified = false };
            double angle = i * 2.399963229728653, radius = 3 + Math.Sqrt(i) * 2;
            var at = player.Layout.Near(((int)Math.Round(kill.At.X + Math.Cos(angle) * radius), (int)Math.Round(kill.At.Y + Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(at.X, at.Y, item);
            placed.Add((player.Instance.Ground.Add(ground, player), ground, $"Consort of the Depths drops {type.Name}"));
        }
        kill.Later(async () =>
        {
            foreach (var (id, ground, log) in placed) await SendGroundItem(player, id, ground, log, justDropped: true);
        });
    }

    static QuestObjectTypes.Info? InfoOf(string type) => QuestObjectTypes.Find(type) ?? QuestObjectTypes.Find(ChestParent);

    static byte Component(QuestObjectTypes.Info? info, string name, byte fallback)
    {
        if (info is not null)
            for (int i = 0; i < info.Components.Count; i++)
                if (info.Components[i] == name) return (byte)i;
        return fallback;
    }

    /// <summary>The chest's component updates as AbyssEncounter sends them: interaction on and Transitionable 2 (ready), and once opened
    /// the object's magic properties and Transitionable 3.</summary>
    static byte[][] ReadyRecords(uint id, string type, bool opened)
    {
        var info = InfoOf(type);
        List<byte[]> records =
        [
            InstanceEntities.ComponentUpdate(id, Component(info, "InteractionAction", 6), [0x01]),
            InstanceEntities.TransitionableUpdate(id, Component(info, "Transitionable", 8), AbyssTables.ChestReadyState),
        ];
        if (opened)
        {
            records.Add(InstanceEntities.ComponentUpdate(id, Component(info, "ObjectMagicProperties", 5), [0x08, 0x00, 0x00, 0x00]));
            records.Add(InstanceEntities.TransitionableUpdate(id, Component(info, "Transitionable", 8), AbyssTables.ChestOpenedState));
        }
        return [.. records];
    }

    static async Task Opened(Player player, uint id, string type)
    {
        var info = InfoOf(type);
        await SendWorldRecord(player, id, InstanceEntities.ComponentUpdate(id, Component(info, "ObjectMagicProperties", 5), [0x08, 0x00, 0x00, 0x00]), "0x02bc Abyssal Lich chest magic properties");
        await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, Component(info, "Transitionable", 8), AbyssTables.ChestOpenedState), "0x02bc Abyssal Lich chest opened");
    }

    static List<Chest>? Planned(Player player) =>
        player.Instance?.ContentState.TryGetValue(ChestsKey, out var text) == true ? JsonSerializer.Deserialize<List<Chest>>(text) : null;

    internal static Task RestoreRewardReturn(Player player) =>
        InArena(player) && Planned(player) is [var first, ..]
            ? AbyssEncounter.ShowRewardReturn(player, (first.X, first.Y))
            : Task.CompletedTask;

    /// <summary>Creates the planned chests this area does not show yet (after the kill, and for a player coming back; an opened one comes opened).</summary>
    public static async Task Entered(Player player)
    {
        if (!InArena(player) || player.Closed || player.LeavingArea || Planned(player) is not { } chests) return;
        var area = player.Area;
        var arena = Arenas.GetOrCreateValue(area);
        await arena.Gate.WaitAsync();
        try
        {
            byte level = (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.PlayedLevel(player.Layout.Id, player.Seed), 1, 100);
            foreach (var chest in chests)
            {
                if (!ReferenceEquals(player.Area, area) || player.Closed || player.LeavingArea) return;
                string type = ChestPath + chest.Kind;
                uint id = chest.Id;
                if (id == 0 || area.Objects.Has(id)) continue;
                var blob = AbyssWire.Chest((chest.X, chest.Y), 0f, level);
                // The ready (and opened) records travel with the create, so a player leaving during the birth wait cannot leave
                // the chest created but unusable; a failed create returns and a later entry retries.
                if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                    $"0x02bb create Abyssal Lich chest {chest.Kind} 0x{id:x} at ({chest.X}, {chest.Y})", afterCreation: () => ReadyRecords(id, type, chest.Opened))) return;
            }
        }
        finally { arena.Gate.Release(); }
        if (chests.Count > 0)
            await AbyssEncounter.ShowRewardReturn(player, (chests[0].X, chests[0].Y));
    }

    /// <summary>GameEvents.ObjectUse: a click on one of the Lich's chests walks up to it and opens it once for the instance.</summary>
    public static async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!InArena(player) || Planned(player) is not { } chests || !player.Area.Objects.Has(use.TargetId)) return false;
        int index = chests.FindIndex(c => c.Id == use.TargetId);
        if (index < 0) return false;
        var arena = Arenas.GetOrCreateValue(player.Area);
        var chest = chests[index];
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        int size = InfoOf(ChestPath + chest.Kind)?.Size ?? AbyssTables.ChestSizeFallback;
        if (chest.Opened || !TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, size, out var walk))
        {
            if (chest.Opened)
            {
                int current = player.ActionCount;
                await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, current));
            }
            return true;
        }
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, chest.X, chest.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null, still: () => PlayerActionCurrent(player, action));
        try
        {
            if (arrive > now) await AreaDelay(player, arrive - now);
            await arena.Gate.WaitAsync();
            try
            {
                if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                    || !PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), size)
                    || Planned(player) is not { } now2 || index >= now2.Count || now2[index].Opened) return true;
                now2[index] = now2[index] with { Opened = true };
                player.Instance.ContentState[ChestsKey] = JsonSerializer.Serialize(now2);
                await Send(player, AbyssWire.ChestClick(use.TargetId, player.Id), $"0x1bd Abyssal Lich chest 0x{use.TargetId:x} click");
                await Opened(player, use.TargetId, ChestPath + chest.Kind);
                var placed = Place(player, chest);
                if (placed.Count > 0)
                    await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
                    {
                        foreach (var (id, ground, log) in placed) await SendGroundItem(viewer, id, ground, log, justDropped: true);
                    });
            }
            finally { arena.Gate.Release(); }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    sealed record ScalingCache(object Key, IReadOnlyDictionary<string, bool> Map);
    static volatile ScalingCache? noPartyScaling;

    public static void LoadGameData() => noPartyScaling = new(ClientTables.CacheKey, BuildNoPartyScaling());

    static Dictionary<string, bool> BuildNoPartyScaling()
    {
        var map = new Dictionary<string, bool>(StringComparer.Ordinal);
        var chests = ClientTables.TableOrEmpty("Chests");
        var mods = ClientTables.TableOrEmpty("Mods");
        var stats = ClientTables.TableOrEmpty("Stats");
        foreach (string kind in Kinds)
        {
            bool found = false;
            var row = chests.FirstOrDefault(r => r.TextOrNull("Id") == ChestPath + kind);
            if (row.Table is not null && row.Has("ModsKeys") && !row.IsNull("ModsKeys"))
                foreach (int key in row.Ints("ModsKeys"))
                    if (mods.Row(key) is { } mod && mod.IntOrNull("StatsKey1") is int stat
                        && stats.Row(stat)?.TextOrNull("Id") == "map_disable_chest_drop_scaling") found = true;
            map[kind] = found;
        }
        return map;
    }

    /// <summary>Whether the kind's Chests row has a mod with map_disable_chest_drop_scaling (preloaded in <see cref="LoadGameData"/>).</summary>
    static bool DisablesPartyScaling(string kind)
    {
        object key = ClientTables.CacheKey;
        var current = noPartyScaling;
        if (current is null || !ReferenceEquals(current.Key, key))
            noPartyScaling = current = new(key, BuildNoPartyScaling());
        return current.Map.GetValueOrDefault(kind);
    }

    /// <summary>The chest's items on the ground around it: its name's category [ESTIMATE: the per-kind base counts; the rows' mods multiply them], at the Depths' area level.</summary>
    static List<(uint Id, WorldItemObject Ground, string Log)> Place(Player player, Chest chest)
    {
        var placed = new List<(uint, WorldItemObject, string)>();
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0") return placed;
        int level = Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.PlayedLevel(player.Layout.Id, player.Seed), 1, 100);
        // The rows' mods as the Abyss final chest's (AbyssEncounter.DropReward): 300% quantity x the area's and the league's,
        // 25000% rarity with the same soft cap. Only the Scarab and Currency rows carry mod 9466 (map_disable_chest_drop_scaling);
        // the Armour, Weapon and Jewellery rows scale with the party.
        double quantity = (100 + AbyssTables.ChestQuantityPct) / 100.0 * (MapModsOf(player)?.QuantityFactor ?? 1.0)
            * Math.Max(0, LeagueFor(player).Rules.ItemDropMultiplier)
            * (DisablesPartyScaling(chest.Kind) ? 1.0 : PartyFactorsOf(player, (chest.X, chest.Y)).Quantity);
        int iir = (int)Math.Round(AbyssTables.ChestRarityPct / (1.0 + AbyssTables.ChestRarityPct / 450.0)) + (MapModsOf(player)?.Rarity ?? 0);
        int Count(double items) => Math.Max(1, (int)Math.Round(items * quantity));
        var rng = AreaRng(player);
        var drops = DropsFor(player);
        var items = new List<ItemDrops.Drop>();
        IReadOnlyList<ItemDrops.Drop> Gear(string[] classes) => drops.Container(level, Count(1), iir, rng, t => classes.Contains(t.Class));
        switch (chest.Kind)
        {
            case "Scarabs":
                for (int i = 0; i < Count(1); i++) if (drops.Scarab(rng, level, MapModsOf(player)) is { } scarab) items.Add(scarab);
                break;
            case "Currency":
                for (int i = 0; i < Count(1.5); i++) if (drops.CurrencyDrop(level, rng) is { } currency) items.Add(currency);
                break;
            case "Armour": items.AddRange(Gear(ArmourClasses)); break;
            case "Weapon": items.AddRange(Gear(WeaponClasses)); break;
            default: items.AddRange(Gear(JewelleryClasses)); break;
        }
        // poewiki (Abyssal Depths): each chest adds "an additional valuable reward depending on the chest type": a unique of
        // its category for Arms, Armour and Trinkets, valuable currency (Divine Orb, Orb of Annulment) for the Coffer. The
        // page also lists 3.30's Weaving chest, so which version it describes is not confirmed: ESTIMATED. Skitterlock: none listed.
        var bonus = chest.Kind switch
        {
            "Armour" => drops.UniqueDrop(level, rng, t => ArmourClasses.Contains(t.Class)),
            "Weapon" => drops.UniqueDrop(level, rng, t => WeaponClasses.Contains(t.Class)),
            "Jewellery" => drops.UniqueDrop(level, rng, t => JewelleryClasses.Contains(t.Class)),
            "Currency" => drops.CurrencyDrop(level, rng, excludeScrolls: true, accepts: t => t.Id is CurrencyEffects.DivineOrb or CurrencyEffects.OrbOfAnnulment),
            _ => null,
        };
        if (bonus is not null) items.Add(bonus);
        for (int i = 0; i < items.Count; i++)
        {
            double angle = i * 2.399963229728653, radius = 7 + Math.Sqrt(i) * 2;
            var at = player.Layout.Near(((int)Math.Round(chest.X + Math.Cos(angle) * radius), (int)Math.Round(chest.Y + Math.Sin(angle) * radius)));
            var ground = new WorldItemObject(at.X, at.Y, items[i].Item);
            uint id = player.Instance.Ground.Add(ground, player);
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? items[i].Type.Name;
            placed.Add((id, ground, $"Abyssal Lich {chest.Kind} chest drops {name} ({ground.Item.Rarity})"));
        }
        return placed;
    }
}
