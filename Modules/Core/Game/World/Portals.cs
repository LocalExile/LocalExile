using System.Net.Sockets;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;

public static partial class Game
{
    // Social calls this after resolving the party member and checking area access.
    public static Func<Player, Player, PendingTransfer, Task<PendingTransfer>>? PartyDeviceVisit;

    // A mission can replace an exhausted device, or a run that Auth confirms is gone.
    // The old portals may be in a different town, so the owner cannot click them here.
    public static async ValueTask<bool> MissionDeviceAvailable(Player player)
    {
        string owner = CharacterName(player);
        var previous = MapDevice.OpenOf(owner);
        if (previous is { EntryPending: true }) return false;
        if (previous is { PortalsLeft: > 0 } && (previous.Instance == 0
            || !await AreaInstances.Gone(player, previous.Area.Hash16, previous.Instance)
            || !ReferenceEquals(previous, MapDevice.OpenOf(owner)))) return false;
        var here = MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber);
        return here is null or { EntryPending: false, PortalsLeft: 0 } || ReferenceEquals(previous, here);
    }

    sealed class MapRunProgress(Guid run, string area)
    {
        public readonly Guid Run = run;
        public readonly HashSet<int> Bosses = [.. CompletionBosses(area)];
        public readonly HashSet<int> Forms = [.. Packs.For(area)?.Bosses ?? []];
        public readonly Dictionary<uint, SpawnedMonster> Tracked = [];
        public int Version = -1, DormantVersion;
        public double ReconcileAt;

        public void Track(uint id, SpawnedMonster monster)
        {
            if (monster.Variety is { } v && Bosses.Contains(v.Row)) Tracked[id] = monster;
            else Tracked.Remove(id);
        }

        public readonly HashSet<int> Killed = [];
        public double NextCheck;
        public volatile bool Completed;
    }
    static readonly Store<InstanceState, MapRunProgress> MapRuns = new();

    // A run survives its owner's area change and belongs to guests too. The instance keeps its exact run even when
    // the owner opens another copy of the same area; neither character names nor area ids identify a run.
    public static bool RunBossKilled(MapDevice.OpenMap? run) => run is not null
        && MapRuns.Any(p => p.Value.Run == run.Run && p.Value.Completed);

    public static bool CurrentMapBossesKilled(Player player) => MapRunOf(player) is not null
        && player.Instance is { } instance && MapRuns.TryGetValue(instance, out var progress) && progress.Completed;

    public static bool CurrentMapBossesKilled(Player player, bool checkCurrentMonsters)
    {
        if (!checkCurrentMonsters) return CurrentMapBossesKilled(player);
        if (player.Instance is not { } instance || MapDevice.ForInstance(player) is not { } run) return false;
        var progress = MapRuns.GetValue(instance, _ => new(run.Run, run.Area.Id));
        lock (progress)
            return progress.Completed || MapBossesDefeatedLocked(player, progress);
    }

    internal static int[] CompletionBosses(string area)
    {
        var bosses = (Packs.For(area)?.Bosses ?? []).Select(row => Monsters.Find(row.ToString()))
            .OfType<MonsterCatalog.Variety>().ToArray();
        if (area == BossForms.PortArea)
            return [.. bosses.Where(b => b.Id == BossForms.PortLast).Select(b => b.Row)];
        // LaterForms places a second form only when its first flees or falls. Only the terminal form has to die;
        // multiple distinct bosses (Strand, for example) must all die. Other unique monsters are irrelevant.
        return [.. bosses.Where(first => !bosses.Any(last => last.Id == first.Id + "2" && last.Name == first.Name))
            .Select(b => b.Row)];
    }

    static void TrackMapBossSpawn(Player player, uint id, SpawnedMonster m)
    {
        if (player.Instance is not { } instance || !MapRuns.TryGetValue(instance, out var progress)
            || progress.Completed || progress.Bosses.Count == 0) return;
        var area = player.Area;
        lock (progress)
        {
            progress.Track(id, m);
            if (m.Binding is not null && progress.Version + 1 == area.MonstersVersion)
                progress.Version++;
            else if (m.Binding is null && progress.DormantVersion + 1 == area.DormantRoster.Version)
                progress.DormantVersion++;
        }
    }

    // Register before any sends, shatter or recursive kill. A twin can die in that interval.
    static void BeginPortTransition(Player player, uint id, SpawnedMonster monster)
    {
        if (player.Layout.Id == BossForms.PortArea && monster.Variety is { } v && BossForms.IsPortShell(v.Id)
            && QuestsOf(player).SecondForm(BossForms.PortArea, v.Id) is not null)
            BossForms.RecordPortShellKill(player.Area, id);
    }

    public static void RecordMapBossKill(Player player, string varietyId, uint objectId)
    {
        if (Monsters.Find(varietyId) is { } v) RecordBossDeath(player, v, objectId);
    }

    // Kill covers personal kills as well as minions and projectile commits. Record the row synchronously
    // even if the corpse has already gone, then do the portal work outside the commit.
    internal static void MapBossDeath(KillContext kill)
    {
        if ((kill.Monster.Variety ?? Monsters.Find(kill.VarietyId)) is { } v
            && RecordBossDeath(kill.Player, v, kill.Monster.ObjectId))
            kill.Later(() => TickMapRunBoss(kill.Player, force: true));
    }

    static bool RecordBossDeath(Player player, MonsterCatalog.Variety variety, uint id)
    {
        if (player.Instance is not { } instance) return false;
        if (MapRuns.TryGetValue(instance, out var current)
            && (current.Completed || !current.Forms.Contains(variety.Row) && !BossForms.IsPortShell(variety.Id))) return false;
        if (MapDevice.ForInstance(player) is not { } run) return false;
        var progress = current ?? MapRuns.GetValue(instance, _ => new(run.Run, run.Area.Id));
        bool shell = run.Area.Id == BossForms.PortArea && BossForms.IsPortShell(variety.Id);
        if (progress.Completed || !shell && !progress.Forms.Contains(variety.Row)) return false;
        lock (progress)
        {
            if (progress.Bosses.Contains(variety.Row)) progress.Killed.Add(variety.Row);
            if (shell && QuestsOf(player).SecondForm(run.Area.Id, variety.Id) is not null)
                BossForms.RecordPortShellKill(player.Area, id);
        }
        return true;
    }

    public static async Task TickMapRunBoss(Player player, bool force = false)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Instance is not { } instance
            || MapDevice.ForInstance(player) is not { } run) return;
        var progress = MapRuns.GetValue(instance, _ => new(run.Run, run.Area.Id));
        double now = AreaTime(player);
        lock (progress)
        {
            if (progress.Completed || progress.Bosses.Count == 0 || !force && now < progress.NextCheck) return;
            progress.NextCheck = now + 0.25;
            if (!MapBossesDefeatedLocked(player, progress)) return;
            progress.Completed = true;
        }
        await MapRunCompleted(player, instance, run);
    }

    /// <summary>Completes the run of a map without a boss to kill (its rooms cleared: GameEvents.MapObjectiveCompleted).</summary>
    public static async Task CompleteMapRun(Player player)
    {
        if (player.Instance is not { } instance || MapDevice.ForInstance(player) is not { } run) return;
        var progress = MapRuns.GetValue(instance, _ => new(run.Run, run.Area.Id));
        lock (progress)
        {
            if (progress.Completed) return;
            progress.Completed = true;
        }
        await MapRunCompleted(player, instance, run);
    }

    static async Task MapRunCompleted(Player player, InstanceState instance, MapDevice.OpenMap run)
    {
        Console.WriteLine($"[gateway] {run.Owner} map run {run.Run} completed: {run.Area.Id}");
        var present = Program.InGame.Keys.Where(c => ReferenceEquals(c.Instance, instance) && !c.Closed && !c.LeavingArea)
            .ToList();
        // The Divine Vessel captures the soul only for an owner who is in the map when its boss dies (the wiki's The
        // Pantheon, Upgrading). Otherwise the vessel, used up when the map opened, stays empty.
        if (run.PantheonSoul is { } soul)
        {
            if (present.Any(c => string.Equals(CharacterName(c), run.Owner, StringComparison.OrdinalIgnoreCase)))
                await DeliverCapturedSouls(player, run.Owner, soul.VesselItemId);
            else
                Console.WriteLine($"[gateway] {run.Owner} was not in {run.Area.Id}: the Divine Vessel captured no soul");
        }
        // LQF 1037 marks completing the first Endgame Atlas Map Boss (a11q1 / Kirac); campaign map-device
        // areas such as Act 7 Maligaro's Sanctum (2_7_5_map, IsMapArea=false) must not set it prematurely.
        if (run.Area.IsMapArea)
            foreach (var member in present.Where(c => !c.Character.LeagueQuestFlags.Contains(1037)))
            {
                try { await SetLeagueQuestFlags(member, [1037]); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            }
        foreach (var visitor in Program.InGame.Keys.Where(c => c.MapPortalRun?.Run == run.Run
            && c.Connection.PlayerSent && !c.Closed && !c.LeavingArea))
        {
            try
            {
                await SendMapPortals(visitor,
                    MapDeviceHere(visitor)?.Id ?? 0, run.Area.Hash16);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // A visitor disconnected; the next listing still reads this run's completed state.
            }
        }
    }

    static bool MapBossesDefeatedLocked(Player player, MapRunProgress progress)
    {
        if (progress.Bosses.Count == 0) return false;
        var area = player.Area;
        double now = AreaTime(player);
        if (area.MonstersVersion != progress.Version || area.DormantRoster.Version != progress.DormantVersion
            || now >= progress.ReconcileAt)
        {
            progress.Tracked.Clear();
            foreach (var (id, m) in area.Monsters) progress.Track(id, m);
            foreach (var (id, m) in area.DormantRoster) progress.Track(id, m);
            progress.Version = area.MonstersVersion;
            progress.DormantVersion = area.DormantRoster.Version;
            progress.ReconcileAt = now + 2;
        }
        bool alive = false;
        foreach (var monster in progress.Tracked.Values)
        {
            if (!monster.Hostile || monster.Variety is not { } variety || !progress.Bosses.Contains(variety.Row)) continue;
            if (monster.Dead || monster.Life <= 0) progress.Killed.Add(variety.Row);
            else alive = true;
        }
        // Keep a defeated boss after its corpse leaves the roster. Check live twins and later forms too.
        if (player.Layout.Id == TwilightTemple.Area && TwilightTemple.UsesEncounter(player))
            return !alive && progress.Killed.Contains(TwilightTemple.SelectedBoss(player));
        return !alive && progress.Bosses.IsSubsetOf(progress.Killed)
            && (player.Layout.Id != BossForms.PortArea || !BossForms.PortShellRemaining(player.Area));
    }

    const string PendingSoulsKey = "pantheon.pendingSouls";

    // The owner can have both inventories full when the soul is captured.
    // Keep undelivered vessels in the character save until the owner makes space and opens the device.
    public static async Task DeliverCapturedSouls(Player context, string ownerName, string? captured = null)
    {
        var owner = Program.InGame.Keys.FirstOrDefault(p => !p.Closed
            && string.Equals(CharacterName(p), ownerName, StringComparison.OrdinalIgnoreCase));
        var catalog = ItemsFor(owner ?? context);
        var items = PlayerInventories.For(ownerName, catalog);
        List<(byte Row, PlayerInventories.Stacking Change)> placed = [];
        // Resolve stack-limit subscribers for every known pending type before the transaction; a concurrently added id
        // stays pending for the next delivery.
        string priorBefore = CharacterSaves.ModuleData(ownerName, PendingSoulsKey) ?? "";
        if (captured is null && priorBefore.Length == 0) return;
        Dictionary<uint, (int Limit, int FullLimit)>? limitsBefore = null;
        if (GameEvents.ItemStackLimit.Any)
        {
            limitsBefore = new Dictionary<uint, (int Limit, int FullLimit)>();
            var pendingBefore = priorBefore.Split('|', StringSplitOptions.RemoveEmptyEntries);
            foreach (string id in pendingBefore)
            {
                if (catalog.Find(id) is not { Supported: true } type) continue;
                var soulItem = ItemCatalog.Create(type);
                if (!limitsBefore.ContainsKey(soulItem.TypeHash))
                    limitsBefore[soulItem.TypeHash] = PlayerInventories.ResolveStackLimits(soulItem, ShapeOf);
            }
            if (captured is not null && catalog.Find(captured) is { Supported: true } capturedType)
            {
                var soulItem = ItemCatalog.Create(capturedType);
                if (!limitsBefore.ContainsKey(soulItem.TypeHash))
                    limitsBefore[soulItem.TypeHash] = PlayerInventories.ResolveStackLimits(soulItem, ShapeOf);
            }
        }
        Saves.Atomically(() =>
        {
            string prior = CharacterSaves.ModuleData(ownerName, PendingSoulsKey) ?? "";
            if (captured is null && prior.Length == 0) return;
            var pending = prior.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (captured is not null) pending.Add(captured);
            var remaining = new List<string>();
            foreach (string id in pending)
            {
                if (catalog.Find(id) is not { Supported: true } type) { remaining.Add(id); continue; }
                var soulItem = ItemCatalog.Create(type);
                IReadOnlyDictionary<byte, PlayerInventories.Stacking> changes;
                if (limitsBefore is not null)
                {
                    if (!limitsBefore.TryGetValue(soulItem.TypeHash, out var soulLimits)) { remaining.Add(id); continue; }
                    changes = items.StackAcross([PlayerInventories.MapDevice, PlayerInventories.MainInventory],
                        soulItem, ShapeOf, soulLimits);
                }
                else
                {
                    changes = items.StackAcross([PlayerInventories.MapDevice, PlayerInventories.MainInventory],
                        soulItem, ShapeOf, (0, 0));
                }
                if (changes.Values.All(c => !c.Any)) remaining.Add(id);
                foreach (var (row, change) in changes)
                    if (change.Any) placed.Add((row, change));
            }
            string next = string.Join('|', remaining);
            if (next != prior) CharacterSaves.ChangeModuleData(ownerName, PendingSoulsKey, _ => next);
        });
        if (owner is null || owner.Closed) return;
        try
        {
            foreach (var (row, change) in placed)
                await Send(owner, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    items.NextRevision(row), change.RemovedIds, change.AddedItems), "0x00bf captured Pantheon soul");
            if (captured is not null && placed.Count == 0)
                await Send(owner, InstanceChat.ChatLine("Soul captured. Make room and open your Map Device to collect it."),
                    "0x0017 pending Pantheon soul");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    public sealed record TownMapDevice(uint Id, int X, int Y);
    static readonly Store<Player, TownMapDevice> TownMapDevices = new();

    /// <summary>The Karui Shores War Room interactive Map Device spawned for this player, or null outside Karui Shores.</summary>
    public static TownMapDevice? EndgameTownDevice(Player player) =>
        player.Layout.Id == MapDevice.EndgameTownArea && TownMapDevices.TryGetValue(player, out var dev) ? dev : null;

    /// <summary>Seal the entrances of this instance's own map. Its return route survives,
    /// as it does after spending the last portal. Replacing the device cannot close its newer run.</summary>
    public static async Task CloseMapEntrances(Player player)
    {
        if (MapDevice.ForInstance(player) is not { } run) return;
        if (MapDevice.TakeOpenMap(run.Owner, run.Run) is { } closed)
            await GameEvents.NotifyMapClosed(player, closed);
        foreach (var visitor in InGame.Keys.Where(c => !c.Closed && !c.LeavingArea && c.MapPortalRun?.Run == run.Run))
        {
            try { await RemoveMapPortals(visitor, run); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    // A run that ends late names itself: a refused transfer's Done is fire-and-forget, and by the time it runs the
    // device may have been activated again. Only a connection still showing that run's portals loses them, so the
    // newer run's six portals and its placement sequence stay (review 2026-11-18: a late failure of run A after B).
    public static async Task RemoveMapPortals(Player player, MapDevice.OpenMap? run = null)
    {
        List<uint> ids;
        lock (player.MapPortals)
        {
            if (run is not null && player.MapPortalRun?.Run != run.Run) return;
            Interlocked.Increment(ref player.MapPortalGeneration);   // stops a sequence still placing them
            player.MapPortalRun = null;
            ids = [.. player.MapPortals.Keys];
            player.MapPortals.Clear();
        }
        uint deviceId = MapDeviceHere(player)?.Id ?? 0;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            if (ids.Count > 0 && deviceId != 0)
                await Send(player, InstanceMapDevice.Portals(deviceId, [.. ids.Select(id => new InstanceMapDevice.Portal(id, 0))]),
                    $"0x008f map device 0x{deviceId:x}: {ids.Count} portal(s) closed");
            foreach (uint id in ids) RemoveAfterDelay(player, id, 0.5, $"0x{InstanceProtocol.RemoveObjectId:x4} remove map portal 0x{id:x}");
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    /// <summary>Creates the interactive War Room Map Device in Karui Shores (<c>2_11_endgame_town</c>) overlaying
    /// camp.arm's FlashBack_MapDevice_01 visual doodad so characters can complete a11q1 without visiting a hideout.</summary>
    public static async Task SpawnEndgameTownDevice(Player player)
    {
        if (player.Layout.Id != MapDevice.EndgameTownArea) return;
        if (QuestObjectTypes.Find(MapDevice.EndgameTownDeviceType) is not { } info
            || !QuestObject.CanSerialize(info.Components))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Karui Shores map device {MapDevice.EndgameTownDeviceType}: unknown or unsupported components");
            return;
        }
        int x = MapDevice.EndgameTownDeviceX, y = MapDevice.EndgameTownDeviceY;
        uint id = player.TakeObjectId();
        var obj = new QuestObject(x, y, info.Components, Rotation: MapDevice.EndgameTownDeviceRotation, TransitionState: 1);
        await SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapDevice.EndgameTownDeviceType), obj.Blob()),
            $"0x02bb create Karui Shores Map Device 0x{id:x} ({MapDevice.EndgameTownDeviceType}) at ({x}, {y})");
        await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
            $"0x01a9 Karui Shores Map Device 0x{id:x} enters wake zone");
        TownMapDevices.AddOrUpdate(player, new(id, x, y));
    }

    public static (uint Id, int X, int Y, bool Campaign)? MapDeviceHere(Player player)
    {
        if (player.Layout.Id == MapDevice.CampaignDeviceArea)
            lock (player.QuestObjects)
                foreach (var (id, obj) in player.QuestObjects)
                    if (obj.Rule.ObjectType == MapDevice.CampaignDeviceType)
                        return (id, obj.At.X, obj.At.Y, true);
        if (EndgameTownDevice(player) is { } townDevice)
            return (townDevice.Id, townDevice.X, townDevice.Y, false);
        lock (player.HideoutDoodads)
            foreach (var (id, device) in player.HideoutDoodads)
                if (HideoutCatalog.IsPlaced(device)) return (id, device.X, device.Y, false);
        return null;
    }
    // Lists the portals already standing again, so a portal cosmetic takes effect without reopening the map device or
    // using another Portal Scroll: 0x008f carries the variation of every entry and the client re-applies the visual.
    // False when nothing stands.
    public static async Task<bool> ResendMapPortals(Player player)
    {
        bool single = await SendSinglePortals(player, "listed again");
        if (player.Instance is { } instance)
        {
            string self = CharacterName(player);
            foreach (var other in instance.Presence.PlayersExcept(player.Id))
            {
                if (other.Closed || other.LeavingArea || !other.Connection.PlayerSent) continue;
                bool hasSelfPortal;
                lock (other.PeerPortals)
                    hasSelfPortal = other.PeerPortals.Values.Any(p => string.Equals(p.Owner, self, StringComparison.OrdinalIgnoreCase));
                if (!hasSelfPortal) continue;
                try { single |= await SendSinglePortals(other, "owner portal cosmetic changed"); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        uint deviceId = MapDeviceHere(player)?.Id ?? 0;
        lock (player.MapPortals)
            if (player.MapPortals.Count == 0) return single;
        await SendMapPortals(player, deviceId,
            player.MapPortalRun?.Area.Hash16 ?? player.Layout.Hash);
        return true;
    }

    // The portals that stand without a map device (a Portal Scroll's, a map's own way back, the portal back to an open
    // town portal): object id Ã¢â€ ’ the area it leads to, for the connection that made them.
    static readonly Store<Player, System.Collections.Concurrent.ConcurrentDictionary<uint, (ushort Area, string? Owner, ushort? Variation)>> SinglePortals = new();

    /// <summary>
    /// Lists a portal that stands without a map device, <paramref name="afterMs"/> after its create and once more
    /// MapPortalRelistMs (or <paramref name="relistMs"/>) later. 0x8f only reaches a portal object the client has built.
    /// The client reads its socket once per update and handles 0x8f at once, while the create waits for its world frame,
    /// so a list that arrives in the same read as the create is lost and the portal is never drawn (seen live 2026-11-12,
    /// a background window in the lockstep mode: 0x8f handled 3 ms before the object was built, sent 100 ms after it).
    /// An entry listed again unchanged leaves the portal as it is.
    /// </summary>
    public static void ListPortal(Player player, uint id, ushort area,
        string what, int afterMs, int? relistMs = null, string? owner = null, ushort? variation = null)
    {
        SinglePortals.GetOrCreateValue(player)[id] = (area, owner, variation);
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                await AreaDelay(player, afterMs / 1000.0);
                if (!await SendSinglePortals(player, what, id)) return;
                await AreaDelay(player, (relistMs ?? MapPortalRelistMs) / 1000.0);
                await SendSinglePortals(player, what + ", listed again", id);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The connection closed while sending.
            }
        });
    }

    /// <summary>
    /// The effect one portal is drawn with. The Portal slot has two choices that are no cosmetic
    /// (MicrotransactionSlotAdditionalDefaultOptions; CÃ¢â€ ’S 0x1f9 with record 0 and the option): 1 "Use one random
    /// variation for every portal" and 2 "Use random variations for all portals". The pick is kept, per area visit for
    /// 1 and per portal for 2, so a portal listed again keeps its effect. Otherwise the worn effect.
    /// </summary>
    public static ushort PortalVariation(Player player, uint portal)
    {
        byte mode = CharacterSaves.Cosmetics(CharacterName(player)).GetValueOrDefault(InstanceMicrotransactions.PortalSlot) is
            { Record: 0, Option: 1 or 2 } choice ? choice.Option : (byte)0;
        if (mode == 0 || Cosmetics.Portals.Count == 0) return player.Character.CosmeticPortalVariation;
        int seed = mode == 1 ? HashCode.Combine(player.Seed, player.Ticket) : HashCode.Combine(player.Seed, player.Ticket, portal);
        return (ushort)Cosmetics.Portals[(int)((uint)seed % (uint)Cosmetics.Portals.Count)].Index;
    }

    public static ushort PortalVariationForOwner(Player viewer, string? owner, uint portal)
    {
        if (owner is null || string.Equals(owner, CharacterName(viewer), StringComparison.OrdinalIgnoreCase))
            return PortalVariation(viewer, portal);
        byte mode = CharacterSaves.Cosmetics(owner).GetValueOrDefault(InstanceMicrotransactions.PortalSlot) is
            { Record: 0, Option: 1 or 2 } choice ? choice.Option : (byte)0;
        if (mode == 0 || Cosmetics.Portals.Count == 0) return CharacterSaves.PortalCosmetic(owner);
        int seed = mode == 1 ? HashCode.Combine(viewer.Seed, viewer.Ticket) : HashCode.Combine(viewer.Seed, viewer.Ticket, portal);
        return (ushort)Cosmetics.Portals[(int)((uint)seed % (uint)Cosmetics.Portals.Count)].Index;
    }

    static InstanceMapDevice.Portal SinglePortalEntry(Player player, uint id, ushort area, string? owner = null, ushort? variation = null) =>
        new(id, area, owner ?? CharacterName(player), Variation: variation ?? PortalVariationForOwner(player, owner, id));

    /// <summary>
    /// For a portal that already stands when the player arrives: its 0x8f entry, sent before its create. The client plays a
    /// portal's opening whenever 0x8f lists it for the first time (or changed), and it keeps an entry whose object does not
    /// exist yet, so the lists after the create (ListPortal, the same entry) show it idle (21-hideouts.md §5).
    /// </summary>
    public static Task ListStandingPortal(Player player, uint id, ushort area, string what,
        string? owner = null, ushort? variation = null) =>
        Send(player, InstanceMapDevice.Portals(0, [SinglePortalEntry(player, id, area, owner, variation)]),
            $"0x008f portal 0x{id:x} leads to 0x{area:x4} before its create ({what} stands already)");

    // Custom standalone portals opened by modules/mods via IPlayerWorld.SpawnPortalAsync. Shared portals live on the
    // instance instead of one player so every party member clicks the same object and shares its resolved instance.
    public sealed class CustomPortal(uint id, int x, int y, ushort targetArea, PortalOptions options, bool isReturnPortal = false)
    {
        public uint Id { get; } = id;
        public int X { get; } = x;
        public int Y { get; } = y;
        public ushort TargetArea { get; } = targetArea;
        public PortalOptions Options { get; } = options;
        public bool IsReturnPortal { get; } = isReturnPortal;
        /// <summary>Whether this portal is listed with S→C 0x8f like a device portal (the return portal); authored portals
        /// such as the ElderPortal use their own object components and are not device-portal entries.</summary>
        public bool Listed { get; init; }
        /// <summary>The map/arena run opened on the first use (a direct-entry boss arena carries the parent map's level
        /// and modifiers).</summary>
        public MapDevice.Run? Map { get; init; }
        public int? UsesLeft = options.UsesLeft;
        public ulong ResolvedInstance = options.TargetInstance;
        public bool InFlight;
    }

    sealed record CustomReturnOrigin(ushort Area, ulong Instance, int X, int Y, string? Owner, ushort? Variation, DateTimeOffset RecordedAt,
        bool PlaceEntrancePortal, int TrialUpgradeChance);
    sealed record CustomReturnKey(ushort Area, ulong Instance);

    static readonly Store<Player, System.Collections.Concurrent.ConcurrentDictionary<uint, CustomPortal>> CustomPortals = new();
    static readonly Store<InstanceState, System.Collections.Concurrent.ConcurrentDictionary<uint, CustomPortal>> SharedCustomPortals = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(ushort Area, ulong Instance), CustomReturnOrigin> CustomReturnOrigins = new();
    static readonly Store<InstanceState, CustomReturnKey> CustomReturnInstanceKeys = new();
    const string CustomReturnOriginKey = "customReturn.origin";
    const string CustomReturnPortalKey = "customReturn.portal";

    static string SaveCustomReturnOrigin(CustomReturnOrigin origin) =>
        $"{origin.Area}|{origin.Instance}|{origin.X}|{origin.Y}|{origin.Owner ?? ""}|{(origin.Variation is { } variation ? variation.ToString() : "")}|{(origin.PlaceEntrancePortal ? 1 : 0)}|{origin.TrialUpgradeChance}";

    static CustomReturnOrigin? ParseCustomReturnOrigin(string text)
    {
        var parts = text.Split('|');
        if (parts.Length != 8 || !ushort.TryParse(parts[0], out ushort area)
            || !ulong.TryParse(parts[1], out ulong instance) || !int.TryParse(parts[2], out int x)
            || !int.TryParse(parts[3], out int y)
            || (parts[5].Length > 0 && !ushort.TryParse(parts[5], out _))
            || parts[6] is not ("0" or "1") || !int.TryParse(parts[7], out int trial))
            return null;
        ushort? variation = parts[5].Length == 0 ? null : ushort.Parse(parts[5]);
        return new CustomReturnOrigin(area, instance, x, y, parts[4].Length == 0 ? null : parts[4], variation, DateTimeOffset.UtcNow,
            parts[6] == "1", trial);
    }

    public static bool HasCustomPortal(Player player, uint id) =>
        CustomPortals.TryGetValue(player, out var portals) && portals.ContainsKey(id)
        || player.Instance is { } instance && SharedCustomPortals.TryGetValue(instance, out var shared) && shared.ContainsKey(id);

    /// <summary>Registers a portal object created by a module for every player in <paramref name="instance"/>; the click
    /// uses one shared <see cref="CustomPortal.ResolvedInstance"/> so a party enters the same destination instance.</summary>
    internal static CustomPortal RegisterSharedCustomPortal(InstanceState instance, uint id, int x, int y, ushort targetArea,
        PortalOptions options, MapDevice.Run? map = null, bool listed = false)
    {
        var portal = new CustomPortal(id, x, y, targetArea, options) { Map = map, Listed = listed };
        SharedCustomPortals.GetOrCreateValue(instance)[id] = portal;
        return portal;
    }

    internal static bool RemoveSharedCustomPortalRegistration(InstanceState instance, uint id) =>
        SharedCustomPortals.TryGetValue(instance, out var shared) && shared.TryRemove(id, out _);

    internal static void RecordCustomReturnOrigin(ushort targetArea, ulong targetInstance,
        ushort originArea, ulong originInstance, int originX, int originY, string? owner = null, ushort? variation = null,
        bool placeEntrancePortal = true, int trialUpgradeChance = 0)
    {
        var now = DateTimeOffset.UtcNow;
        if (CustomReturnOrigins.Count >= 64)
        {
            // Belt-and-suspenders sweep for transfers abandoned before the target instance was ever entered.
            foreach (var entry in CustomReturnOrigins)
                if (now - entry.Value.RecordedAt > TimeSpan.FromHours(1))
                    CustomReturnOrigins.TryRemove(entry.Key, out _);
        }
        CustomReturnOrigins[(targetArea, targetInstance)] =
            new CustomReturnOrigin(originArea, originInstance, originX, originY, owner, variation, now, placeEntrancePortal, trialUpgradeChance);
    }

    internal static bool HasCustomReturnOrigin(ushort targetArea, ulong targetInstance) =>
        CustomReturnOrigins.ContainsKey((targetArea, targetInstance));

    /// <summary>Evicts any custom return-portal origin bound to a closing sub-area instance (<see cref="InstanceEvents.InstanceClosing"/>).</summary>
    public static void ReleaseCustomReturnOrigin(InstanceState instance)
    {
        if (CustomReturnInstanceKeys.TryGetValue(instance, out var key))
            CustomReturnOrigins.TryRemove((key.Area, key.Instance), out _);
        instance.ContentState.TryRemove(CustomReturnOriginKey, out _);
        instance.ContentState.TryRemove(CustomReturnPortalKey, out _);
    }

    /// <summary>Spawns a clickable standalone portal at <c>(x, y)</c> leading to <paramref name="targetArea"/>.</summary>
    public static Task<uint?> SpawnCustomPortal(Player player, int x, int y, ushort targetArea, PortalOptions? options = null) =>
        SpawnCustomPortalCore(player, x, y, targetArea, options, isReturnPortal: false, standing: false);

    static async Task<uint?> SpawnCustomPortalCore(Player player, int x, int y, ushort targetArea, PortalOptions? options,
        bool isReturnPortal, bool standing)
    {
        if (player.Closed || player.LeavingArea || targetArea == 0) return null;
        var opts = options ?? new PortalOptions();
        var (px, py) = player.Layout.Walkable?.Invoke(x, y) == false ? player.Layout.Near((x, y)) : (x, y);
        uint id = player.TakeObjectId();
        var portal = new CustomPortal(id, px, py, targetArea, opts, isReturnPortal);
        CustomPortals.GetOrCreateValue(player)[id] = portal;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        bool sent = false;
        try
        {
            if (standing) await ListStandingPortal(player, id, targetArea, "custom return portal", owner: opts.Owner, variation: opts.Variation);
            sent = await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                new MapPortalObject(px, py, -1, MapPortalType, Open: 1, Rotation: player.PortalRotationRadians).Blob()),
                $"0x02bb create custom portal 0x{id:x} at ({px}, {py}) -> 0x{targetArea:x4}", wake: true, awaitBirth: false);
        }
        catch
        {
            if (CustomPortals.TryGetValue(player, out var portals)) portals.TryRemove(id, out _);
            if (SinglePortals.TryGetValue(player, out var singles)) singles.TryRemove(id, out _);
            throw;
        }
        finally { Program.ViewOf.Value = previousView; }
        if (!sent)
        {
            if (CustomPortals.TryGetValue(player, out var portals)) portals.TryRemove(id, out _);
            if (SinglePortals.TryGetValue(player, out var singles)) singles.TryRemove(id, out _);
            return null;
        }
        ListPortal(player, id, targetArea, "custom portal", MapPortalEntryMs, owner: opts.Owner, variation: opts.Variation);
        return id;
    }

    /// <summary>Removes a standalone custom portal spawned via <see cref="SpawnCustomPortal"/>.</summary>
    public static async Task<bool> RemoveCustomPortal(Player player, uint id)
    {
        bool removed = false;
        if (CustomPortals.TryGetValue(player, out var portals) && portals.TryRemove(id, out _)) removed = true;
        if (player.Instance is { } instance && SharedCustomPortals.TryGetValue(instance, out var shared)
            && shared.TryRemove(id, out _))
        {
            removed = true;
            if (instance.ContentState.TryGetValue(CustomReturnPortalKey, out var stored) && stored == id.ToString())
                instance.ContentState.TryRemove(CustomReturnPortalKey, out _);
        }
        if (!removed) return false;
        if (SinglePortals.TryGetValue(player, out var singles)) singles.TryRemove(id, out _);
        if (!player.Closed && !player.LeavingArea)
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await Send(player, InstanceMapDevice.Portals(0, [new(id, 0)]), null);
                RemoveAfterDelay(player, id, 0.5, $"0x02bd remove custom portal 0x{id:x}");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        return true;
    }

    /// <summary>Handles clicks on standalone or instance-shared custom portals (GameEvents.ObjectUse).</summary>
    public static async Task<bool> TryUseCustomPortal(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        System.Collections.Concurrent.ConcurrentDictionary<uint, CustomPortal>? playerPortals = null, sharedPortals = null;
        CustomPortal? portal = null;
        if (CustomPortals.TryGetValue(player, out var own) && own.TryGetValue(use.TargetId, out portal))
            playerPortals = own;
        else if (player.Instance is { } instance && SharedCustomPortals.TryGetValue(instance, out var shared)
            && shared.TryGetValue(use.TargetId, out portal))
            sharedPortals = shared;
        if (portal is null) return false;
        bool StillActive() =>
            playerPortals?.TryGetValue(use.TargetId, out var mine) == true && ReferenceEquals(mine, portal)
            || sharedPortals?.TryGetValue(use.TargetId, out var theirs) == true && ReferenceEquals(theirs, portal);
        if (!TryBeginObjectWalk(player, requestedAt, portal.X, portal.Y, AreaTransitionObjectSize, out var walk)) return true;
        var (action, now, _, stop, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PendingTransfer is not null) return true;
        if (!PlayerWalk.InWalkUpRange(stop, (portal.X, portal.Y), AreaTransitionObjectSize)) return true;
        if (!StillActive()) return true;

        ulong targetInstance;
        lock (portal)
        {
            if (portal.InFlight || portal.UsesLeft is <= 0) return true;
            portal.InFlight = true;
            targetInstance = portal.ResolvedInstance;
        }

        bool spent = false;
        try
        {
            ushort destArea = portal.TargetArea;
            bool newInstance = targetInstance == 0 && portal.Options.NewInstance;
            (int X, int Y)? arriveAt = portal.Options.ArriveAt;
            if (targetInstance != 0 && await AreaInstances.Gone(player, destArea, targetInstance))
            {
                CustomReturnOrigins.TryRemove((destArea, targetInstance), out _);
                if (AreaInstances.RecreatedOnEntry(destArea))
                {
                    targetInstance = 0;
                    newInstance = false;
                }
                else if (portal.IsReturnPortal)
                {
                    (destArea, targetInstance) = ResolveReturnWorldArea(player, null, null);
                    newInstance = false;
                    arriveAt = null;
                }
                else if (portal.Options.NewInstance && portal.Map is not null)
                {
                    // A persistent authored portal (the ElderPortal) opens a fresh arena instance when the old one expired.
                    targetInstance = 0;
                    newInstance = true;
                }
                else
                {
                    await Send(player, InstanceChat.ChatLine("The instance does not exist."), "0x0017 custom portal instance expired");
                    await RemoveCustomPortal(player, portal.Id);
                    return true;
                }
            }
            if (!PlayerActionCurrent(player, action) || player.PendingTransfer is not null) return true;

            ushort originArea = player.Layout.Hash;
            ulong originInstance = player.InstanceNumber;
            int originX = portal.X, originY = portal.Y;
            var transfer = new PendingTransfer(destArea, targetInstance, newInstance, ArriveAt: arriveAt)
            {
                TransitionType = InstanceTransfer.TransitionMapPortal,
                Map = portal.Map,
                Done = response =>
                {
                    if (!response.Ok || response.Instance == 0) return;
                    lock (portal)
                    {
                        if (targetInstance == 0 || portal.ResolvedInstance == 0)
                            portal.ResolvedInstance = response.Instance;
                        if (portal.UsesLeft is int left && left > 0)
                        {
                            portal.UsesLeft = left - 1;
                            spent = portal.UsesLeft == 0;
                        }
                    }
                    if (portal.Options.SpawnReturnPortal)
                        RecordCustomReturnOrigin(destArea, response.Instance,
                            originArea, originInstance, originX, originY, portal.Options.Owner, portal.Options.Variation);
                },
            };
            await ChangeArea(player, transfer, $"custom portal to 0x{destArea:x4}");
        }
        finally
        {
            lock (portal) portal.InFlight = false;
        }
        if (spent) await RemoveCustomPortal(player, portal.Id);
        return true;
    }

    static async Task<uint?> SpawnSharedCustomPortalCore(Player driver, InstanceState instance, int x, int y,
        ushort targetArea, PortalOptions options, bool isReturnPortal, bool listed)
    {
        if (driver.Closed || driver.LeavingArea || targetArea == 0 || !ReferenceEquals(driver.Instance, instance)) return null;
        var opts = options;
        var (px, py) = driver.Layout.Walkable?.Invoke(x, y) == false ? driver.Layout.Near((x, y)) : (x, y);
        uint id = instance.World.TakeObjectId();
        var portal = new CustomPortal(id, px, py, targetArea, opts, isReturnPortal) { Listed = listed };
        SharedCustomPortals.GetOrCreateValue(instance)[id] = portal;
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        bool sent;
        try
        {
            sent = await SendWorldCreate(driver, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(MapPortalObject.MetadataPath),
                    new MapPortalObject(px, py, -1, MapPortalType, Open: 1, Rotation: driver.PortalRotationRadians).Blob()),
                $"0x02bb create shared custom portal 0x{id:x} at ({px}, {py}) -> 0x{targetArea:x4}", wake: true, awaitBirth: false);
        }
        catch
        {
            RemoveSharedCustomPortalRegistration(instance, id);
            throw;
        }
        finally { Program.ViewOf.Value = previousView; }
        if (!sent)
        {
            RemoveSharedCustomPortalRegistration(instance, id);
            return null;
        }
        if (listed)
        {
            var members = instance.PlayersExcept(0).Where(m => !m.Closed && !m.LeavingArea).ToList();
            if (!members.Contains(driver) && !driver.Closed && !driver.LeavingArea) members.Add(driver);
            foreach (var member in members)
                ListPortal(member, id, targetArea, "shared custom portal", MapPortalEntryMs,
                    owner: opts.Owner, variation: opts.Variation);
        }
        return id;
    }

    static void ReplaySharedCustomPortals(Player player)
    {
        if (player.Instance is not { } instance || !SharedCustomPortals.TryGetValue(instance, out var shared)) return;
        foreach (var portal in shared.Values)
            if (portal.Listed)
                ListPortal(player, portal.Id, portal.TargetArea, "shared custom portal", MapPortalEntryMs,
                    owner: portal.Options.Owner, variation: portal.Options.Variation);
    }

    /// <summary>Re-registers the shared portals of a reloaded module after a hot reload (the world objects were removed).</summary>
    internal static void CleanupSharedCustomPortalsOnUnload(InstanceState instance, GameArea? area)
    {
        if (SharedCustomPortals.TryGetValue(instance, out var shared))
        {
            foreach (uint id in shared.Keys.ToArray())
            {
                if (area is { } a) OnSharedPortalArea(a, ar => ar.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id)));
                shared.TryRemove(id, out _);
            }
        }
        instance.ContentState.TryRemove(CustomReturnPortalKey, out _);
    }

    internal static void RemoveSharedCustomPortalAt(InstanceState instance, GameArea? area, uint id)
    {
        RemoveSharedCustomPortalRegistration(instance, id);
        if (area is { } a) OnSharedPortalArea(a, ar => ar.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id)));
        if (instance.ContentState.TryGetValue(CustomReturnPortalKey, out var stored) && stored == id.ToString())
            instance.ContentState.TryRemove(CustomReturnPortalKey, out _);
    }

    static void OnSharedPortalArea(GameArea area, Action<GameArea> cleanup)
    {
        if (area.Driven && !area.Owned) area.Defer(cleanup);
        else if (area.Owned) cleanup(area);
    }

    /// <summary>Spawns an automatic return portal when entering an instance opened with <see cref="PortalOptions.SpawnReturnPortal"/>.</summary>
    public static Task SpawnCustomReturnPortal(Player player) => EnsureCustomReturnPortal(player, listExisting: true);

    internal static async Task EnsureCustomReturnPortal(Player player, bool listExisting)
    {
        if (player.Instance is not { } instance || player.InstanceNumber == 0) return;
        if (listExisting) ReplaySharedCustomPortals(player);
        CustomReturnOrigin? origin = null;
        if (CustomReturnOrigins.TryGetValue((player.Layout.Hash, player.InstanceNumber), out var recorded)) origin = recorded;
        else if (instance.ContentState.TryGetValue(CustomReturnOriginKey, out var saved))
            origin = ParseCustomReturnOrigin(saved);
        if (origin is null) return;
        CustomReturnInstanceKeys.GetValue(instance, _ => new CustomReturnKey(player.Layout.Hash, player.InstanceNumber));
        if (!origin.PlaceEntrancePortal) return;
        instance.ContentState[CustomReturnOriginKey] = SaveCustomReturnOrigin(origin);
        if (SharedCustomPortals.TryGetValue(instance, out var shared)
            && shared.Values.Any(p => p.IsReturnPortal)) return;
        var (x, y) = player.Layout.Near((player.Layout.SpawnX, player.Layout.SpawnY));
        var opts = new PortalOptions(
            TargetInstance: origin.Instance,
            NewInstance: false,
            ArriveAt: (origin.X, origin.Y),
            UsesLeft: null,
            SpawnReturnPortal: false,
            Owner: origin.Owner,
            Variation: origin.Variation);
        if (await SpawnSharedCustomPortalCore(player, instance, x, y, origin.Area, opts, isReturnPortal: true, listed: true) is uint id)
            instance.ContentState[CustomReturnPortalKey] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // One 0x8f without a device for every portal of SinglePortals that still stands, each with the worn portal effect.
    // With an id, only while that portal stands. False when nothing was sent.
    static async Task<bool> SendSinglePortals(Player player, string why, uint only = 0)
    {
        if (player.Closed || !SinglePortals.TryGetValue(player, out var portals)) return false;
        bool Stands(uint id)
        {
            if (player.ReturnPortal?.Id == id || player.BackPortal?.Id == id || HasCustomPortal(player, id)) return true;
            lock (player.PeerPortals) return player.PeerPortals.ContainsKey(id);
        }
        foreach (uint gone in portals.Keys.Where(id => !Stands(id)).ToList()) portals.TryRemove(gone, out _);
        if (portals.IsEmpty || (only != 0 && !portals.ContainsKey(only))) return false;
        var list = portals.OrderBy(p => p.Key)
            .Select(p => SinglePortalEntry(player, p.Key, p.Value.Area, p.Value.Owner, p.Value.Variation)).ToList();
        await Send(player, InstanceMapDevice.Portals(0, list),
            $"0x008f {string.Join(", ", list.Select(p => $"portal 0x{p.ObjectId:x} leads to 0x{p.Area:x4}"))} (variation {string.Join(", ", list.Select(p => p.Variation))}; {why})");
        return true;
    }

    // SÃ¢â€ ’C 0x8f: the device's portals and where they lead (21-hideouts.md Ã‚§5). Without it the client never draws them; a
    // portal listed with area 0 (one just taken) closes.
    public static Task SendMapPortals(Player player, uint deviceId, ushort area, uint closed = 0) =>
        SendMapPortals(player, deviceId, area, closed, justOpened: false);

    public static async Task SendMapPortals(Player player, uint deviceId, ushort area, uint closed, bool justOpened)
    {
        byte style = player.MapPortalStyle;
        List<(uint Id, int Index)> ids;
        MapDevice.OpenMap? run;
        lock (player.MapPortals)
        {
            ids = [.. player.MapPortals.OrderBy(p => p.Key).Select(p => (p.Key, p.Value.Index))];
            run = player.MapPortalRun;
            area = run?.Area.Hash16 ?? area;
        }
        // The listing carries the run's remaining uses and original capacity independently of the listed portal objects:
        // single-portal devices list one portal while the run still has up to six uses.
        MapDevice.OpenMap? live = run is not null && MapDevice.OpenOf(run.Owner) is { } open && open.Run == run.Run ? open : run;
        byte? remainingUses = live is null ? null : (byte)Math.Clamp(live.PortalsLeft, 0, byte.MaxValue);
        byte? maxUses = live is null ? null : (byte)Math.Clamp(live.MaxPortals, 0, byte.MaxValue);
        byte kind = MapDeviceKindFor(player, deviceId);
        ushort shuffleSeed = run is null ? (ushort)0 : MapPortalSeed(run.Run);
        string owner = run?.Owner ?? CharacterName(player);
        var list = (closed == 0 ? [] : new List<InstanceMapDevice.Portal> { new(closed, 0) })
            .Concat(ids.Select(p => new InstanceMapDevice.Portal(p.Id, area, owner, style,
                run is null ? PortalVariation(player, p.Id) : MapPortalVariation(run, p.Index)))).ToList();
        byte areaLevel = (byte)Math.Clamp(run?.Area.Level ?? 0, 0, byte.MaxValue);
        await Send(player, InstanceMapDevice.Portals(deviceId, list, RunBossKilled(run), areaLevel,
                justOpened: justOpened, openPortals: remainingUses, maxUses: maxUses, shuffleSeed: shuffleSeed, kind2e: kind),
            $"0x008f map device 0x{deviceId:x} portals: {ids.Count} open to 0x{area:x4} (level {areaLevel}, kind {kind}, seed {shuffleSeed}, uses {remainingUses?.ToString() ?? "-"}/{maxUses?.ToString() ?? "-"}){(justOpened ? ", just opened" : "")}{(closed == 0 ? "" : $", 0x{closed:x} closed")}");
    }

    // Stable per-run seed in S→C 0x008f's u16 shuffle seed field (FNV-1a over the run Guid bytes).
    public static ushort MapPortalSeed(Guid run)
    {
        uint h = 2166136261u;
        foreach (byte b in run.ToByteArray()) { h ^= b; h *= 16777619u; }
        return (ushort)(h ^ (h >> 16));
    }

    // The active hideout device's MapDevices.dat row (+0x2e kind); 0 when no hideout doodad matches (town/campaign).
    static byte MapDeviceKindFor(Player player, uint deviceId)
    {
        if (deviceId == 0) return 0;
        lock (player.HideoutDoodads)
            if (player.HideoutDoodads.TryGetValue(deviceId, out var d))
                return HideoutCatalog.MapDeviceKind(d.Hash, d.Variation) ?? 0;
        return 0;
    }

    static ushort MapPortalVariation(MapDevice.OpenMap run, int index)
    {
        if (run.PortalVariation != 0) return run.PortalVariation;   // the recipe's own portal (MapDeviceRecipes)
        byte mode = CharacterSaves.Cosmetics(run.Owner).GetValueOrDefault(InstanceMicrotransactions.PortalSlot) is
            { Record: 0, Option: 1 or 2 } choice ? choice.Option : (byte)0;
        if (mode == 0 || Cosmetics.Portals.Count == 0) return CharacterSaves.PortalCosmetic(run.Owner);
        int seed = HashCode.Combine(run.Run, mode == 1 ? 0 : index);
        return (ushort)Cosmetics.Portals[(int)((uint)seed % (uint)Cosmetics.Portals.Count)].Index;
    }
}
