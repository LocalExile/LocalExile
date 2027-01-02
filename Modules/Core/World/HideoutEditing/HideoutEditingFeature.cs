using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

static partial class HideoutEditingFeature
{
    const string DecorationKeyPrefix = "deco:";
    const int MaxUncapturedCoordinate = 2048;
    static readonly ConditionalWeakTable<GameArea, SemaphoreSlim> ImportGates = new();

    static Dictionary<uint, HideoutCatalog.Doodad> DecorationsOf(Player player) =>
        player.Area.Store<Dictionary<uint, HideoutCatalog.Doodad>>("hideout.decorations")
            .GetOrAdd(default, static _ => []);

    static IEnumerable<Player> AreaPlayers(Player player) =>
        player.Frames.Players().Where(p => !p.Closed && !p.LeavingArea).Append(player).Distinct();

    static async Task BroadcastRebuildCollision(Player player, string reason)
    {
        // 0x0161 is not an EntityMessage, so a raw send overtook the frame's queued world records on the socket.
        // Stamp its world-header order key to uint.MaxValue (WorldOrder.Last) so both the server's frame delta
        // (StableSortByOrder) and the client's lockstep frame phases (0x142183ce0) execute 0x0161 AFTER all
        // Teleport/Rotation (0), 0x02bb Create (0xffffffff) and 0x02bd Remove (0xffffffff) records in the frame.
        foreach (var member in AreaPlayers(player))
        {
            if (member.Closed || member.LeavingArea) continue;
            byte[] packet = InstanceHideoutEditing.RebuildCollision();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6), uint.MaxValue);
            try { await SendOwnWorldRecord(member, packet, reason); }
            catch (Exception ex) when (IsDisconnectError(ex)) { }
        }
    }

    static async Task SendInUseDecorations(Player player, bool inUse, IEnumerable<uint> hashes)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout || hideout.Row is < 0 or > ushort.MaxValue) return;
        uint[] recordIds = [.. hashes.Distinct().Select(h => Mtx.ByHash(h)?.Id ?? 0u).Where(id => id != 0)];
        if (recordIds.Length == 0) return;
        await Send(player, InstanceHideoutEditing.InUseDecorations((ushort)hideout.Row, inUse, recordIds),
            $"0x0214 hideout {hideout.Row} decorations inUse={inUse} ({recordIds.Length} record(s))");
    }

    static bool PlacementInBounds(AreaLayout layout, int x, int y)
    {
        if (HideoutEditing.Cells(layout) is { } cells) return cells(x, y);
        int maxW = layout.GridW > 0 ? layout.GridW : MaxUncapturedCoordinate;
        int maxH = layout.GridH > 0 ? layout.GridH : MaxUncapturedCoordinate;
        return x >= 0 && y >= 0 && x < maxW && y < maxH;
    }

    static bool InEditableHideout(Player player)
    {
        if (!OwnHideout(player)) return false;
        if (global::Game.IsGuildHideoutInstance(player))
            return HideoutCatalog.ByArea(player.Layout.Hash) is { } current
                && (!GameEvents.GuildHideoutHash.Any || GameEvents.ResolveGuildHideoutHash(player) == current.Hash16);
        return HomeHideout(player)?.AreaHash16 == player.Layout.Hash;
    }

    static bool CanEditHere(Player player) =>
        player.Connection.PlayerSent && player.PendingTransfer is null && InEditableHideout(player);

    static bool CanPlaceDecoration(uint hash)
    {
        if (HideoutCatalog.DoodadByHash(hash) is ({ } type, _))
            return !HideoutCatalog.IsMapDevice(type) && HideoutCatalog.TypeOf(type) is var (components, _)
                && HideoutObject.CanSerialize(components);
        return global::Game.MtxEffects.Of(hash) is { PetType.Length: > 0 } pet
            && PetObject.CanSerialize(pet.PetComponents, pet.PetStates is not null);
    }

    static async Task<uint?> SpawnDecorationObject(Player player, global::Game.SavedHideoutDecoration saved, string label,
        Func<bool>? commit = null)
    {
        if (HideoutCatalog.DoodadByHash(saved.Hash) is null && global::Game.MtxEffects.Of(saved.Hash) is { PetType: { Length: > 0 } petType } pet)
            return await SpawnPet(player, saved, petType, pet, label);
        if (HideoutCatalog.DoodadByHash(saved.Hash) is not var (type, models) || string.IsNullOrEmpty(type)) return null;
        // Old layouts can contain a device as ordinary furniture. Preserve serializable models, but never spawn a Puzzle Cube.
        if (HideoutCatalog.IsMapDevice(type) && !global::Game.ServableMapDevice(type)) return null;
        if (HideoutCatalog.TypeOf(type) is not var (components, states) || !HideoutObject.CanSerialize(components)) return null;
        byte variation = HideoutCatalog.ClampVariation(saved.Hash, saved.Variation);
        if (variation != saved.Variation) saved = saved with { Variation = variation };
        string? model = HideoutCatalog.ModelForVariation(saved.Hash, saved.Variation)
            ?? (models is { Length: > 0 } ? models[Math.Clamp(saved.Variation, 0, models.Length - 1)] : null);
        uint id = player.TakeObjectId();
        var obj = new HideoutObject(saved.X, saved.Y, saved.Rotation, components,
            new HideoutDoodad(saved.Hash, saved.Variation, 0),
            [.. states.Select(s => s == "variation" ? (int)saved.Variation : 0)], model)
        {
            SharedTimers = HideoutCatalog.SharedTimers(type),
            DisplayCase = type == HideoutCatalog.ItemDisplayCaseType ? DisplayCaseData(player, saved.Key) : null,
            Mirrored = saved.Mirrored,
        };
        if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(type), obj.Blob()),
            $"0x02bb {label} 0x{id:x} ({type}) at ({saved.X}, {saved.Y})")) return null;
        if (commit is not null)
        {
            try
            {
                if (!commit())
                {
                    await global::Game.SendWorldRemoval(player, id, "discard stale hideout decoration replacement");
                    return null;
                }
            }
            catch
            {
                await global::Game.SendWorldRemoval(player, id, "discard unsaved hideout decoration replacement");
                throw;
            }
        }
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
            $"0x01a9 {label} 0x{id:x} enters wake zone");
        var doodad = new HideoutCatalog.Doodad(saved.Key, saved.Hash, type, model, saved.X, saved.Y, saved.Rotation, saved.Variation)
        {
            CollisionRadius = HideoutCatalog.CollisionRadius(model),
            Mirrored = saved.Mirrored,
        };
        AddAreaDecoration(player, id, doodad);
        await RegisterStationaryCollision(player, id, type, saved.X, saved.Y, saved.Rotation, saved.Key, model, saved.Mirrored);
        return id;
    }

    // A pet has no HideoutDoodads row: its Pet.dat object stands with no owner to follow (PetAi 0), at its saved facing.
    static async Task<uint?> SpawnPet(Player player, global::Game.SavedHideoutDecoration saved, string type,
        CosmeticEffects.Effect pet, string label)
    {
        if (!PetObject.CanSerialize(pet.PetComponents, pet.PetStates is not null))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {label} pet {type}: components {string.Join(", ", pet.PetComponents ?? [])} not supported");
            return null;
        }
        uint id = player.TakeObjectId();
        await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type),
            new PetObject(saved.X, saved.Y, 0, pet.PetComponents, pet.PetStates) { Rotation = saved.Rotation }.Blob()),
            $"0x02bb {label} pet 0x{id:x} ({type}) at ({saved.X}, {saved.Y})");
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
            $"0x01a9 {label} pet 0x{id:x} enters wake zone");
        AddAreaDecoration(player, id, new HideoutCatalog.Doodad(saved.Key, saved.Hash, type, null, saved.X, saved.Y, saved.Rotation, saved.Variation));
        await RegisterStationaryCollision(player, id, type, saved.X, saved.Y, saved.Rotation, saved.Key);
        return id;
    }

    static void AddAreaDecoration(Player player, uint id, HideoutCatalog.Doodad doodad)
    {
        var areaDecorations = DecorationsOf(player);
        lock (areaDecorations) areaDecorations[id] = doodad;
        foreach (var member in AreaPlayers(player))
            member.SetHideoutDoodad(id, doodad);
    }

    /// <summary>Copies the area's spawned custom hideout decorations into an entering player's doodad lookup and
    /// syncs S→C 0x0214 in-use decoration record bits for the hideout owner.</summary>
    internal static async Task SyncAreaDecorations(Player player)
    {
        var inUseHashes = new List<uint>();
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var area = player.Area;
        var instance = player.Instance;
        // Keep only Gateway data with the area's objects, so a module reload cannot lose the id-to-save-key map.
        var areaDecorations = DecorationsOf(player);
        KeyValuePair<uint, HideoutCatalog.Doodad>[] snapshot;
        lock (areaDecorations) snapshot = [.. areaDecorations];
        foreach (var (id, doodad) in snapshot)
        {
            if (!player.Area.Objects.Has(id)) continue;
            player.SetHideoutDoodad(id, doodad);
            inUseHashes.Add(doodad.Hash);
            if (doodad.Type is { } type && !player.HideoutEditor.TryGet(id, out _))
                await global::Game.RegisterPlayerCollision(player, id, type, doodad.X, doodad.Y, doodad.Rotation,
                    doodad.Name, doodad.Model, doodad.Mirrored);
        }
        await SyncStations(player, entering: true);
        if (OwnHideout(player))
        {
            if (global::Game.AccountMapDevice(player) is { Hash: not 0 } device)
                inUseHashes.Add(device.Hash);
            if (inUseHashes.Count > 0)
                await SendInUseDecorations(player, inUse: true, inUseHashes);
        }
        await SyncHideoutRulesBinding(player, clearIfNone: true, area, instance);
        await SyncHideoutMusic(player);
    }

    static int MusicOverrideStatValue(ushort? musicRow) =>
        musicRow is null or 0 or InstanceHideoutEditing.DefaultMusicRow ? 0 : musicRow.Value;

    static bool IsDisconnectError(Exception ex) =>
        ex is IOException or ObjectDisposedException
            or System.Net.Sockets.SocketException or OperationCanceledException;

    // Shared on GameArea using a runtime type (long[] = [value, version]) so module hot-reload
    // never splits the music version counter across old and new HideoutEditing assemblies.
    static long[] MusicStateOf(GameArea area) =>
        area.Store<long[]>("hideout.music").GetOrAdd(default, static _ => new long[2]);

    static long CurrentMusicVersion(long[] state)
    {
        lock (state) return state[1];
    }

    static (long[] State, int Value, long Version) SetAreaMusicValue(GameArea area, ushort? musicRow)
    {
        int value = MusicOverrideStatValue(musicRow);
        var state = MusicStateOf(area);
        lock (state)
        {
            state[0] = value;
            state[1]++;
            return (state, value, state[1]);
        }
    }

    static bool IsMusicRecipient(Player member, GameArea area, InstanceState? instance) =>
        !member.Closed && !member.LeavingArea
        && ReferenceEquals(member.Area, area)
        && (instance is null || ReferenceEquals(member.Instance, instance));

    // Include Instance.PlayersSnapshot alongside Frames.Players so already-entered visitors between
    // PlayerEntered and AreaFrames.Join still receive music edits without waiting for re-entry.
    static List<Player> MusicRecipients(Player player, GameArea area, AreaFrames frames, InstanceState? instance)
    {
        var seen = new HashSet<Player>(ReferenceEqualityComparer.Instance);
        var recipients = new List<Player>();
        void Add(Player candidate)
        {
            if (IsMusicRecipient(candidate, area, instance) && seen.Add(candidate))
                recipients.Add(candidate);
        }
        Add(player);
        foreach (var member in frames.Players())
            Add(member);
        if (instance is not null)
        {
            foreach (var member in instance.PlayersSnapshot)
                if (InstancePresence.IsInGame(member))
                    Add(member);
        }
        return recipients;
    }

    // World::UpdateMusic (0x141658e10) reads primary area stat map_music_override (0x21e5 / Stat.MapMusicOverride)
    // and plays Music.dat[val] (0 = hideout default, 1 = Silence, 2 = Random, >2 = track row).
    static async Task SendMusicOverride(Player member, GameArea area, InstanceState? instance,
        long[] state, byte[] packet, int value, long version)
    {
        if (!IsMusicRecipient(member, area, instance) || CurrentMusicVersion(state) != version) return;
        try
        {
            // Keep atGate null so Program.Send preserves still for SendAsync's send-gate check.
            await Send(member, packet, $"0x019e hideout music override {value}",
                still: () => IsMusicRecipient(member, area, instance) && CurrentMusicVersion(state) == version);
        }
        catch (Exception ex) when (IsDisconnectError(ex)) { }
    }

    static async Task SyncHideoutMusic(Player player)
    {
        var area = player.Area;
        var instance = player.Instance;
        var state = MusicStateOf(area);
        long versionBefore = CurrentMusicVersion(state);
        int loaded = MusicOverrideStatValue(global::Game.AccountHideoutMusic(player));
        int value;
        long version;
        lock (state)
        {
            if (state[1] != versionBefore) (value, version) = ((int)state[0], state[1]);
            else (value, version) = (loaded, versionBefore);
        }
        if (value == 0) return;
        byte[] packet = InstanceProtocol.AreaStatUpdate((ushort)Stat.MapMusicOverride, value);
        await SendMusicOverride(player, area, instance, state, packet, value, version);
    }

    static async Task BroadcastHideoutMusic(Player player, GameArea area, AreaFrames frames, InstanceState? instance,
        long[] state, int value, long version)
    {
        if (CurrentMusicVersion(state) != version) return;
        byte[] packet = InstanceProtocol.AreaStatUpdate((ushort)Stat.MapMusicOverride, value);
        foreach (var member in MusicRecipients(player, area, frames, instance))
            await SendMusicOverride(member, area, instance, state, packet, value, version);
    }

    // S→C 0x02c9 HideoutRules (row 17) mode 0: bind a leaderboard map device's HideoutDoodads row + entity id.
    // 3.29 consumer 0x1406eb330 looks the row up in LeaderboardMapDevice.dat and resolves the entity for its UI.
    static bool IsLeaderboardMapDevice(int row, HideoutCatalog.Doodad device)
    {
        if (ClientTables.TableOrNull("LeaderboardMapDevice") is { } table)
            return table.Any(r => r.IntOrNull("Doodad") == row);
        // 3.29 client.db predates this table; the 3.29 LeaderboardMapDevice.dat rows are Delirium/Ritual/Expedition.
        string type = device.Type ?? "";
        return type.Contains("/DeliriumMapDevice/", StringComparison.Ordinal)
            || type.Contains("/RitualMapDevice/", StringComparison.Ordinal)
            || type.Contains("/ExpeditionMapDevice/", StringComparison.Ordinal);
    }

    static bool HasPlacedLeaderboardMapDevice(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        lock (player.HideoutDoodads)
            foreach (var (_, doodad) in player.HideoutDoodads)
                if (HideoutCatalog.IsPlaced(doodad))
                    return HideoutCatalog.DoodadRow(doodad.Hash) is int row && row is >= 0 and <= ushort.MaxValue
                        && IsLeaderboardMapDevice(row, doodad);
        return false;
    }

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is OutputWriteFailedException or System.Net.Sockets.SocketException or ObjectDisposedException
        || Program.OutputEnded(player) && ex is OperationCanceledException or InvalidOperationException;

    static async Task SyncHideoutRulesBinding(Player player, bool clearIfNone = false,
        GameArea? area = null, InstanceState? instance = null)
    {
        area ??= player.Area;
        instance ??= player.Instance;
        bool StillPresent() =>
            !player.Closed && !player.LeavingArea && !Program.OutputEnded(player)
            && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance);
        if (!StillPresent() || HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        uint deviceId = 0;
        HideoutCatalog.Doodad? device = null;
        lock (player.HideoutDoodads)
            foreach (var (id, doodad) in player.HideoutDoodads)
                if (HideoutCatalog.IsPlaced(doodad))
                {
                    deviceId = id;
                    device = doodad;
                    break;
                }
        int? row = device is not null ? HideoutCatalog.DoodadRow(device.Hash) : null;
        try
        {
            if (deviceId != 0 && device is not null && row is int validRow && validRow is >= 0 and <= ushort.MaxValue
                && IsLeaderboardMapDevice(validRow, device))
            {
                await Send(player, InstanceRulesets.HideoutRules((ushort)validRow, deviceId),
                    $"0x02c9 ruleset HideoutRules (row {InstanceRulesets.HideoutRulesetRow}) mode 0: "
                    + $"doodad row {validRow}, entity 0x{deviceId:x}",
                    still: StillPresent);
                return;
            }
            if (clearIfNone)
            {
                // HideoutDoodads is 0-based; ushort.MaxValue hits the NULL branch in 0x1416981b0
                // and clears [rdi + 0x18..+0x20] to nullptr instead of binding row 0.
                await Send(player, InstanceRulesets.HideoutRules(ushort.MaxValue, 0),
                    $"0x02c9 ruleset HideoutRules (row {InstanceRulesets.HideoutRulesetRow}) mode 0: "
                    + "clear leaderboard device binding",
                    still: StillPresent);
            }
        }
        catch (Exception ex) when (IsOutputFailure(player, ex)) { }
    }

    /// <summary>Spawns saved custom hideout decorations (placed via C→S 0x59/0x5a) when entering a hideout.</summary>
    internal static async Task SpawnDecorations(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var savedList = global::Game.AccountHideoutDecorations(player);
        foreach (var saved in savedList)
            await SpawnDecorationObject(player, saved, "saved hideout decoration");
        if (savedList.Count != 0) await SyncStations(player);
    }

    /// <summary>C→S 0x59 / 0x5a: places a hideout decoration at the requested grid cell, saves it and updates collision.</summary>
    internal static async Task PlaceDecoration(Player player, InstanceHideoutEditing.Place place)
    {
        Task Tell(string text) => Send(player, InstanceChat.ChatLine(text), $"0x0017 chat line \"{text}\"");
        string what = place.ByHash ? $"hash 0x{place.Id:x8}" : $"record {place.Id}";
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x{(place.ByHash ? InstanceHideoutEditing.PlaceByHashId : InstanceHideoutEditing.PlaceId):x4} place decoration "
            + $"{what} at ({place.X},{place.Y}) rotation {place.Rotation:0.###} variation {place.Variation} mirrored {place.Mirrored}");
        if (!CanEditHere(player) || (!global::Game.IsGuildHideoutInstance(player) && player.Character.Account is null) || !float.IsFinite(place.Rotation))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: not the character's own hideout, no account or a bad rotation");
            return;
        }
        if (!PlacementInBounds(player.Layout, place.X, place.Y))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what} at ({place.X},{place.Y}): out of bounds or unwalkable cell");
            return;
        }
        if ((place.ByHash ? place.Id : global::Game.OwnedRecord(player, place.Id)?.MtxTypeHash) is not uint hash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: not an owned record");
            return;
        }
        if (place.ByHash && GameEvents.OwnedCosmetics.Any && global::Game.Mtx.ByHash(hash) is not null
            && !global::Game.OwnedCosmeticHashes(player).Contains(hash))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: a cosmetic the player does not own");
            return;
        }
        if (HideoutCatalog.HideoutNpcIdByHash(hash) is { } npcId)
        {
            await PlaceHideoutNpc(player, npcId, place, Tell);
            return;
        }
        var fixedGroup = HideoutCatalog.FixedGroupByHash(hash);
        if (fixedGroup is { GroupId: "MapDevice" } mapDeviceGroup)
        {
            string? deviceType = HideoutCatalog.DoodadByHash(hash)?.Type;
            if (deviceType is null || !global::Game.ServableMapDevice(deviceType))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} refused map device {deviceType}: unknown type, unsupported components or a puzzle this server does not run");
                await Tell("This map device cannot be placed on this server yet.");
                return;
            }
            uint clampHash = mapDeviceGroup.IsBase ? (TemplateMapDeviceHash(player) ?? hash) : hash;
            byte devVar = HideoutCatalog.ClampVariation(clampHash, place.Variation);
            if (mapDeviceGroup.IsBase)
            {
                uint? previousHash = global::Game.AccountMapDevice(player)?.Hash;
                global::Game.SetAccountMapDevice(player, null, new HideoutPlacement(place.X, place.Y, place.Rotation));
                global::Game.SetAccountHideoutAppearance(player, player.Layout.Id, global::Game.MapDeviceKey,
                    new(devVar, place.Mirrored));
                await RefreshMapDevice(player);
                if (previousHash is uint oldHash && oldHash != 0 && oldHash != hash)
                    await SendInUseDecorations(player, inUse: false, [oldHash]);
                return;
            }
            await ReplaceMapDevice(player,
                new(global::Game.MapDeviceKey, hash, place.X, place.Y, place.Rotation, devVar, place.Mirrored));
            return;
        }
        if (HideoutCatalog.DoodadByHash(hash) is ({ } deviceTypeFallback, _)
            && HideoutCatalog.IsMapDevice(deviceTypeFallback))
        {
            if (!global::Game.ServableMapDevice(deviceTypeFallback))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} refused map device {deviceTypeFallback}: "
                    + "unknown type, unsupported components or a puzzle this server does not run");
                await Tell("This map device cannot be placed on this server yet.");
                return;
            }
            await ReplaceMapDevice(player, new(global::Game.MapDeviceKey, hash, place.X, place.Y, place.Rotation,
                HideoutCatalog.ClampVariation(hash, place.Variation), place.Mirrored));
            return;
        }
        List<(uint Id, string Key, uint Hash)>? replacingStationSkins = null;
        if (fixedGroup is var (groupId, isBase) && FixedGroupKey(groupId) is { } stationKey)
        {
            bool isSkinnableFamily = stationKey is "stash" or "guild-stash" or "waypoint" or "bench" or "harvest";
            if (isSkinnableFamily && isBase)
            {
                if (FindEditorObjectByKey(player, stationKey) is null && !IsFixedGroupUnlocked(player, groupId))
                {
                    await Tell("You have not unlocked this station for your hideout yet.");
                    return;
                }
                var priorAppearances = SnapshotAppearances(player);
                byte clampedVar = HideoutCatalog.ClampVariation(hash, place.Variation);
                var pos = new HideoutPlacement(place.X, place.Y, place.Rotation);
                global::Game.SetAccountHideoutPlacement(player, player.Layout.Id, stationKey, pos);
                if (HideoutCatalog.HideoutDoodadComponentIndex(HideoutCatalog.DoodadByHash(hash)?.Type) >= 0)
                    global::Game.SetAccountHideoutAppearance(player, player.Layout.Id, stationKey,
                        new(clampedVar, place.Mirrored));
                var removedHashes = await RemoveStationSkins(player, stationKey);
                if (removedHashes.Count > 0)
                {
                    await SyncStations(player);
                    await ClearUnusedHashes(player, removedHashes);
                }
                if (FindEditorObjectByKey(player, stationKey) is uint liveStationId)
                {
                    await MoveHideoutObjectCore(player, liveStationId, place.X, place.Y, place.Rotation,
                        clampedVar, place.Mirrored, persist: false, priorAppearances: priorAppearances);
                }
                else if (removedHashes.Count == 0 && stationKey == "harvest"
                    && IsFixedGroupUnlocked(player, groupId)
                    && LeagueFor(player).Modules.Contains("Harvest"))
                {
                    await RestoreStation(player, "harvest");
                    await BroadcastRebuildCollision(player,
                        "rebuild hideout collision after restoring harvest");
                    await PushOutOfCollision(player);
                }
                else if (removedHashes.Count > 0)
                {
                    await BroadcastRebuildCollision(player, $"rebuild hideout collision after restoring {stationKey}");
                    await PushOutOfCollision(player);
                }
                return;
            }
            if (isSkinnableFamily && !isBase)
            {
                if (FindEditorObjectByKey(player, stationKey) is null && !IsFixedGroupUnlocked(player, groupId))
                {
                    await Tell("You have not unlocked this station for your hideout yet.");
                    return;
                }
                replacingStationSkins = GetStationSkins(player, stationKey);
            }
            else if (!isSkinnableFamily && FindEditorObjectByKey(player, stationKey) is uint existingFixedId)
            {
                await MoveHideoutObjectCore(player, existingFixedId, place.X, place.Y, place.Rotation,
                    HideoutCatalog.ClampVariation(hash, place.Variation), place.Mirrored, persist: true);
                return;
            }
            else if (!isSkinnableFamily
                && FindDecorationByFixedGroup(player, groupId, hash) is uint existingFixedDecoId)
            {
                await MoveHideoutObjectCore(player, existingFixedDecoId, place.X, place.Y, place.Rotation,
                    HideoutCatalog.ClampVariation(hash, place.Variation), place.Mirrored, persist: true);
                return;
            }
            else if (!isSkinnableFamily && !IsFixedGroupUnlocked(player, groupId))
            {
                await Tell("You have not unlocked this station for your hideout yet.");
                return;
            }
        }
        else if (fixedGroup is { GroupId: "Recombinator" })
        {
            if (FindDecorationByHash(player, hash) is uint existingRecombId)
            {
                await MoveHideoutObjectCore(player, existingRecombId, place.X, place.Y, place.Rotation,
                    HideoutCatalog.ClampVariation(hash, place.Variation), place.Mirrored, persist: true);
                return;
            }
            if (!IsFixedGroupUnlocked(player, "Recombinator"))
            {
                await Tell("You have not unlocked this station for your hideout yet.");
                return;
            }
        }
        if (!CanPlaceDecoration(hash))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what} (0x{hash:x8}): unknown or unsupported decoration type");
            await Tell("This decoration cannot be placed on this server yet.");
            return;
        }
        string key = DecorationKeyPrefix + Guid.NewGuid().ToString("N")[..12];
        var saved = new global::Game.SavedHideoutDecoration(key, hash, place.X, place.Y, place.Rotation,
            HideoutCatalog.ClampVariation(hash, place.Variation), place.Mirrored);
        uint id;
        List<uint>? replacedSkinHashes = null;
        if (replacingStationSkins is { Count: > 0 })
        {
            var replacedKeys = new HashSet<string>(replacingStationSkins.Select(s => s.Key), StringComparer.Ordinal);
            int limit = global::Game.MaxHideoutDecorations;
            if (global::Game.AccountHideoutDecorations(player).Count(d => !replacedKeys.Contains(d.Key)) >= limit)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: "
                    + $"hideout decoration limit ({limit}) reached");
                await Tell($"Hideout decoration limit ({limit}) reached.");
                return;
            }
            if (await SpawnDecorationObject(player, saved, "hideout decoration",
                    commit: () => global::Game.ReplaceAccountHideoutDecorations(player, player.Layout.Id,
                        replacedKeys, saved)) is not uint spawnedId)
            {
                await Tell("This decoration cannot be placed on this server yet.");
                return;
            }
            id = spawnedId;
            replacedSkinHashes = [];
            var areaDecorations = DecorationsOf(player);
            foreach (var (oldId, oldKey, oldHash) in replacingStationSkins)
            {
                lock (areaDecorations) areaDecorations.Remove(oldId);
                await ForgetDecoration(player, oldId);
                await global::Game.SendWorldRemoval(player, oldId,
                    $"0x02bd replace hideout skin {oldKey} (0x{oldId:x})");
                replacedSkinHashes.Add(oldHash);
            }
        }
        else
        {
            if (!global::Game.AddAccountHideoutDecoration(player, player.Layout.Id, saved))
            {
                int limit = global::Game.MaxHideoutDecorations;
                Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: "
                    + $"hideout decoration limit ({limit}) reached");
                await Tell($"Hideout decoration limit ({limit}) reached.");
                return;
            }
            if (await SpawnDecorationObject(player, saved, "hideout decoration") is not uint spawnedId)
            {
                global::Game.RemoveAccountHideoutDecoration(player, player.Layout.Id, key);
                await Tell("This decoration cannot be placed on this server yet.");
                return;
            }
            id = spawnedId;
        }
        await SendInUseDecorations(player, inUse: true, [hash]);
        if (replacedSkinHashes is { Count: > 0 })
            await ClearUnusedHashes(player, replacedSkinHashes);
        await SyncStations(player);
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after placing {key} (0x{id:x})");
        await PushOutOfCollision(player);
    }

    static uint? TemplateMapDeviceHash(Player player) =>
        HideoutCatalog.ByArea(player.Layout.Hash)?.Doodads.FirstOrDefault(HideoutCatalog.IsPlaced)?.Hash;

    static bool IsFixedGroupUnlocked(Player player, string groupId)
    {
        HashSet<int> lqfs;
        lock (player.Character.LeagueQuestFlags)
            lqfs = new HashSet<int>(player.Character.LeagueQuestFlags);
        if (groupId == "HarvestCraftingBench" && lqfs.Contains(Quests.League.HarvestOshabiIntroduced))
            return true;
        if (groupId == "HeistLocker" && lqfs.Contains(Quests.League.HeistFoundCoin))
            return true;
        if (groupId == "GraftLocker" && lqfs.Contains(636)) // ChayulaLeagueAreaUnlocked
            return true;
        return HideoutUnlockCatalog.FixedDoodadById(groupId)?.LeagueFlag is not int reqLqf
            || lqfs.Contains(reqLqf);
    }

    static string? FixedGroupKey(string groupId) => groupId switch
    {
        "Stash" => "stash",
        "GuildStash" => "guild-stash",
        "Waypoint" => "waypoint",
        "CraftingBench" => "bench",
        "MapDevice" => global::Game.MapDeviceKey,
        "HarvestCraftingBench" => "harvest",
        "GraftLocker" => "breach-locker",
        "HeistLocker" => "heist-locker",
        "ExpeditionLocker" => "expedition-locker",
        "SanctumLocker" => "sanctum-locker",
        "MercenaryBannerOne" => "mercenary-banner-1",
        "MercenaryBannerTwo" => "mercenary-banner-2",
        "MercenaryBannerThree" => "mercenary-banner-3",
        _ => null,
    };

    static uint? KnownHashForKey(string key) => key switch
    {
        "mercenary-banner-1" => HideoutCatalog.FixedBaseHash("MercenaryBannerOne"),
        "mercenary-banner-2" => HideoutCatalog.FixedBaseHash("MercenaryBannerTwo"),
        "mercenary-banner-3" => HideoutCatalog.FixedBaseHash("MercenaryBannerThree"),
        "sentinel-locker" => HideoutCatalog.DoodadHashByType(
            "Metadata/MiscellaneousObjects/Sentinel/SentinelLocker_Hideout"),
        "harvest" => HideoutCatalog.FixedBaseHash("HarvestCraftingBench"),
        "breach-locker" => HideoutCatalog.FixedBaseHash("GraftLocker"),
        "heist-locker" => HideoutCatalog.FixedBaseHash("HeistLocker"),
        "expedition-locker" => HideoutCatalog.FixedBaseHash("ExpeditionLocker"),
        "sanctum-locker" => HideoutCatalog.FixedBaseHash("SanctumLocker"),
        "stash" => HideoutCatalog.FixedBaseHash("Stash"),
        "guild-stash" => HideoutCatalog.FixedBaseHash("GuildStash"),
        "waypoint" => HideoutCatalog.FixedBaseHash("Waypoint"),
        "bench" => HideoutCatalog.FixedBaseHash("CraftingBench"),
        global::Game.MapDeviceKey => HideoutCatalog.FixedBaseHash("MapDevice"),
        _ => null,
    };

    static string? KnownTypeForKey(string key) => key switch
    {
        "stash" => StashObject.MetadataPath,
        "guild-stash" => StashObject.GuildMetadataPath,
        "waypoint" => WaypointObject.MetadataPath,
        "bench" => HideoutCatalog.CraftingBenchType,
        "harvest" => "Metadata/MiscellaneousObjects/Harvest/CraftingSilo_Hideout",
        "breach-locker" => "Metadata/MiscellaneousObjects/Brequel/GraftLocker_Hideout",
        "heist-locker" => "Metadata/MiscellaneousObjects/Heist/HeistStash_Hideout",
        "expedition-locker" => "Metadata/MiscellaneousObjects/Expedition/ExpeditionStash_Hideout",
        "sanctum-locker" => "Metadata/MiscellaneousObjects/Sanctum/SanctumLocker_Hideout",
        "sentinel-locker" => "Metadata/MiscellaneousObjects/Sentinel/SentinelLocker_Hideout",
        "mercenary-banner-1" or "mercenary-banner-2" or "mercenary-banner-3"
            => "Metadata/MiscellaneousObjects/HideoutDoodad",
        _ => null,
    };

    static uint? FindEditorObjectByKey(Player player, string key)
    {
        if (key == "waypoint" && player.HideoutEditor.TryGet(WaypointCatalog.ObjectId, out _))
            return WaypointCatalog.ObjectId;
        foreach (var (id, entry) in player.HideoutEditor.All())
            if (entry.Key == key)
                return id;
        return null;
    }

    static uint? FindDecorationByHash(Player player, uint hash)
    {
        var areaDecorations = DecorationsOf(player);
        lock (areaDecorations)
        {
            foreach (var (id, d) in areaDecorations)
                if (d.Hash == hash && d.Name.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
                    return id;
        }
        return null;
    }

    static uint? FindDecorationByFixedGroup(Player player, string groupId, uint preferredHash)
    {
        var areaDecorations = DecorationsOf(player);
        uint? groupMatch = null;
        lock (areaDecorations)
        {
            foreach (var (id, d) in areaDecorations)
            {
                if (!d.Name.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)) continue;
                if (d.Hash == preferredHash) return id;
                if (groupMatch is null
                    && HideoutCatalog.FixedGroupByHash(d.Hash) is { } g && g.GroupId == groupId)
                    groupMatch = id;
            }
        }
        return groupMatch;
    }

    static List<(uint Id, string Key, uint Hash)> GetStationSkins(Player player, string familyKey)
    {
        var areaDecorations = DecorationsOf(player);
        List<(uint Id, string Key, uint Hash)> result = [];
        lock (areaDecorations)
        {
            foreach (var (id, d) in areaDecorations)
            {
                if (!d.Name.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)) continue;
                if (global::Game.HideoutStationSkin(d.Type) != familyKey) continue;
                result.Add((id, d.Name, d.Hash));
            }
        }
        return result;
    }

    static async Task<List<uint>> RemoveStationSkins(Player player, string familyKey)
    {
        var areaDecorations = DecorationsOf(player);
        var toRemove = GetStationSkins(player, familyKey);
        var removedHashes = new List<uint>();
        foreach (var (id, key, hash) in toRemove)
        {
            if (!global::Game.RemoveAccountHideoutDecoration(player, player.Layout.Id, key)) continue;
            lock (areaDecorations) areaDecorations.Remove(id);
            await ForgetDecoration(player, id);
            await global::Game.SendWorldRemoval(player, id,
                $"0x02bd replace hideout {familyKey} skin {key} (0x{id:x})");
            removedHashes.Add(hash);
        }
        return removedHashes;
    }

    static async Task ClearUnusedHashes(Player player, IEnumerable<uint> candidateHashes)
    {
        var areaDecorations = DecorationsOf(player);
        List<uint> unused;
        lock (areaDecorations)
            unused = [.. candidateHashes.Distinct()
                .Where(h => h != 0 && !areaDecorations.Values.Any(d => d.Hash == h))];
        if (unused.Count > 0)
            await SendInUseDecorations(player, inUse: false, unused);
    }

    static uint? FindNpcObjectId(Player player, string canonicalNpcId)
    {
        lock (player.Npcs)
        {
            foreach (var (id, spawned) in player.Npcs)
                if (HideoutUnlockCatalog.CanonicalHideoutNpcId(spawned.Npc.Id) == canonicalNpcId)
                    return id;
        }
        return null;
    }

    static bool IsHideoutNpcUnlocked(Player player, string canonicalNpcId, NpcCatalog.Placement? placement)
    {
        const string helenaHideoutId = "Metadata/NPC/Missions/Hideout/Helena";
        if (global::Game.IsGuildHideoutInstance(player))
            return canonicalNpcId == helenaHideoutId;

        bool sameCharacter = string.IsNullOrEmpty(player.InstanceOwner)
            || Saves.SaveNames.Equals(player.InstanceOwner, CharacterName(player));
        bool sameOwnerLeague = sameCharacter;
        HashSet<string>? invitedSet = null;
        HashSet<int>? ownerLqfs = null;
        HashSet<int>? ownerQfRows = null;
        if (Saves.IsOpen && global::Game.HideoutOwnerIdentity(player) is
            { Account: var ownerAccount, League: { Length: > 0 } ownerLeague, CharacterName: var ownerChar })
        {
            sameOwnerLeague = Saves.SaveNames.Equals(ownerAccount, player.Character.Account)
                && string.Equals(ownerLeague, player.Character.League, StringComparison.OrdinalIgnoreCase);
            var ownerStash = sameOwnerLeague
                ? PersonalStashOf(player)
                : AccountStash.For(AccountStash.Key(ownerAccount, ownerLeague),
                    global::Game.ItemsForLeague(ownerLeague));
            invitedSet = ownerStash.InvitedHideoutNpcs();
            if (!sameOwnerLeague)
                ownerLqfs = ownerStash.LeagueQuestFlags.ToHashSet();
            if (!sameCharacter && CharacterSaves.Load(ownerChar)?.QuestFlags is { } savedQfs)
                ownerQfRows = [.. Quests.Rows(savedQfs)];
        }
        else if (Saves.IsOpen && string.IsNullOrEmpty(player.InstanceOwner))
        {
            invitedSet = PersonalStashOf(player).InvitedHideoutNpcs();
        }
        if (sameOwnerLeague)
        {
            lock (player.Character.LeagueQuestFlags)
                ownerLqfs = new HashSet<int>(player.Character.LeagueQuestFlags);
        }
        if (sameCharacter)
            ownerQfRows = [.. Quests.Rows(player.Character.QuestFlagsSnapshot())];

        bool invited = false;
        if (invitedSet is not null)
        {
            if (HideoutUnlockCatalog.HideoutNpcByHideoutId(canonicalNpcId) is { } unlock)
            {
                for (int i = 0; i < unlock.HideoutNpcIds.Count; i++)
                    if (invitedSet.Contains(unlock.HideoutNpcIds[i])) { invited = true; break; }
            }
            else
            {
                invited = invitedSet.Contains(canonicalNpcId);
            }
        }

        if (placement is null)
        {
            if (invited) return true;
            if (HideoutUnlockCatalog.HideoutNpcByHideoutId(canonicalNpcId)?.LeagueFlag is int lqf)
                return ownerLqfs?.Contains(lqf) == true;
            return false;
        }
        if (placement.RequiresInvite && !invited) return false;
        if (placement.RequiredLeagueFlag is int reqLqf && !invited && ownerLqfs?.Contains(reqLqf) != true)
            return false;
        if (placement.RequiredQuestFlag is int reqQf && !invited)
        {
            bool helenaFallback = canonicalNpcId == helenaHideoutId
                && ownerLqfs?.Contains(Quests.League.HaveHideout) == true;
            if (!helenaFallback && ownerQfRows?.Contains(reqQf) != true) return false;
        }
        return true;
    }

    static async Task PlaceHideoutNpc(Player player, string npcId, InstanceHideoutEditing.Place place,
        Func<string, Task> tell)
    {
        string canonical = HideoutUnlockCatalog.CanonicalHideoutNpcId(npcId);
        if (FindNpcObjectId(player, canonical) is uint existingId)
        {
            await MoveHideoutObjectCore(player, existingId, place.X, place.Y, place.Rotation, 0,
                place.Mirrored, persist: true);
            return;
        }
        var placement = NpcCatalog.HideoutNpcs.FirstOrDefault(
            p => HideoutUnlockCatalog.CanonicalHideoutNpcId(p.Id) == canonical);
        var npc = placement is not null ? Npcs.Place(placement) : Npcs.Find(canonical);
        if (npc is not { Supported: true })
        {
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} refused hideout NPC {canonical}: unknown or unsupported NPC");
            await tell("This NPC cannot be placed on this server yet.");
            return;
        }
        if (!IsHideoutNpcUnlocked(player, canonical, placement))
        {
            await tell("You have not unlocked this NPC for your hideout yet.");
            return;
        }
        global::Game.SetAccountHideoutPlacement(player, player.Layout.Id, "npc:" + npc.Id,
            new HideoutPlacement(place.X, place.Y, place.Rotation));
        var members = AreaPlayers(player).ToList();
        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea) continue;
            try { await global::Game.SpawnNpc(member, npc, place.X, place.Y, place.Rotation); }
            catch (Exception ex) when (IsDisconnectError(ex)) { }
        }
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after placing npc:{npc.Id}");
        await PushOutOfCollision(player);
    }

    /// <summary>C→S 0x5d: reclaims a placed decoration or map device variant for the owned MTX record ID.</summary>
    internal static async Task ReclaimDecorationByRecord(Player player, uint recordId)
    {
        if (!CanEditHere(player)) return;
        if (global::Game.OwnedRecord(player, recordId)?.MtxTypeHash is not uint hash)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout reclaim record {recordId}: "
                + "not an owned record");
            return;
        }
        if (global::Game.AccountMapDevice(player) is { } dev && dev.Hash == hash)
        {
            await ReplaceMapDevice(player, null);
            return;
        }
        uint? matchedId = null;
        uint? fallbackId = null;
        var areaDecorations = DecorationsOf(player);
        lock (areaDecorations)
        {
            foreach (var (id, d) in areaDecorations)
            {
                if (d.Hash != hash || !d.Name.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)) continue;
                if (d.Type == HideoutCatalog.ItemDisplayCaseType
                    && global::Game.DisplayCaseHasStoredItem(player, player.Layout.Id, d.Name))
                {
                    fallbackId ??= id;
                    continue;
                }
                matchedId = id;
                break;
            }
        }
        if ((matchedId ?? fallbackId) is not uint objectId)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout reclaim record {recordId} "
                + $"(0x{hash:x8}): no matching placed decoration");
            return;
        }
        await ReclaimDecoration(player, objectId);
    }

    /// <summary>C→S 0x5c (the editor's Delete key): reclaims a placed custom decoration (core stations and NPCs
    /// cannot be reclaimed).</summary>
    internal static async Task ReclaimDecoration(Player player, uint objectId)
    {
        if (!CanEditHere(player)) return;
        bool device;
        lock (player.HideoutDoodads)
            device = player.HideoutDoodads.GetValueOrDefault(objectId) is { } d && HideoutCatalog.IsPlaced(d)
                || global::Game.MapDeviceOfButton(player, objectId) is not null;
        if (device && global::Game.AccountMapDevice(player) is not null)
        {
            await ReplaceMapDevice(player, null);
            return;
        }
        if (!player.HideoutEditor.TryGet(objectId, out var entry) || !entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout reclaim 0x{objectId:x}: not a removable custom decoration");
            return;
        }
        if (global::Game.DisplayCaseHasStoredItem(player, player.Layout.Id, entry.Key))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout reclaim 0x{objectId:x}: display case holds a stored item");
            if (player.Commands is { } cmd)
                await cmd.Reply("Cannot reclaim this Item Display Case while it holds a stored item. Remove the displayed item first.");
            return;
        }
        uint? removedHash = null;
        var areaDecorations = DecorationsOf(player);
        lock (areaDecorations)
            if (areaDecorations.TryGetValue(objectId, out var existing)) removedHash = existing.Hash;
        if (!global::Game.RemoveAccountHideoutDecoration(player, player.Layout.Id, entry.Key)) return;
        bool hashStillInUse;
        lock (areaDecorations)
        {
            areaDecorations.Remove(objectId);
            hashStillInUse = removedHash is uint h && areaDecorations.Values.Any(d => d.Hash == h);
        }
        await ForgetDecoration(player, objectId);
        await global::Game.SendWorldRemoval(player, objectId,
            $"0x02bd reclaim hideout decoration {entry.Key} (0x{objectId:x})");
        if (removedHash is uint cleared && !hashStillInUse)
            await SendInUseDecorations(player, inUse: false, [cleared]);
        await SyncStations(player);
        await BroadcastRebuildCollision(player, "rebuild hideout collision after decoration reclaim");
    }

    // A map device variant placed from the panel takes the device's place: the old device goes, the new one is the
    // working device. Null goes back to the template's device, where the last device stood. The device is each player's
    // own view, as on entry, so everyone in the hideout has theirs replaced. The map portals standing at it close and the
    // run's remaining ones stand again where the new device puts them (one at a time for a single-portal device).
    static async Task ReplaceMapDevice(Player player, global::Game.SavedHideoutDecoration? variant)
    {
        uint? previousHash = global::Game.AccountMapDevice(player)?.Hash;
        HideoutCatalog.Doodad? last;
        lock (player.HideoutDoodads) last = player.HideoutDoodads.Values.FirstOrDefault(HideoutCatalog.IsPlaced);
        HideoutPlacement? at = variant is not null ? new(variant.X, variant.Y, variant.Rotation)
            : last is not null ? new(last.X, last.Y, last.Rotation) : null;
        global::Game.SetAccountMapDevice(player, variant, at);
        await RefreshMapDevice(player);
        if (previousHash is uint oldHash && oldHash != variant?.Hash)
            await SendInUseDecorations(player, inUse: false, [oldHash]);
        if (variant is { Hash: not 0 })
            await SendInUseDecorations(player, inUse: true, [variant.Hash]);
    }

    static async Task RefreshMapDevice(Player player)
    {
        var members = AreaPlayers(player).ToList();
        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea) continue;
            try { await PortalsRules.RemoveMapPortals(member); }
            catch (Exception ex) when (IsDisconnectError(ex)) { }
        }
        var previousView = Program.ViewOf.Value;
        try
        {
            foreach (var member in members)
            {
                if (member.Closed || member.LeavingArea) continue;
                try
                {
                    Program.ViewOf.Value = member;
                    bool hadLeaderboard = HasPlacedLeaderboardMapDevice(member);
                    await global::Game.RemoveHideoutDevice(member);
                    if (member.Closed || member.LeavingArea) continue;
                    member.Furniture = null;
                    await global::Game.SpawnHideoutDevice(member);
                    if (member.Closed || member.LeavingArea) continue;
                    await SyncHideoutRulesBinding(member, clearIfNone: hadLeaderboard);
                    if (MapDevice.AtEntrance(member.Layout.Hash, member.InstanceNumber) is { PortalsLeft: > 0 } open)
                        await PortalsRules.SpawnMapPortals(member, open);
                }
                catch (Exception ex) when (IsDisconnectError(ex)) { }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
        await BroadcastRebuildCollision(player, "rebuild hideout collision after replacing the map device");
        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea) continue;
            try { await PushOutOfCollision(member); }
            catch (Exception ex) when (IsDisconnectError(ex)) { }
        }
    }

    /// <summary>C→S 0x5e: mode 0 reclaims all custom decorations; mode 1 resets placements and decorations to defaults.</summary>
    internal static async Task ResetHideout(Player player, byte mode)
    {
        if (!CanEditHere(player)) return;
        if (global::Game.HideoutHasStoredDisplayCaseItems(player, player.Layout.Id))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout reset mode {mode}: an Item Display Case holds a stored item");
            if (player.Commands is { } cmd)
                await cmd.Reply("Cannot reset hideout while an Item Display Case holds a stored item. Remove all displayed items first.");
            return;
        }
        bool resetPlacements = mode != 0;
        uint? previousDeviceHash = global::Game.AccountMapDevice(player)?.Hash;
        if (!global::Game.ClearAccountHideoutDecorations(player, player.Layout.Id, resetPlacements)) return;
        var custom = player.HideoutEditor.All()
            .Where(o => o.Entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
            .ToList();
        var areaDecorations = DecorationsOf(player);
        var clearedHashes = new HashSet<uint>();
        if (resetPlacements && previousDeviceHash is uint prevDevice && prevDevice != 0)
            clearedHashes.Add(prevDevice);
        foreach (var (id, entry) in custom)
        {
            lock (areaDecorations)
            {
                if (areaDecorations.TryGetValue(id, out var d)) clearedHashes.Add(d.Hash);
                areaDecorations.Remove(id);
            }
            await ForgetDecoration(player, id);
            await global::Game.SendWorldRemoval(player, id,
                $"0x02bd reclaim hideout decoration {entry.Key} (0x{id:x})");
        }
        if (!resetPlacements && previousDeviceHash is uint keptDevice && keptDevice != 0)
            clearedHashes.Remove(keptDevice);
        player.Furniture = null;
        if (clearedHashes.Count > 0) await SendInUseDecorations(player, inUse: false, clearedHashes);
        if (resetPlacements && previousDeviceHash is not null) await RefreshMapDevice(player);
        await SyncStations(player);
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after 0x5e mode {mode}");
        if (player.Commands is { } commands)
            await commands.Reply(resetPlacements
                ? $"Hideout reset to default layout ({custom.Count} decoration(s) reclaimed; re-enter hideout to restore default station positions)."
                : $"Reclaimed {custom.Count} hideout decoration(s).");
    }

    /// <summary>C→S 0x255: validates, persists, and broadcasts the hideout music box selection (u16 Music.dat row; 0/0xffff = default).</summary>
    internal static async Task SetMusic(Player player, ushort musicRow)
    {
        if (player.Closed || player.LeavingArea || !CanEditHere(player)
            || (!global::Game.IsGuildHideoutInstance(player) && player.Character.Account is null)) return;
        if (HideoutCatalog.HideoutMusicName(musicRow) is not { } track)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0255 hideout music row {musicRow}: not available in hideouts");
            return;
        }
        var area = player.Area;
        var frames = player.Frames;
        var instance = player.Instance;
        (long[] State, int Value, long Version)? committed = null;
        Saves.Atomically(() =>
        {
            global::Game.SetAccountHideoutMusic(player, player.Layout.Id, musicRow);
            Saves.Db.OnCommit(() => committed = SetAreaMusicValue(area, musicRow));
        });
        if (committed is var (state, value, version))
            await BroadcastHideoutMusic(player, area, frames, instance, state, value, version);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0255 hideout music set to row {musicRow} ({track}), saved");
    }

    /// <summary>What a case at <paramref name="key"/> shows: its item (any league's, <see cref="global::Game.DisplayCaseContents"/>).
    /// A saved item that no longer loads shows an empty case rather than failing the hideout.</summary>
    static ItemDisplayCaseData DisplayCaseData(Player player, string key)
    {
        try
        {
            if (global::Game.DisplayCaseContents(player, player.Layout.Id, key) is not var (saved, otherLeague))
                return ItemDisplayCaseData.Empty;
            return new ItemDisplayCaseData(CharacterSaves.FromSaved(saved, ItemsFor(player)), otherLeague);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Item Display Case {key}: stored item not shown: {e.Message}");
            return ItemDisplayCaseData.Empty;
        }
    }

    /// <summary>S→C 0x2bc: the case shows what it now holds.</summary>
    static async Task RefreshDisplayCase(Player player, uint objectId, string key)
    {
        if (HideoutCatalog.TypeOf(HideoutCatalog.ItemDisplayCaseType) is not var (components, _)) return;
        int index = components.ToList().IndexOf("ItemDisplayCase");
        if (index < 0) return;
        var data = DisplayCaseData(player, key);
        await global::Game.SendWorldRecord(player, objectId, InstanceEntities.ItemDisplayCaseUpdate(objectId, (byte)index, data),
            $"0x02bc Item Display Case 0x{objectId:x} shows {(data.Item is null ? "nothing" : $"item 0x{data.Item.TypeHash:x8}")}");
    }

    /// <summary>Object click on a placed Item Display Case: walks up and opens S→C 0x7b kind 0x49.</summary>
    internal static async Task<bool> UseDisplayCase(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads) doodad = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
        if (doodad?.Type != HideoutCatalog.ItemDisplayCaseType) return false;
        if (!TryBeginObjectWalk(player, requestedAt, doodad.X, doodad.Y, player.StationaryInteractionSize(use.TargetId), out var walk))
            return true;
        var (action, now, _, stop, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current()
        {
            if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(stop, (doodad.X, doodad.Y), player.StationaryInteractionSize(use.TargetId)))
                return false;
            lock (player.HideoutDoodads) return player.HideoutDoodads.GetValueOrDefault(use.TargetId) == doodad;
        }
        if (!Current()) return true;
        await Send(player, InstanceWaypoints.OpenUi(InstanceHideoutEditing.DisplayCaseUi, use.TargetId),
            $"0x007b open Item Display Case 0x{use.TargetId:x} (kind 0x{InstanceHideoutEditing.DisplayCaseUi:x2})",
            still: Current);
        if (Current())
        {
            string window = DisplayCaseWindow(use.TargetId);
            player.ModuleWindow = window;
            player.ModuleWindowAnchor = (window, doodad.X, doodad.Y);
        }
        return true;
    }

    static string DisplayCaseWindow(uint id) => $"hideout.display-case:{id}";

    // All three mutations require the same open, unmoved case, including the destructive cross-league operation.
    static bool EditableCase(Player player, uint id, out HideoutEditing.Entry entry)
    {
        entry = null!;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Character.Account is null
            || player.ModuleWindow != DisplayCaseWindow(id) || player.ModuleWindowAnchor is not { } anchor
            || anchor.Owner != player.ModuleWindow || !CanEditHere(player) || !player.HideoutEditor.TryGet(id, out entry))
            return false;
        lock (player.HideoutDoodads)
            return player.HideoutDoodads.GetValueOrDefault(id) is { Type: HideoutCatalog.ItemDisplayCaseType } doodad
                && doodad.Name == entry.Key && (doodad.X, doodad.Y) == (anchor.X, anchor.Y)
                && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (doodad.X, doodad.Y),
                    player.StationaryInteractionSize(id));
    }

    static bool CaseStillPlaced(Player player, string key) =>
        !key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)
        || global::Game.AccountHideoutDecorations(player).Any(d => d.Key == key);

    /// <summary>C→S 0x67: places or swaps the cursor item into an Item Display Case, persisting per league across hideout visits.</summary>
    internal static async Task PlaceDisplayCaseItem(Player player, InstanceHideoutEditing.DisplayCasePlace place)
    {
        if (!EditableCase(player, place.ObjectId, out var entry)) return;
        var items = ItemsOf(player);
        if (PlayerInventories.Row(place.InventoryId) is not byte row || row != PlayerInventories.Cursor)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0067 display case 0x{place.ObjectId:x}: expected cursor inventory, got {place.InventoryId}");
            return;
        }
        var catalog = ItemsFor(player);
        InventoryItem? removed = null, restored = null;
        bool ok = Saves.Atomically(() =>
        {
            if (!CaseStillPlaced(player, entry.Key) || items.IsOffered(place.ItemId)) return false;
            var held = items.Items(PlayerInventories.Cursor).FirstOrDefault(i => i.Id == place.ItemId);
            if (held is null) return false;
            if (held.Item.Components.Contains("Quest") || catalog.Stash.IsQuestItem(held.Item.TypeHash)) return false;
            // One item per case: another league's item stays until it is destroyed there or here.
            if (global::Game.DisplayCaseContents(player, player.Layout.Id, entry.Key) is (_, true)) return false;
            var existing = global::Game.AccountDisplayCaseItem(player, player.Layout.Id, entry.Key);
            removed = items.Remove(PlayerInventories.Cursor, place.ItemId);
            if (removed is null) return false;
            if (!global::Game.SetAccountDisplayCaseItem(player, player.Layout.Id, entry.Key,
                    CharacterSaves.ToSaved(removed.Item, catalog.Mods)))
                throw new InvalidOperationException("Failed to persist Item Display Case item");
            if (existing is not null)
            {
                var prior = CharacterSaves.FromSaved(existing, catalog);
                restored = items.Put(PlayerInventories.Cursor, new InventoryItem(items.NewItemId(), 0, 0, prior));
            }
            return true;
        });
        if (!ok || removed is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0067 display case 0x{place.ObjectId:x}: item {place.ItemId} refused or not on cursor");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [removed.Id], restored is null ? [] : [restored]),
            $"0x00bf cursor: placed item {removed.Id} into Item Display Case 0x{place.ObjectId:x}");
        await RefreshDisplayCase(player, place.ObjectId, entry.Key);
    }

    /// <summary>C→S 0x68: toggles an Item Display Case; when turning off with a stored item, returns it to cursor or inventory.</summary>
    internal static async Task ToggleDisplayCase(Player player, InstanceHideoutEditing.DisplayCaseToggle toggle)
    {
        if (!EditableCase(player, toggle.ObjectId, out var entry)) return;
        if (toggle.Flag)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0068 display case 0x{toggle.ObjectId:x} toggle on");
            return;
        }
        var items = ItemsOf(player);
        byte targetRow = PlayerInventories.Cursor;
        InventoryItem? returned = null;
        bool ok = Saves.Atomically(() =>
        {
            if (!CaseStillPlaced(player, entry.Key)) return false;
            var existing = global::Game.AccountDisplayCaseItem(player, player.Layout.Id, entry.Key);
            if (existing is null) return false;
            var item = CharacterSaves.FromSaved(existing, ItemsFor(player));
            if (items.Items(PlayerInventories.Cursor).Count == 0)
            {
                targetRow = PlayerInventories.Cursor;
                returned = items.Put(PlayerInventories.Cursor, new InventoryItem(items.NewItemId(), 0, 0, item));
            }
            else if (ShapeOf(item) is { } shape && items.FreeCell(PlayerInventories.MainInventory, shape.Width, shape.Height, ShapeOf) is { } cell)
            {
                targetRow = PlayerInventories.MainInventory;
                returned = items.Put(PlayerInventories.MainInventory, new InventoryItem(items.NewItemId(), cell.X, cell.Y, item));
            }
            else return false;
            if (!global::Game.SetAccountDisplayCaseItem(player, player.Layout.Id, entry.Key, null))
                throw new InvalidOperationException("Failed to clear Item Display Case item");
            return true;
        });
        if (!ok || returned is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0068 display case 0x{toggle.ObjectId:x} reclaim: empty or no room");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(targetRow),
            items.NextRevision(targetRow), [], [returned]),
            $"0x00bf row {targetRow}: reclaimed item {returned.Id} from Item Display Case 0x{toggle.ObjectId:x}");
        await RefreshDisplayCase(player, toggle.ObjectId, entry.Key);
    }

    /// <summary>C→S 0x69: the case's "Destroy Item", offered for an item placed in another league (it cannot be taken
    /// here). The current league's item is never destroyed: it is taken back with "Take Item".</summary>
    internal static async Task DestroyDisplayCaseItem(Player player, uint objectId)
    {
        if (!EditableCase(player, objectId, out var entry)) return;
        bool destroyed = Saves.Atomically(() => CaseStillPlaced(player, entry.Key)
            && global::Game.DestroyOtherLeagueDisplayCaseItem(player, player.Layout.Id, entry.Key));
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0069 display case 0x{objectId:x} destroy: "
            + (destroyed ? "another league's item destroyed" : "no other league's item"));
        if (destroyed) await RefreshDisplayCase(player, objectId, entry.Key);
    }

    /// <summary>Creates the Monster Statue decorations saved for this account's hideout.</summary>
    internal static async Task SpawnMonsterStatues(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        foreach (var s in global::Game.AccountMonsterStatues(player))
        {
            uint id = player.TakeObjectId();
            await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(InstanceMonsterStatue.TypePath),
                InstanceMonsterStatue.Blob(s.X, s.Y, s.MonsterHash16, s.Scale, s.Variation, s.Rotation)),
                $"0x02bb saved monster statue at ({s.X}, {s.Y})");
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
                $"0x01a9 saved monster statue 0x{id:x} enters wake zone");
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1),
                $"0x1b2 saved monster statue 0x{id:x} idle");
        }
    }

    /// <summary>C→S 0x0209: the Monster Statue Creator used on a monster. Replaces it with the stone statue and saves it.</summary>
    internal static async Task CreateMonsterStatue(Player player, (uint Action, uint Target) create)
    {
        if (create.Action != InstanceMonsterStatue.CreatorAction)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0209 action 0x{create.Action:x8} is not the Monster Statue Creator");
            return;
        }
        if (!InEditableHideout(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0209 in {player.Layout.Id}: not the character's hideout");
            return;
        }
        SpawnedMonster? monster;
        monster = player.Area.Monsters.GetValueOrDefault(create.Target);
        if (monster?.Variety is not { } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0209 target 0x{create.Target:x}: not a known monster");
            return;
        }
        var (x, y) = monster.Walk.Position(AreaTime(player));
        uint id = player.TakeObjectId();
        await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(InstanceMonsterStatue.TypePath),
            InstanceMonsterStatue.Blob(x, y, variety.Hash16)), $"0x02bb monster statue of {variety} at ({x}, {y})");
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
            $"0x01a9 monster statue 0x{id:x} enters wake zone");
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 1),
            $"0x1b2 monster statue 0x{id:x} idle");
        await global::Game.SendWorldRemoval(player, create.Target,
            $"0x02bd remove the monster 0x{create.Target:x} turned into a statue");
        player.Area.Monsters.Remove(create.Target);
        if (CharacterName(player) is { } character)
            global::Game.AddAccountMonsterStatue(player,
                new CharacterSaves.SavedMonsterStatue(x, y, 0, variety.Hash16));
    }

    sealed record MovedMeta(uint Hash, string? Type, string? Model, byte PrevVariation, bool PrevMirrored,
        bool IsMapDevice, bool IsWaypoint, bool IsNpc);

    static IReadOnlyDictionary<string, global::Game.SavedHideoutAppearance> SnapshotAppearances(Player player) =>
        global::Game.SavedHideoutAppearances(player) is { } apps
            ? new Dictionary<string, global::Game.SavedHideoutAppearance>(apps, StringComparer.Ordinal)
            : new Dictionary<string, global::Game.SavedHideoutAppearance>(StringComparer.Ordinal);

    static MovedMeta ResolveMovedMetadata(Player player, uint objectId, string key, HideoutCatalog.Doodad? areaDoodad,
        IReadOnlyDictionary<string, global::Game.SavedHideoutAppearance>? priorAppearances = null)
    {
        var savedApp = (priorAppearances ?? global::Game.SavedHideoutAppearances(player))?.GetValueOrDefault(key);
        if (key == global::Game.MapDeviceKey)
        {
            HideoutCatalog.Doodad? dev;
            lock (player.HideoutDoodads) dev = player.HideoutDoodads.GetValueOrDefault(objectId);
            dev ??= global::Game.HideoutFurniture(player)?.Device;
            uint devHash = dev?.Hash ?? KnownHashForKey(key) ?? 0u;
            string? devType = dev?.Type ?? (devHash != 0 ? HideoutCatalog.DoodadByHash(devHash)?.Type : null);
            return new(devHash, devType, dev?.Model,
                dev is not null ? (byte)Math.Clamp(dev.Variation, 0, byte.MaxValue) : savedApp?.Variation ?? (byte)0,
                dev?.Mirrored ?? savedApp?.Mirrored ?? false,
                IsMapDevice: true, IsWaypoint: false, IsNpc: false);
        }
        if (objectId == WaypointCatalog.ObjectId || key == "waypoint")
        {
            var wp = player.Layout.Waypoint;
            var wpTemplate = HideoutCatalog.ByArea(player.Layout.Hash)?.First(WaypointObject.MetadataPath);
            uint wpHash = wp?.Hideout?.Hash ?? wpTemplate?.Hash ?? HideoutCatalog.FixedBaseHash("Waypoint") ?? 0u;
            byte wpVar = wp?.Hideout?.Variation ?? savedApp?.Variation ?? (byte)0;
            bool wpMirrored = wp?.Mirrored ?? savedApp?.Mirrored ?? false;
            return new(wpHash, WaypointObject.MetadataPath, wp?.Model ?? wpTemplate?.Model, wpVar, wpMirrored,
                IsMapDevice: false, IsWaypoint: true, IsNpc: false);
        }
        if (key.StartsWith("npc:", StringComparison.Ordinal))
            return new(0u, null, null, 0, false, IsMapDevice: false, IsWaypoint: false, IsNpc: true);
        if (areaDoodad is not null)
            return new(areaDoodad.Hash, areaDoodad.Type, areaDoodad.Model,
                (byte)Math.Clamp(areaDoodad.Variation, 0, byte.MaxValue), areaDoodad.Mirrored,
                IsMapDevice: false, IsWaypoint: false, IsNpc: false);
        if (key == "bench")
        {
            var bench = global::Game.HideoutFurniture(player)?.Bench;
            uint benchHash = bench?.Hash ?? KnownHashForKey(key) ?? 0u;
            var fallbackBench = priorAppearances is not null
                ? (HideoutCatalog.ByArea(player.Layout.Hash)?.First(HideoutCatalog.CraftingBenchType)
                    ?? HideoutCatalog.Default?.First(HideoutCatalog.CraftingBenchType))
                : bench;
            return new(benchHash, bench?.Type ?? HideoutCatalog.CraftingBenchType, bench?.Model,
                savedApp?.Variation ?? (byte)Math.Clamp(fallbackBench?.Variation ?? 0, 0, byte.MaxValue),
                savedApp?.Mirrored ?? fallbackBench?.Mirrored ?? false,
                IsMapDevice: false, IsWaypoint: false, IsNpc: false);
        }
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads) doodad = player.HideoutDoodads.GetValueOrDefault(objectId);
        if (doodad is not null)
            return new(doodad.Hash, doodad.Type, doodad.Model,
                (byte)Math.Clamp(doodad.Variation, 0, byte.MaxValue), doodad.Mirrored,
                IsMapDevice: false, IsWaypoint: false, IsNpc: false);
        string? knownType = KnownTypeForKey(key);
        uint knownHash = KnownHashForKey(key)
            ?? (knownType is not null ? HideoutCatalog.DoodadHashByType(knownType) ?? 0u : 0u);
        return new(knownHash, knownType, null, savedApp?.Variation ?? (byte)0, savedApp?.Mirrored ?? false,
            IsMapDevice: false, IsWaypoint: false, IsNpc: false);
    }

    static (uint Id, HideoutCatalog.Doodad Doodad)? FindPlacedMapDevice(Player player)
    {
        lock (player.HideoutDoodads)
            foreach (var (id, d) in player.HideoutDoodads)
                if (HideoutCatalog.IsPlaced(d))
                    return (id, d);
        return null;
    }

    static async Task SendAppearanceUpdates(Player player, uint targetId, MovedMeta meta,
        byte nextVariation, bool variationChanged, bool nextMirrored, bool mirroredChanged)
    {
        int compIdx = meta.Hash != 0 ? HideoutCatalog.HideoutDoodadComponentIndex(meta.Type) : -1;
        if (compIdx < 0) return;
        if (variationChanged)
            await global::Game.SendWorldRecord(player, targetId,
                InstanceHideoutEditing.HideoutDoodadUpdate(targetId, (byte)compIdx,
                    new HideoutDoodad(meta.Hash, nextVariation, 1)),
                $"0x02bc hideout doodad variation {meta.Type} 0x{targetId:x} -> {nextVariation}");
        if (mirroredChanged)
            await global::Game.SendWorldRecord(player, targetId,
                InstanceHideoutEditing.PositionedMirror(targetId, nextMirrored),
                $"0x01bf hideout mirror 0x{targetId:x} -> {nextMirrored}");
    }

    internal static async Task MoveHideoutObject(Player player, InstanceHideoutEditing.Move move)
    {
        if (!player.Connection.PlayerSent || player.PendingTransfer is not null) return;
        if (!InEditableHideout(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout move 0x{move.ObjectId:x}: {player.Layout.Id} is not the character's selected hideout");
            return;
        }
        if (!float.IsFinite(move.Rotation) || !PlacementInBounds(player.Layout, move.X, move.Y))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout move 0x{move.ObjectId:x} to ({move.X},{move.Y})");
            return;
        }
        await MoveHideoutObjectCore(player, move.ObjectId, move.X, move.Y, move.Rotation, move.Variation, move.Mirrored,
            persist: true, rebuildAndPush: true);
    }

    static async Task MoveHideoutObjectCore(Player player, uint objectId, int x, int y, float rotation,
        byte variation, bool mirrored, bool persist, bool rebuildAndPush = true,
        IReadOnlyDictionary<string, global::Game.SavedHideoutAppearance>? priorAppearances = null)
    {
        if (!player.HideoutEditor.TryGet(objectId, out var current))
        {
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} refused hideout move 0x{objectId:x}: not registered");
            return;
        }
        var areaDecorations = DecorationsOf(player);
        HideoutCatalog.Doodad? areaDoodad;
        lock (areaDecorations) areaDoodad = areaDecorations.GetValueOrDefault(objectId);

        var meta = ResolveMovedMetadata(player, objectId, current.Key, areaDoodad, priorAppearances);
        bool supportsHideoutDoodad = meta.Hash != 0 && HideoutCatalog.HideoutDoodadComponentIndex(meta.Type) >= 0;
        byte nextVariation = meta.Hash != 0 ? HideoutCatalog.ClampVariation(meta.Hash, variation) : (byte)0;
        bool nextMirrored = supportsHideoutDoodad ? mirrored : meta.PrevMirrored;
        bool variationChanged = supportsHideoutDoodad && nextVariation != meta.PrevVariation;
        bool mirroredChanged = supportsHideoutDoodad && nextMirrored != meta.PrevMirrored;
        string? nextModel = meta.Hash != 0
            ? (HideoutCatalog.ModelForVariation(meta.Hash, nextVariation) ?? meta.Model)
            : meta.Model;
        double? nextRadius = nextModel is not null
            ? HideoutCatalog.CollisionRadius(nextModel)
            : current.CollisionRadius;
        if (nextRadius is <= 0) nextRadius = current.CollisionRadius;
        var p = new HideoutPlacement(x, y, rotation);

        if (persist)
        {
            if (current.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
                global::Game.UpdateAccountHideoutDecoration(player, player.Layout.Id, current.Key,
                    p, nextVariation, nextMirrored);
            else if (current.Key == global::Game.MapDeviceKey)
                global::Game.UpdateAccountMapDevice(player, p, nextVariation, nextMirrored);
            else
            {
                global::Game.SetAccountHideoutPlacement(player, player.Layout.Id, current.Key, p);
                if (supportsHideoutDoodad && (variationChanged || mirroredChanged))
                    global::Game.SetAccountHideoutAppearance(player, player.Layout.Id, current.Key,
                        new(nextVariation, nextMirrored));
            }
        }
        var entry = current with { Position = p, CollisionRadius = nextRadius };
        player.HideoutEditor.Register(objectId, entry.Key, p.X, p.Y, p.Rotation,
            entry.BlockerSize, entry.CollisionRadius);

        var members = AreaPlayers(player).ToList();
        if (meta.IsMapDevice)
        {
            var sharedHull = meta.Type is not null
                ? StationaryCollision.ResolveHull(meta.Type, p.X, p.Y, p.Rotation, nextModel, mirrored: nextMirrored)
                : null;
            var previousView = Program.ViewOf.Value;
            try
            {
                foreach (var member in members)
                {
                    if (member.Closed || member.LeavingArea) continue;
                    try
                    {
                        var found = FindPlacedMapDevice(member);
                        if (found is not var (memberDeviceId, memberDevice)) continue;
                        var updatedDevice = memberDevice with
                        {
                            X = p.X, Y = p.Y, Rotation = p.Rotation,
                            Variation = nextVariation, Model = nextModel,
                            CollisionRadius = nextRadius ?? 0, Mirrored = nextMirrored,
                        };
                        member.HideoutEditor.Register(memberDeviceId, entry.Key, p.X, p.Y, p.Rotation,
                            entry.BlockerSize, entry.CollisionRadius);
                        member.SetHideoutDoodad(memberDeviceId, updatedDevice);
                        member.Furniture = null;
                        if (meta.Type is not null)
                            await global::Game.RegisterPlayerCollisionCore(member, memberDeviceId, meta.Type,
                                p.X, p.Y, p.Rotation, entry.Key, nextModel, nextMirrored, sharedHull);
                        global::Game.ApplyMapDeviceFallbackCap(member, memberDeviceId, updatedDevice);
                        Program.ViewOf.Value = member;
                        await global::Game.SendWorldRecord(member, memberDeviceId,
                            InstanceProtocol.Teleport(memberDeviceId, p.X, p.Y, 0x7fffffff,
                                InstanceProtocol.FollowTerrainZ),
                            $"hideout move {entry.Key} 0x{memberDeviceId:x} to ({p.X},{p.Y}), saved");
                        await global::Game.SendWorldRecord(member, memberDeviceId,
                            InstanceHideoutEditing.Rotation(memberDeviceId, p.Rotation),
                            $"hideout rotation {p.Rotation:0.###}");
                        await SendAppearanceUpdates(member, memberDeviceId, meta,
                            nextVariation, variationChanged, nextMirrored, mirroredChanged);
                        await global::Game.SyncMapDeviceButton(member, memberDeviceId, updatedDevice);
                    }
                    catch (Exception ex) when (IsDisconnectError(ex)) { }
                }
            }
            finally { Program.ViewOf.Value = previousView; }
            if (MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber) is { PortalsLeft: > 0 } open)
            {
                foreach (var member in members)
                {
                    if (member.Closed || member.LeavingArea) continue;
                    try
                    {
                        await PortalsRules.RemoveMapPortals(member);
                        var prevView = Program.ViewOf.Value;
                        Program.ViewOf.Value = member;
                        try { await PortalsRules.SpawnMapPortals(member, open, standing: true); }
                        finally { Program.ViewOf.Value = prevView; }
                    }
                    catch (Exception ex) when (IsDisconnectError(ex)) { }
                }
            }
        }
        else if (meta.IsWaypoint)
        {
            var previousView = Program.ViewOf.Value;
            try
            {
                foreach (var member in members)
                {
                    if (member.Closed || member.LeavingArea) continue;
                    if (!member.HideoutEditor.TryGet(WaypointCatalog.ObjectId, out _)) continue;
                    try
                    {
                        member.HideoutEditor.Register(WaypointCatalog.ObjectId, entry.Key, p.X, p.Y, p.Rotation,
                            entry.BlockerSize, entry.CollisionRadius);
                        if (member.Layout.Waypoint is { } wp)
                        {
                            var hd = wp.Hideout is { } wh
                                ? wh with { Variation = nextVariation }
                                : (meta.Hash != 0 ? new HideoutDoodad(meta.Hash, nextVariation) : null);
                            member.MoveWaypoint(wp with
                            {
                                GridX = p.X, GridY = p.Y, Rotation = p.Rotation,
                                Model = nextModel ?? wp.Model, Hideout = hd, Mirrored = nextMirrored,
                            });
                        }
                        member.Furniture = null;
                        Program.ViewOf.Value = member;
                        await global::Game.SendWorldRecord(member, WaypointCatalog.ObjectId,
                            InstanceProtocol.Teleport(WaypointCatalog.ObjectId, p.X, p.Y, 0x7fffffff,
                                InstanceProtocol.FollowTerrainZ),
                            $"hideout move waypoint 0x{WaypointCatalog.ObjectId:x} to ({p.X},{p.Y})");
                        await global::Game.SendWorldRecord(member, WaypointCatalog.ObjectId,
                            InstanceHideoutEditing.Rotation(WaypointCatalog.ObjectId, p.Rotation),
                            $"hideout rotation {p.Rotation:0.###}");
                        await SendAppearanceUpdates(member, WaypointCatalog.ObjectId, meta,
                            nextVariation, variationChanged, nextMirrored, mirroredChanged);
                    }
                    catch (Exception ex) when (IsDisconnectError(ex)) { }
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        else if (meta.IsNpc)
        {
            string canonicalNpcId = HideoutUnlockCatalog.CanonicalHideoutNpcId(entry.Key["npc:".Length..]);
            SpawnedNpc? npcForMove = null;
            lock (player.Npcs) player.Npcs.TryGetValue(objectId, out npcForMove);
            var sharedNpcHull = npcForMove is not null
                ? StationaryCollision.ResolveHull(npcForMove.Npc.Id, p.X, p.Y, p.Rotation,
                    npcForMove.Npc.Model, mirrored: nextMirrored)
                : null;
            var previousView = Program.ViewOf.Value;
            try
            {
                foreach (var member in members)
                {
                    if (member.Closed || member.LeavingArea) continue;
                    try
                    {
                        uint? memberNpcId = null;
                        SpawnedNpc? memberNpc = null;
                        lock (member.Npcs)
                        {
                            if (member.Npcs.TryGetValue(objectId, out var direct)
                                && HideoutUnlockCatalog.CanonicalHideoutNpcId(direct.Npc.Id) == canonicalNpcId)
                                (memberNpcId, memberNpc) = (objectId, direct);
                            else
                            {
                                foreach (var (id, spawned) in member.Npcs)
                                    if (HideoutUnlockCatalog.CanonicalHideoutNpcId(spawned.Npc.Id) == canonicalNpcId)
                                    {
                                        (memberNpcId, memberNpc) = (id, spawned);
                                        break;
                                    }
                            }
                            if (memberNpcId is uint foundId && memberNpc is not null)
                                member.Npcs[foundId] = memberNpc with { X = p.X, Y = p.Y };
                        }
                        if (memberNpcId is not uint targetNpcId || memberNpc is null) continue;
                        member.HideoutEditor.Register(targetNpcId, entry.Key, p.X, p.Y, p.Rotation,
                            entry.BlockerSize, entry.CollisionRadius);
                        member.Furniture = null;
                        await global::Game.RegisterPlayerCollisionCore(member, targetNpcId, memberNpc.Npc.Id, p.X, p.Y,
                            p.Rotation, entry.Key, memberNpc.Npc.Model, nextMirrored, sharedNpcHull);
                        Program.ViewOf.Value = member;
                        await global::Game.SendWorldRecord(member, targetNpcId,
                            InstanceProtocol.Teleport(targetNpcId, p.X, p.Y, 0x7fffffff,
                                InstanceProtocol.FollowTerrainZ),
                            $"hideout move {entry.Key} 0x{targetNpcId:x} to ({p.X},{p.Y})");
                        await global::Game.SendWorldRecord(member, targetNpcId,
                            InstanceHideoutEditing.Rotation(targetNpcId, p.Rotation),
                            $"hideout rotation {p.Rotation:0.###}");
                        await SendAppearanceUpdates(member, targetNpcId, meta,
                            nextVariation, variationChanged, nextMirrored, mirroredChanged);
                    }
                    catch (Exception ex) when (IsDisconnectError(ex)) { }
                }
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        else
        {
            lock (areaDecorations)
                if (areaDecorations.TryGetValue(objectId, out var existing))
                    areaDecorations[objectId] = existing with
                    {
                        X = p.X, Y = p.Y, Rotation = p.Rotation,
                        Variation = nextVariation, Model = nextModel,
                        CollisionRadius = nextRadius ?? 0, Mirrored = nextMirrored,
                    };
            bool isSharedMove = global::Game.HasSharedStationaryCollision(player, objectId);
            foreach (var member in members)
            {
                bool ownsDoodad;
                lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(objectId);
                if (!ReferenceEquals(member, player) && (isSharedMove || ownsDoodad))
                    member.HideoutEditor.Register(objectId, entry.Key, p.X, p.Y, p.Rotation,
                        entry.BlockerSize, entry.CollisionRadius);
                if (objectId == member.StashObject) member.StashAt = (p.X, p.Y);
                if (objectId == member.GuildStashObject) member.GuildStashAt = (p.X, p.Y);
                if (objectId == member.CraftingBenchObject) member.CraftingBenchAt = (p.X, p.Y);
                lock (member.HideoutDoodads)
                    if (member.HideoutDoodads.TryGetValue(objectId, out var doodad))
                        member.SetHideoutDoodad(objectId, doodad with
                        {
                            X = p.X, Y = p.Y, Rotation = p.Rotation,
                            Variation = nextVariation, Model = nextModel,
                            CollisionRadius = nextRadius ?? 0, Mirrored = nextMirrored,
                        });
                member.Furniture = null;
            }
            if (objectId == player.StashObject) global::Game.SetAreaStash(player, objectId, (p.X, p.Y));
            if (objectId == player.GuildStashObject) global::Game.SetAreaGuildStash(player, objectId, (p.X, p.Y));
            if (objectId == player.CraftingBenchObject) global::Game.SetAreaBench(player, objectId, (p.X, p.Y));

            bool updatedCollision = false;
            if (meta.Type is { } movedType && global::Game.HideoutStationSkin(movedType) is not null)
            {
                await RegisterStationaryCollision(player, objectId, movedType, p.X, p.Y, p.Rotation,
                    entry.Key, nextModel, nextMirrored);
                await SyncStations(player);
                updatedCollision = true;
            }
            else
            {
                updatedCollision = await global::Game.MoveStationaryCollision(player, objectId, p.X, p.Y, p.Rotation,
                    nextMirrored, meta.Type, nextModel, entry.Key);
            }
            if (!updatedCollision && entry.BlockerSize >= 0)
                foreach (var member in members)
                {
                    bool ownsDoodad;
                    lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(objectId);
                    if (ReferenceEquals(member, player) || isSharedMove || ownsDoodad)
                        member.SetBlocker(objectId, p.X, p.Y, entry.BlockerSize, entry.CollisionRadius);
                }
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                await global::Game.SendWorldRecord(player, objectId,
                    InstanceProtocol.Teleport(objectId, p.X, p.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
                    $"hideout move {entry.Key} 0x{objectId:x} to ({p.X},{p.Y})");
                await global::Game.SendWorldRecord(player, objectId,
                    InstanceHideoutEditing.Rotation(objectId, p.Rotation),
                    $"hideout rotation {p.Rotation:0.###}");
                await SendAppearanceUpdates(player, objectId, meta,
                    nextVariation, variationChanged, nextMirrored, mirroredChanged);
            }
            finally { Program.ViewOf.Value = previousView; }
        }

        if (rebuildAndPush)
        {
            await BroadcastRebuildCollision(player, "rebuild hideout model collision from current placements");
            if (meta.IsMapDevice)
            {
                foreach (var member in members)
                {
                    if (member.Closed || member.LeavingArea) continue;
                    try { await PushOutOfCollision(member); }
                    catch (Exception ex) when (IsDisconnectError(ex)) { }
                }
            }
            else
            {
                await PushOutOfCollision(player);
            }
        }
        await GameEvents.RunHideoutObjectMoved(player, objectId, p);
    }

    /// <summary>C→S 0x0213: imports a hideout template layout, validating hideout match, bounds and serializable doodads,
    /// replacing saved custom decorations, moving matched functional stations and broadcasting world updates.</summary>
    internal static async Task ImportLayout(Player player, InstanceHideoutEditing.Layout layout)
    {
        if (player.Closed || player.LeavingArea || !CanEditHere(player)
            || (!global::Game.IsGuildHideoutInstance(player) && player.Character.Account is null)) return;
        var gate = ImportGates.GetValue(player.Area, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !CanEditHere(player)
                || (!global::Game.IsGuildHideoutInstance(player) && player.Character.Account is null)) return;
            await ImportLayoutLocked(player, layout);
        }
        finally { gate.Release(); }
    }

    static async Task ImportLayoutLocked(Player player, InstanceHideoutEditing.Layout layout)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout || layout.HideoutHash != hideout.Hash16)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0213 hideout import: template hash 0x{layout.HideoutHash:x4} does not match current hideout {player.Layout.Id}");
            if (player.Commands is { } wrongCmd)
                await wrongCmd.Reply("Cannot import hideout layout: template does not match the current hideout.");
            return;
        }
        if (global::Game.HideoutHasStoredDisplayCaseItems(player, player.Layout.Id))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0213 hideout import: an Item Display Case holds a stored item");
            if (player.Commands is { } dcCmd)
                await dcCmd.Reply("Cannot import hideout layout while an Item Display Case holds a stored item. Remove all displayed items first.");
            return;
        }

        // Map known functional station hashes so imported templates reposition installed stations rather than duplicating them.
        var functionalByHash = new Dictionary<uint, string>();
        void MapFunctional(uint hash, string key) { if (hash != 0) functionalByHash.TryAdd(hash, key); }
        if (hideout.First(WaypointObject.MetadataPath) is { } wp) MapFunctional(wp.Hash, "waypoint");
        if (global::Game.HideoutFurniture(player) is { } scene)
        {
            MapFunctional(scene.Stash.Hash, "stash");
            if (hideout.First(StashObject.GuildMetadataPath) is { } gs) MapFunctional(gs.Hash, "guild-stash");
            MapFunctional(scene.Bench.Hash, "bench");
        }
        foreach (string stationKey in new[]
        {
            "waypoint", "stash", "guild-stash", "bench", "harvest",
            "breach-locker", "heist-locker", "expedition-locker", "sanctum-locker", "sentinel-locker",
            "mercenary-banner-1", "mercenary-banner-2", "mercenary-banner-3",
        })
        {
            if (KnownHashForKey(stationKey) is uint kh) MapFunctional(kh, stationKey);
        }
        var objectIdByKey = new Dictionary<string, (uint Id, HideoutEditing.Entry Entry)>(StringComparer.Ordinal);
        foreach (var (id, entry) in player.HideoutEditor.All())
        {
            if (entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)) continue;
            string mapKey = entry.Key.StartsWith("npc:", StringComparison.Ordinal)
                ? "npc:" + HideoutUnlockCatalog.CanonicalHideoutNpcId(entry.Key["npc:".Length..])
                : entry.Key;
            objectIdByKey.TryAdd(mapKey, (id, entry));
        }

        var importedPlacements = new Dictionary<string, HideoutPlacement>(StringComparer.Ordinal);
        var importedAppearances = new Dictionary<string, global::Game.SavedHideoutAppearance>(StringComparer.Ordinal);
        var importedDecorations = new List<global::Game.SavedHideoutDecoration>();
        global::Game.SavedHideoutDecoration? importedDevice = null;
        bool sawMapDevice = false;
        int skipped = 0;
        var owned = GameEvents.OwnedCosmetics.Any ? global::Game.OwnedCosmeticHashes(player) : null;
        foreach (var d in layout.Doodads)
        {
            if (!PlacementInBounds(player.Layout, d.X, d.Y)) { skipped++; continue; }
            float rot = d.RotationRadians;
            if (!float.IsFinite(rot)) { skipped++; continue; }
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } deviceType, _) && HideoutCatalog.IsMapDevice(deviceType))
            {
                if (sawMapDevice || !global::Game.ServableMapDevice(deviceType)) { skipped++; continue; }
                sawMapDevice = true;
                bool isBaseDevice = HideoutCatalog.FixedGroupByHash(d.Hash) is { GroupId: "MapDevice", IsBase: true };
                uint clampHash = isBaseDevice ? (TemplateMapDeviceHash(player) ?? d.Hash) : d.Hash;
                byte devVar = HideoutCatalog.ClampVariation(clampHash, d.Variation);
                if (!isBaseDevice)
                    importedDevice = new(global::Game.MapDeviceKey, d.Hash, d.X, d.Y, rot, devVar, d.Mirrored);
                importedPlacements[global::Game.MapDeviceKey] = new(d.X, d.Y, rot);
                importedAppearances[global::Game.MapDeviceKey] = new(devVar, d.Mirrored);
                continue;
            }
            if (HideoutCatalog.HideoutNpcIdByHash(d.Hash) is { } npcId)
            {
                string npcKey = "npc:" + HideoutUnlockCatalog.CanonicalHideoutNpcId(npcId);
                if (!importedPlacements.ContainsKey(npcKey))
                    importedPlacements[npcKey] = new HideoutPlacement(d.X, d.Y, rot);
                continue;
            }
            if (functionalByHash.TryGetValue(d.Hash, out string? key) && !importedPlacements.ContainsKey(key))
            {
                importedPlacements[key] = new HideoutPlacement(d.X, d.Y, rot);
                byte clampedVar = HideoutCatalog.ClampVariation(d.Hash, d.Variation);
                importedAppearances[key] = new(clampedVar, d.Mirrored);
                continue;
            }
            if (importedDecorations.Count >= global::Game.MaxHideoutDecorations) { skipped++; continue; }
            if (!CanPlaceDecoration(d.Hash) || owned is not null && global::Game.Mtx.ByHash(d.Hash) is not null
                && !owned.Contains(d.Hash))
            {
                skipped++;
                continue;
            }
            string decoKey = DecorationKeyPrefix + Guid.NewGuid().ToString("N")[..12];
            importedDecorations.Add(new(decoKey, d.Hash, d.X, d.Y, rot,
                HideoutCatalog.ClampVariation(d.Hash, d.Variation), d.Mirrored));
        }
        ushort? musicRow = HideoutCatalog.HideoutMusicRowByHash16(layout.MusicHash);

        uint? previousDeviceHash = global::Game.AccountMapDevice(player)?.Hash;
        var priorAppearances = SnapshotAppearances(player);
        var musicArea = player.Area;
        var musicFrames = player.Frames;
        var musicInstance = player.Instance;
        (long[] State, int Value, long Version)? importedMusic = null;
        bool replaced = Saves.Atomically(() =>
        {
            if (!global::Game.ReplaceAccountHideoutLayout(player, player.Layout.Id, importedPlacements,
                    importedDecorations, musicRow, importedDevice, importedAppearances))
                return false;
            if (musicRow is not null)
                Saves.Db.OnCommit(() => importedMusic = SetAreaMusicValue(musicArea, musicRow));
            return true;
        });
        if (!replaced) return;

        int spawned = 0;
        try
        {
            // Remove previously spawned custom decorations before spawning the imported layout.
            var existingCustom = player.HideoutEditor.All()
                .Where(o => o.Entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
                .ToList();
            var areaDecorations = DecorationsOf(player);
            var removedHashes = new HashSet<uint>();
            if (previousDeviceHash is uint prevDev && prevDev != 0 && prevDev != importedDevice?.Hash)
                removedHashes.Add(prevDev);
            foreach (var (oldId, oldEntry) in existingCustom)
            {
                lock (areaDecorations)
                {
                    if (areaDecorations.TryGetValue(oldId, out var prev)) removedHashes.Add(prev.Hash);
                    areaDecorations.Remove(oldId);
                }
                await ForgetDecoration(player, oldId);
                await global::Game.SendWorldRemoval(player, oldId,
                    $"0x02bd remove replaced hideout decoration {oldEntry.Key} (0x{oldId:x})");
            }

            bool refreshDevice = importedDevice is not null || previousDeviceHash is not null;

            // Move matched functional objects in place and broadcast teleport, rotation, variation and mirror updates.
            foreach (var (key, p) in importedPlacements)
            {
                if ((refreshDevice && key == global::Game.MapDeviceKey)
                    || !objectIdByKey.TryGetValue(key, out var target)) continue;
                var app = importedAppearances.GetValueOrDefault(key);
                await MoveHideoutObjectCore(player, target.Id, p.X, p.Y, p.Rotation,
                    app?.Variation ?? 0, app?.Mirrored ?? false, persist: false, rebuildAndPush: false,
                    priorAppearances: priorAppearances);
            }

            if (refreshDevice) await RefreshMapDevice(player);

            // Spawn newly imported custom decorations.
            var spawnedHashes = new HashSet<uint>();
            if (importedDevice is { Hash: not 0 }) spawnedHashes.Add(importedDevice.Hash);
            foreach (var deco in importedDecorations)
                if (await SpawnDecorationObject(player, deco, "imported hideout decoration") is not null)
                {
                    spawned++;
                    spawnedHashes.Add(deco.Hash);
                }

            removedHashes.ExceptWith(spawnedHashes);
            if (removedHashes.Count > 0) await SendInUseDecorations(player, inUse: false, removedHashes);
            if (spawnedHashes.Count > 0) await SendInUseDecorations(player, inUse: true, spawnedHashes);

            player.Furniture = null;
            await SyncStations(player);
            await BroadcastRebuildCollision(player, $"rebuild hideout collision after 0x0213 import ({spawned} decoration(s))");
            await PushOutOfCollision(player);
        }
        finally
        {
            if (importedMusic is var (musicState, musicValue, musicVersion))
                await BroadcastHideoutMusic(player, musicArea, musicFrames, musicInstance, musicState, musicValue, musicVersion);
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0213 hideout import {hideout.Name}: {spawned} decoration(s), {importedPlacements.Count} station(s), {skipped} skipped");
        if (player.Commands is { } cmd)
            await cmd.Reply($"Imported hideout layout \"{hideout.Name}\" ({spawned} decoration(s), {importedPlacements.Count} station(s)" +
                (skipped > 0 ? $", {skipped} skipped" : "") + ").");
    }
}
