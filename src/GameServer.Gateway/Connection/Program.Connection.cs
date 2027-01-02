using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Accounts;
using GameServer.Storage;
using GameServer.Core.Diagnostics;
using WalkEstimator = GameServer.Core.World.WalkEstimator;

public partial class Program
{
    static readonly Lazy<PacketLogQueue> PacketSummaries = new(() => new(Console.WriteLine));
    /// <summary>Optional hook supplying the initial monster types to register via S→C 0x0020 (preload=0) immediately
    /// before S→C 0x001d AreaInstance, avoiding main-thread hitches when packs spawn.</summary>
    public static Func<Player, byte, IReadOnlyList<(ushort Row, byte Level)>>? PreloadMonsterTypes;
    /// <summary>Optional hook supplying static object type hashes (v1) and ArchnemesisMods Mods.HASH16 rows (v4) to
    /// preload in S→C 0x001d AreaInstance.</summary>
    public static Func<Player, byte, (IReadOnlyList<uint> ObjectTypes, IReadOnlyList<ushort> Mods)>? AreaPreloads;
    /// <summary>Optional hook supplying active area environment overrides (optc8) to include in S→C 0x001d AreaInstance
    /// so active overrides survive area re-entry and party join.</summary>
    public static Func<Player, IReadOnlyList<(ushort Row, byte Slot, float Seconds)>>? AreaEnvironmentOverrides;

    public static string CharacterName(Player player) => string.IsNullOrEmpty(player.Character.Name) ? "Exile" : player.Character.Name;

    /// <summary>The online character (or account) a player means by the name typed: <see cref="Saves.TypedName"/>. Call
    /// it before taking a lock, since telling a pair apart reads the database.</summary>
    public static string OnlineName(string typed, bool orAccount = false)
    {
        var online = InGame.Select(p => p.Key).Where(c => c.Listed && !c.Closed);
        var known = online.Select(c => (string?)CharacterName(c));
        return Saves.TypedName(typed, orAccount ? known.Concat(online.Select(c => c.Character.Account)) : known,
            orAccount);
    }

    // Set while a projectile's output is sent: false drops it (Send).
    public static readonly AsyncLocal<Func<bool>?> ProjectileOutputGuard = new();

    /// <summary>The player whose work this is: set by their handlers (Handle) and the loops and tasks run as theirs,
    /// and flows into what those start. What a player causes in the area can name them as its source by it (a monster's
    /// ailment); the area's own systems run with none.</summary>
    public static readonly AsyncLocal<Player?> ActingPlayer = new();

    public static void SaveUnsavedProgressNow(string? why)
    {
        try
        {
            HardcoreDeathPersistence.RetryPending(Saves.Db);
            CharacterSaves.SaveExperience();
            PlayerInventories.SaveAllUnsaved();
            foreach (var subscriber in GameEvents.BeforeSaveFlush.Snapshot)
                GameEventOwners.Guard(subscriber.Owner, nameof(GameEvents.BeforeSaveFlush), subscriber.Run);
            Saves.FlushAll();
            if (why is not null) Console.WriteLine($"[gateway] unsaved progress saved ({why})");
        }
        catch (Exception e)
        {
            // Kept in memory: the next save tries again.
            Console.WriteLine($"[gateway] unsaved progress not saved{(why is null ? "" : $" ({why})")}: {ServerLog.Describe(e)}");
        }
    }

    /// <summary>Runs a non-blocking background loop that checkpoints only dirty pinned saves to SQLite every
    /// <paramref name="interval"/> without unpinning sessions or touching the area frame loops.</summary>
    public static async Task RunPeriodicSaveCheckpointsAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        if (interval <= TimeSpan.Zero) return;
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                CheckpointDirtyProgress();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    static void CheckpointDirtyProgress()
    {
        if (!Saves.IsOpen) return;
        try
        {
            HardcoreDeathPersistence.RetryPending(Saves.Db);
            CharacterSaves.SaveExperience();
            PlayerInventories.SaveAllUnsaved();
            Saves.FlushDirty();
        }
        catch (Exception e)
        {
            // Kept in memory: the next checkpoint, area leave, or shutdown tries again.
            Console.WriteLine($"[gateway] periodic save checkpoint failed: {ServerLog.Describe(e)}");
        }
    }

    public static string? FindUp(string relative)
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, relative))) return Path.Combine(dir.FullName, relative);
        return null;
    }

    /// <summary>The destination instance's resolved area rules, playable seed and layout: prepared during a transfer
    /// while the client displays "Entering &lt;area&gt;", then reused when the client connects during its loading screen.</summary>
    public sealed record PreparedArea(InstanceState Instance, MapDevice.Run? Map, byte AreaLevel,
        IReadOnlyDictionary<uint, int> AreaStats, int LeagueCategory,
        IReadOnlyList<(ushort Plugin, byte[] State)> PluginStates, uint Seed, AreaLayout Layout,
        IReadOnlyDictionary<uint, int>? AreaDisplayStats = null, bool HardMode = false);

    /// <summary>Prepares the destination instance's map, area stats, league category, terrain plugin states, playable
    /// seed and generated layout before S→C 0x27 opens the client's loading screen.</summary>
    public static PreparedArea PrepareTransferArea(ulong instanceId, long created, string? soloOwner, uint ticket,
        ushort areaHash, uint authSeed, string characterName, string? league, string? leagueForm) =>
        PrepareInstanceArea(Instances.Prepare(instanceId, created, soloOwner), ticket, areaHash, instanceId, authSeed,
            characterName, league, leagueForm);

    /// <summary>Resolves or reuses the area rules, playable seed and layout for <paramref name="instance"/>.</summary>
    public static PreparedArea PrepareInstanceArea(InstanceState instance, uint ticket, ushort areaHash, ulong instanceId,
        uint authSeed, string characterName, string? league, string? leagueForm)
    {
        var map = MapDevice.Admit(instance, ticket, areaHash, instanceId);
        // An opened map's level goes in 0x1d (0: the client takes the area's WorldAreas level).
        byte areaLevel = map is { Area.Level: > 0 } ? (byte)Math.Clamp(map.Area.Level, 1, 100) : (byte)0;
        // The area stats the instance is played with (0x1d's first list, InstanceEvents.AreaStats): the client
        // generates its level with them, so the Gateway does too. Composed by the instance's first preparation.
        var areaLeague = ServerLeagues.Resolve(leagueForm, league, LeagueCatalog.Startup);
        var areaRequest = new AreaStatsRequest(characterName, league, areaHash, map) { Seed = authSeed, HardMode = areaLeague.HardMode };
        var areaStats = instance.AreaStats(() => InstanceEvents.ComposeAreaStats(areaLeague, areaRequest));
        var areaDisplayStats = instance.AreaDisplayStats(() => InstanceEvents.ComposeAreaDisplayStats(areaLeague, areaRequest));
        // The league content category (0x1d +0x28, InstanceEvents.LeagueCategory): the client picks the topology by it.
        int leagueCategory = instance.LeagueCategory(() => InstanceEvents.ComposeLeagueCategory(areaLeague, areaRequest));
        // The terrain plugin states (0x1d extra data, InstanceEvents.TerrainPluginStates), which a plugin builds its part
        // of the level from. A Labyrinth room's extra data is its node, so it gets none.
        var pluginStates = LabyrinthDay.DifficultyOf(AreaLayouts.IdOf(areaHash)) is not null ? []
            : instance.TerrainPluginStates(() => InstanceEvents.ComposeTerrainPluginStates(areaLeague,
                areaRequest with { Seed = authSeed, HardMode = areaLeague.HardMode, AreaStats = areaStats }));
        // The client generates the area at the seed, level, stats, category, plugin states and HardMode flag of 0x1d: a
        // seed the Gateway can generate too. Cached on the instance so a transfer that pre-generated it while the client
        // showed "Entering <area>" hands the finished layout straight to HandleAsync without regenerating on the loading
        // screen.
        var (seed, layout) = instance.PreparedLayout(authSeed, areaLevel, () =>
        {
            uint playable = AreaLayouts.PlayableSeed(areaHash, authSeed, areaLevel, instance.LevelStats(areaStats),
                leagueCategory, pluginStates, areaLeague.HardMode);
            return (playable, AreaLayouts.For(areaHash, playable));
        }, knownSeed => AreaLayouts.For(areaHash, knownSeed), Instances.Now);
        return new(instance, map, areaLevel, areaStats, leagueCategory, pluginStates, seed, layout, areaDisplayStats,
            areaLeague.HardMode);
    }

    public static async Task HandleAsync(TcpClient client, InstanceKeyring keyring)
    {
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        // Nagle off: it would hold a small 0x1c back until the previous write is acknowledged (up to ~200 ms, issue #46).
        client.NoDelay = true;
        Console.WriteLine($"[gateway] CONNECT {remote} at {DateTime.Now:HH:mm:ss.fff}");
        long total = 0;
        uint ticket = 0;
        Player? left = null;
        AreaFrames? attached = null;
        InstanceState? entered = null;
        bool prepared = false;
        bool timerAcquired = false;
        (string Character, string? Account, string? League)? pinnedSession = null;
        long connectedAt = Stopwatch.GetTimestamp();
        string? reason = null;   // why the connection ended, for the DISCONNECT line
        bool vanished = false;   // the client closed it outside an area change or exit
        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var buffer = new byte[8192];
                var pending = new List<byte>();
                InstanceOpening? opening = null;
                using (var handshakeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    try
                    {
                        while (opening is null)
                        {
                            int n = await stream.ReadAsync(buffer, handshakeTimeout.Token);
                            if (n == 0) return;
                            total += n;
                            if (pending.Count + n > InstanceProtocol.MaxClientCarryBytes)
                            {
                                reason = $"opening exceeded {InstanceProtocol.MaxClientCarryBytes} bytes";
                                Console.WriteLine($"[gateway] {remote} opening exceeded {InstanceProtocol.MaxClientCarryBytes} bytes; closing");
                                return;
                            }
                            pending.AddRange(buffer.AsSpan(0, n));
                            opening = InstanceProtocol.TryReadOpening(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending));
                        }
                    }
                    catch (OperationCanceledException) when (handshakeTimeout.IsCancellationRequested)
                    {
                        reason = "opening handshake timed out";
                        Console.WriteLine($"[gateway] {remote} opening handshake timed out; closing");
                        return;
                    }
                }
                if (GameLogicOrNull is null)
                {
                    Console.WriteLine($"[gateway] {remote} the game module is not loaded; connection refused");
                    return;
                }
                Console.WriteLine($"[gateway] {remote} opening: ticket=0x{opening.Ticket:x8} digest={Convert.ToHexString(opening.Digest)} " +
                                  $"address=0x{opening.Address:x8} u32={opening.U32_128} realm=0x{opening.Realm:x2} flag={opening.Flag}");
                if (!InstanceProtocol.VerifyOpeningDigest(opening, keyring.Data8(opening.Ticket), DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                {
                    Console.WriteLine($"[gateway] {remote} opening digest mismatch for ticket 0x{opening.Ticket:x8}; connection refused");
                    return;
                }
                ticket = opening.Ticket;

                // Which area and instance this ticket was issued for (Auth's instance registry).
                var resolved = await InstanceControl.CallAsync(new ControlRequest { Op = "resolve", Ticket = ticket });
                if (!resolved.Ok || string.IsNullOrEmpty(resolved.Character))
                {
                    // Without the character, its progress would go to another save: refuse instead.
                    Console.WriteLine($"[gateway] {remote} resolve failed ({resolved.Error ?? "no character"}); connection refused");
                    return;
                }
                // A prior lethal write may have failed while Auth still saw the source HC league. Retry it before any
                // world state is sent, then independently reject that now-stale ticket. Normal saves never revive HC.
                HardcoreDeathPersistence.RetryPendingCharacter(Saves.Db, resolved.CharacterId);
                var canonicalCharacter = new SqliteAccountStore(Saves.Db).FindCharacter(resolved.Character);
                if (canonicalCharacter is null ||
                    CharacterBuildImports.IsApplying(canonicalCharacter.Id) ||
                    !HardcoreDeathRules.TicketMatches(canonicalCharacter, resolved.CharacterId, resolved.League))
                {
                    Console.WriteLine($"[gateway] {remote} character is dead or its league changed; connection refused");
                    // resolve redeemed the ticket and put the character in the instance: leaving it is what expires the
                    // instance and lets the character be renamed, deleted or migrated again.
                    await InstanceControl.CallAsync(new ControlRequest { Op = "leave", Ticket = ticket });
                    return;
                }
                ushort areaHash = resolved.Area;
                ulong instanceId = resolved.Instance;
                var instance = Instances.Enter(instanceId, resolved.Created, resolved.Ssf ? resolved.CharacterId?.ToString("N") : null);
                entered = instance;
                string characterName = string.IsNullOrEmpty(resolved.Character) ? "Exile" : resolved.Character;
                // The instance caches the first hook results, including empty lists.
                await ServerModules.WaitForReloadAsync();
                var preparedArea = PrepareInstanceArea(instance, ticket, areaHash, instanceId, resolved.Seed,
                    characterName, resolved.League, resolved.LeagueForm);
                byte areaLevel = preparedArea.AreaLevel;
                var areaStats = preparedArea.AreaStats;
                int leagueCategory = preparedArea.LeagueCategory;
                var pluginStates = preparedArea.PluginStates;
                uint seed = preparedArea.Seed;
                var layout = preparedArea.Layout;
                Console.WriteLine($"[gateway] {remote} ticket 0x{ticket:x8}: {resolved.Character ?? "?"} → instance {instanceId}, {layout.Describe()}");

                ConnectionCiphers ciphers = keyring.Ciphers(opening.Ticket);
                await stream.WriteAsync(InstanceProtocol.StartEncryption());
                Console.WriteLine($"[gateway] {remote} => 0x0011 (start encryption)");

                // Anything after the opening was already encrypted by the client.
                var player = new Player(layout, ticket, seed) { Character = { Name = resolved.Character, Id = resolved.CharacterId, CosmeticPortalVariation = resolved.Character is { Length: > 0 } savedCharacter ? CharacterSaves.PortalCosmetic(savedCharacter) : (ushort)0, PortraitFrame = resolved.PortraitFrame, Account = resolved.Account, League = resolved.League, Hardcore = resolved.Hardcore, Ssf = resolved.Ssf, LeagueForm = resolved.LeagueForm, LastTown = resolved.LastTown, ClassRow = Skills.RowOfClass(resolved.Class) }, InstanceOwner = resolved.InstanceOwner, CameFrom = AreaLayouts.CameFrom.TryRemove(ticket, out var from) ? from : null, ArrivalEntrance = AreaLayouts.ArrivalEntrances.TryRemove(ticket, out var entrance) ? entrance : null, Instance = instance, InstanceNumber = instanceId, InstanceCreated = resolved.Created, Pools = CharacterStats.For(Skills.ClassFor(Skills.RowOfClass(resolved.Class)), resolved.Level) };
                player.Connection.Session = new(remote, stream, ciphers) { Hnc = new HncSender(keyring.Key(opening.Ticket)), Keyring = keyring };
                ConnectionMetrics.Add(ciphers, player.Connection.Performance);
                PacketHistories.Add(ciphers, player.Connection.Session.Packets);
                // Another connection's requests (a trade, a party invite) reach this client through its own send gate, and
                // a rule that takes this connection over (AdmittingAsync) can tell it why before it is prepared.
                player.Connection.Outbox = (bytes, log) => Send(remote, stream, ciphers, bytes, log);
                using var reading = new CancellationTokenSource();
                byte[] rest = [.. pending.Skip(InstanceProtocol.OpeningLength)];
                if (MergedContentSnapshot.Current is { HasGameplayContent: true })
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        reason = await LeceHandshake.AdmitAsync(player, stream, rest, timeout.Token);
                    }
                    catch
                    {
                        Client.Release(player);
                        PlayersByCiphers.Remove(ciphers);
                        player.Connection.Ended.TrySetResult();
                        throw;
                    }
                    if (player.Connection.Session.Carry.Length > rest.Length)
                        total += player.Connection.Session.Carry.Length - rest.Length;
                    if (reason is not null)
                    {
                        Console.WriteLine($"[gateway] {remote} content refused: {reason}");
                        try
                        {
                            // Before S→C 0x001d the client has no in-game chat HUD (LoadingState FUN_140d54c50);
                            // S→C 0x0026 Disconnect delivers the refusal message directly to its disconnect UI and log.
                            await Send(remote, stream, ciphers,
                                InstanceProtocol.Disconnect(InstanceProtocol.DisconnectErrorCode, reason),
                                "0x0026 content refused");
                        }
                        catch (Exception) { /* client may have already closed */ }
                        Client.Release(player);
                        PlayersByCiphers.Remove(ciphers);
                        player.Connection.Ended.TrySetResult();
                        goto Cleanup;
                    }
                    rest = []; // Already decrypted. OnClientData drains the buffered frames after admission.
                }
                // Only an admitted connection can own game state that needs Logic.Save or Logic.Left at cleanup.
                left = player;
                // From here the connection is in the area: everything it does to the game runs in the area's frames
                // (AreaFrames), its messages too. The read loop answers ticks; the rest waits in the inbox for the frame's
                // input phase (ClientInbox, issue #46).
                var inbox = new ClientInbox(player.Connection.Performance);
                player.Connection.Inbox = inbox;
                var frames = player.Frames;
                WindowsTimerResolution.Acquire();
                timerAcquired = true;
                frames.Attach(player, inbox, reading);
                attached = frames;
                // A rule may end the connection this one replaces first (one connection per character, AdmittingAsync):
                // this connection's character is loaded only after that.
                // Closed: a third login of the character ended this one while it waited for the first.
                bool admitted = await frames.Run(async () =>
                {
                await ServerModules.WaitForReloadAsync(reading.Token);
                if (!await Logic.AdmittingAsync(player) || player.Closed) return false;
                await ServerModules.WaitForReloadAsync(reading.Token);
                if (player.Closed) return false;
                Logic.Admitting(player);
                player.Commands = Commands(player);
                HotReload.Register(player);
                InGame[player] = 0;
                player.ArriveAtWaypoint = WaypointArrivals.TryRemove(ticket, out _) || HideoutCatalog.ByArea(layout.Hash) is not null;
                player.LoggedIn = !TakeTransferTicket(ticket);
                player.ArriveAt = SpotArrivals.TryRemove(ticket, out var spot) ? spot
                    : TakeArrivalKind(ticket) is byte arrivalKind ? GameEvents.ResolveArrivalSpot(player, arrivalKind) : null;
                string pinnedName = CharacterName(player);
                Saves.PinSession(pinnedName, player.Character.Account, player.Character.League);
                pinnedSession = (pinnedName, player.Character.Account, player.Character.League);
                int level = Logic.PrepareCharacter(player, resolved.Level);
                prepared = true;
                byte requestAreaLevel = areaLevel;
                var layoutBeforeHeader = player.Layout;
                var moduleHeader = MergeAreaHeaders(player);
                bool headerReplacedLayout = !ReferenceEquals(player.Layout, layoutBeforeHeader);
                if (headerReplacedLayout) layout = player.Layout;
                byte headerLevel = moduleHeader?.Level ?? areaLevel;
                bool levelChanged = headerLevel > 0 && headerLevel != areaLevel;
                areaLevel = headerLevel;
                // A room of today's Labyrinth names its node (LabyrinthDay): the client then builds the day's layout and
                // applies the room's overrides and secrets, as the server's own generation of it does (ServerLevels).
                var labyrinthNode = moduleHeader?.Terrain is null ? LabyrinthDay.NodeFor(layout.Id, seed) : null;
                // The plaza's door is shut whenever someone comes: each run is chosen at its device again.
                if (layout.Id == LabyrinthDay.Plaza) player.Instance.ClearState(LabyrinthDay.PlazaDoorOpen);
                // A module's own extra data (Delve's) takes the place of the plugin states: the instance and the server's
                // level drop them too, so both sides build the level without them.
                bool droppedPluginStates = false;
                if (pluginStates.Count > 0 && moduleHeader?.Terrain is not null)
                {
                    Console.WriteLine($"[gateway] {remote} {layout.Id}: the module's extra data is sent in place of the terrain plugin states");
                    instance.DropTerrainPluginStates();
                    ServerLevels.PlayWithoutPluginStates(layout.Id, seed);
                    pluginStates = [];
                    droppedPluginStates = true;
                }
                // Refresh player.Layout when AreaHeader dropped plugin states, changed the area level sent in 0x1d,
                // or replaced player.Layout directly (e.g. DelveRoutes.MineHeader), keeping the original requestAreaLevel key
                // so party joins and re-entries into Simulacrum/Delve still hit the cache instead of advancing the seed.
                if (droppedPluginStates || levelChanged)
                {
                    if (levelChanged) ServerLevels.PlayAtLevel(layout.Id, seed, areaLevel);
                    layout = AreaLayouts.For(areaHash, seed);
                    instance.UpdatePreparedLayout(resolved.Seed, requestAreaLevel, seed, layout, Instances.Now);
                    player.Use(layout);
                }
                else if (headerReplacedLayout)
                {
                    instance.UpdatePreparedLayout(resolved.Seed, requestAreaLevel, seed, layout, Instances.Now);
                }
                byte[]? terrainData = moduleHeader?.Terrain ?? (labyrinthNode is not null ? LabyrinthDay.ExtraData(labyrinthNode)
                    : pluginStates.Count > 0 ? InstanceProtocol.TerrainPluginStates(pluginStates) : null);
                AreaLayouts.Announce(layout, seed, moduleHeader?.Terrain);
                // A map area always carries the level it is played at, as the official does: over every first message
                // of the decoded captures, an area whose level comes from the item that opens it carries it, while
                // every campaign zone, town, hideout and league hub carries 0 and lets the client take the WorldAreas
                // level. WorldAreas.IsMapArea is the client's own flag for the first set, so a map entered without a
                // device open — a dev goto, a second entry into the same instance — carries the level the Gateway
                // generated the layout at instead of 0.
                if (areaLevel == 0 && ServerLevels.IsMapArea(layout.Id))
                    areaLevel = (byte)Math.Clamp(ServerLevels.PlayedLevel(layout.Id, seed), 1, 100);
                var rules = GameEvents.AreaRulesets(player);
                bool guildHideout = HideoutCatalog.ByArea(areaHash) is not null
                    && player.InstanceOwner?.StartsWith("guild:", StringComparison.OrdinalIgnoreCase) == true;
                var preloadObjects = new List<uint>();
                var seenPreloadObjects = new HashSet<uint>();
                foreach (uint hash in player.Area.PreloadedObjectTypes.Keys)
                    if (hash != 0 && seenPreloadObjects.Add(hash))
                    {
                        preloadObjects.Add(hash);
                        player.Connection.PreloadedObjectTypes.TryAdd(hash, 0);
                    }
                IReadOnlyList<ushort>? preloadMods = null;
                if (Volatile.Read(ref AreaPreloads) is { } areaPreloadHook)
                {
                    var (extraObjects, mods) = areaPreloadHook(player, areaLevel);
                    foreach (uint hash in extraObjects)
                        if (hash != 0 && seenPreloadObjects.Add(hash))
                        {
                            preloadObjects.Add(hash);
                            player.Area.PreloadedObjectTypes.TryAdd(hash, 0);
                            player.Connection.PreloadedObjectTypes.TryAdd(hash, 0);
                        }
                    if (mods.Count > 0) preloadMods = mods;
                }
                var envOverrides = Volatile.Read(ref AreaEnvironmentOverrides)?.Invoke(player);
                var area = new AreaInstance(InstanceId: (uint)instanceId, AreaHash: areaHash, Seed: seed, Level: areaLevel,
                    Text: resolved.League ?? "", LeagueStats: InstanceEvents.Merge(areaStats, Logic.AreaLeagueStats(player)),
                    TerrainData: terrainData, B20: UnownedHideout(player, areaHash) ? AreaInstance.UnownedHideoutKind : (byte)0,
                    AchievementSets: moduleHeader?.AchievementSets, B28: (byte)leagueCategory,
                    GuildHideout: guildHideout,
                    ReturnAreaHash: player.ReturnAreaHash,
                    DisplayStats: preparedArea.AreaDisplayStats, Rulesets: rules.Rows, PreloadGroups: rules.PreloadGroups,
                    HardMode: preparedArea.HardMode)
                {
                    PreloadObjectTypes = preloadObjects.Count > 0 ? preloadObjects : null,
                    PreloadMods = preloadMods,
                    EnvironmentOverrides = envOverrides is { Count: > 0 } ? envOverrides : null,
                    GroupedStats = moduleHeader?.GroupedStats,
                };
                // Register known area monster types (preload=0) immediately before S→C 0x001d, matching retail's
                // 0x0011 → 0x0020 → 0x001d sequence so types are ready during area generation without spawn hitches.
                // Track sent types per connection (SentMonsterTypes) so re-entering and party-joining clients receive
                // all existing types here and any types added before JoinArea in their first frame.
                var initialTypes = new List<(ushort Row, byte Level)>();
                lock (player.Area.MonsterTypes)
                {
                    foreach (var (row, mLevel) in player.Area.MonsterTypes)
                        if (player.Connection.SentMonsterTypes.TryAdd(((ushort)row, mLevel), 0))
                            initialTypes.Add(((ushort)row, mLevel));
                }
                if (Volatile.Read(ref PreloadMonsterTypes) is { } preloadHook)
                {
                    var hookTypes = preloadHook(player, areaLevel);
                    lock (player.Area.MonsterTypes)
                    {
                        bool soleJoiner = true;
                        foreach (var other in player.Frames.Players())
                            if (!ReferenceEquals(other, player) && !other.Closed && !other.LeavingArea)
                            {
                                soleJoiner = false;
                                break;
                            }
                        foreach (var (row, mLevel) in hookTypes)
                        {
                            // Only seed shared Area.MonsterTypes when no peer is already in the area; otherwise a
                            // preloaded variety not yet sent to existing peers would skip their 0x0020 on spawn.
                            if (soleJoiner) player.Area.MonsterTypes.Add((row, mLevel));
                            if (player.Connection.SentMonsterTypes.TryAdd((row, mLevel), 0))
                                initialTypes.Add((row, mLevel));
                        }
                    }
                }
                await Send(remote, stream, ciphers, InstanceEntities.MonsterTypes(initialTypes, preload: 0),
                    $"0x0020 initial monster types ({initialTypes.Count}, preload=0)");
                await Send(remote, stream, ciphers, area.Encode(), $"0x001d {area}; {areaStats.Count} area stat(s); ascendancy family {player.Character.MainAscendancy.Selection?.Family.Name()}" +
                    (labyrinthNode is null ? "" : $"; labyrinth day {labyrinthNode.Seed} node {labyrinthNode.Row} difficulty {labyrinthNode.Difficulty}") +
                    string.Concat(pluginStates.Select(p => $"; plugin {p.Plugin} state {Convert.ToHexString(p.State)}")));
                await Logic.Entered(player, level, resolved.Level);
                // A Labyrinth run: the rooms been in, for the Labyrinth map (S→C 0x1cb); anywhere else it ends.
                if (resolved.Character is { Length: > 0 } runner)
                {
                    var progress = LabyrinthDay.Enter(runner, layout.Id, seed) ?? (labyrinthNode is null ? null : LabyrinthDay.Visit(labyrinthNode));
                    if (progress is not null)
                        await Send(remote, stream, ciphers, progress, $"0x01cb labyrinth progress: now node {labyrinthNode?.Row}");
                }
                return true;
                });
                if (!admitted)
                {
                    if (timerAcquired) { timerAcquired = false; WindowsTimerResolution.Release(); }
                    player.Connection.CloseReason ??= "the game rules refused the connection";
                    Console.WriteLine($"[gateway] {remote} connection refused by the rules");
                    reason = player.Connection.CloseReason;
                    // The rules claimed the character and the instance was entered before they refused: this connection
                    // still has to release both, or the next login waits for ever on its Ended and is refused, the
                    // instance never expires and its frame driver never stops.
                    goto Cleanup;
                }
                try
                {
                    if (rest.Length > 0 || player.Connection.Session.Carry.Length > 0)
                        await OnClientData(remote, stream, ciphers, rest, player, inbox, Stopwatch.GetTimestamp());
                    // Closed early by C→S 0x153 (exit to character selection) or a handler error: the handler task cancels
                    // the read, and leaving the loop closes the connection.
                    while (!player.Closed)
                    {
                        int n = await stream.ReadAsync(buffer, reading.Token);
                        if (n == 0)
                        {
                            // An area change closes it too; otherwise the client went away by itself: a crash (or a closed
                            // game), whose cause is usually in the last packets (PacketHistory).
                            vanished = !Volatile.Read(ref player.PendingCharacterSelectExit) && player.Connection.CloseReason is null
                                && !player.LeavingArea && player.PendingTransfer is null;
                            reason = player.Connection.CloseReason ?? (vanished
                                ? "the client closed the connection (no area change or exit: a client crash or a closed game?)"
                                : "the client closed the connection (area change)");
                            break;
                        }
                        total += n;
                        await OnClientData(remote, stream, ciphers, buffer.AsSpan(0, n).ToArray(), player, inbox, Stopwatch.GetTimestamp());
                        // A lost stream (ClientInbox.LostAfterUnframedReads) or input queue overflow: leaving the loop closes the connection.
                        if (player.Connection.Session.UnframedRun >= ClientInbox.LostAfterUnframedReads) { reason = player.Connection.CloseReason; break; }
                        if (inbox.Overflowed)
                        {
                            player.Connection.CloseReason ??= $"client input queue exceeded {ClientInbox.MaxPendingBatches} pending batches; closing";
                            reason = player.Connection.CloseReason;
                            break;
                        }
                    }
                    reason ??= player.Connection.CloseReason ?? "closed by the server";
                }
                catch (OperationCanceledException) when (reading.IsCancellationRequested) { reason = player.Connection.CloseReason ?? "closed by the server"; }
                finally
                {
                    await frames.Run(() =>
                    {
                        player.Closed = true;
                        player.InvalidateIncomingHits();
                        try { Logic.Closing(player); }
                        catch (Exception e) { Console.WriteLine($"[gateway] {remote} closing failed: {ServerLog.Describe(e)}"); }
                    });
                    inbox.Complete();
                    inbox.DiscardPending();
                    // The batch it was on finishes first.
                    try { await frames.Handling(player); }
                    catch (Exception) { }
                    await frames.Run(async () =>
                    {
                    // An open trade ends with its owner: the other side gets its items back in view and the window closes.
                    // An area change already ran this for the player (ChangeArea, "left the area") and its removals are
                    // out: running it again with the connection's end would send every other client of the instance a
                    // second 0x02bd for the player and its minions.
                    if (!player.LeavingArea)
                    {
                        try { await GameEvents.RunPlayerLeaving(player, "disconnected"); }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                    }
                    if (player.BuildImport.Confirmed is { } build)
                    {
                        bool imported = false;
                        try
                        {
                            Logic.Save(player, prepared);
                            if (pinnedSession is { } buildPin)
                            {
                                pinnedSession = null;
                                Saves.UnpinAndFlushSession(buildPin.Character, buildPin.Account, buildPin.League);
                            }
                            Logic.Left(player);
                            player.BuildFinalized = true;
                            CharacterBuildImports.Apply(build);
                            imported = true;
                            Console.WriteLine($"[character-build] {CharacterName(player)}: committed {build.Class} level {build.Level}");
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine($"[character-build] {CharacterName(player)}: import failed: {e.Message}");
                            try { await player.Commands!.Reply("Build import failed: " + e.Message); }
                            catch (Exception send) when (send is IOException or ObjectDisposedException) { }
                        }
                        if (imported)
                        {
                            try { await player.Commands!.Reply("Build applied. Select your character again."); }
                            catch (Exception send) when (send is IOException or ObjectDisposedException) { }
                        }
                    }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            // A client leaving for another area often resets the connection instead of closing it; otherwise a reset
            // (IOException) is how a crashed client often looks from here, and its packets are the lead.
            if (left is { Closed: true, Connection.CloseReason: { } declared })
                reason = declared;   // the server ended it on purpose (another login took the character, a failed output)
            else if (ex is IOException && left is { } leaving && (leaving.LeavingArea || leaving.PendingTransfer is not null))
                reason = "the client reset the connection (area change)";
            else
            {
                reason = $"error: {ex.GetType().Name}: {ex.Message}";
                Console.WriteLine($"[gateway] {remote} error: {ServerLog.Describe(ex)}");
                left?.Connection.Session.Packets.Print(remote, "before the error");
            }
        }
        Cleanup:
        if (left is not null && vanished)
            left.Connection.Session.Packets.Print(remote, "before the client closed the connection");
        if (left is not null)
        {
            try
            {
                bool saved = true;
                void Leave()
                {
                    // The connection ends (a logout, an area change, a crash of the client): what waits in memory is saved now.
                    try
                    {
                        if (!left.BuildFinalized) Logic.Save(left, prepared);
                    }
                    catch (Exception e)
                    {
                        saved = false;
                        Console.WriteLine($"[gateway] {remote} unsaved progress not saved at disconnect (kept for the next save): {ServerLog.Describe(e)}");
                    }
                    if (pinnedSession is { } pin)
                    {
                        pinnedSession = null;
                        try { Saves.UnpinAndFlushSession(pin.Character, pin.Account, pin.League); }
                        catch (Exception e)
                        {
                            saved = false;
                            Console.WriteLine($"[gateway] {remote} session save flush failed at disconnect (kept for the next save): {ServerLog.Describe(e)}");
                        }
                    }
                    // What follows must run whatever the rules do, or the player stays in the instance.
                    try { if (!left.BuildFinalized) Logic.Left(left); }
                    catch (Exception e) { Console.WriteLine($"[gateway] {remote} leaving failed: {ServerLog.Describe(e)}"); }
                    left.Instance.Presence.RemovePlayerIfCurrent(left);
                    left.Instance.Ground.ReleaseOwner(left);
                }
                if (attached is not null) await attached.Run(Leave); else Leave();
                // The character has left the game with its save written (not an area change, whose next connection holds
                // it already). It is still listed in game here, so a login of it waits on Ended below. Not for a
                // connection that never loaded it (a refused login): another one may still hold the character.
                if (saved && prepared && !left.TransferAccepted)
                {
                    await GameEvents.RunCharacterAtRest(left);
                    string leftName = CharacterName(left);
                    if (!InGame.Keys.Any(other => !ReferenceEquals(other, left) && !other.Closed
                        && Saves.SaveNames.Equals(CharacterName(other), leftName)))
                    {
                        PlayerInventories.Invalidate(leftName);
                        CharacterEquipmentState.Replaced(leftName);
                    }
                }
                InGame.TryRemove(left, out _);
                ForgetCommands(left);
                Client.Release(left);
                Instances.Leave(left.Instance);
                CharacterBuildImports.Release(left);
            }
            finally
            {
                HotReload.Unregister(left);
                if (timerAcquired) { timerAcquired = false; WindowsTimerResolution.Release(); }
                if (pinnedSession is { } pin)
                {
                    pinnedSession = null;
                    try { Saves.UnpinAndFlushSession(pin.Character, pin.Account, pin.League); }
                    catch (Exception e) { Console.WriteLine($"[gateway] {remote} session save flush failed: {ServerLog.Describe(e)}"); }
                }
                left.RetirePlayerUpdates();
                left.RetireOwnedCombat();
                left.RetireResourceEffects();
                if (left.Connection.Session.Ciphers is { } leftCiphers) PlayersByCiphers.Remove(leftCiphers);
                attached?.Detach(left);
                // The connection has ended and its save is written: whoever ended it for another connection goes on. Set
                // whatever threw above, or that login (and every later one of the character) would wait for ever.
                left.Connection.Ended.TrySetResult();
            }
        }
        else if (entered is not null) Instances.Leave(entered);   // ended before its Player existed
        if (ticket != 0)
        {
            ArrivalKinds.TryRemove(ticket, out _);
            TransferTickets.TryRemove(ticket, out _);
            await InstanceControl.CallAsync(new ControlRequest { Op = "leave", Ticket = ticket });
        }
        string? dump = left is not null && PacketHistory.DumpFolder is { } folder
            ? left.Connection.Session.Packets.Dump(folder, remote, $"{remote} {CharacterName(left)} in {left.Layout.Id} seed {left.Seed}: {reason ?? "?"}")
            : null;
        Console.WriteLine($"[gateway] DISCONNECT {remote} total={total} after {Stopwatch.GetElapsedTime(connectedAt).TotalSeconds:0.0} s: " +
                          $"{reason ?? "?"}{(dump is null ? "" : $" (packets: {dump})")}");
    }

    // The read loop's part: decrypts one read, frames it (InstanceProtocol.SplitClientMessages), answers its 0x1b ticks with
    // 0x1c at once and queues the rest for the area's input phase (Handle). readAt is when the read completed: a tick answered more than
    // ClientInbox.SlowAfter later is logged.
    public static async Task OnClientData(string remote, NetworkStream stream, ConnectionCiphers ciphers, byte[] data, Player player,
        ClientInbox inbox, long readAt)
    {
        ciphers.Receive.Process(data);
        var session = player.Connection.Session;
        byte[] all = session.Carry.Length == 0 ? data : [.. session.Carry, .. data];
        var messages = InstanceProtocol.SplitClientMessages(all, out session.Carry, out byte[] unknown);
        if (session.Carry.Length > InstanceProtocol.MaxClientCarryBytes)
        {
            unknown = unknown.Length == 0 ? session.Carry : [.. unknown, .. session.Carry];
            session.Carry = [];
        }
        (ushort[] Predictive, ushort[] Lockstep)? mixed = null;
        foreach (var (id, bytes) in messages)
        {
            player.Connection.Session.Packets.Received(id, bytes);
            mixed ??= player.Connection.NotePacket(remote, id);
            // ServerTrace.Client: every C→S message in full, the 0x1b ticks too, to compare what clients send.
            if (ServerTrace.Client || ServerTrace.Packets && PacketHistory.Kept(sent: false, id))
                Console.WriteLine($"[packets] {remote} <= 0x{id:x4} {bytes.Length} B: {Convert.ToHexString(bytes)}");
            // Exit to Log In Screen (C→S 0x001a): the client sends 0x02cd + 0x001a and immediately calls shutdown(SD_SEND),
            // so EOF often arrives before AreaFrames dequeues ClientInbox and DiscardPending() would silently drop 0x001a.
            // Notify Auth to close the login socket immediately so LoginState::Enter lands on the Login Screen (not Character Select).
            if (id == InstanceProtocol.ExitToLoginId && Interlocked.Exchange(ref player.ExitToLoginHandled, 1) == 0)
            {
                Console.WriteLine($"[gateway] {remote} <= 0x001a exit to log in screen: closing login and instance connections");
                player.Connection.SetCloseReasonIfUnset("exit to log in screen (0x001a)");
                if (player.Ticket != 0)
                    await InstanceControl.CallAsync(new ControlRequest { Op = "logout", Ticket = player.Ticket });
                player.Closed = true;
            }
        }
        if (mixed is { } both) await ReportMixedModes(remote, stream, ciphers, both.Predictive, both.Lockstep);
        if (unknown.Length > 0) player.Connection.Session.Packets.Received(0xffff, unknown);   // bytes no known message frames ("unframed")
        player.Connection.Session.UnframedRun = ClientInbox.UnframedRun(player.Connection.Session.UnframedRun, messages.Count, unknown.Length);
        if (player.Connection.Session.UnframedRun == ClientInbox.LostAfterUnframedReads)
            player.Connection.CloseReason = $"the client's stream no longer decodes ({player.Connection.Session.UnframedRun} reads in a row framed nothing): closed, so the client can connect again";
        if (MoveTrace)
            foreach (var (id, bytes) in messages)
                // 0x18e click, 0x192 the held button's newest target, 0x193 retarget onto an object, 0x195 release:
                // a lockstep client's whole move input, beside the predictive 0x24/0x25/0x190/0x191.
                if (id is 0x0024 or 0x0025 or 0x018e or 0x0190 or 0x0191 or 0x0192 or 0x0193 or 0x0195)
                    Console.WriteLine($"[move-trace] qpc={readAt} recv 0x{id:x4} {Convert.ToHexString(bytes)}");
        foreach (var bytes in inbox.Post(messages, unknown, readAt))
        {
            long tick = ++player.Ticks;
            if ((tick - 1) % 50 == 0 && ServerTrace.Ticks) Console.WriteLine($"[gateway] {remote} <= 0x001b tick #{tick}: {Convert.ToHexString(bytes)} (answered with 0x001c)");
            if (player.Connection.WorldOutput.Started && !player.Paused && player.Connection.LockstepClient)
            {
                // Retail lockstep holds 0x001c until the frame flush (0x02b7), coalescing multiple ticks in one frame
                // into ackIndex = N - 1 and reporting real elapsed serverDelay (0..FrameMs).
                inbox.QueueFrameTick(readAt);
                continue;
            }
            // Before frames start, while paused, or in predictive mode: answer after prior batches complete, folding in
            // any frame-queued ticks left over from an active-to-paused transition.
            int count = 1 + inbox.DrainFrameTickCount(out long firstReadAt);
            inbox.DeferTick(async () =>
            {
                await SendPong(stream, ciphers, player.Connection.Session.Hnc!, inbox, ClientInbox.ServerDelayMs, count);
                var waited = Stopwatch.GetElapsedTime(firstReadAt != 0 ? firstReadAt : readAt);
                player.Connection.Performance.RecordMilliseconds(LatencyPhase.PongWait, waited.TotalMilliseconds);
                if (waited > ClientInbox.SlowAfter)
                    Console.WriteLine($"[gateway] {remote} slow tick #{tick}: 0x001c sent {waited.TotalMilliseconds:0} ms after the 0x001b was read");
            });
        }
    }

    // One batch of a connection's messages (every message but the ticks), handled in the area's input phase
    // (AreaFrames.Input), in order. A batch that runs longer than ClientInbox.SlowAfter is logged. An error or 0x153 closes
    // the connection by cancelling its read.
    public static async Task Handle(Player player, ClientInbox inbox, ClientInbox.Batch batch, CancellationTokenSource reading)
    {
        string remote = player.Connection.Session.Remote;
        ActingPlayer.Value = player;
        long start = Stopwatch.GetTimestamp();
        try { await Logic.OnClientMessages(batch.Messages, batch.Unknown, player, batch.ReadAt); }
        catch (Exception ex)
        {
            string ids = " handling " + string.Join(", ", batch.Messages.Select(m => $"0x{m.Id:x4}"));
            player.Connection.CloseReason = $"handler error{ids}: {ex.GetType().Name}: {ex.Message}";
            Console.WriteLine($"[gateway] {remote} error{ids}: {ServerLog.Describe(ex)}");
            if (ex is not (IOException or ObjectDisposedException)) player.Connection.Session.Packets.Print(remote, "before the handler error");
            reading.Cancel();
            return;
        }
        finally { inbox.Handled(); }
        player.Connection.Performance.Elapsed(LatencyPhase.Handler, start);
        foreach (var (id, _) in batch.Messages)
            if (id == GameServer.Core.Protocol.Instance.InstanceProtocol.AreaGeneratedId)
                player.Connection.Performance.AreaLoaded(remote, player.Layout.Id, start);
        player.Connection.Performance.MaybeLog(remote, inbox.PendingBatches);
        var took = Stopwatch.GetElapsedTime(start);
        if (took > ClientInbox.SlowAfter)
        {
            var ids = batch.Messages.Select(m => $"0x{m.Id:x4}").Concat(batch.Unknown.Length > 1 ? [$"unframed 0x{batch.Unknown[0] << 8 | batch.Unknown[1]:x4}"] : []);
            Console.WriteLine($"[gateway] {remote} slow handler: {string.Join(", ", ids)} took {took.TotalMilliseconds:0} ms (ticks answered meanwhile)");
        }
        if (player.Closed) reading.Cancel();
    }

    // Monster AI, one decision every MonsterAiCadence.StepMilliseconds of game time per connection (StartMonsterAi). A monster within its aggro range (MonsterVarieties MaxAgroRange, in
    // cells) of the player starts chasing: it walks (Move action 0x1ab, skill 0x2909; the client paths it) to its own cell
    // around the player (MonsterSurround), re-ordered when that cell has moved by 3+ cells. Beyond twice the range it gives up and stops.
    // Positions are the server's estimates (PlayerWalk at MonsterVarieties MovementSpeed cells/s).
    public static async Task WhilePaused(Player player)
    {
        while (player.Paused && !player.Closed) await Task.Delay(100);
    }

    // One sender at a time per connection: the Salsa20 keystream must be applied and written in the same order (the read
    // loop, the monster AI tick and the transfer timer all send).
    // `still`, when given, is checked inside the connection's send gate and drops the packet when false: a packet decided
    // before another task's packets were sent can check that it still applies (SendFlinch).
    // Projectile impacts commit their short locked damage mutation inside this gate before relocation.
    // A factory samples clock-sensitive state and constructs its packet after earlier sends; null sends nothing.
    /// <summary>Sees every message before it is encrypted and written (a test's or a tool's observer); it must copy what it keeps.</summary>
    /// <remarks>An immediate world batch for a server-driven player uses one observer for all its records.</remarks>
    public static Action<Player, byte[]>? Outgoing;
    /// <summary>The player each connection's ciphers send for (Player.Session), for <see cref="Outgoing"/>.</summary>
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionCiphers, Player> PlayersByCiphers = new();

    // How often a state sync that an update loop offers every 16-32 ms may take the send gate. The packets are
    // idempotent snapshots, so a skipped step publishes nothing lost, and the input handlers stop queueing behind them.
    public const double SyncPublishMilliseconds = 100;

    /// <summary>Sends to the player's client (<see cref="Send(string, NetworkStream, ConnectionCiphers, byte[], string?, Func{bool}?, Func{byte[]?}?, string?)"/>).</summary>
    /// A player made without a connection (Session.None: a tool's, a test's) has nobody to send to.
    public static Task Send(Player player, byte[] bytes, string? log,
        Func<bool>? still = null, Func<byte[]?>? atGate = null, string? sync = null) =>
        SendCore(player, bytes, log, still, atGate, sync);

    /// <summary>For a private NPC page, run the admission callback once at delivery.
    /// A world frame may check ordinary send guards several times before it takes the page.</summary>
    public static Task SendTalk(Player player, byte[] bytes, string log, Func<bool> admit) =>
        SendCore(player, bytes, log, null, null, null, admit);

    static Task SendCore(Player player, byte[] bytes, string? log, Func<bool>? still,
        Func<byte[]?>? atGate, string? sync, Func<bool>? admitTalk = null)
    {
        if (InSendCallback(player.Connection.Session.Ciphers)) return Task.CompletedTask;
        // In the area's frame a message about an entity goes to every client in the area, the sender's too, at the frame's end.
        // Player-private world messages (such as S→C 0x0084 NPC Talk) also go into the frame (only: player) so they stay
        // strictly ordered behind queued 0x02bc quest/league-flag updates instead of overtaking them on the socket.
        if (player.Area.Owned && player.Connection.WorldOutput.Started
            && (EntityMessage(atGate is null ? bytes : null) is not false || PlayerWorldMessage(atGate is null ? bytes : null) is not false))
        {
            var performance = sync is not null ? MetricsFor(player.Connection.Session.Ciphers) : null;
            if (performance is not null && !performance.SyncReady(sync!, SyncPublishMilliseconds)) return Task.CompletedTask;
            if (still is not null && !still()) return Task.CompletedTask;
            if (atGate is not null) bytes = atGate() ?? [];
            if (bytes.Length == 0) return Task.CompletedTask;
            if (PlayerWorldMessage(bytes) is true)
            {
                performance?.SyncPublished(sync!);
                player.Connection.QueueTalk(bytes, admitTalk ?? still);
                player.Area.Delta.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)),
                    bytes, log, AreaDelta.Kind.NpcTalk, only: player);
                return Task.CompletedTask;
            }
            if (EntityMessage(bytes) is true)
            {
                performance?.SyncPublished(sync!);
                ToArea(player, bytes, log, only: ViewOf.Value ?? player.Area.Delta.ViewerOf(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)), player));
                return Task.CompletedTask;
            }
            atGate = null; // Project once, but revalidate the packet at the send gate.
        }
        if (!player.Area.Owned && player.Connection.LockstepClient && player.Connection.WorldOutput.Started
            && !player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
            && PlayerWorldMessage(atGate is null ? bytes : null) is not false)
            return SendFramedTalk(player, bytes, log, still, atGate, sync, admitTalk);
        var session = player.Connection.Session;
        return session.Connected
            ? Send(session.Remote, session.Stream, session.Ciphers, bytes, log, admitTalk ?? still, atGate, sync)
            : Task.CompletedTask;
    }

    /// <summary>Like <see cref="Send(Player, byte[], string?, Func{bool}?, Func{byte[]?}?, string?)"/> but bypasses an
    /// active <see cref="SendBatched"/> or <see cref="WireBatch"/> scope so <paramref name="atGate"/> runs against the
    /// real send gate and the caller observes actual admission instead of a queued batch placeholder.</summary>
    public static Task SendImmediate(Player player, byte[] bytes, string? log,
        Func<bool>? still = null, Func<byte[]?>? atGate = null, string? sync = null) =>
        SendImmediateCore(player, bytes, log, still, atGate, sync, direct: false);

    /// <summary>A private, non-world packet whose factory must run at the send gate even during an
    /// area frame. World routing would otherwise need to call the factory early to inspect its opcode.</summary>
    public static Task SendPrivateImmediate(Player player, Func<byte[]?> atGate, string? log) =>
        SendImmediateCore(player, [], log, null, atGate, null, direct: true);

    static async Task SendImmediateCore(Player player, byte[] bytes, string? log,
        Func<bool>? still, Func<byte[]?>? atGate, string? sync, bool direct)
    {
        var session = player.Connection.Session;
        if (InSendCallback(session.Ciphers)) return;
        var saved = CurrentSendBatch.Value;
        CurrentSendBatch.Value = null;
        try
        {
            using var pause = await PauseForDirectSend(session.Ciphers, session.Stream);
            if (!direct) await Send(player, bytes, log, still, atGate, sync).ConfigureAwait(false);
            else if (session.Connected)
                await Send(session.Remote, session.Stream, session.Ciphers, bytes, log, still, atGate, sync).ConfigureAwait(false);
        }
        finally { CurrentSendBatch.Value = saved; }
    }

    /// <summary>Direct transport only. True after writing a nonempty packet, false for skipped sends.
    /// Framed world output uses SendRecords and reports admission at the frame boundary.</summary>
    public static Task<bool> TrySendImmediate(Player player, byte[] bytes, string? log,
        Func<bool>? still = null, Func<byte[]?>? atGate = null, string? sync = null)
    {
        var wire = player.Connection.Session;
        if (!wire.Connected || wire.Stream is null || InSendCallback(wire.Ciphers)) return NotAdmitted;
        bool Current() => ReferenceEquals(wire, player.Connection.Session) && !player.Closed
            && !player.Connection.WorldOutput.Closed;
        return SendAsync(wire.Remote, wire.Stream, wire.Ciphers, bytes, log, still, atGate, sync, Current);
    }

    // Projections and observers can synchronously wait on child tasks. Reject a send that
    // would wait for its own callback, including nested callbacks on different connections.
    static readonly AsyncLocal<SendCallback?> CurrentCallback = new();
    /// <summary>A publisher in this connection's callback cannot wait for its own send gate.</summary>
    public static bool InSendCallback(Player player) => InSendCallback(player.Connection.Session.Ciphers);

    static bool InSendCallback(ConnectionCiphers ciphers)
    {
        for (var scope = CurrentCallback.Value; scope is not null; scope = scope.Previous)
            if (scope.Connection is { } current && ReferenceEquals(current, ciphers)) return true;
        return false;
    }

    // A projection is synchronous. Its follow-ups belong to this particular send, never
    // to an observer, a child task, or a different connection's nested projection.
    [ThreadStatic] static (ConnectionCiphers? Connection, SendCallback? Scope, Action? FollowUp, bool WireBatch) projection;

    // Wire projections run outside the append lock. Concurrent activity can still reject
    // the projection, so publish its state only when the corresponding bytes were admitted.
    public static bool AfterWireBatchProjection(Player player, Action admitted) =>
        projection.WireBatch && AfterSendProjection(player, admitted);

    public static bool AfterSendProjection(Player player, Action followUp)
    {
        if (projection.Connection is null || !ReferenceEquals(projection.Scope, CurrentCallback.Value)
            || !ReferenceEquals(projection.Connection, player.Connection.Session.Ciphers))
            return false;
        projection.FollowUp += followUp;
        return true;
    }

    static byte[]? ProjectSend(ConnectionCiphers ciphers, Func<byte[]?> project, out Action? followUp, bool wireBatch = false)
    {
        var previous = projection;
        projection = (ciphers, CurrentCallback.Value, null, wireBatch);
        try
        {
            var bytes = project();
            followUp = projection.FollowUp;
            return bytes;
        }
        finally { projection = previous; }
    }

    sealed class SendCallback : IDisposable
    {
        public readonly SendCallback? Previous = CurrentCallback.Value;
        public volatile ConnectionCiphers? Connection;
        public SendCallback(ConnectionCiphers ciphers)
        {
            Connection = ciphers;
            CurrentCallback.Value = this;
        }
        public void Dispose()
        {
            // A task that outlives the callback can use its connection again.
            Connection = null;
            CurrentCallback.Value = Previous;
        }
    }

    static async Task SendFramedTalk(Player player, byte[] bytes, string? log,
        Func<bool>? still, Func<byte[]?>? atGate, string? sync, Func<bool>? admitTalk)
    {
        if (player.Closed || player.LeavingArea || player.Connection.WorldOutput.Closed) return;
        var performance = sync is not null ? MetricsFor(player.Connection.Session.Ciphers) : null;
        if (performance is not null && !performance.SyncReady(sync!, SyncPublishMilliseconds)) return;
        if (still is not null && !still()) return;
        if (atGate is not null) bytes = atGate() ?? [];
        if (bytes.Length == 0) return;
        if (PlayerWorldMessage(bytes) is not true)
        {
            if (player.Connection.Session.Connected)
                await Send(player.Connection.Session.Remote, player.Connection.Session.Stream, player.Connection.Session.Ciphers, bytes, log, still, sync: sync);
            return;
        }
        // Keep player-private 0x0084 NPC Talk ordered behind queued 0x02bc quest/league-flag updates in WorldOutput
        // even when triggered outside an owned area frame (e.g. C→S 0x0082 ChooseNpcOption on the connection reader loop).
        uint npcId = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2));
        var order = new WorldOrder(
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(6)),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(10)));
        WorldObject target;
        try { target = player.Connection.WorldOutput.PublishedObject(npcId); }
        catch (ObjectDisposedException) { return; }
        var previousView = ViewOf.Value;
        ViewOf.Value = player;
        try
        {
            await SendRecords(player, [target], _ =>
            {
                performance?.SyncPublished(sync!);
                if (player.Connection.LockstepClient)
                    player.Connection.QueueTalk(bytes, admitTalk ?? still);
                return new(OutputRecord.World(target, order, bytes, log));
            }, still);
        }
        finally { ViewOf.Value = previousView; }
    }

    /// <summary>Whether a message is a player-private world-group message that must preserve order with <see cref="AreaDelta"/>
    /// world records (such as <c>0x02bc</c> quest/league flags) without broadcasting to other players in the area.
    /// Excludes <c>Talk(0)</c> (objectId == 0) because <c>Talk(0)</c> closes NPC/shipping/vendor panels on the client
    /// (<c>0x140dca380</c>) and must never be delayed behind immediate <c>0x007b OpenUi</c> or <c>0x02b4 ChangeArea</c>.</summary>
    static bool? PlayerWorldMessage(byte[]? bytes) => bytes is null ? null
        : bytes.Length >= 12 && (bytes[0] << 8 | bytes[1]) is InstanceNpcs.TalkId
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != 0;

    /// <summary>Whether a message is about one entity (null: not known yet, its bytes are made at the gate).</summary>
    static bool? EntityMessage(byte[]? bytes) => bytes is null ? null : bytes.Length >= 12 && (bytes[0] << 8 | bytes[1]) is
        InstanceProtocol.ActionStartedId or 0x1ac or InstanceProtocol.ActionTargetId or 0x1ae or InstanceProtocol.ActionHitId
        or InstanceProtocol.ActionResultFlagId or InstanceProtocol.InstantActionId or InstanceProtocol.AnimationUpdateId
        or InstanceProtocol.AnimationEventActionId or InstanceProtocol.DetachedActionUpdateId
        or InstanceProtocol.ChestUpdateId or InstanceProtocol.ActorAnimationId or InstanceProtocol.AnimatedSwapRowId
        or InstanceProtocol.AnimatedSwapPathId or InstanceProtocol.AnimatedSpeedId or InstanceProtocol.DestroyObjectId
        or InstanceProtocol.AliveStateId or InstanceProtocol.ActorOnKillId
        or InstanceProtocol.SetBlockingId or InstanceProtocol.ActionDataId
        or InstanceNpcs.ConversationId
        or InstanceEntities.AddBuffId or InstanceEntities.RemoveBuffId or InstanceEntities.StatsUpdateId
        or InstanceEntities.SkillStatsUpdateId or InstanceProtocol.TeleportId or 0x1b9 or InstanceProtocol.MoveToId
        or InstanceProtocol.EnterWakeZoneId or InstanceProtocol.LeaveWakeZoneId
        or InstanceEntities.BlockageUpdateId or InstanceEntities.ComponentUpdateId
        or InstanceEntities.CreateObjectId or InstanceProtocol.RemoveObjectId;

    /// <summary>Records about the area's entities, for every client in it (or all but one), in this frame's delta.</summary>
    public static void ToArea(Player player, byte[] bytes, string? log, Player? except = null, Player? only = null)
    {
        uint entity = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2));
        ushort id = (ushort)(bytes[0] << 8 | bytes[1]);
        player.Area.Delta.Add(entity, bytes, log, id switch
        {
            InstanceEntities.CreateObjectId => AreaDelta.Kind.Create,
            InstanceProtocol.RemoveObjectId => AreaDelta.Kind.Remove,
            _ => AreaDelta.Kind.World,
        }, except, only);
    }

    public static Task Send(string remote, NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes, string? log,
        Func<bool>? still = null, Func<byte[]?>? atGate = null, string? sync = null) =>
        SendCore(remote, stream, ciphers, bytes, log, still, atGate, sync, null);

    static Task SendCore(string remote, NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes, string? log,
        Func<bool>? still, Func<byte[]?>? atGate, string? sync, DirectReplay? replay)
    {
        if (InSendCallback(ciphers)) return Task.CompletedTask;
        // A state sync the loops offer many times a second: unless its window is up, do not take the gate or the lock at
        // all. See ConnectionPerformance.SyncDue: the queue behind these is what the input handlers waited in.
        if (sync is not null && !MetricsFor(ciphers).SyncReady(sync, SyncPublishMilliseconds)) return Task.CompletedTask;
        // Inside a batch (SendBatched) the send waits for the batch's one turn at the gate. A batch already flushed
        // or abandoned by an earlier async flow is closed; its late sends fall back to the direct gate path.
        if (CurrentSendBatch.Value is { } batch && ReferenceEquals(batch.Ciphers, ciphers)
            && batch.TryAdd(new(bytes, log, still, atGate, ProjectileOutputGuard.Value, sync, replay)))
            return Task.CompletedTask;
        // Inside an unframed wire batch this flow already holds the send gate and buffers the packet for one write.
        if (CurrentWireBatch.Value is { } wireBatch && wireBatch.IsActiveFor(ciphers, stream))
        {
            long? version = still is null && atGate is null && ProjectileOutputGuard.Value is null && sync is null
                ? null : wireBatch.Version;
            Action? followUp = null;
            using (still is not null || atGate is not null || ProjectileOutputGuard.Value is not null
                ? new SendCallback(ciphers) : null)
            {
                if (replay is not null && !replay.Current()) return Task.CompletedTask;
                if (ProjectileOutputGuard.Value is { } projectileGuard && !projectileGuard()) return Task.CompletedTask;
                if (still is not null && !still()) return Task.CompletedTask;
                if (atGate is not null)
                {
                    if (ProjectSend(ciphers, atGate, out followUp, wireBatch: true) is not { } current)
                        return Task.CompletedTask;
                    bytes = current;
                }
            }
            if (bytes.Length == 0) return Task.CompletedTask;
            if (wireBatch.TryQueue(remote, bytes, log, version, replay))
            {
                if (sync is not null) MetricsFor(ciphers).SyncPublished(sync);
                RecordBatchedSend(ciphers, bytes);
                followUp?.Invoke();
            }
            else if (version is null) return SendAsync(remote, stream, ciphers, bytes, log, null, null, null);
            return Task.CompletedTask;
        }
        return SendAsync(remote, stream, ciphers, bytes, log, still, atGate, sync, replay: replay);
    }

    static async Task<bool> SendAsync(string remote, NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes, string? log,
        Func<bool>? still, Func<byte[]?>? atGate, string? sync, Func<bool>? currentSession = null, DirectReplay? replay = null)
    {
        if (InSendCallback(ciphers)) return false;
        using var pause = await PauseForDirectSend(ciphers, stream).ConfigureAwait(false);
        var gate = SendGates.GetValue(ciphers, _ => new SemaphoreSlim(1, 1));
        var performance = MetricsFor(ciphers);
        long waitingAt = Stopwatch.GetTimestamp();
        await gate.WaitAsync();
        performance.Elapsed(LatencyPhase.SendWait, waitingAt);
        long heldAt = Stopwatch.GetTimestamp();
        ushort? sentId = null;
        Action? followUp = null;
        try
        {
            Action? projected = null;
            Action<Player, byte[]>? observer = null;
            using (still is not null || atGate is not null || ProjectileOutputGuard.Value is not null
                ? new SendCallback(ciphers) : null)
            {
                if (sync is not null && !performance.SyncReady(sync, SyncPublishMilliseconds)) return false;
                if (ProjectileOutputGuard.Value is { } projectileGuard && !projectileGuard()) return false;
                if (currentSession is not null && !currentSession()) return false;
                if (replay is { CreatesObject: true }) replay.BeginCreate();
                if (replay is not null && !replay.Current()) return false;
                if (still is not null && !still()) return false;
                if (atGate is not null)
                {
                    observer = ProjectionObserver(ciphers);
                    if (ProjectSend(ciphers, atGate, out projected) is not { } current) return false;
                    bytes = current;
                }
            }
            // Nothing to send (a sync with no change): nothing written, nothing in the history.
            if (bytes.Length == 0 || currentSession is not null && !currentSession()) return false;
            if (replay?.WithdrawUnpublished() == true) return true;
            sentId = (ushort)(bytes[0] << 8 | bytes[1]);
            await WritePacketDirect(remote, stream, ciphers, bytes, log, null, ownedBytes: false, observer).ConfigureAwait(false);
            replay?.Commit();
            if (replay?.Registration is { UnframedRemoval: { } removal, PublishedThrough: { } original }
                && currentSession?.Invoke() == true)
            {
                await WritePacketDirect(remote, stream, ciphers, removal, null, null, ownedBytes: false).ConfigureAwait(false);
                replay.RemovedAfterWrite(original);
            }
            followUp = projected;
            if (sync is not null) performance.SyncPublished(sync);
            return true;
        }
        finally
        {
            if (replay is { CreatesObject: true }) replay.EndCreate();
            long held = Stopwatch.GetTimestamp();
            var hold = Stopwatch.GetElapsedTime(heldAt, held);
            gate.Release();
            performance.Elapsed(LatencyPhase.SendHold, heldAt);
            if (sentId is ushort id)
            {
                performance.Send(id, held - heldAt, bytes.Length);
                // Why a full player stat packet went out (its log label names the cause), per interval.
                if (ConnectionPerformance.LagProbe && id == 0x01b3)
                    performance.Count(log is not null && log.IndexOf('(') is >= 0 and var open
                        ? "stats sent " + log[open..(log.IndexOfAny([':', ')'], open) is >= 0 and var close ? close : log.Length)].TrimEnd() + ")"
                        : "stats sent (no cause in its label)");
            }
            else if (ConnectionPerformance.LagProbe) performance.EmptySend(SendCaller(), held - heldAt);
            // Temporary: which send holds the gate while input waits behind it.
            if (ConnectionPerformance.LagProbe && hold > TimeSpan.FromMilliseconds(50))
                Console.WriteLine($"[slow-send] {remote} {log ?? "?"} wait={Stopwatch.GetElapsedTime(waitingAt, heldAt).TotalMilliseconds:0} "
                    + $"hold={hold.TotalMilliseconds:0} bytes={bytes.Length}"
                    + (log is null ? " at=" + string.Join(" <- ", new StackTrace(1, false).GetFrames()
                        .Take(4).Select(frame => frame.GetMethod()?.Name ?? "?")) : ""));
            followUp?.Invoke();
        }
    }

    // Called under SendGate. Diagnostics and the shared-object observer see actual transmission, not queueing.
    public static Task WritePacket(Player player, byte[] bytes, string? log, WorldOutput.Packet? record = null) =>
        WritePacket(player.Connection.Session.Remote, player.Connection.Session.Stream, player.Connection.Session.Ciphers, bytes, log, record);

    public static Task WritePacket(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        byte[] bytes, string? log, WorldOutput.Packet? record = null) =>
        WritePacketCore(remote, stream, ciphers, bytes, log, record, ownedBytes: false);

    internal static Task WritePacketOwned(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        byte[] bytes, string? log, WorldOutput.Packet? record = null) =>
        WritePacketCore(remote, stream, ciphers, bytes, log, record, ownedBytes: true);

    static Task WritePacketCore(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        byte[] bytes, string? log, WorldOutput.Packet? record, bool ownedBytes, Action<Player, byte[]>? observer = null)
    {
        if (CurrentWireBatch.Value is { } wireBatch && wireBatch.IsActiveFor(ciphers, stream))
        {
            if (wireBatch.TryQueue(remote, bytes, log, observer: observer))
            {
                RecordBatchedSend(ciphers, bytes);
                return Task.CompletedTask;
            }
            // The batch paused or disposed after IsActiveFor: its send gate is released, so reacquire it before writing.
            return TrackBatchedWriteAsync(
                WritePacketDirectGatedAsync(remote, stream, ciphers, bytes, log, record, ownedBytes, observer),
                ciphers, bytes);
        }
        return WritePacketDirect(remote, stream, ciphers, bytes, log, record, ownedBytes, observer);
    }

    // Called under the send gate: the caller already owns the wire order (SendAsync, a batch, or a single-record path).
    static Task WritePacketDirect(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        byte[] bytes, string? log, WorldOutput.Packet? record, bool ownedBytes, Action<Player, byte[]>? observer = null)
    {
        SupersedeQueuedTalks(ciphers, bytes);
        string? trace = Written(remote, ciphers, bytes, log, record, observer: observer);
        Task write = WriteCore(stream, ciphers, bytes, ownedBytes);
        if (!write.IsCompletedSuccessfully) return FinishWritePacketAsync(write, trace);
        if (trace is not null) Console.WriteLine($"[move-trace] qpc={Stopwatch.GetTimestamp()} send {trace}");
        return Task.CompletedTask;
    }

    // Fallback when a WireBatch stopped being active before a send could queue: take the send gate and write directly.
    static async Task WritePacketDirectGatedAsync(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        byte[] bytes, string? log, WorldOutput.Packet? record, bool ownedBytes, Action<Player, byte[]>? observer = null)
    {
        var gate = SendGates.GetValue(ciphers, static _ => new(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try { await WritePacketDirect(remote, stream, ciphers, bytes, log, record, ownedBytes, observer).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    static async Task TrackBatchedWriteAsync(Task write, ConnectionCiphers ciphers, byte[] bytes)
    {
        try { await write.ConfigureAwait(false); }
        finally { RecordBatchedSend(ciphers, bytes); }
    }

    static void RecordBatchedSend(ConnectionCiphers ciphers, byte[] bytes)
    {
        if (ConnectionPerformance.LagProbe && bytes.Length > 0)
            MetricsFor(ciphers).Send(PacketHistory.IdOf(bytes), 0, bytes.Length);
    }

    static async Task FinishWritePacketAsync(Task write, string? trace)
    {
        await write.ConfigureAwait(false);
        if (trace is not null) Console.WriteLine($"[move-trace] qpc={Stopwatch.GetTimestamp()} send {trace}");
    }

    internal readonly record struct DeferredPong(HncSender Hnc, ClientInbox Inbox, ushort ServerDelayMs, int TickCount);
    internal const int PongPacketLength = 10;

    /// <summary>Writes a run of packets (a frame's) in one write, each logged, kept and mirrored as on its own. Under the
    /// send gate.</summary>
    public static Task WritePackets(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        IReadOnlyList<(byte[] Bytes, string? Log, WorldOutput.Packet? Record)> packets) =>
        WritePackets(remote, stream, ciphers, packets, trailingPong: null);

    internal static async Task WritePackets(string remote, NetworkStream stream, ConnectionCiphers ciphers,
        IReadOnlyList<(byte[] Bytes, string? Log, WorldOutput.Packet? Record)> packets, DeferredPong? trailingPong, Action<Player, byte[]>? observer = null)
    {
        int length = 0;
        for (int i = 0; i < packets.Count; i++) length += packets[i].Bytes.Length;
        if (length == 0 && trailingPong is null) return;
        if (HasNoWire(ciphers))
        {
            var noWireHistory = HistoryFor(ciphers);
            noWireHistory.SentBatch(packets);
            for (int i = 0; i < packets.Count; i++)
            {
                var (bytes, log, record) = packets[i];
                if (Written(remote, ciphers, bytes, log, record, recordHistory: false, observer: observer) is { } trace)
                    Console.WriteLine($"[move-trace] qpc={Stopwatch.GetTimestamp()} send {trace}");
            }
            if (trailingPong is { } p)
            {
                var wire = WireGates.GetValue(ciphers, _ => new SemaphoreSlim(1, 1));
                await wire.WaitAsync().ConfigureAwait(false);
                try
                {
                    byte[] pong = InstanceProtocol.Pong(p.ServerDelayMs, p.Inbox.NextAckIndex(p.TickCount), p.Hnc.NextIdleU32());
                    Written(remote, ciphers, pong, null, null);
                }
                finally { wire.Release(); }
            }
            return;
        }
        int capacity = length + (trailingPong.HasValue ? PongPacketLength : 0);
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            HistoryFor(ciphers).SentBatch(packets);
            int at = 0;
            for (int i = 0; i < packets.Count; i++)
            {
                var (bytes, log, record) = packets[i];
                if (Written(remote, ciphers, bytes, log, record, recordHistory: false, observer: observer) is { } trace)
                    Console.WriteLine($"[move-trace] qpc={Stopwatch.GetTimestamp()} send {trace}");
                Buffer.BlockCopy(bytes, 0, rented, at, bytes.Length);
                at += bytes.Length;
            }
            var wire = WireGates.GetValue(ciphers, _ => new SemaphoreSlim(1, 1));
            var performance = MetricsFor(ciphers);
            long waitingAt = Stopwatch.GetTimestamp();
            await wire.WaitAsync().ConfigureAwait(false);
            performance.Elapsed(LatencyPhase.WireWait, waitingAt);
            long heldAt = Stopwatch.GetTimestamp();
            try
            {
                int totalLength = at;
                if (trailingPong is { } p)
                {
                    var pongSpan = rented.AsSpan(totalLength, PongPacketLength);
                    InstanceProtocol.WritePong(pongSpan, p.ServerDelayMs,
                        p.Inbox.NextAckIndex(p.TickCount), p.Hnc.NextIdleU32());
                    if (ServerTrace.Packets || Outgoing is not null)
                        Written(remote, ciphers, pongSpan.ToArray(), null, null);
                    else
                        HistoryFor(ciphers).Sent(pongSpan);
                    totalLength += PongPacketLength;
                }
                ciphers.Send.Process(rented.AsSpan(0, totalLength));
                long writeAt = Stopwatch.GetTimestamp();
                try { await stream.WriteAsync(rented.AsMemory(0, totalLength)).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                    && e is not OutputWriteFailedException)
                { throw new OutputWriteFailedException(e); }
                finally { performance.Elapsed(LatencyPhase.SocketWrite, writeAt); }
            }
            finally
            {
                wire.Release();
                performance.Elapsed(LatencyPhase.WireHold, heldAt);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // What a packet's write tells the rest of the server before the wire: its log line, the history, the mirror to the
    // instance's other clients. Its move trace, if traced, for after the write.
    static string? Written(string remote, ConnectionCiphers ciphers, byte[] bytes, string? log, WorldOutput.Packet? record, bool recordHistory = true,
        Action<Player, byte[]>? observer = null)
    {
        WrittenEffects(remote, ciphers, bytes, log, recordHistory, observer);
        return MoveTrace && bytes.Length >= 6 && (bytes[0] << 8 | bytes[1]) is 0x01ab or 0x01b7 or 0x01ba
            ? Convert.ToHexString(bytes) : null;
    }

    static void WrittenEffects(string remote, ConnectionCiphers ciphers, byte[] bytes, string? log, bool recordHistory = true,
        Action<Player, byte[]>? observer = null)
    {
        if (log is not null)
        {
            string line = $"[gateway] {remote} => {log}: {Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 96)))}";
            // Explicit traces retain synchronous output; normal summaries cannot stall the wire on disk IO.
            if (ServerTrace.Packets) Console.WriteLine(line);
            else PacketSummaries.Value.Write(line);
        }
        if (ServerTrace.Packets && PacketHistory.Kept(sent: true, PacketHistory.IdOf(bytes)))
            Console.WriteLine($"[packets] {remote} => 0x{PacketHistory.IdOf(bytes):x4} {bytes.Length} B: {Convert.ToHexString(bytes)}");
        if (recordHistory) HistoryFor(ciphers).Sent(bytes);   // before Write, which encrypts the bytes in place
        NotifyOutgoing(ciphers, bytes, observer);
    }

    static Action<Player, byte[]>? ProjectionObserver(ConnectionCiphers ciphers) =>
        Outgoing is { } observer && HasNoWire(ciphers) ? observer : null;

    // What the wire is about to send for a connection: the benchmark/observer hook and, under the lag probe only, the
    // lockstep request -> action record write timing. Both the direct packet paths and SendBatched call this once.
    static void NotifyOutgoing(ConnectionCiphers ciphers, byte[] bytes, Action<Player, byte[]>? observer = null)
    {
        bool traceLockstep = ConnectionPerformance.TraceLockstep;
        observer ??= Outgoing;
        if (observer is null && !traceLockstep) return;
        if (!PlayersByCiphers.TryGetValue(ciphers, out var player)) return;
        if (traceLockstep && bytes.Length >= 6)
        {
            ushort id = (ushort)(bytes[0] << 8 | bytes[1]);
            if (id is InstanceProtocol.ActionStartedId or InstanceProtocol.ActionTargetId or InstanceProtocol.TeleportId or 0x01ae
                && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) == player.Id)
                player.Connection.Performance.LockstepResponse(id);
        }
        if (observer is { } outgoing)
            using (new SendCallback(ciphers)) outgoing(player, bytes);
    }

    // At the send gate so an already-taken frame cannot reopen a panel after a direct close reaches the client.
    static void SupersedeQueuedTalks(ConnectionCiphers ciphers, byte[] bytes)
    {
        if (bytes.Length >= 12 && (bytes[0] << 8 | bytes[1]) == InstanceNpcs.TalkId
            && PlayersByCiphers.TryGetValue(ciphers, out var player))
            player.Connection.SupersedeTalks();
    }

    // A run of sends that each would take the send gate on their own (the player tick's eleven state publications: Antiquarian,
    // Onslaught, totems, Spirit Chieftain, recent hits, attacker slows, Lifetap, leech, Petrified Blood, enemy auras,
    // blind) queue in a batch and take the gate once, in their order, each still evaluated at the gate as on its own; the
    // packets go out in one write. The input handlers then wait behind one hold instead of eleven.
    sealed record BatchedSend(byte[] Bytes, string? Log, Func<bool>? Still, Func<byte[]?>? AtGate, Func<bool>? Guard, string? Sync, DirectReplay? Replay);
    sealed class SendBatch(ConnectionCiphers ciphers)
    {
        readonly Lock gate = new();
        readonly List<BatchedSend> items = [];
        bool closed;
        public readonly ConnectionCiphers Ciphers = ciphers;

        public bool TryAdd(BatchedSend item)
        {
            lock (gate)
            {
                if (closed) return false;
                items.Add(item);
                return true;
            }
        }

        public void Close()
        {
            lock (gate) closed = true;
        }

        public BatchedSend[] Take(bool final = false)
        {
            lock (gate)
            {
                // An async child may retain the batch after its owner abandoned it.
                if (closed && !final) return [];
                var pending = items.ToArray();
                items.Clear();
                return pending;
            }
        }
    }
    static readonly AsyncLocal<SendBatch?> CurrentSendBatch = new();

    /// <summary>Runs <paramref name="body"/>, whose sends to this connection take the send gate together at its end.
    /// Its result is the body's. A send inside returns before it is published, so the body must not rely on one having
    /// gone out.</summary>
    public static Task<bool> SendBatched(Player player, Func<Task<bool>> body) => player.Connection.Session.Connected
        ? SendBatched(player.Connection.Session.Remote, player.Connection.Session.Stream, player.Connection.Session.Ciphers, body) : body();

    public static async Task<bool> SendBatched(string remote, NetworkStream stream, ConnectionCiphers ciphers, Func<Task<bool>> body)
    {
        if (InSendCallback(ciphers)) return false;
        if (CurrentSendBatch.Value is not null) return await body();
        if (CurrentWireBatch.Value is { } wireBatch && wireBatch.IsActiveFor(ciphers, stream)) return await body();
        using var pause = await PauseForDirectSend(ciphers, stream);
        var batch = new SendBatch(ciphers);
        bool result;
        CurrentSendBatch.Value = batch;
        try { result = await body(); }
        finally
        {
            CurrentSendBatch.Value = null;
            batch.Close();
        }
        await FlushSendBatch(remote, stream, ciphers, batch.Take(final: true));
        return result;
    }

    /// <summary>Run queued gate callbacks before their caller uses the results. Flush the entire prefix
    /// in order, leaving the rest of the tick free to batch again.</summary>
    public static Task FlushSendBatch(Player player)
    {
        var (remote, stream, ciphers) = player.Connection.Session;
        return CurrentSendBatch.Value is { } batch && ReferenceEquals(batch.Ciphers, ciphers)
            ? FlushSendBatch(remote, stream, ciphers, batch.Take()) : Task.CompletedTask;
    }

    static async Task FlushSendBatch(string remote, NetworkStream stream, ConnectionCiphers ciphers, BatchedSend[] items)
    {
        if (items.Length == 0) return;
        var gate = SendGates.GetValue(ciphers, _ => new SemaphoreSlim(1, 1));
        var performance = MetricsFor(ciphers);
        long waitingAt = Stopwatch.GetTimestamp();
        await gate.WaitAsync();
        performance.Elapsed(LatencyPhase.SendWait, waitingAt);
        long heldAt = Stopwatch.GetTimestamp();
        Action? followUp = null;
        try
        {
            var all = new List<byte>();
            List<DirectReplay>? replay = null;
            foreach (var item in items)
            {
                using var callback = item.Guard is not null || item.Still is not null || item.AtGate is not null
                    ? new SendCallback(ciphers) : null;
                if (item.Sync is not null && !performance.SyncReady(item.Sync, SyncPublishMilliseconds)) continue;
                if (item.Replay is { } target && !target.Current()) continue;
                if (item.Guard is { } guard && !guard()) continue;
                if (item.Still is not null && !item.Still()) continue;
                var bytes = item.Bytes;
                Action? projected = null;
                var observer = item.AtGate is null ? null : ProjectionObserver(ciphers);
                if (item.AtGate is not null)
                {
                    if (ProjectSend(ciphers, item.AtGate, out projected) is not { } current) continue;
                    bytes = current;
                }
                if (bytes.Length == 0) continue;
                if (item.Sync is not null) performance.SyncPublished(item.Sync);
                SupersedeQueuedTalks(ciphers, bytes);
                if (item.Log is not null)
                {
                    string line = $"[gateway] {remote} => {item.Log}: {Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 96)))}";
                    if (ServerTrace.Packets) Console.WriteLine(line);
                    else PacketSummaries.Value.Write(line);
                }
                HistoryFor(ciphers).Sent(bytes);
                NotifyOutgoing(ciphers, bytes, observer);
                all.AddRange(bytes);
                followUp += projected;
                if (item.Replay is { } entry) (replay ??= []).Add(entry);
            }
            if (all.Count > 0) await Write(stream, ciphers, [.. all]).ConfigureAwait(false);
            if (replay is not null) foreach (var entry in replay) entry.Commit();
        }
        finally
        {
            gate.Release();
            performance.Elapsed(LatencyPhase.SendHold, heldAt);
        }
        followUp?.Invoke();
    }

    // Temporary lag instrumentation: the async method whose builder published nothing, from its state machine type.
    static string SendCaller()
    {
        foreach (var frame in new StackTrace(1, false).GetFrames())
        {
            var method = frame.GetMethod();
            string name = method?.Name ?? "?";
            if (name is not ("Start" or "MoveNext"))
            {
                if (name is not "Send") return name;
                continue;
            }
            string type = method?.DeclaringType?.Name ?? "";
            int end = type.IndexOf('>');
            if (!type.StartsWith('<') || end <= 1) continue;
            string owner = type[1..end];
            if (owner is not "Send") return owner;
        }
        return "?";
    }

    // The wire itself: the keystream must be applied and written in one order, so encryption and the write share this
    // short gate. Send's gate orders the packets and runs their state callbacks; it never holds this one while waiting.
    // Encrypts into a pooled copy so caller buffers (shared broadcasts, retries) are never mutated in place.
    public static Task Write(NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes) =>
        WriteCore(stream, ciphers, bytes, ownedBytes: false);

    /// <summary>An unframed run of direct sends queued under one send-gate hold and written together. Every packet still
    /// goes through its own log, history and outgoing-damage observer before it is queued, in the same order, and the
    /// keystream is applied once to the concatenated plaintext at flush. The send gate is held across the run, so no
    /// other writer on the connection can interleave and the wire order matches the side-effect order.</summary>
    public sealed class WireBatch : IAsyncDisposable
    {
        internal readonly ConnectionCiphers Ciphers;
        readonly NetworkStream stream;
        readonly SemaphoreSlim sendGate;
        readonly WireBatch? previous;
        readonly object sync = new();
        byte[]? buffer;
        int length;
        volatile bool active;
        bool disposed;
        ConnectionPerformance? performance;

        internal WireBatch(ConnectionCiphers ciphers, NetworkStream stream, SemaphoreSlim sendGate, WireBatch? previous)
        {
            Ciphers = ciphers; this.stream = stream; this.sendGate = sendGate; this.previous = previous;
            active = true;
        }

        internal bool IsActiveFor(ConnectionCiphers ciphers, NetworkStream? target = null) =>
            active && ReferenceEquals(Ciphers, ciphers) && (target is null || ReferenceEquals(target, stream));

        long version;
        internal long Version => Volatile.Read(ref version);
        List<DirectReplay>? replay;

        internal bool TryQueue(string remote, byte[] bytes, string? log, long? expectedVersion = null,
            DirectReplay? entry = null, Action<Player, byte[]>? observer = null)
        {
            lock (sync)
            {
                // Validation runs outside the monitor. A newer append, flush or pause invalidates its result.
                if (!active || disposed || expectedVersion is { } expected && version != expected) return false;
                version++;
                int needed = length + bytes.Length;
                if (buffer is null || needed > buffer.Length)
                {
                    int size = buffer is null ? Math.Max(4096, needed) : Math.Max(needed, buffer.Length * 2);
                    byte[] next = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
                    if (length > 0) Buffer.BlockCopy(buffer!, 0, next, 0, length);
                    if (buffer is not null) System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                    buffer = next;
                }
                SupersedeQueuedTalks(Ciphers, bytes);
                WrittenEffects(remote, Ciphers, bytes, log, observer: observer);
                if (entry is not null) (replay ??= []).Add(entry);
                if (bytes.Length > 0)
                {
                    Buffer.BlockCopy(bytes, 0, buffer!, length, bytes.Length);
                    length = needed;
                }
                return true;
            }
        }

        internal bool TryAppend(ConnectionCiphers ciphers, NetworkStream target, byte[] bytes)
        {
            if (!ReferenceEquals(ciphers, Ciphers)) return false;
            lock (sync)
            {
                if (!active || disposed || !ReferenceEquals(target, stream)) return false;
                version++;
                int needed = length + bytes.Length;
                if (buffer is null || needed > buffer.Length)
                {
                    int size = buffer is null ? Math.Max(4096, needed) : Math.Max(needed, buffer.Length * 2);
                    byte[] next = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
                    if (length > 0) Buffer.BlockCopy(buffer!, 0, next, 0, length);
                    if (buffer is not null) System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                    buffer = next;
                }
                if (bytes.Length > 0)
                {
                    Buffer.BlockCopy(bytes, 0, buffer!, length, bytes.Length);
                    length = needed;
                }
                return true;
            }
        }

        readonly SemaphoreSlim drain = new(1, 1);

        public async Task FlushAsync()
        {
            if (InSendCallback(Ciphers)) throw new InvalidOperationException("Reentrant wire batch flush.");
            await drain.WaitAsync().ConfigureAwait(false);
            try { await FlushCore().ConfigureAwait(false); }
            finally { drain.Release(); }
        }

        async Task FlushCore()
        {
            byte[]? rented;
            int total;
            List<DirectReplay>? published;
            lock (sync)
            {
                version++;
                if (length == 0) return;
                published = replay;
                replay = null;
                rented = buffer; total = length;
                buffer = null; length = 0;
            }
            try
            {
                var wire = WireGates.GetValue(Ciphers, static _ => new SemaphoreSlim(1, 1));
                var perf = performance ??= MetricsFor(Ciphers);
                long waitingAt = Stopwatch.GetTimestamp();
                if (!wire.Wait(0)) await wire.WaitAsync().ConfigureAwait(false);
                perf.Elapsed(LatencyPhase.WireWait, waitingAt);
                long heldAt = Stopwatch.GetTimestamp();
                try
                {
                    Ciphers.Send.Process(rented.AsSpan(0, total));
                    long writeAt = Stopwatch.GetTimestamp();
                    try { await stream.WriteAsync(rented.AsMemory(0, total)).ConfigureAwait(false); }
                    catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                        && e is not OutputWriteFailedException)
                    { throw new OutputWriteFailedException(e); }
                    finally { perf.Elapsed(LatencyPhase.SocketWrite, writeAt); }
                    if (published is not null)
                        foreach (var entry in published) entry.Commit();
                }
                finally
                {
                    wire.Release();
                    perf.Elapsed(LatencyPhase.WireHold, heldAt);
                }
            }
            finally
            {
                if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }

        public async Task PauseAsync()
        {
            if (InSendCallback(Ciphers)) throw new InvalidOperationException("Reentrant wire batch pause.");
            bool held;
            lock (sync)
            {
                resumeAfterSends = false;
                held = PauseLocked();
            }
            await ReleaseAfterFlush(held).ConfigureAwait(false);
        }

        bool PauseLocked()
        {
            bool held = active;
            active = false;
            version++;
            return held;
        }

        async Task ReleaseAfterFlush(bool held)
        {
            try { await FlushAsync().ConfigureAwait(false); }
            finally { if (held) sendGate.Release(); }
        }

        int directSends;
        bool resumeAfterSends;

        // Child tasks inherit the same batch. Even an already paused batch must stay paused until
        // every direct sender has released the gate, including a sender waiting for a birth.
        internal async ValueTask<IDisposable?> PauseForSend(ConnectionCiphers ciphers, NetworkStream target, bool resume)
        {
            if (!ReferenceEquals(Ciphers, ciphers) || !ReferenceEquals(stream, target)) return null;
            if (InSendCallback(Ciphers)) throw new InvalidOperationException("Reentrant wire batch pause.");
            bool held;
            lock (sync)
            {
                if (disposed) return null;
                held = PauseLocked();
                // A frame-dependent sender or an explicit pause vetoes automatic resume for the entire overlap.
                resumeAfterSends = resume && (directSends == 0 ? held : resumeAfterSends);
                directSends++;
            }
            var scope = new DirectSend(this);
            try { await ReleaseAfterFlush(held).ConfigureAwait(false); }
            catch { scope.Dispose(); throw; }
            return scope;
        }

        sealed class DirectSend(WireBatch batch) : IDisposable
        {
            public void Dispose()
            {
                lock (batch.sync)
                {
                    if (--batch.directSends != 0 || !batch.resumeAfterSends) return;
                    batch.resumeAfterSends = false;
                    batch.Resume();
                }
            }
        }

        public bool Resume()
        {
            lock (sync)
            {
                if (active) return true;
                if (disposed || directSends != 0 || !sendGate.Wait(0)) return false;
                active = true;
                version++;
            }
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (InSendCallback(Ciphers)) throw new InvalidOperationException("Reentrant wire batch pause.");
            bool held;
            lock (sync) { held = active; active = false; disposed = true; }
            try { await FlushAsync().ConfigureAwait(false); }
            finally
            {
                if (held) sendGate.Release();
                if (ReferenceEquals(CurrentWireBatch.Value, this)) CurrentWireBatch.Value = previous;
            }
        }
    }
    static readonly AsyncLocal<WireBatch?> CurrentWireBatch = new();

    static ValueTask<IDisposable?> PauseForDirectSend(ConnectionCiphers ciphers, NetworkStream stream, bool resume = true) =>
        CurrentWireBatch.Value is { } batch ? batch.PauseForSend(ciphers, stream, resume) : default;

    /// <summary>Fast path for a single direct World record (no still/atGate/sync) inside the current wire batch:
    /// same guard, direct-area recording, logging, history, mirror and buffer append as Send with a closure gate,
    /// without the closure, task or send-gate lookup. Null when no current batch applies; a task when it handled the
    /// record, including a stale projection that lost its place in the batch.</summary>
    public static Task? TrySendDirectWorldInBatch(Player player, uint id, byte[] bytes, string? log)
    {
        var wire = player.Connection.Session;
        var wireBatch = CurrentWireBatch.Value;
        if (wireBatch is null || !wireBatch.IsActiveFor(wire.Ciphers, wire.Stream)) return null;
        if (CurrentSendBatch.Value is { } batch && ReferenceEquals(batch.Ciphers, wire.Ciphers)) return null;
        long? version = ProjectileOutputGuard.Value is null ? null : wireBatch.Version;
        if (InSendCallback(wire.Ciphers) || bytes.Length == 0) return Task.CompletedTask;
        using (ProjectileOutputGuard.Value is not null ? new SendCallback(wire.Ciphers) : null)
        {
            if (ProjectileOutputGuard.Value is { } guard && !guard()) return Task.CompletedTask;
        }
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Connection.Session, wire)) return Task.CompletedTask;
        if (!wireBatch.TryQueue(wire.Remote, bytes, log, version, DirectReplay.Update(player, id, bytes, log)))
            return version is null ? null : Task.CompletedTask;
        RecordBatchedSend(wire.Ciphers, bytes);
        return Task.CompletedTask;
    }

    /// <summary>Lockstep single-record hit inside the current wire batch. Null falls back to the original path.</summary>
    public static Task? TrySendLockstepWorldInBatch(Player player, uint id, byte[] bytes, string? log, bool owned = false)
    {
        var wire = player.Connection.Session;
        var wireBatch = CurrentWireBatch.Value;
        if (wireBatch is null || !wireBatch.IsActiveFor(wire.Ciphers, wire.Stream)) return null;
        if (CurrentSendBatch.Value is { } batch && ReferenceEquals(batch.Ciphers, wire.Ciphers)) return null;
        var output = player.Connection.WorldOutput;
        if (!output.TryGetDirectPublished(id, out var target)) return null;
        // Keep the target and rules through a pause racing this optimistic lookup.
        return SendSingleWorldRecord(player, target, bytes, log, owned);
    }

    /// <summary>Starts buffering this unframed connection's direct sends into one write, or returns null when the
    /// connection is framed (frames already write together), already inside a batch, or its send gate is busy.</summary>
    public static WireBatch? BeginWireBatch(Player player)
    {
        var wire = player.Connection.Session;
        if (wire.Ciphers is null || wire.Stream is null || HasNoWire(wire.Ciphers) || MoveTrace
            || CurrentWireBatch.Value is not null || CurrentSendBatch.Value is not null) return null;
        var output = player.Connection.WorldOutput;
        if (player.Area.Owned && output.Started) return null;
        var gate = SendGates.GetValue(wire.Ciphers, static _ => new(1, 1));
        if (!gate.Wait(0)) return null;
        var batch = new WireBatch(wire.Ciphers, wire.Stream, gate, null);
        CurrentWireBatch.Value = batch;
        return batch;
    }

    static Task WriteCore(NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes, bool ownedBytes)
    {
        if (HasNoWire(ciphers) || bytes.Length == 0) return Task.CompletedTask;
        if (CurrentWireBatch.Value is { } wireBatch && wireBatch.TryAppend(ciphers, stream, bytes))
            return Task.CompletedTask;
        var wire = WireGates.GetValue(ciphers, static _ => new SemaphoreSlim(1, 1));
        var performance = MetricsFor(ciphers);
        long waitingAt = Stopwatch.GetTimestamp();
        if (!wire.Wait(0)) return WriteWaitAsync(stream, ciphers, bytes, wire, performance, waitingAt);
        performance.Elapsed(LatencyPhase.WireWait, waitingAt);
        long heldAt = Stopwatch.GetTimestamp();
        byte[]? rented = null;
        bool transferred = false;
        try
        {
            byte[] buffer = bytes;
            if (!ownedBytes)
            {
                rented = System.Buffers.ArrayPool<byte>.Shared.Rent(bytes.Length);
                Buffer.BlockCopy(bytes, 0, rented, 0, bytes.Length);
                buffer = rented;
            }
            ciphers.Send.Process(buffer.AsSpan(0, bytes.Length));
            long writeAt = Stopwatch.GetTimestamp();
            ValueTask write;
            try { write = stream.WriteAsync(buffer.AsMemory(0, bytes.Length)); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                && e is not OutputWriteFailedException)
            { throw new OutputWriteFailedException(e); }
            if (!write.IsCompletedSuccessfully)
            {
                transferred = true;
                return FinishWriteAsync(write, rented, wire, performance, heldAt, writeAt);
            }
            write.GetAwaiter().GetResult();
            performance.Elapsed(LatencyPhase.SocketWrite, writeAt);
            return Task.CompletedTask;
        }
        finally
        {
            if (!transferred)
            {
                if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
                wire.Release();
                performance.Elapsed(LatencyPhase.WireHold, heldAt);
            }
        }
    }

    static async Task WriteWaitAsync(NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes,
        SemaphoreSlim wire, ConnectionPerformance performance, long waitingAt)
    {
        await wire.WaitAsync().ConfigureAwait(false);
        performance.Elapsed(LatencyPhase.WireWait, waitingAt);
        long heldAt = Stopwatch.GetTimestamp();
        byte[]? rented = null;
        try
        {
            rented = System.Buffers.ArrayPool<byte>.Shared.Rent(bytes.Length);
            Buffer.BlockCopy(bytes, 0, rented, 0, bytes.Length);
            ciphers.Send.Process(rented.AsSpan(0, bytes.Length));
            long writeAt = Stopwatch.GetTimestamp();
            try { await stream.WriteAsync(rented.AsMemory(0, bytes.Length)).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                && e is not OutputWriteFailedException)
            { throw new OutputWriteFailedException(e); }
            finally { performance.Elapsed(LatencyPhase.SocketWrite, writeAt); }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            wire.Release();
            performance.Elapsed(LatencyPhase.WireHold, heldAt);
        }
    }

    static async Task FinishWriteAsync(ValueTask write, byte[]? rented, SemaphoreSlim wire,
        ConnectionPerformance performance, long heldAt, long writeAt)
    {
        try
        {
            try { await write.ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
                && e is not OutputWriteFailedException)
            { throw new OutputWriteFailedException(e); }
            finally { performance.Elapsed(LatencyPhase.SocketWrite, writeAt); }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            wire.Release();
            performance.Elapsed(LatencyPhase.WireHold, heldAt);
        }
    }

    /// <summary>The client sent both Predictive-only and Lockstep-only messages in this area (ClientPackets), which one
    /// client never does: the log and the client's chat say so, the chat six times so the player sees it.</summary>
    static async Task ReportMixedModes(string remote, NetworkStream stream, ConnectionCiphers ciphers, ushort[] predictive, ushort[] lockstep)
    {
        static string Ids(ushort[] ids) => string.Join(", ", ids.Select(id => $"0x{id:x4}"));
        string line = $"Network mode error: this area received both Predictive-only ({Ids(predictive)}) and Lockstep-only " +
            $"({Ids(lockstep)}) client messages. Please report this to the developers with these packet ids.";
        Console.WriteLine($"[gateway] {remote} {line}");
        // The wire encrypts the message buffer in place. Each diagnostic needs its own plaintext.
        for (int i = 0; i < 6; i++)
            await Send(remote, stream, ciphers, InstanceChat.ChatLine(line), $"0x0017 chat line (network mode error {i + 1}/6)");
    }

    // A tick's answer (0x1c) only reports that the server is there: it needs no game state, so it takes the wire alone
    // and goes out between two other packets instead of waiting behind their state callbacks (combat, Rage, stats).
    public static Task SendPong(NetworkStream stream, ConnectionCiphers ciphers, byte[] bytes) => Write(stream, ciphers, bytes);
    sealed class PendingLockstepProbe { public byte[]? Bytes; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, PendingLockstepProbe> PendingLockstepProbes = new();
    /// <summary>Queues the lockstep probe's AFK request (0x194) for the connection's next frame write. The probe rides
    /// that frame's own WritePackets, so it never holds the wire gate across a blocked client socket ahead of frame
    /// writes; only the latest queued probe is kept and EndWorldFrame stamps LockstepProbeSentAt when it builds the
    /// frame's WritePackets call (before awaiting socket-write completion).</summary>
    public static Task SendPong(Player player, byte[] bytes)
    {
        if (bytes.Length == 0) return Task.CompletedTask;
        var slot = PendingLockstepProbes.GetValue(player, static _ => new PendingLockstepProbe());
        lock (slot) slot.Bytes = bytes;
        return Task.CompletedTask;
    }

    internal static byte[]? TakePendingLockstepProbe(Player player)
    {
        if (!PendingLockstepProbes.TryGetValue(player, out var slot)) return null;
        lock (slot)
        {
            var bytes = slot.Bytes;
            slot.Bytes = null;
            return bytes;
        }
    }

    // Serializes ackIndex, HncSender.NextIdleU32() (unsynchronized Salsa20 state), encryption, and socket write under
    // WireGates so deferred ticks and frame-synced Pongs never race on HNC state or transmit out of order.
    internal static async Task SendPong(NetworkStream stream, ConnectionCiphers ciphers, HncSender hnc, ClientInbox inbox,
        ushort serverDelayMs, int tickCount)
    {
        if (HasNoWire(ciphers)) return;
        var wire = WireGates.GetValue(ciphers, _ => new SemaphoreSlim(1, 1));
        var performance = MetricsFor(ciphers);
        long waitingAt = Stopwatch.GetTimestamp();
        await wire.WaitAsync().ConfigureAwait(false);
        performance.Elapsed(LatencyPhase.WireWait, waitingAt);
        long heldAt = Stopwatch.GetTimestamp();
        byte[]? rented = null;
        try
        {
            byte[] pong = InstanceProtocol.Pong(serverDelayMs, inbox.NextAckIndex(tickCount), hnc.NextIdleU32());
            rented = System.Buffers.ArrayPool<byte>.Shared.Rent(pong.Length);
            Buffer.BlockCopy(pong, 0, rented, 0, pong.Length);
            ciphers.Send.Process(rented.AsSpan(0, pong.Length));
            long writeAt = Stopwatch.GetTimestamp();
            try { await stream.WriteAsync(rented.AsMemory(0, pong.Length)).ConfigureAwait(false); }
            finally { performance.Elapsed(LatencyPhase.SocketWrite, writeAt); }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            wire.Release();
            performance.Elapsed(LatencyPhase.WireHold, heldAt);
        }
    }

    /// <summary>A hideout instance that belongs to someone else (a visit: <see cref="Player.InstanceOwner"/>): its 0x1d carries
    /// <see cref="AreaInstance.UnownedHideoutKind"/>, so the client shows its own "Leave Hideout" button.</summary>
    static bool UnownedHideout(Player player, ushort areaHash)
    {
        if (HideoutCatalog.ByArea(areaHash) is null || player.InstanceOwner is not { Length: > 0 } owner) return false;
        if (owner.StartsWith("guild:", StringComparison.OrdinalIgnoreCase))
        {
            return GameEvents.ResolveGuildStorageKey(player) is not { Length: > 2 } key
                || !key.StartsWith("g:", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(owner, "guild:" + key[2..], StringComparison.OrdinalIgnoreCase);
        }
        if (Saves.SaveNames.Equals(owner, CharacterName(player))) return false;
        if (player.Character.Account is { Length: > 0 } account)
        {
            if (Saves.SaveNames.Equals(owner, account)) return false;
            // InstanceOwner is a character name (InstanceDirectory), so another character on the same account owns
            // the same account hideout (matching HideoutEditing.OwnHideout / AccountHideout.HideoutAccount).
            if (Saves.IsOpen)
            {
                var store = new SqliteAccountStore(Saves.Db);
                if (store.FindCharacter(owner) is { } ownerChar
                    && Saves.SaveNames.Equals(store.GetAccount(ownerChar.AccountId)?.Name, account))
                    return false;
            }
        }
        return true;
    }

    // Composes every AreaHeader subscriber so an AchievementSets-only contributor cannot shadow a later module's
    // Terrain or Level override (e.g. Delve mine terrain or Simulacrum wave level).
    static AreaHeader? MergeAreaHeaders(Player player)
    {
        byte[]? terrain = null;
        IReadOnlyList<IReadOnlyDictionary<uint, int>>? groupedStats = null;
        byte? level = null;
        List<byte>? sets = null;
        bool any = false;
        foreach (var (owner, run) in GameEvents.AreaHeader.Subscribers(player))
        {
            AreaHeader? next = null;
            GameEventOwners.Guard(owner, nameof(GameEvents.AreaHeader), () => next = run(player));
            if (next is null) continue;
            any = true;
            terrain ??= next.Terrain;
            if (next.GroupedStats is { Count: > 0 }) groupedStats ??= next.GroupedStats;
            if (level is null && next.Level is > 0) level = next.Level;
            if (next.AchievementSets is { Count: > 0 } nextSets)
            {
                sets ??= [];
                foreach (byte set in nextSets)
                    if (!sets.Contains(set)) sets.Add(set);
            }
        }
        return any ? new AreaHeader(terrain, sets) { Level = level, GroupedStats = groupedStats } : null;
    }

    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionCiphers, SemaphoreSlim> WireGates = new();
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionCiphers, ConnectionPerformance> ConnectionMetrics = new();
    public static ConnectionPerformance MetricsFor(ConnectionCiphers ciphers) => ConnectionMetrics.GetValue(ciphers, _ => new());
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionCiphers, PacketHistory> PacketHistories = new();
    public static PacketHistory HistoryFor(ConnectionCiphers ciphers) => PacketHistories.GetValue(ciphers, _ => new());
}

/// <summary>Thrown when writing packets to the client socket fails with a transport/disposal error.</summary>
public sealed class OutputWriteFailedException(Exception inner) : IOException(inner.Message, inner);
