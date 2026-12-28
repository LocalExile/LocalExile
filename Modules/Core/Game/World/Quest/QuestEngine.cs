using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;
using GameServer.Core;

// The quest engine's hooks (Quests, Agents/docs/protocol/12-quests.md §5, Agents/docs/game/campaign-quests.md): what the
// quests' tables and the client's data ask of the game on entering an area, on a kill, a pickup, an item move or use, a click
// on a quest object, a dialogue choice and the nearby presentations. The tables come from a module (QuestObjects' Acts/); with none
// registered every query is empty and these do nothing. Quest flags are read through conn.QuestFlagsSnapshot /
// ClientHasQuestFlag and changed through SetQuestFlags (in the area's frame); flag changes and the item syncs hold
// conn.QuestGate, inventory removals happen only on the message path (area entry, after a read that moved items) so their
// 0xbf revisions keep their order.
public static partial class Game
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadQuestEngineData()
    {
        ChestModels = LoadChestModels();
    }

    // Ids of the server's walk blockers that mirror the client's own quest blockers (Quests.BlockerRule): blockers only,
    // never created on the client (it spawns those objects itself from the room).
    public const uint QuestBlockerFirstId = 0xfe000000;

    // A quest object, chest or ground item is the player's own view (their flags chose it), so its create, records and
    // removal are theirs alone: what a player's view makes never enters the area's shared record (Program.ViewOf, as
    // SpawnNpc does), or a later entrant would be written another character's quest objects.
    public static async Task Private(Player player, Func<Task> send)
    {
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try { await send(); }
        finally { Program.ViewOf.Value = previous; }
    }

    // ---- quest items (QuestItems: the .it Quest component) ----

    public static QuestItemFlags? QuestFlagsOf(Player player, Item item) => ItemsFor(player).ByHash(item.TypeHash)?.Quest;

    public static IEnumerable<QuestItemFlags> QuestItemTypes(Player player) => ItemsFor(player).QuestItemTypes.Select(t => t.Quest!);

    // The grant flags follow the quest items carried and the extra flags come with them (QuestItems.Sync), whatever moved
    // them (a pickup, a drop, a sale, the stash). With removeItems (the message path only), carried items whose
    // remove_flag is set go: the glyphs once placed, a Medicine Chest after Nessa has one, a used book's copies.
    public static async Task SyncQuestItems(Player player, bool removeItems)
    {
        await player.Character.QuestGate.WaitAsync();
        try
        {
            var items = ItemsOf(player);
            List<string> set, clear;
            List<(byte Row, InventoryItem Item)> removed = [];
            if (HardcoreProgressBlocked(player)) return;
            var own = player.Character.QuestFlagsSnapshot();
            var client = PlayerQuestFlags(player);
            bool Has(string flag) => Quests.ClientHas(flag, own, client);
            bool HasLeague(int flag) { lock (player.Character.LeagueQuestFlags) return player.Character.LeagueQuestFlags.Contains(flag); }
            var carried = QuestItems.Carried(items).Select(c => QuestFlagsOf(player, c.Item.Item)).OfType<QuestItemFlags>().ToHashSet();
            (set, clear, var remove) = QuestItems.Sync(QuestItemTypes(player), carried, Has, HasLeague);
            if (removeItems && remove.Count > 0) removed = QuestItems.RemoveAll(items, i => QuestFlagsOf(player, i), remove);
            foreach (var row in removed.GroupBy(r => r.Row))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                    [.. row.Select(r => r.Item.Id)], []),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row.Key)}: quest items {string.Join(", ", row.Select(r => r.Item.Id))} removed (remove_flag set)");
            if (set.Count > 0) await SetQuestFlagsHeld(player, set, true);
            if (clear.Count > 0) await SetQuestFlagsHeld(player, clear, false);
            await HideCollectedQuestMarkers(player);
        }
        finally { player.Character.QuestGate.Release(); }
    }

    // Quest items on this instance's ground whose remove_flag the character has are not needed any more: they go (a glyph
    // left behind before the glyphs were placed).
    public static async Task RemoveDoneQuestItemsFromGround(Player player)
    {
        var done = player.Instance.Ground.All().Where(e => QuestFlagsOf(player, e.Item.Item) is { } q
            && QuestItems.Removed(q, f => ClientHasQuestFlag(player, f), lqf => { lock (player.Character.LeagueQuestFlags) return player.Character.LeagueQuestFlags.Contains(lqf); })
            && QuestDropVisibleTo(player, e.Id))
            .Select(e => e.Id).ToList();
        foreach (uint id in done)
            if (player.Instance.Ground.Take(id) is not null)
                await Private(player, () => Game.SendWorldRemoval(player, id, $"0x02bd remove quest item 0x{id:x}: its remove_flag is set"));
    }

    // A quest item dropped by a monster or a chest where it stands (on the nearest walkable cell), unless the character no
    // longer needs it (QuestItems.Drops: remove_flag set, one carried or on this instance's ground).
    public static async Task DropQuestItem(Player player, string itemId, (int X, int Y) at, string source)
    {
        foreach (var output in CommitQuestItem(player, itemId, at, source))
            await Private(player, () => SendWorldReceipt(player, output));
    }

    public static List<PlayerMinions.Output> CommitQuestItem(Player player, string itemId, (int X, int Y) at, string source)
    {
        string remote = player.Connection.Remote;
        if (ItemsFor(player).Find(itemId) is not { Supported: true } type || type.Id != itemId)
        {
            Console.WriteLine($"[gateway] {remote} quest drop {itemId} from {source}: not in the item data");
            return [];
        }
        bool carried = QuestItems.Carried(ItemsOf(player)).Any(c => c.Item.Item.TypeHash == type.Hash);
        // This character's copy only: in a shared instance another player's quest item is theirs (SharedKills.cs).
        bool onGround = player.Instance.Ground.All().Any(e => e.Item.Item.TypeHash == type.Hash
            && QuestDropVisibleTo(player, e.Id));
        if (!QuestItems.Drops(type.Quest, f => ClientHasQuestFlag(player, f), carried, onGround, lqf => { lock (player.Character.LeagueQuestFlags) return player.Character.LeagueQuestFlags.Contains(lqf); }))
        {
            Console.WriteLine($"[gateway] {remote} {source}: no {type.Name}, the character has one or does not need it");
            return [];
        }
        var (x, y) = player.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? player.Layout.Near(at) : at;
        var ground = new WorldItemObject(x, y, ItemCatalog.Create(type));
        uint id = player.Instance.Ground.Add(ground, player, shared: false);
        return [new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true)),
            $"0x02bb quest item {type.Name} 0x{id:x} from {source} at ({x}, {y})", WorldId: id, CreatesObject: true) { Private = true },
            new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id) { Private = true }];
    }

    internal static bool QuestDropVisibleTo(Player player, uint id)
    {
        var (by, shared) = player.Instance.Ground.Origin(id);
        return shared || ReferenceEquals(by, player) || by is Player { Character.Name: { } name } && name == player.Character.Name;
    }

    // A party kill's quest items for another player in the instance (SharedKills.cs): their own copy, on their own client.
    public static async Task DropQuestItemsForKill(Player player,
        string varietyId, (int X, int Y) at, string source)
    {
        foreach (string item in QuestDropsOnKill(player, varietyId))
            foreach (var output in CommitQuestItem(player, item, at, source))
                await Private(player, () => SendWorldReceipt(player, output));
    }

    public static void CommitAcceptedQuestKill(KillContext kill)
    {
        foreach (string item in QuestDropsOnKill(kill.Player, kill.VarietyId))
            kill.Player.Minions.OutputQueue.AddRange(CommitQuestItem(kill.Player, item, kill.At, kill.Monster.Label));
        kill.Player.Minions.OutputQueue.Add(new([], "quest kill effects (current Game)", Target: kill.Monster,
            Kind: PlayerMinions.OutputKind.QuestKill, At: kill.At));
    }

    public static async Task DropGroundItem(Player player, string itemId, (int X, int Y) at, string source)
    {
        if (ItemsFor(player).Find(itemId) is not { Supported: true } type || type.Id != itemId)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} drop {itemId} from {source}: not in the item data");
            return;
        }
        var (x, y) = player.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? player.Layout.Near(at) : at;
        var ground = new WorldItemObject(x, y, ItemCatalog.Create(type));
        uint id = player.Instance.Ground.Add(ground, player, shared: false);
        await Private(player, () => SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true)),
            $"0x02bb {type.Name} 0x{id:x} from {source} at ({x}, {y})", wake: true, awaitBirth: false));
    }

    // C→S 0x82 on a dialogue row that sets a quest item's remove_flag (QuestItems.HandedIn: Nessa's "The Medicine Chest",
    // Fairgraves' "Thank You"): the item is handed in with the flag, in one save. Without one carried the talk does not
    // happen: the option list comes back. True when the talk may go on.
    public static async Task<bool> HandInQuestItems(Player player, NpcCatalog.Talk talk,
        string npcId)
    {
        // A row whose script sets carried quest items' remove_flag (Eramir's "Bandit Amulets", NPCTalk 95:
        // SetQuestFlag(…, "a2b-DeliveredAmulets")) takes them with that flag, in one save; so does a row a hand-in rule
        // names (Quests.HandInRule: Hargan's busts), for each of its items carried.
        var carried = QuestItems.Carried(ItemsOf(player)).Select(c => ItemsFor(player).ByHash(c.Item.Item.TypeHash)?.Id).OfType<string>().ToHashSet();
        var ruledItems = QuestsOf(player).HandsIn(npcId, talk.Option, talk.Row).Where(carried.Contains).ToList();
        var ruled = ruledItems.Select(i => ItemsFor(player).Find(i)?.Quest?.Remove).OfType<string>();
        var directHandIns = ruledItems
            .Select(i => ItemsFor(player).Find(i))
            .Where(t => t is not null && t.Quest?.Remove is null)
            .OfType<ItemCatalog.BaseType>()
            .ToList();
        bool Has(string f) => ClientHasQuestFlag(player, f);
        var carriedTypes = carried.Select(i => ItemsFor(player).Find(i)?.Quest).OfType<QuestItemFlags>().ToList();
        // Every item the row takes goes in this one click and one save, as the official servers do: the items whose
        // remove_flag its QuestFlag4 sets (Silk's "Black Venom": the venom and the map; Yeena's "Fireflies": all seven), its
        // script sets or a hand-in rule names, and those whose remove_flag its QuestFlag3 lists for an item it requires
        // (Sin's "_take_ingredients_", NPCTalk 1336: QuestFlag4 only DeliveredItem1, QuestFlag3 both ingredients).
        var flags = talk.ScriptSets.Where(f => QuestItemTypes(player).Any(t => t.Remove == f)).Concat(ruled).ToList();
        if (QuestItems.HandedIn(talk.StartFlag, QuestItemTypes(player), Has) is { } type)
        {
            if (!carriedTypes.Any(t => t.Remove == type.Remove))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {talk.Option}: the quest item for {type.Remove} is not carried");
                await SyncQuestItems(player, removeItems: true);
                await Send(player, InstanceNpcs.Talk(player.TalkingTo), $"0x0084 npc 0x{player.TalkingTo:x}: options again (no quest item)");
                return false;
            }
            flags.Add(type.Remove!);
        }
        flags.AddRange(QuestItems.HandInsOfRow(talk, carriedTypes));
        if (Npcs.Find(npcId) is { } speaker)
        {
            var all = new HashSet<string>(Quests.Names(PlayerQuestFlags(player)));
            all.UnionWith(player.Character.QuestFlagsSnapshot());
            flags.AddRange(QuestItems.SiblingHandIns(talk, Npcs.TalksOf(speaker), all, carriedTypes));
        }
        flags = [.. flags.Where(f => !Has(f)).Distinct()];
        if (flags.Count > 0) await ConsumeQuestItemsAndSet(player, flags, $"{talk.Option} (NPCTalk {talk.Row})");
        if (directHandIns.Count > 0)
        {
            var hashes = directHandIns.Select(t => t.Hash).ToHashSet();
            var grantsToClear = directHandIns.Select(t => t.Quest?.Grant).OfType<string>().Distinct().ToList();
            await player.Character.QuestGate.WaitAsync();
            try
            {
                if (!HardcoreProgressBlocked(player))
                {
                    var items = ItemsOf(player);
                    var removed = Saves.Atomically(() =>
                        QuestItems.Carried(items)
                            .Where(c => hashes.Contains(c.Item.Item.TypeHash))
                            .ToList()
                            .Select(c => (c.Row, Removed: items.Remove(c.Row, c.Item.Id)))
                            .Where(c => c.Removed is not null)
                            .Select(c => (c.Row, Item: c.Removed!))
                            .ToList());
                    foreach (var row in removed.GroupBy(r => r.Row))
                        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                            [.. row.Select(r => r.Item.Id)], []),
                            $"0x00bf inventory {PlayerInventories.InventoryId(row.Key)}: quest items {string.Join(", ", row.Select(r => r.Item.Id))} handed in ({talk.Option})");
                    if (grantsToClear.Count > 0)
                        await SetQuestFlagsHeld(player, grantsToClear, on: false);
                }
            }
            finally { player.Character.QuestGate.Release(); }
        }
        return true;
    }

    // C→S 0x58 on a quest item with a use_flag (the quest books): it is used up and its flag set, in one save; the
    // QuestStaticRewards of the flag (passive or refund points) follow from it (SetQuestFlags sends the tree).
    public static async Task<bool> UseQuestItem(Player player, PlayerInventories items,
        byte row, InventoryItem item, ItemCatalog.BaseType type)
    {
        var flags = type.Quest!;
        await player.Character.QuestGate.WaitAsync();
        try
        {
            PlayerInventories.Consumption? taken;
            if (HardcoreProgressBlocked(player)) return false;
            taken = QuestItems.Use(items, CharacterName(player), row, item.Id, flags);
            if (taken is null) return false;
            uint inventoryId = PlayerInventories.InventoryId(row);
            await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row), [item.Id], taken.Left is { } left ? [left] : []),
                $"0x00bf inventory {inventoryId}: {type.Name} used ({flags.Use})");
            await Send(player, InstanceItems.ItemUsed(item.Item.TypeHash, inventoryId, item.Id), $"0x0263 {type.Name} used");
            if (type.Id.StartsWith("Metadata/Items/QuestItems/SkillBooks/", StringComparison.OrdinalIgnoreCase))
                await SendSkillBookUseEffect(player);
            ushort beforeRefunds = player.Character.RefundPoints;
            var committed = await SetQuestFlagsHeldWithResult(player, [flags.Use!]);
            if (flags.Grant is { } grant) await SetQuestFlagsHeld(player, [grant], on: false);
            if (committed is not null && committed.Changed.Contains(flags.Use!) && QuestStaticRewards.Default.Find(flags.Use!) is { } reward)
            {
                int passivePoints = QuestStaticRewards.BookPoints(reward.PassivePoints);
                if (passivePoints > 0)
                    await Send(player, InstanceProtocol.GameMessage(
                            InstanceProtocol.GameMessageSource.BackendError,
                            passivePoints == 1 ? InstanceProtocol.BackendErrorId.ReceivedPassivePoint1 : InstanceProtocol.BackendErrorId.ReceivedPassivePointN,
                            numericArgs: passivePoints == 1 ? null : [(0, passivePoints)]),
                        $"0x0018 {type.Name}: +{passivePoints} passive point(s)");
                // Only report refund points that were actually credited (respects QuestRefundsCredited & cap).
                int refundDelta = player.Character.RefundPoints - beforeRefunds;
                if (refundDelta > 0)
                    await Send(player, InstanceProtocol.GameMessage(
                            InstanceProtocol.GameMessageSource.BackendError,
                            refundDelta == 1 ? InstanceProtocol.BackendErrorId.ReceivedRespecPoint1 : InstanceProtocol.BackendErrorId.ReceivedRespecPointN,
                            numericArgs: refundDelta == 1 ? null : [(0, refundDelta)]),
                        $"0x0018 {type.Name}: +{refundDelta} respec point(s)");
            }
            return true;
        }
        finally { player.Character.QuestGate.Release(); }
    }

    // ---- static rewards (QuestStaticRewards) ----

    // The passive skill points the character's quest flags give (a1q6/a1q7/a1q9 books …): part of 0x33's extra_skill_points.
    public static int QuestPassivePoints(Player player) => QuestStaticRewards.Default.PassivePoints(player.Character.QuestFlagsSnapshot());

    // QuestStaticRewards' permanent stats as stat sources, as a passive's would be: the bandit lords' help rewards (a2q1: 8%
    // movement speed, a2q2: +15% to all elemental resistances, a2q3: +40 life). Kitava's two penalties are
    // ResistancePenalty's (Player/Player.cs), so their flags are left out here.
    public static Dictionary<uint, int> WithQuestStats(Player player, Dictionary<uint, int> sources)
    {
        var rewards = CachedQuestStats(player);
        if (rewards.Count == 0) return sources;
        var stats = new Dictionary<uint, int>(sources);
        foreach (var (stat, value) in rewards)
            stats[stat] = stats.GetValueOrDefault(stat) + value;
        return stats;
    }

    internal static Dictionary<uint, int> WithQuestStatsInPlace(Player player, Dictionary<uint, int> sources)
    {
        var rewards = CachedQuestStats(player);
        if (rewards.Count == 0) return sources;
        foreach (var (stat, value) in rewards)
            sources[stat] = sources.GetValueOrDefault(stat) + value;
        return sources;
    }

    static IReadOnlyDictionary<uint, int> CachedQuestStats(Player player)
    {
        var slot = QuestStatCaches.GetOrCreateValue(player);
        var cur = slot.Current;
        HashSet<string>? snapshot = null;
        lock (player.Character.QuestFlagsLock)
        {
            if (cur is not null && cur.Flags.SetEquals(player.Character.QuestFlags))
                return cur.Stats;
            snapshot = [.. player.Character.QuestFlags];
        }
        var stats = QuestStaticRewards.Default.Stats(snapshot.Except(ResistancePenaltyAct5).Except(ResistancePenaltyAct10));
        // Only publish if no newer snapshot superseded us while computing stats outside QuestFlagsLock.
        lock (player.Character.QuestFlagsLock)
        {
            if (snapshot.SetEquals(player.Character.QuestFlags))
                slot.Current = new(snapshot, stats);
        }
        return stats;
    }

    sealed record QuestStatSnapshot(HashSet<string> Flags, IReadOnlyDictionary<uint, int> Stats);

    sealed class QuestStatCache
    {
        public volatile QuestStatSnapshot? Current;
    }
    static readonly Store<Player, QuestStatCache> QuestStatCaches = new();

    // Whether a flag change moves QuestStaticRewards' permanent stats (the pools and the panel follow).
    public static bool ChangesQuestStats(IEnumerable<string> changed) =>
        changed.Any(f => !ResistancePenaltyAct5.Contains(f) && !ResistancePenaltyAct10.Contains(f) && QuestStaticRewards.Default.Find(f) is { Stats.Count: > 0 });

    // Whether a flag change moves what QuestStaticRewards gives (the tree must be sent again).
    public static bool ChangesStaticRewards(IEnumerable<string> changed) =>
        changed.Any(f => QuestStaticRewards.Default.Find(f) is { PassivePoints: > 0 } or { RefundPoints: > 0 } or { AscendancyPoints: > 0 });

    // ---- kills ----

    // After a monster's kill flags (both kill paths commit those first; the QuestObjects module runs this from the kill's
    // GameEvents.Kill, after the commit): its quest drops, a fight of several bosses, a boss that forms, NPCs that appear or
    // are freed, its second form, and whether the area is now cleared.
    public static async Task QuestKillEffects(Player player, SpawnedMonster m,
        MonsterCatalog.Variety variety, (int X, int Y) at, bool dropsCommitted = false)
    {
        string area = player.Layout.Id;
        if (QuestsOf(player).Doors(area).Any(r => r.Monster == variety.Id))
        {
            string opened = Quests.InstanceFlag("door-kill:" + variety.Id);
            if (player.Instance.SetState(opened))
            {
                QueueDoorRefresh(player, [opened]);
                foreach (var peer in player.Instance.PlayersExcept(player.Id))
                    if (peer is { } other) QueueDoorRefresh(other, [opened]);
            }
        }
        foreach (string item in dropsCommitted ? [] : QuestDropsOnKill(player, variety.Id))
            await DropQuestItem(player, item, at, m.Label);
        // Use the same instance check for quest flags and the NPC's arrival at the last boss's death site.
        bool encounterFinished = true;
        foreach (var rule in QuestsOf(player).KilledAllOf(area, variety.Id))
        {
            if (AnyKilledAllRemaining(player, rule))
                encounterFinished = false;
            else await SetQuestFlags(player, rule.Flags);
        }
        // A boss that forms once these are all dead (Quests.FormsRule: The Depraved Trinity), at its own boss point.
        await FormQuestBosses(player, m, variety.Id, at);
        // Device-recipe phases (Atziri): not quest flags, same spawn path.
        if (area is not (Sirus.Area or MavenNucleus.Area) && MapBossFights.Current.FormsAfter(area, variety.Id, id =>
            {
                return player.Area.Monsters.Values.Any(o => o.Variety?.Id == id && !o.Dead && o.Life > 0);
            }) is { } formedId)
        {
            bool formed = player.Area.Monsters.Values.Any(o => o.Variety?.Id == formedId);
            var where = player.LaterFormPoints.GetValueOrDefault(formedId, at);
            if (!formed && Monsters.Find(formedId) is { Supported: true } phaseBoss && phaseBoss.Id == formedId)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {m.Label} died: {phaseBoss.Name} forms at ({where.X}, {where.Y})");
                await SpawnMonster(player, phaseBoss, m.Level, MonsterRarity.Unique, where.X, where.Y);
                if (MapBossFights.StormsWith(formedId) && Monsters.Find(MapBossFights.StormVariety) is { Supported: true } storm
                    && storm.Id == MapBossFights.StormVariety)
                    for (int i = 0; i < MapBossFights.StormCount; i++)
                        await SpawnMonster(player, storm, m.Level, MonsterRarity.Unique,
                            where.X + (i + 1) * 6, where.Y, log: true, alone: false);
            }
        }
        if (MapBossFights.Current.Unlock(PersonalStashOf(player), variety.Id, CharacterName(player)) is { } stone)
        {
            if (stone.Flag.Length > 0) await SetQuestFlags(player, [stone.Flag]);
            var stoneType = ItemsFor(player).Find(stone.ItemId);
            if (stoneType is not null
                && QuestRewardCatalog.Load().Find(111)?.Choices.FirstOrDefault(c => c.ItemRow == stoneType.Row)?.RequiredLeagueFlag is int voidstoneLqf)
                await SetLeagueQuestFlags(player, [voidstoneLqf]);
            await DropGroundItem(player, stone.ItemId, at, m.Label);
            string name = stoneType?.Name ?? stone.ItemId.Split('/')[^1];
            await Send(player, InstanceChat.ChatLine($"Atlas: {name} unlocked."),
                $"0x0017 Voidstone slot {stone.Slot} from {m.Label}");
        }
        if (encounterFinished && QuestsOf(player).AppearOnKill(area, variety.Id) is { Count: > 0 } appearing)
        {
            var bossArea = player.Area;
            var bossInstance = player.Instance;
            var bossFrames = player.Frames;
            await QuestNpcsAppear(player, variety, at);
            if (appearing.Any(r => r.ReplacesBody)) await RemoveReplacedBody(player, bossArea, bossInstance, bossFrames, m);
        }
        string? next = area == BossForms.MaelstromArea && variety.Id == BossForms.MaelstromFirst
            ? BossForms.MaelstromSecond : QuestsOf(player).SecondForm(area, variety.Id);
        if (next is not null && Monsters.Find(next) is { Supported: true } form && form.Id == next)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {m.Label} died: its second form {form.Name} appears");
            // The new form cannot be hurt while it takes shape, plays its emerge/transform clip when present
            // (e.g. BossMerveil2's merveil_transformed, 2.666 s), opens with its teleport when it has one, and the body
            // of the form before it leaves when the change is done instead of lying under it (BossForms).
            double transformSeconds = Math.Max(BossForms.TransformSeconds, Emerges.Seconds(form));
            uint before = player.Area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, m)).Key;
            uint secondFormId = 0;
            SpawnedMonster? formedRef = null;
            bool finishStarted = false;
            try
            {
                uint formed = await SpawnMonster(player, form, m.Level, MonsterRarity.Unique, at.X, at.Y,
                    owned: (spawnedId, spawned) =>
                    {
                        secondFormId = spawnedId;
                        formedRef = spawned;
                        spawned.EntranceGrace = true;
                        spawned.BusyUntil = AreaTime(player) + transformSeconds;
                        CampaignBossHelpers.SetInvulnerable(player, spawnedId, spawned, true, BossForms.CannotBeDamagedBuff);
                        BossKits.OpenWithTeleport(spawned);
                    });
                if (formed != 0 && formedRef is not null)
                {
                    finishStarted = true;
                    if (area == BossForms.PortArea && BossForms.IsPortShell(variety.Id))
                        BossForms.ClearPortShellKill(player.Area, m.ObjectId);
                    _ = BossForms.Finish(player, before, m, formed, formedRef, transformSeconds);
                    if (Emerges.Kind(form, MonsterRarity.Unique) == EmergeKind.None && Emerges.ClipIndex(form) is uint emergeClip)
                        await SendWorldRecord(player, formed, InstanceProtocol.AnimationUpdate(formed, 0, emergeClip, 1),
                            $"0x01b2 {form.Name} 0x{formed:x} transform animation (clip {emergeClip}, {transformSeconds:0.###} s)");
                }
            }
            finally
            {
                if (!finishStarted && secondFormId != 0 && formedRef is not null)
                {
                    formedRef.EntranceGrace = false;
                    CampaignBossHelpers.ClearInvulnerableOnUnload(player.Area, secondFormId, formedRef, BossForms.CannotBeDamagedBuff);
                }
            }
        }
        // A room NPC this death frees (Quests.NpcRule.FreedBy) or transitions via committed kill flags (minion/merc
        // kills commit quest flags directly via CommitQuestFlags without going through SetQuestFlags): update both
        // quest objects/chests and quest NPCs so TransitionedBy NPCs (e.g. Helena climbing out of the vines) and
        // OpensWith chests update immediately.
        bool frees;
        lock (player.QuestNpcs) frees = player.Character.KilledVarieties.Add(variety.Id) && QuestsOf(player).Frees(area, variety.Id);
        if (frees)
        {
            // The freed NPC stays freed after a relog: KilledVarieties is saved with the character.
            CharacterSaves.AddKilledVarieties(CharacterName(player), [variety.Id]);
        }
        IReadOnlyList<string> committedKillFlags = dropsCommitted ? QuestsOf(player).OnMonsterKilled(area, variety.Id) : [];
        if (committedKillFlags.Count > 0)
        {
            await UpdateShownTransitions(player, $"quest flags {string.Join(", ", committedKillFlags)}");
            await SyncCampaignTransitionsForFlags(player, committedKillFlags);
            await UpdateQuestObjectStates(player, committedKillFlags);
        }
        if (frees || committedKillFlags.Count > 0)
            await UpdateQuestNpcs(player, $"{m.Label} died");
        if (QuestsOf(player).WatchesClear(area))
        {
            bool alive;
            alive = HeldBackLocked(player).Count > 0 || player.Area.Monsters.Values.Any(MonsterLiving);
            if (!alive) await SetQuestFlags(player, QuestsOf(player).OnCleared(area, f => ClientHasQuestFlag(player, f)));
        }
    }

    // A party kill's quest state for a player who did not land the last hit (SharedKills.ShareKill): what follows from
    // the instance's monsters being dead, evaluated for this player as it is for the killer (QuestKillEffects) — a
    // multi-boss fight's flags, the room NPC the death frees, an area now cleared and the Voidstone. Nothing here spawns
    // and nothing is granted twice: the fight's bodies, its second form and the kill's drops belong to the killer's
    // commit, and every flag, freed NPC and stone slot is idempotent.
    public static async Task ShareQuestKillEffects(Player player, SpawnedMonster m,
        MonsterCatalog.Variety variety, (int X, int Y) at)
    {
        if (HardcoreProgressBlocked(player)) return;
        string area = player.Layout.Id;
        // A fight of several bosses (Quests.KilledAllRule): its flags once none of them is left alive in the instance.
        foreach (var rule in QuestsOf(player).KilledAllOf(area, variety.Id))
            if (!AnyKilledAllRemaining(player, rule)) await SetQuestFlags(player, rule.Flags);
        if (MapBossFights.Current.Unlock(PersonalStashOf(player), variety.Id, CharacterName(player)) is { } stone)
        {
            if (stone.Flag.Length > 0) await SetQuestFlags(player, [stone.Flag]);
            var stoneType = ItemsFor(player).Find(stone.ItemId);
            if (stoneType is not null
                && QuestRewardCatalog.Load().Find(111)?.Choices.FirstOrDefault(c => c.ItemRow == stoneType.Row)?.RequiredLeagueFlag is int voidstoneLqf)
                await SetLeagueQuestFlags(player, [voidstoneLqf]);
            await DropGroundItem(player, stone.ItemId, at, m.Label);
            string name = stoneType?.Name ?? stone.ItemId.Split('/')[^1];
            await Send(player, InstanceChat.ChatLine($"Atlas: {name} unlocked."),
                $"0x0017 Voidstone slot {stone.Slot} from {m.Label} (party kill)");
        }
        // A room NPC this death frees (Quests.NpcRule.FreedBy): its last Transitionable state (UpdateQuestNpcs, QuestNpcs.cs).
        bool frees;
        lock (player.QuestNpcs) frees = player.Character.KilledVarieties.Add(variety.Id) && QuestsOf(player).Frees(area, variety.Id);
        if (frees)
        {
            // The freed NPC stays freed after a relog: KilledVarieties is saved with the character.
            CharacterSaves.AddKilledVarieties(CharacterName(player), [variety.Id]);
            await UpdateQuestNpcs(player, $"{m.Label} died (party kill)");
        }
        if (QuestsOf(player).WatchesClear(area))
        {
            bool alive;
            alive = HeldBackLocked(player).Count > 0 || player.Area.Monsters.Values.Any(MonsterLiving);
            if (!alive) await SetQuestFlags(player, QuestsOf(player).OnCleared(area, f => ClientHasQuestFlag(player, f)));
        }
    }

    static bool AnyKilledAllRemaining(Player player, Quests.KilledAllRule rule) =>
        player.Area.Monsters.Values.Any(o => o.Variety is { } v && rule.Varieties.Contains(v.Id) && !o.Dead && o.Life > 0)
        || player.Area.DormantRoster.Values.Any(o => o.Variety is { } v && rule.Varieties.Contains(v.Id) && !o.Dead && o.Life > 0)
        || HeldBackLocked(player).Any(h => Monsters.Find(h.Variety.ToString()) is { } v && rule.Varieties.Contains(v.Id));

    // ---- area entry ----

    // Entering an area: quest items synced (and done ones removed), the entered flags, and the quest objects of the area's
    // rooms and tiles: chests, NPCs, the engine's own quest objects (seals, levers, altars), the mirrored blockers and the
    // objects the sight rules watch.
    public static async Task StartQuestArea(Player player)
    {
        await SyncQuestItems(player, removeItems: true);
        await RemoveDoneQuestItemsFromGround(player);
        string area = player.Layout.Id;
        if (area is "1_1_11_1" or "1_1_11_2" && !ClientHasQuestFlag(player, "a1q3-KilledSeaWitch"))
        {
            ushort merveilLine = area == "1_1_11_1" ? (ushort)68 : (ushort)69; // MerveilEnterWrath / MerveilEnterAnger
            await Send(player, InstanceNpcs.TextAudio(0, 8, merveilLine),
                $"0x01c7 Merveil area entry dialogue {merveilLine}");
        }
        if (QuestsOf(player).OnEntered(area, f => ClientHasQuestFlag(player, f)) is { Count: > 0 } entered)
            await SetQuestFlags(player, entered);
        var chests = QuestsOf(player).Chests(area);
        var near = QuestsOf(player).NearObjects(area);
        var blockers = QuestsOf(player).Blockers(area);
        var questObjects = QuestsOf(player).Objects(area);
        var notes = new List<string>();
        var placed = new QuestObjectTypes.AreaPlacements(area, player.Seed, notes);
        var doors = PlacedQuestDoors(player, placed);
        lock (player.QuestNpcs) player.QuestNpcs.AddRange([.. QuestNpcCandidates(player, placed), .. AppearedBefore(player, placed)]);
        await UpdateQuestNpcs(player, "entering the area");
        var nearSpawns = QuestsOf(player).NearSpawns(area);
        if (chests.Count + near.Count + blockers.Count + questObjects.Count + nearSpawns.Count + doors.Count == 0) return;
        player.QuestNear = [.. near.SelectMany(r => placed.Of(r.ObjectType).Select(o => (r, o.X, o.Y)))];
        player.QuestNearSpawns = [.. nearSpawns.SelectMany(r => placed.Of(r.ObjectType).Take(1).Select(o => (r, o.X, o.Y, false)))];
        player.QuestBlockers = [.. blockers.SelectMany(r => placed.Of(r.ObjectType).Select(o => (r, o.X, o.Y)))];
        player.QuestBlockers.AddRange(doors.Select(d => (d.Blocker, d.At.X, d.At.Y)));
        UpdateQuestBlockers(player);
        foreach (var n in notes.Where(n => n.StartsWith("no ", StringComparison.Ordinal))) Console.WriteLine($"[gateway] {player.Connection.Remote} quest objects: {n}");
        if (player.QuestBlockers.Count > 0)
            Console.WriteLine($"[gateway] {player.Connection.Remote} quest blockers: {player.QuestBlockers.Count} on the server's walk map until " +
                string.Join(", ", player.QuestBlockers.Select(b => b.Rule.UnblockedBy).Distinct()));
        var scattered = ScatterQuestChests(player, [.. chests.Where(r => r.Scattered && placed.Of(r.ChestType).Count == 0)]);
        foreach (var rule in chests)
        {
            var at = placed.Of(rule.ChestType);
            if (at.Count == 0 && scattered.TryGetValue(rule, out var spot)) at = [spot];
            if (at.Count == 0) Console.WriteLine($"[gateway] {player.Connection.Remote} quest chest {rule.ChestType}: no room or tile places it");
            foreach (var o in at)
                await CreateQuestChest(player, rule, o with { Model = QuestChestPlacedModel(o) });
        }
        foreach (var door in doors) await CreateQuestObject(player, door.Object, door.At);
        foreach (var rule in questObjects)
        {
            var at = placed.Of(rule.ObjectType);
            if (at.Count == 0) Console.WriteLine($"[gateway] {player.Connection.Remote} quest object {rule.ObjectType}: no room or tile places it");
            foreach (var o in at) await CreateQuestObject(player, rule, o);
            if (at.Count > 0 && QuestObjectTransitioned(player, rule))
                await SpawnQuestEncounter(player, rule, at[0], restoring: true);
        }
        await HideCollectedQuestMarkers(player);
    }

    internal static List<(Quests.ObjectRule Object, Quests.BlockerRule Blocker, GlyphQuest.Placement At)> PlacedQuestDoors(
        Player player, QuestObjectTypes.AreaPlacements placements)
    {
        var doors = new List<(Quests.ObjectRule, Quests.BlockerRule, GlyphQuest.Placement)>();
        foreach (var rule in QuestsOf(player).Doors(player.Layout.Id))
        {
            if (QuestObjectTypes.Find(rule.Type) is not { } info || !QuestObject.CanSerialize(info.Components)) continue;
            foreach (var at in placements.Of(rule.Type))
            {
                if (rule.Room is not null)
                {
                    var room = player.Layout.Level?.Records.SelectMany(r => r.Rooms).FirstOrDefault(r =>
                        r.Room.Path.Equals(rule.Room, StringComparison.OrdinalIgnoreCase) && at.X >= r.X * 23 && at.X < (r.X + r.Width) * 23
                        && at.Y >= r.Y * 23 && at.Y < (r.Y + r.Height) * 23);
                    if (room is null) continue;
                    // A closed arena door is safe only with a usable teleport across it in this placed room.
                    bool Inside(int x, int y) => x >= room.X * 23 && x < (room.X + room.Width) * 23
                        && y >= room.Y * 23 && y < (room.Y + room.Height) * 23;
                    if (!player.Layout.AreaTransitions.Any(t => t.Transition.SourceType == rule.Entrance &&
                        t.Transition.TeleportTo is { } pad && Inside(t.Transition.GridX, t.Transition.GridY) && Inside(pad.X, pad.Y)
                        && (long)(t.Transition.GridX - at.X) * (pad.X - at.X) + (long)(t.Transition.GridY - at.Y) * (pad.Y - at.Y) < 0
                        && player.Layout.WalkableFor(pad.X, pad.Y, 1) && TransitionShown(player, t.Id, t.Transition))) continue;
                }
                string flag = rule.Flag is { } questFlag ? questFlag
                    : rule.Monster is { } monster ? Quests.InstanceFlag("door-kill:" + monster)
                    : Quests.InstanceFlag($"door:{rule.Type}:{at.X},{at.Y}");
                // A door that opens in place stays, open, after its flag (created transitioned on a later entry).
                var obj = new Quests.ObjectRule(rule.Area, rule.Type, flag)
                    { OpensOnUse = rule.Monster is null && rule.Flag is null, GoneWhenTransitioned = !QuestObjectTypes.OpensInPlace(rule.Type) };
                doors.Add((obj, new(rule.Area, rule.Type, info.Size, flag), at));
            }
        }
        return doors;
    }

    static void QueueDoorRefresh(Player player, IReadOnlyCollection<string> flags)
    {
        player.KillShares.Enqueue(async _ =>
        {
            if (player.Closed || player.LeavingArea) return;
            UpdateQuestBlockers(player);
            await UpdateQuestObjectStates(player, flags);
            await UpdateShownTransitions(player, "instance door opened");
        });
    }

    // ---- the engine's quest objects (Quests.ObjectRule) ----

    // Where a quest object is transitioned: its rule's flag (the seal opened, the tree poisoned), unless an
    // UntransitionedBy flag has returned it to state 1 (Prisoner's Gate spikes reopening on a1q9-RoadOpened).
    public static bool QuestObjectTransitioned(Player player, Quests.ObjectRule rule) =>
        rule.TransitionedBy is { } flag && ClientHasQuestFlag(player, flag)
        && (rule.UntransitionedBy is null || !ClientHasQuestFlag(player, rule.UntransitionedBy));

    public static byte[] QuestObjectBlob(Player player, Quests.ObjectRule rule, GlyphQuest.Placement at, QuestObjectTypes.Info info)
    {
        bool done = QuestObjectTransitioned(player, rule);
        // A tile record's virtual model; a room line's object keeps its type's own, or takes the line's without one.
        string? roomModel = string.IsNullOrEmpty(at.Model) ? null : at.Model;
        string? model = at.VirtualModel ? at.Model : info.Model ?? (info.OwnModel ? null : roomModel);
        return new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, model, (byte)(done ? info.States : 1), Blocked: !done)
        {
            Scale = at.Scale,
            Flipped = at.Flipped,
        }.Blob();
    }

    static string? QuestObjectModel(GlyphQuest.Placement at, QuestObjectTypes.Info info) =>
        at.VirtualModel ? at.Model : info.Model ?? (info.OwnModel ? info.AnimatedModel : string.IsNullOrEmpty(at.Model) ? null : at.Model);

    // Mirrors a TriggerableBlockage quest object's .ao walk and sight hulls on the server while blocked (e.g.
    // Act 5 Ossuary_HiddenDoor's 80x24 secret wall) so server walk/blink estimates never clip through closed doors.
    internal static void ApplyQuestObjectBarrier(Player player, uint id, GlyphQuest.Placement at, QuestObjectTypes.Info info, bool blocked)
    {
        if (!blocked || !info.Components.Contains("TriggerableBlockage"))
        {
            bool removed = player.RemoveDoorBarrier(id);
            if (removed) player.UpdateBarrier();
            return;
        }
        string? model = QuestObjectModel(at, info);
        if (string.IsNullOrEmpty(model)) return;
        var barrier = ServerLevels.ModelWalkCells(model, at.X, at.Y, at.Rotation, at.Scale, at.Flipped);
        if (barrier.Count == 0) return;
        player.SetDoorBarrier(id, barrier, ServerLevels.HasModelHull(model)
            ? ServerLevels.ModelSightCells(model, at.X, at.Y, at.Rotation, at.Scale, at.Flipped) : null);
        player.UpdateBarrier();
    }

    public static async Task CreateQuestObject(Player player, Quests.ObjectRule rule, GlyphQuest.Placement at)
    {
        if (QuestObjectTypes.Find(rule.ObjectType) is not { } info || !QuestObject.CanSerialize(info.Components))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} quest object {rule.ObjectType}: not in data/object-types.json or components not written " +
                $"({string.Join(", ", QuestObjectTypes.Find(rule.ObjectType)?.Components ?? [])})");
            return;
        }
        if (rule.GoneWhenTransitioned && QuestObjectTransitioned(player, rule)) return;
        if (!QuestsOf(player).Exists(player.Layout.Id, rule.ObjectType, f => ClientHasQuestFlag(player, f))) return;
        uint id = player.TakeObjectId();
        // The summit room's fixed heights put the Resonator, lever and exit effect above the platform.
        // Let Positioned follow the terrain, as for the exit in ApplyCampaignTransitionState.
        if (rule.ObjectType is ResonatorDeviceType or ResonatorLeverType) at = at with { Z = null };
        lock (player.QuestObjects) player.QuestObjects[id] = (rule, at, info);
        bool done = QuestObjectTransitioned(player, rule);
        if (info.Blocking && !done) player.SetObjectBlocker(id, at.X, at.Y, info.Size, info.ActorOrChest,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(rule.ObjectType));
        if (!done) ApplyQuestObjectBarrier(player, id, at, info, blocked: true);
        await Private(player, () => SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(rule.ObjectType), QuestObjectBlob(player, rule, at, info)),
            $"0x02bb quest object 0x{id:x} {rule.ObjectType} at ({at.X}, {at.Y}), {(done ? "transitioned" : "untransitioned")}" +
            (rule.TransitionedBy is { } f ? $" (flag {f})" : ""), wake: true, awaitBirth: false));
    }

    // C→S 0x24 on a quest object: walk up; with the needs of its use rule the flags are set and the carried quest items
    // they finish are taken (QuestItems.Consume), in one save; then what the use brings (Quests.SpawnRule).
    public static async Task UseQuestObject(Player player, InstanceTransfer.UseSkillOnObject use,
        Quests.ObjectRule rule, GlyphQuest.Placement at, QuestObjectTypes.Info info, double requestedAt, Func<Task>? reached = null)
    {
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, info.Size, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player uses quest object 0x{use.TargetId:x} {rule.ObjectType.Split('/')[^1]} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return;
        try
        {
            if (!GameServer.Core.World.PlayerWalk.InReach(stop, (at.X, at.Y), info.Size, player.Layout.Walkable))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {rule.ObjectType}: out of reach from ({stop.X}, {stop.Y})");
                return;
            }
            // What the object does besides its rules' flags (the Sarn plaque's trials window), once the player is there.
            if (reached is not null) await reached();
            string area = player.Layout.Id;
            bool Has(string f) => ClientHasQuestFlag(player, f);
            var flags = QuestsOf(player).OnUsed(area, rule.ObjectType, Has).Where(f => !Has(f)).ToList();
            if (rule.OpensOnUse && rule.TransitionedBy is { } door && !Has(door)) flags.Add(door);
            if (flags.Count == 0)
            {
                var missing = QuestsOf(player).UseMissing(area, rule.ObjectType, Has);
                Console.WriteLine($"[gateway] {player.Connection.Remote} {rule.ObjectType}: nothing to do" + (missing.Count > 0 ? $" (needs {string.Join(", ", missing)})" : " (done)"));
                return;
            }
            // The instance's own states (the Library's hidden door) are kept on the instance; the rest are the character's.
            var instance = flags.Where(Quests.IsInstanceFlag).Where(player.Instance.SetState).ToList();
            if (instance.Count > 0)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {rule.ObjectType.Split('/')[^1]} used: instance state {string.Join(", ", instance)} set");
                UpdateQuestBlockers(player);
                await UpdateShownTransitions(player, $"instance state {string.Join(", ", instance)}");
                await UpdateQuestObjectStates(player, instance);
                foreach (var peer in player.Instance.PlayersExcept(player.Id))
                    if (peer is { } other) QueueDoorRefresh(other, instance);
            }
            if (flags.Where(f => !Quests.IsInstanceFlag(f)).ToList() is { Count: > 0 } own)
                await ConsumeQuestItemsAndSet(player, own, rule.ObjectType.Split('/')[^1]);
            await SpawnQuestEncounter(player, rule, at);
        }
        finally { await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null); }
    }

    // Claim each encounter member once per instance. Joining a live fight or returning after its
    // first phase must not create another first body, even when two players enter together.
    static async Task SpawnQuestEncounter(Player player, Quests.ObjectRule rule, GlyphQuest.Placement at, bool restoring = false)
    {
        string area = player.Layout.Id;
        var quests = QuestsOf(player);
        foreach (string id in quests.SpawnsOnUse(area, rule.ObjectType))
        {
            bool Has(string flag) => ClientHasQuestFlag(player, flag);
            if (restoring && (quests.SpawnEncounterFinished(area, id, Has)
                    || id == KitavaActFive.First && Has(KitavaActFive.Complete))) continue;
            if (Monsters.Find(id) is not { Supported: true } variety || variety.Id != id) continue;
            string claim = Quests.InstanceFlag($"quest-spawn:{rule.ObjectType}:{id}");
            var instance = player.Instance;
            if (!instance.SetState(claim)) continue;
            bool spawned = false;
            try
            {
                // A hot-reloaded instance can already contain a fight created before the claim existed.
                spawned = instance.World.Area.Monsters.Values.Any(m => m.Variety?.Id == id
                    || id == KitavaActFive.First && KitavaActFive.IsActor(m.Variety));
                if (spawned) continue;
                var owner = player.Frames.View ?? (instance.World.Runner is { Closed: false, LeavingArea: false } runner ? runner : player);
                var point = owner.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? owner.Layout.Near((at.X, at.Y)) : (at.X, at.Y);
                byte level = (byte)Math.Clamp(Packs.For(area)?.AreaLevel ?? 1, 1, 100);
                spawned = await SpawnMonster(owner, variety, level,
                    MonsterRarity.Unique, point.Item1, point.Item2) != 0;
            }
            finally { if (!spawned) instance.ClearState(claim); }
        }
    }

    // Sets the flags and takes the carried quest items whose remove_flag is among them (and clears their grant flags), in
    // one save (QuestItems.Consume): the emblem into its seal, the spike and the gem into the tree, the Apex on the altar.
    public static async Task ConsumeQuestItemsAndSet(Player player, IReadOnlyList<string> flags, string what)
    {
        var items = ItemsOf(player);
        await player.Character.QuestGate.WaitAsync();
        try
        {
            QuestItems.Consumed? consumed;
            if (HardcoreProgressBlocked(player)) return;
            consumed = QuestItems.Consume(CharacterName(player), items, i => QuestFlagsOf(player, i), flags);
            if (consumed is null) return;
            foreach (var row in consumed.Removed.GroupBy(r => r.Row))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key), [.. row.Select(r => r.Item.Id)], []),
                    $"0x00bf inventory {PlayerInventories.InventoryId(row.Key)}: quest items {string.Join(", ", row.Select(r => r.Item.Id))} used on {what}");
            await SetQuestFlagsHeld(player, flags);
            if (consumed.Cleared.Count > 0) await SetQuestFlagsHeld(player, consumed.Cleared, on: false);
        }
        finally { player.Character.QuestGate.Release(); }
    }

    // The quest objects and chests whose state follows a flag the client now has differently: their Transitionable steps
    // (0x2bc); an object with a TriggerableBlockage (no update reader) is created again, unblocked. (The quest NPCs follow
    // their flags in UpdateQuestNpcs, QuestNpcs.cs.)
    public static async Task UpdateQuestObjectStates(Player player, IReadOnlyCollection<string> effective)
    {
        string area = player.Layout.Id;
        var quests = QuestsOf(player);
        bool Has(string f) => ClientHasQuestFlag(player, f);
        List<(uint Id, Quests.ObjectRule Rule, GlyphQuest.Placement At, QuestObjectTypes.Info Info)> snapshot;
        lock (player.QuestObjects)
        {
            // A chest-only area still needs its OpensWith updates below.
            snapshot = new(player.QuestObjects.Count);
            foreach (var o in player.QuestObjects)
                snapshot.Add((o.Key, o.Value.Rule, o.Value.At, o.Value.Info));
        }
        List<(uint Id, Quests.ObjectRule Rule, GlyphQuest.Placement At, QuestObjectTypes.Info Info)>? objects = null;
        List<(uint Id, Quests.ObjectRule Rule, GlyphQuest.Placement At, QuestObjectTypes.Info Info)>? vanished = null;
        foreach (var entry in snapshot)
        {
            if (!quests.Exists(area, entry.Rule.ObjectType, Has))
                (vanished ??= []).Add(entry);
            else if (entry.Rule.TransitionedBy is { } f && effective.Contains(f)
                || entry.Rule.UntransitionedBy is { } u && effective.Contains(u))
                (objects ??= []).Add(entry);
        }
        if (vanished is not null)
        foreach (var (id, rule, at, info) in vanished)
        {
            bool removed;
            lock (player.QuestObjects) removed = player.QuestObjects.Remove(id);
            if (!removed) continue;
            await Private(player, async () =>
            {
                if (info.Blocking) player.RemoveBlocker(id);
                ApplyQuestObjectBarrier(player, id, at, info, blocked: false);
                await HideQuestObjectMinimapIcon(player, id, rule.ObjectType);
                await Game.SendWorldRemoval(player, id,
                    $"0x02bd quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} removed (ExistsRule false)");
            });
        }
        if (objects is not null)
        foreach (var (id, rule, at, info) in objects)
            // The objects are the player's own view: what is written about them is theirs alone (Private).
            await Private(player, async () =>
            {
                bool done = QuestObjectTransitioned(player, rule);
                if (info.Blocking)
                {
                    if (done) player.RemoveBlocker(id);
                    else player.SetObjectBlocker(id, at.X, at.Y, info.Size, info.ActorOrChest,
                        collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(rule.ObjectType));
                }
                if (done && QuestObjectTypes.OpensInPlace(rule.ObjectType) && QuestObject.TransitionableIndex(info.Components) is int opening and >= 0)
                {
                    ApplyQuestObjectBarrier(player, id, at, info, blocked: false);
                    byte target = rule.TransitionedTo ?? (byte)info.States;
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)opening, target),
                        $"0x02bc quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} opens: Transitionable → {target}");
                    if (rule.ThenFinalState && target < info.States)
                        await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)opening, (byte)info.States),
                            $"0x02bc quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} completes: Transitionable → {info.States}");
                    // 0x01c6 is not an EntityMessage: as a world record of the object it stays ordered behind the frame's
                    // queued 0x02bc instead of overtaking it on the socket.
                    await SendWorldRecord(player, id, InstanceEntities.BlockageUpdate(id, false), $"0x01c6 quest object 0x{id:x} unblocked");
                }
                else if (done && rule.GoneWhenTransitioned)
                {
                    ApplyQuestObjectBarrier(player, id, at, info, blocked: false);
                    lock (player.QuestObjects) player.QuestObjects.Remove(id);
                    await HideQuestObjectMinimapIcon(player, id, rule.ObjectType);
                    await Game.SendWorldRemoval(player, id,
                        $"0x02bd quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} removed (transitioned)");
                }
                else if (info.Components.Contains("TriggerableBlockage"))
                {
                    ApplyQuestObjectBarrier(player, id, at, info, blocked: false);
                    uint next = player.TakeObjectId();
                    lock (player.QuestObjects) { player.QuestObjects.Remove(id); player.QuestObjects[next] = (rule, at, info); }
                    if (!done) ApplyQuestObjectBarrier(player, next, at, info, blocked: true);
                    await HideQuestObjectMinimapIcon(player, id, rule.ObjectType);
                    await Game.SendWorldRemoval(player, id, null);
                    await SendWorldCreate(player, next, () => InstanceEntities.CreateObject(next, InstanceEntities.ObjectTypeHash(rule.ObjectType), QuestObjectBlob(player, rule, at, info)),
                        $"0x02bb quest object 0x{next:x} {rule.ObjectType.Split('/')[^1]} again (was 0x{id:x}), {(done ? "transitioned, unblocked" : "blocked")}",
                        wake: true, awaitBirth: false);
                }
                else if (QuestObject.TransitionableIndex(info.Components) is int index and >= 0)
                {
                    byte target = done ? (rule.TransitionedTo ?? (byte)info.States) : (byte)1;
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)index, target),
                        $"0x02bc quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} Transitionable → {target}");
                    if (done && rule.ThenFinalState && target < info.States)
                        await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)index, (byte)info.States),
                            $"0x02bc quest object 0x{id:x} {rule.ObjectType.Split('/')[^1]} Transitionable → {info.States}");
                }
            });
        await UpdateQuestChestStates(player, effective);
    }

    // Existing clients keep their chest entities across a rules reload. Replay
    // only unlocked, unopened chests on the area frame, never the item reward.
    internal static Func<Player, double, Task>? BindQuestChestRefresh(Player player)
    {
        if (!player.Connection.PlayerSent) return null;
        lock (player.QuestChests)
            if (!player.QuestChests.Values.Any(c => c.Rule.OpensWith is not null)) return null;
        bool sent = false;
        return (p, _) =>
        {
            if (sent || p.Closed || p.LeavingArea) return Task.CompletedTask;
            sent = true;
            return UpdateQuestChestStates(p, null);
        };
    }

    static async Task UpdateQuestChestStates(Player player, IReadOnlyCollection<string>? effective)
    {
        List<(uint Id, Quests.ChestRule Rule, GlyphQuest.Placement At)> chests;
        lock (player.QuestChests)
            chests = [.. player.QuestChests
                .Where(c => c.Value.Rule.OpensWith is { } f && (effective is null || effective.Contains(f)))
                .Select(c => (c.Key, c.Value.Rule, c.Value.At))];
        foreach (var (id, rule, at) in chests)
            if ((effective is not null || QuestChestReady(player, rule))
                && QuestObjectTypes.Find(rule.ChestType) is { } info
                && QuestObject.TransitionableIndex(info.Components) is int index and >= 0
                && !player.Instance.ChestOpened(at.X, at.Y, QuestChestOwner(player)) && !PersonalChestComplete(player, rule))
                await Private(player, () => SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)index, QuestChestState(player, rule, info, false)),
                    $"0x02bc quest chest 0x{id:x} {rule.ChestType.Split('/')[^1]} Transitionable → {QuestChestState(player, rule, info, false)}"));
    }

    // The mirrored blockers (Quests.BlockerRule) as the client has their flags: on the server's walk map until then.
    // In the area's frame.
    public static void UpdateQuestBlockers(Player player)
    {
        for (int i = 0; i < player.QuestBlockers.Count; i++)
        {
            var (rule, x, y) = player.QuestBlockers[i];
            if (ClientHasQuestFlag(player, rule.UnblockedBy)) player.RemoveBlocker(QuestBlockerFirstId + (uint)i);
            else player.SetBlocker(QuestBlockerFirstId + (uint)i, x, y, rule.Size);
        }
    }

    // ---- quest chests (Quests.ChestRule) ----

    // Chests.dat AOFiles: a chest's model by its Id.
    public static Dictionary<string, string> ChestModels = default!;

    static Dictionary<string, string> LoadChestModels()
    {
        var models = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!ClientTables.Has("Chests")) return models;
        var doc = ClientTables.Table("Chests");
        foreach (var r in doc)
            if (r.Text("Id") is { Length: > 0 } id && r.Texts("AOFiles").FirstOrDefault() is { Length: > 0 } model)
                models.TryAdd(id, model);
        return models;
    }

    public static string? QuestChestModel(string type) => ChestModels.GetValueOrDefault(type);

    // A chest placed from a tile record whose Chests.dat model is only a placeholder barrel (ChurchAltar, the Golden Hand
    // altar in The Crypt: AOFiles Barrel1.ao) shows the tile's own mesh through the record's virtual model, as the Rhoa
    // Nests do; sending the barrel put a breakable barrel on the altar.
    static string QuestChestPlacedModel(GlyphQuest.Placement o) =>
        QuestChestModel(o.Type) is { } own
        && !(o.VirtualModel && o.Model.Length > 0 && own.StartsWith("Metadata/Chests/Barrels/", StringComparison.OrdinalIgnoreCase))
            ? own : o.Model;

    // A quest chest's Positioned size (Chest.ot object_size 2, blocking).
    public const int QuestChestSize = 1;

    // Every quest chest is this character's own copy, whether or not it has encounter guards: the instance keeps
    // the opened state per character, so another player opening the chest in a shared instance does not consume it.
    static string QuestChestOwner(Player player) => CharacterName(player);

    static bool ChestDoneByLeagueFlag(Player player, Quests.ChestRule rule)
    {
        if (rule.UntilLeagueFlag is not int lqf) return false;
        lock (player.Character.LeagueQuestFlags)
            return player.Character.LeagueQuestFlags.Contains(lqf);
    }

    static bool PersonalChestComplete(Player player, Quests.ChestRule rule) =>
        ChestDoneByLeagueFlag(player, rule)
        || QuestMarkerCollected(player, rule.Item, QuestItems.Carried(ItemsOf(player)).Select(i => i.Item.Item.TypeHash).ToHashSet());

    public static bool QuestChestReady(Player player, Quests.ChestRule rule)
    {
        if (rule.OpensWith is not { } flag || !ClientHasQuestFlag(player, flag)) return false;
        if (rule.Guards is null) return true;
        return !player.Area.Monsters.Values.Any(m => MonsterLiving(m) && m.Variety is { } v && rule.Guards.Contains(v.Id))
            && !HeldBackLocked(player).Any(h => Monsters.Find(h.Variety.ToString()) is { } v && rule.Guards.Contains(v.Id));
    }

    // Only pending encounter chests need a transition when another player finishes the fight.
    static readonly Store<Player,
        System.Collections.Concurrent.ConcurrentDictionary<uint, Quests.ChestRule>> PendingEncounterChests = new();

    // Ordinary chests start untransitioned: FireflyChestBase disables targeting in create_transitioned.
    // Only a gated chest uses state 2 to signal that its prerequisite has unlocked it.
    public static byte QuestChestState(Player player, Quests.ChestRule rule, QuestObjectTypes.Info info, bool opened) =>
        (byte)(opened ? info.States : QuestChestReady(player, rule) ? Math.Min(2, info.States) : 1);

    // A quest chest's 0x2bb blob: its type's components (QuestObjectTypes; a Chests.dat row without an .ot as its
    // InheritsFrom), else the Rhoa Nest's.
    public static byte[] QuestChestBlob(Player player, Quests.ChestRule rule, GlyphQuest.Placement at, bool opened, bool hideMinimapIcon = false) =>
        QuestObjectTypes.Find(rule.ChestType) is { } info && QuestObject.CanSerialize(info.Components)
            ? new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, at.Model, QuestChestState(player, rule, info, opened), opened)
                { HideMinimapIcon = hideMinimapIcon }.Blob()
            : GlyphQuest.NestBlob(at, opened, hideMinimapIcon);

    static readonly Store<Player, HashSet<uint>> HiddenQuestMarkers = new();

    public static bool QuestMarkerCollected(Player player, string itemId, IReadOnlySet<uint> carried) =>
        ItemsFor(player).Find(itemId) is { } type && (carried.Contains(type.Hash)
            || type.Quest is { } quest && QuestItems.Removed(quest, f => ClientHasQuestFlag(player, f)));

    // Hide the minimap icon on the old entity (0x02bc MinimapIcon 0x06) before 0x02bd removal so sticky (__col3 == 0)
    // QuestObject markers are erased cleanly instead of detached and pinned on the minimap/tab map.
    static Task HideQuestObjectMinimapIcon(Player player, uint id, string type)
    {
        int miIdx = QuestObjectTypes.Find(type)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
        return miIdx >= 0
            ? SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx), null)
            : Task.CompletedTask;
    }

    public static async Task HideCollectedQuestMarkers(Player player)
    {
        List<(uint Id, Quests.ChestRule Rule, GlyphQuest.Placement At)> chests;
        lock (player.QuestChests) chests = [.. player.QuestChests.Select(c => (c.Key, c.Value.Rule, c.Value.At))];
        List<(uint Id, GlyphQuest.Nest Nest)> nests;
        lock (player.GlyphNests) nests = [.. player.GlyphNests.Select(c => (c.Key, c.Value))];
        if (chests.Count + nests.Count == 0) return;
        var hidden = HiddenQuestMarkers.GetOrCreateValue(player);
        hidden.IntersectWith(chests.Select(c => c.Id).Concat(nests.Select(c => c.Id)));
        if (chests.All(c => hidden.Contains(c.Id)) && nests.All(c => hidden.Contains(c.Id))) return;
        HashSet<uint> carried;
        carried = [.. QuestItems.Carried(ItemsOf(player)).Select(c => c.Item.Item.TypeHash)];
        foreach (var (id, rule, at) in chests)
        {
            if (hidden.Contains(id) || (!QuestMarkerCollected(player, rule.Item, carried) && !ChestDoneByLeagueFlag(player, rule))) continue;
            uint next = player.TakeObjectId();
            lock (player.QuestChests) { player.QuestChests.Remove(id); player.QuestChests[next] = (rule, at); }
            player.RemoveBlocker(id);
            StationaryCollision.Chest(rule.ChestType, QuestChestSize).Place(player, next, at.X, at.Y,
                QuestObjectTypes.Find(rule.ChestType)?.ActorOrChest ?? true);
            await Private(player, async () =>
            {
                await HideQuestObjectMinimapIcon(player, id, rule.ChestType);
                await SendWorldRemoval(player, id, null);
                await SendWorldCreate(player, next, () => InstanceEntities.CreateObject(next, InstanceEntities.ObjectTypeHash(rule.ChestType),
                    QuestChestBlob(player, rule, at, opened: true, hideMinimapIcon: true)),
                        $"0x02bb quest chest 0x{next:x}: hide collected item marker ({rule.Item})", wake: true, awaitBirth: false);
            });
            hidden.Add(next);
        }
        foreach (var (id, nest) in nests)
        {
            if (hidden.Contains(id) || !QuestMarkerCollected(player, GlyphQuest.Glyphs[nest.Glyph], carried)) continue;
            uint next = player.TakeObjectId();
            lock (player.GlyphNests) { player.GlyphNests.Remove(id); player.GlyphNests[next] = nest; }
            player.RemoveBlocker(id);
            StationaryCollision.Chest(nest.Type, GlyphQuest.NestSize).Place(player, next, nest.At.X, nest.At.Y,
                QuestObjectTypes.Find(nest.Type)?.ActorOrChest ?? true);
            await Private(player, async () =>
            {
                await HideQuestObjectMinimapIcon(player, id, nest.Type);
                await SendWorldRemoval(player, id, null);
                await SendWorldCreate(player, next, () => InstanceEntities.CreateObject(next, InstanceEntities.ObjectTypeHash(nest.Type),
                    GlyphQuest.NestBlob(nest.At, player.Instance.ChestOpened(nest.At.X, nest.At.Y, CharacterName(player)), hideMinimapIcon: true)),
                        $"0x02bb Rhoa Nest 0x{next:x}: hide collected glyph marker", wake: true, awaitBirth: false);
            });
            hidden.Add(next);
        }
    }

    public static async Task CreateQuestChest(Player player, Quests.ChestRule rule, GlyphQuest.Placement at)
    {
        bool collected = PersonalChestComplete(player, rule);
        bool opened = collected || player.Instance.ChestOpened(at.X, at.Y, QuestChestOwner(player));
        uint id = player.TakeObjectId();
        lock (player.QuestChests) player.QuestChests[id] = (rule, at);
        StationaryCollision.Chest(rule.ChestType, QuestChestSize).Place(player, id, at.X, at.Y,
            QuestObjectTypes.Find(rule.ChestType)?.ActorOrChest ?? true);
        bool pending = !opened && rule.Guards is not null && !QuestChestReady(player, rule);
        await Private(player, () => SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(rule.ChestType), QuestChestBlob(player, rule, at, opened, hideMinimapIcon: collected)),
            $"0x02bb quest chest 0x{id:x} {rule.ChestType} at ({at.X}, {at.Y}), opened={opened}" + (rule.OpensWith is { } f ? $", opens with {f}" : ""), wake: true, awaitBirth: false));
        if (collected) HiddenQuestMarkers.GetOrCreateValue(player).Add(id);
        if (pending) PendingEncounterChests.GetOrCreateValue(player)[id] = rule;
    }

    // C→S 0x24 on a quest chest: walk up, open it (once per character in the instance; the opened chest replaces it
    // under a new id, as Chest has no update reader), its used flags, and its item while the character needs it.
    public static async Task OpenQuestChest(Player player, InstanceTransfer.UseSkillOnObject use,
        Quests.ChestRule rule, GlyphQuest.Placement at, double requestedAt)
    {
        if (player.Instance.ChestOpened(at.X, at.Y, QuestChestOwner(player)) || PersonalChestComplete(player, rule)) return;
        if (rule.OpensWith is { } needs && !QuestChestReady(player, rule))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {rule.ChestType}: cannot be opened before {needs}");
            return;
        }
        int chestSize = StationaryCollision.Chest(rule.ChestType, QuestChestSize).Size;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, chestSize, out var objectWalk)) return;
        var (action, now, here, stop, arrive) = objectWalk;
        if (!use.Started)   // a lockstep client got its start from the frame pass
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                $"0x01ab player opens quest chest 0x{use.TargetId:x} from ({here.X}, {here.Y}): reached at ({stop.X}, {stop.Y}) in {arrive - now:0.00} s",
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife <= 0)
            return;
        var current = player.Walk.Position(AreaTime(player));
        if (!GameServer.Core.World.PlayerWalk.InReach(current, (at.X, at.Y), chestSize, player.Layout.Walkable)
            || !player.Instance.OpenChest(at.X, at.Y, QuestChestOwner(player)))
        {
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} {rule.ChestType}: out of reach from ({current.X}, {current.Y})");
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
            return;
        }
        RecordOpenedChest(player);
        await Private(player, async () =>
        {
            if (QuestObjectTypes.Find(rule.ChestType) is { } info && QuestObject.TransitionableIndex(info.Components) is int tSlot and >= 0)
                await SendWorldRecord(player, use.TargetId, InstanceEntities.TransitionableUpdate(use.TargetId, (byte)tSlot, (byte)info.States), null);
            await HideQuestObjectMinimapIcon(player, use.TargetId, rule.ChestType);
            await ChestAnimations.Open(player, use.TargetId);
        });
        if (QuestsOf(player).OnUsed(player.Layout.Id, rule.ChestType, f => ClientHasQuestFlag(player, f)) is { Count: > 0 } used) await SetQuestFlags(player, used);
        if (rule.ChestType == "Metadata/Chests/QuestChests/Ossuary/PurityBox")
            await SpawnOssuaryTombAmbush(player, (at.X, at.Y));
        if (!ChestDoneByLeagueFlag(player, rule))
        {
            var outputs = CommitQuestItem(player, rule.Item, (at.X, at.Y), rule.ChestType.Split('/')[^1]);
            if (outputs.Count > 0)
                await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds, async viewer =>
                {
                    foreach (var output in outputs) await SendWorldReceipt(viewer, output);
                }, personal: true);
        }
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null);
    }

    // Opening the Tomb of the First Templar (PurityBox) in The Ossuary triggers a skeleton ambush around the tomb.
    static async Task SpawnOssuaryTombAmbush(Player player, (int X, int Y) at)
    {
        const string claim = "instance:ossuary-puritybox-ambush";
        if (!player.Instance.SetState(claim)) return;
        byte level = (byte)Math.Clamp(Packs.For(player.Layout.Id)?.AreaLevel ?? 43, 1, 100);
        (string VarietyId, int Dx, int Dy, MonsterRarity Rarity)[] ambush =
        [
            ("Metadata/Monsters/Skeletons/SkeletonMelee2Black", -4, -3, MonsterRarity.Normal),
            ("Metadata/Monsters/Skeletons/SkeletonMelee2Black2", 4, -3, MonsterRarity.Normal),
            ("Metadata/Monsters/Skeletons/SkeletonMelee2Black", -4, 3, MonsterRarity.Normal),
            ("Metadata/Monsters/Skeletons/SkeletonMelee2Black2", 4, 3, MonsterRarity.Normal),
            ("Metadata/Monsters/Skeletons/SkeletonCasterBlack", 0, -5, MonsterRarity.Normal),
            ("Metadata/Monsters/Skeletons/SkeletonCasterBlack", 0, 5, MonsterRarity.Normal),
            ("Metadata/Monsters/SkeletonCannon/SkeletonCannon1", 0, -7, MonsterRarity.Rare),
        ];
        foreach (var (varietyId, dx, dy, rarity) in ambush)
        {
            if (Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId) continue;
            var target = (at.X + dx, at.Y + dy);
            var (sx, sy) = player.Layout.Walkable is { } walks && !walks(target.Item1, target.Item2) ? player.Layout.Near(target) : target;
            await SpawnMonster(player, variety, level, rarity, sx, sy,
                owned: (_, spawned) => spawned.Aggro = true);
        }
    }

    // ---- dialogue ----

    // A dialogue row chosen (after its availability and hand-in checks): its scripts' flags, and an NPC whose script
    // transitions a monster variety turns into it (Quests.TurnsIntoRule: Fairgraves).
    public static async Task OnQuestTalk(Player player, uint npcId, SpawnedNpc npc, NpcCatalog.Talk talk)
    {
        if (talk.ScriptSets is { Count: > 0 } sets) await SetQuestFlags(player, sets);
        if (talk.ScriptClears is { Count: > 0 } clears) await SetQuestFlags(player, clears, on: false);
        if (talk.Row == 534) DeferTalkWorldScript(player, npcId, talk);
        else await RunTalkWorldScript(player, npcId, npc, talk);
        foreach (var rule in QuestsOf(player).TurnsInto(player.Layout.Id).Where(r => r.NpcType == npc.Npc.Id && talk.TransitionsVarieties.Contains(r.Variety)))
        {
            bool already;
            already = player.Area.Monsters.Values.Any(m => m.Variety?.Id == rule.Variety && !m.Dead && m.Life > 0);
            if (already || Monsters.Find(rule.Variety) is not { Supported: true } variety || variety.Id != rule.Variety) continue;
            // The NPC's Transitionable steps to 2: its on_transition disables targeting, fades it out and hides its marker.
            int component = npc.Npc.Components!.ToList().IndexOf("Transitionable");
            if (component >= 0)
                await Private(player, () => SendWorldRecord(player, npcId, InstanceEntities.TransitionableUpdate(npcId, (byte)component, 2), $"0x02bc npc 0x{npcId:x} {npc.Npc.Name} transitions"));
            lock (player.Npcs) player.Npcs.Remove(npcId);
            byte level = (byte)Math.Clamp(Packs.For(player.Layout.Id)?.AreaLevel ?? 1, 1, 100);
            Console.WriteLine($"[gateway] {player.Connection.Remote} {npc.Npc.Name} turns into {variety.Name} ({talk.Option})");
            uint bossId = await SpawnMonster(player, variety, level, MonsterRarity.Unique, npc.X, npc.Y);
            if (rule.Variety == "Metadata/Monsters/Skeletons/SkeletonBossFairgraves")
                await Send(player, InstanceNpcs.TextAudio(bossId, 4, 153),
                    "0x01c7 Fairgraves combat dialogue (FairgravesAttacks)");
        }
    }

    // ---- the nearby presentations ----

    // Where the player stands (a nearby presentation): the sight rules for room objects and exits (Quests.NearRule, NearExitRule).
    public static async Task CheckQuestSights(Player player, (int X, int Y) at)
    {
        if (PendingEncounterChests.TryGetValue(player, out var pending) && !pending.IsEmpty)
            foreach (var (id, chest) in pending)
            {
                lock (player.QuestChests)
                    if (!player.QuestChests.ContainsKey(id)) { pending.TryRemove(id, out _); continue; }
                if (QuestChestReady(player, chest) && pending.TryRemove(id, out _) &&
                    QuestObjectTypes.Find(chest.ChestType) is { } info && QuestObject.TransitionableIndex(info.Components) is int slot and >= 0)
                    await Private(player, () => SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)slot, 2),
                        $"quest chest 0x{id:x} {chest.ChestType} unlocked"));
            }
        foreach (var (rule, x, y) in player.QuestNear)
        {
            if (Dist(at, (x, y)) > Quests.SightRange || rule.Flags.All(player.Character.HasQuestFlag)) continue;
            bool pietySpikeIntro = rule.ObjectType == "Metadata/NPC/Act1/PietyBlockage" && !player.Character.HasQuestFlag("a1q9-RoadBlocked");
            if (rule.Needs is null)
            {
                await SetQuestFlags(player, rule.Flags);
                if (pietySpikeIntro)
                {
                    // PietyBlockage.ot has no client PlayTextAudio; send her class-specific Prisoner's Gate line via 0x1c7.
                    ushort line = player.Character.ClassRow switch
                    {
                        4 => 388, // Duelist
                        5 => 389, // Shadow
                        6 => 390, // Templar
                        1 => 391, // Witch
                        0 => 392, // Marauder
                        3 => 393, // Ranger
                        2 => 394, // Scion
                        _ => 387, // PietyIntroSpikePassageNormal
                    };
                    await Send(player, InstanceNpcs.TextAudio(0, 31, line),
                        $"0x01c7 Piety Prisoner's Gate dialogue {line}");
                }
                continue;
            }
            // A conditional sight (Quests.NearWith): only with its needs, and the quest items its flags finish go.
            if (!rule.Needs.All(f => ClientHasQuestFlag(player, f))) continue;
            await ConsumeQuestItemsAndSet(player, [.. rule.Flags.Where(f => !player.Character.HasQuestFlag(f))],
                rule.ObjectType.Split('/')[^1]);
        }
        foreach (var rule in QuestsOf(player).NearExits(player.Layout.Id))
            if (!rule.Flags.All(player.Character.HasQuestFlag) && player.Layout.AreaTransitions.Any(t => AreaTransitionCatalog.IdOf(t.Transition.DestinationHash16) == rule.To
                && Dist(at, (t.Transition.GridX, t.Transition.GridY)) <= Quests.SightRange))
                await SetQuestFlags(player, rule.Flags);
    }

    // The proximity spawns (Quests.NearSpawnRule): the monster appears at its object once per instance as the player comes
    // near (NearSpawnRange: a little beyond sight, as the event starts around the scene: Plaguewing's spawner is 61 cells
    // from Bannon), unless its Until flag is set.
    public const double NearSpawnRange = Quests.SightRange * 1.5;

    public static async Task CheckQuestNearSpawns(Player player, (int X, int Y) at)
    {
        for (int i = 0; i < player.QuestNearSpawns.Count; i++)
        {
            var (rule, x, y, spawned) = player.QuestNearSpawns[i];
            if (spawned || Dist(at, (x, y)) > NearSpawnRange || rule.Until is { } until && ClientHasQuestFlag(player, until)) continue;
            player.QuestNearSpawns[i] = (rule, x, y, true);
            if (Monsters.Find(rule.Variety) is not { Supported: true } variety || variety.Id != rule.Variety)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {rule.ObjectType}: {rule.Variety} cannot be created");
                continue;
            }
            byte level = (byte)Math.Clamp(Packs.For(player.Layout.Id)?.AreaLevel ?? 1, 1, 100);
            var (sx, sy) = player.Layout.Walkable is { } walks && !walks(x, y) ? player.Layout.Near((x, y)) : (x, y);
            Console.WriteLine($"[gateway] {player.Connection.Remote} near {rule.ObjectType.Split('/')[^1]}: {variety.Name} appears at ({sx}, {sy})");
            await SpawnMonster(player, variety, level, MonsterRarity.Unique, sx, sy);
        }
    }

    // Places for the area's scattered quest chests (Quests.ChestRule.Scattered: no room or tile has them): walkable cells of
    // a coarse grid, away from the arrival, each as far from the others as can be (farthest-point picking from a first cell
    // the seed chooses), so the same seed gives the same cells.
    public static Dictionary<Quests.ChestRule, GlyphQuest.Placement> ScatterQuestChests(Player player, IReadOnlyList<Quests.ChestRule> rules)
    {
        var result = new Dictionary<Quests.ChestRule, GlyphQuest.Placement>();
        var layout = player.Layout;
        if (rules.Count == 0 || layout.Walkable is not { } walkable || layout.GridW <= 0 || layout.GridH <= 0) return result;
        // Quest chests never go inside a feature sub-area (an Incursion past room, the Sacred Grove): those rooms hold
        // their own mechanic, not the parent area's quest items.
        var cells = ScatterCells((x, y) => !layout.InFeatureArea(x, y) && walkable(x, y), layout.GridW, layout.GridH,
            (layout.SpawnX, layout.SpawnY), rules.Count, HashCode.Combine(layout.Hash, player.Seed, 0x7f1a));
        for (int i = 0; i < cells.Count; i++)
            result[rules[i]] = new GlyphQuest.Placement(rules[i].ChestType, QuestChestModel(rules[i].ChestType) ?? "", cells[i].X, cells[i].Y, 0, null, 0);
        return result;
    }

    public static List<(int X, int Y)> ScatterCells(Func<int, int, bool> walkable, int width, int height, (int X, int Y) arrival, int count, int seed)
    {
        const int Step = 12, Margin = 40;
        var cells = new List<(int X, int Y)>();
        for (int y = Step; y < height - Step; y += Step)
            for (int x = Step; x < width - Step; x += Step)
                if (walkable(x, y) && walkable(x + 2, y) && walkable(x - 2, y) && walkable(x, y + 2) && walkable(x, y - 2)
                    && Dist((x, y), arrival) >= Margin)
                    cells.Add((x, y));
        if (cells.Count == 0 || count <= 0) return [];
        var rng = new Random(seed);
        var chosen = new List<(int X, int Y)> { cells[rng.Next(cells.Count)] };
        while (chosen.Count < count) chosen.Add(cells.MaxBy(c => chosen.Min(p => Dist(c, p))));
        return chosen;
    }

    // ---- thresholds (Quests.ThresholdRule) ----

    // A nearby presentation in an area with a quest threshold: a monster any hit took to its threshold (a projectile, Rampage, a
    // monster mod's damage: every path that takes life marks it, TakeDamageLocked) leaves the fight here, wherever the hit
    // came from; melee and spell hits also call QuestThreshold at once.
    public static async Task CheckQuestThresholds(Player player)
    {
        if (!QuestsOf(player).HasThresholds(player.Layout.Id)) return;
        List<(uint Id, SpawnedMonster Monster)> reached;
        reached = [.. player.Area.Monsters.Where(m => m.Value.ThresholdReached && !m.Value.Dead).Select(m => (m.Key, m.Value))];
        foreach (var (id, m) in reached) await QuestThreshold(player, id, m);
    }

    // A monster that never dies reached its quest threshold (Kitava destroys the Sign of Purity): its flags, once, and it
    // leaves the fight (removed from the instance, no death, no drops, no experience).
    public static async Task QuestThreshold(Player player, uint id, SpawnedMonster m)
    {
        Quests.ThresholdRule? rule;
        if (!m.ThresholdReached || m.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m)) return;
        rule = m.Threshold;
        var instance = player.Instance;
        string[] instanceFlags = rule is null ? [] : [.. rule.Flags.Where(Quests.IsInstanceFlag).Where(instance.SetState)];
        m.Dead = true;
        m.Aggro = false;
        player.Area.Monsters.Remove(id);
        if (rule is null) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} {m.Label} 0x{id:x} reached {rule.LifePct}% life: {string.Join(", ", rule.Flags)}; it leaves the fight");
        var at = m.Walk.Position(ProjectileWorldTime(player));
        if (m.Variety?.Id == "Metadata/Monsters/Axis/PietyEscape")
            await SpawnPietyRetreatPortal(player, at);
        if (m.Variety?.ComponentsOrBase.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
            await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx), null);
        await Game.SendWorldRemoval(player, id, $"0x02bd monster 0x{id:x} {m.Label} leaves (quest threshold)");
        var own = rule.Flags.Where(f => !Quests.IsInstanceFlag(f)).ToArray();
        if (own.Length > 0) await SetQuestFlags(player, own);
        if (instanceFlags.Length > 0)
        {
            UpdateQuestBlockers(player);
            await UpdateQuestObjectStates(player, instanceFlags);
            await UpdateQuestNpcs(player, $"quest threshold {string.Join(", ", instanceFlags)}");
            await UpdateShownTransitions(player, $"quest threshold {string.Join(", ", instanceFlags)}");
        }
        // The Harvest: Malachai's first form leaves after Piety’s second cleanse and the gate into the Black Core opens with it
        // (MalachaiEncounter.GateShown); before that the arena behind it is empty and his second form forms there later.
        bool malachaiP1Done = m.Variety?.Id == MalachaiEncounter.MalachaiP1 && player.Layout.Id == MalachaiEncounter.Area
            && instance.SetState(MalachaiEncounter.Act4P1DoneFlag);
        if (malachaiP1Done)
            await UpdateShownTransitions(player, "Malachai's first form left the fight");
        if (own.Length > 0 || instanceFlags.Length > 0 || malachaiP1Done)
        {
            foreach (var peer in instance.Presence.PlayersExcept(player.Id))
            {
                if (peer is not { Closed: false, LeavingArea: false, Connection.PlayerSent: true } other
                    || !ReferenceEquals(other.Instance, instance)) continue;
                other.KillShares.Enqueue(async _ =>
                {
                    if (other.Closed || other.LeavingArea || !ReferenceEquals(other.Instance, instance)) return;
                    if (own.Length > 0 && !HardcoreProgressBlocked(other))
                        await SetQuestFlags(other, own);
                    if (instanceFlags.Length > 0)
                    {
                        UpdateQuestBlockers(other);
                        await UpdateQuestObjectStates(other, instanceFlags);
                        await UpdateQuestNpcs(other, $"quest threshold {string.Join(", ", instanceFlags)}");
                        await UpdateShownTransitions(other, $"quest threshold {string.Join(", ", instanceFlags)}");
                    }
                    if (malachaiP1Done)
                        await UpdateShownTransitions(other, "Malachai's first form left the fight");
                });
            }
        }
        if (m.Variety is { } variety)
            await FormQuestBosses(player, m, variety.Id, at);
    }

    // Crematorium's piety_fight.arm does not load PietySinsPortal (that QuestObject is only in Act 2's Chamber of Sins
    // boss_1a.arm), so sending its 0x02bb hash in 1_3_3_1 triggers "Unknown object type serialized by server". Play
    // MiscAnimated row 124 (PietyPortal) on the globally registered PermanentServerEffect (MiscObjects row 666) with
    // rig.amd clip 2 (Piety_portalescape, 5833 ms).
    internal static byte[] PietyRetreatPortalCreate(uint portalId, (int X, int Y) at)
    {
        const string portalArt = "Metadata/Effects/Environment/piety_portal/close.ao";
        const uint portalEscapeClip = 2;
        var portal = new EffectObject(at.X, at.Y, portalArt) { AnimatedFlags = 9, AnimationId = portalEscapeClip };
        return InstanceEntities.CreateObject(portalId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), portal.Blob());
    }

    static async Task SpawnPietyRetreatPortal(Player player, (int X, int Y) at)
    {
        uint portalId = player.TakeObjectId();
        var instance = player.Instance;
        if (!await SendWorldCreate(player, portalId, () => PietyRetreatPortalCreate(portalId, at),
            $"0x02bb Piety retreat portal 0x{portalId:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
            return;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                await AreaDelay(player, 5.8);
                if (LiveAreaPlayer(player, instance) is not { } live) return;
                await SendWorldRemoval(live, portalId, $"0x02bd Piety retreat portal 0x{portalId:x} closed");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        });
    }

    // A FormsRule can follow either a death or a quest threshold, using the point fitted for the new variety.
    static async Task FormQuestBosses(Player player, SpawnedMonster source, string variety, (int X, int Y) at)
    {
        foreach (var rule in QuestsOf(player).FormsAfter(player.Layout.Id, variety))
        {
            bool left = player.Area.Monsters.Values.Any(o => o.Variety is { } v && rule.Varieties.Contains(v.Id) && !o.Dead && o.Life > 0);
            bool formed = player.Area.Monsters.Values.Any(o => o.Variety?.Id == rule.Next);
            var where = player.LaterFormPoints.GetValueOrDefault(rule.Next, at);
            if (left || formed || Monsters.Find(rule.Next) is not { Supported: true } boss || boss.Id != rule.Next) continue;
            Console.WriteLine($"[gateway] {player.Connection.Remote} {source.Label} leaves: {boss.Name} forms at ({where.X}, {where.Y})");
            await SpawnMonster(player, boss, source.Level, MonsterRarity.Unique, where.X, where.Y,
                lifePercent: rule.InitialLifePercent);
        }
    }
}
