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
        byte variation = StationVariation(saved.Hash, saved.Variation);
        if (variation != saved.Variation) saved = saved with { Variation = variation };
        string? model = models is { Length: > 0 } ? models[Math.Clamp(saved.Variation, 0, models.Length - 1)] : null;
        uint id = player.TakeObjectId();
        byte flags = (byte)(saved.Mirrored ? 1 : 0);
        var obj = new HideoutObject(saved.X, saved.Y, saved.Rotation, components,
            new HideoutDoodad(saved.Hash, saved.Variation, flags),
            [.. states.Select(_ => 0)], model)
        {
            SharedTimers = HideoutCatalog.SharedTimers(type),
            DisplayCase = type == HideoutCatalog.ItemDisplayCaseType ? DisplayCaseData(player, saved.Key) : null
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
        await SyncHideoutRulesBinding(player);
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
        long prevValue;
        long version;
        lock (state)
        {
            prevValue = state[0];
            state[0] = value;
            version = ++state[1];
        }
        if (Saves.Db.InAtomic)
            Saves.Db.OnRollback(() =>
            {
                lock (state)
                {
                    state[0] = prevValue;
                    state[1]++;
                }
            });
        return (state, value, version);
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

    static async Task SyncHideoutRulesBinding(Player player, bool clearIfNone = false)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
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
        if (deviceId != 0 && device is not null && row is int validRow && validRow is >= 0 and <= ushort.MaxValue
            && IsLeaderboardMapDevice(validRow, device))
        {
            await Send(player, InstanceRulesets.HideoutRules((ushort)validRow, deviceId),
                $"0x02c9 ruleset HideoutRules (row {InstanceRulesets.HideoutRulesetRow}) mode 0: doodad row {validRow}, entity 0x{deviceId:x}");
            return;
        }
        if (clearIfNone)
        {
            ushort fallbackRow = row is int r and >= 0 and <= ushort.MaxValue ? (ushort)r : (ushort)0;
            await Send(player, InstanceRulesets.HideoutRules(fallbackRow, 0),
                $"0x02c9 ruleset HideoutRules (row {InstanceRulesets.HideoutRulesetRow}) mode 0: clear leaderboard device binding");
        }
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
        if (HideoutCatalog.DoodadByHash(hash) is ({ } deviceType, _) && HideoutCatalog.IsMapDevice(deviceType))
        {
            if (!global::Game.ServableMapDevice(deviceType))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} refused map device {deviceType}: unknown type, unsupported components or a puzzle this server does not run");
                await Tell("This map device cannot be placed on this server yet.");
                return;
            }
            await ReplaceMapDevice(player, new(global::Game.MapDeviceKey, hash, place.X, place.Y, place.Rotation, place.Variation, place.Mirrored));
            return;
        }
        if (!CanPlaceDecoration(hash))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what} (0x{hash:x8}): unknown or unsupported decoration type");
            await Tell("This decoration cannot be placed on this server yet.");
            return;
        }
        string key = DecorationKeyPrefix + Guid.NewGuid().ToString("N")[..12];
        var saved = new global::Game.SavedHideoutDecoration(key, hash, place.X, place.Y, place.Rotation,
            StationVariation(hash, place.Variation), place.Mirrored);
        if (!global::Game.AddAccountHideoutDecoration(player, player.Layout.Id, saved))
        {
            int limit = global::Game.MaxHideoutDecorations;
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout place {what}: hideout decoration limit ({limit}) reached");
            await Tell($"Hideout decoration limit ({limit}) reached.");
            return;
        }
        if (await SpawnDecorationObject(player, saved, "hideout decoration") is not uint id)
        {
            global::Game.RemoveAccountHideoutDecoration(player, player.Layout.Id, key);
            await Tell("This decoration cannot be placed on this server yet.");
            return;
        }
        await SendInUseDecorations(player, inUse: true, [hash]);
        await SyncStations(player);
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after placing {key} (0x{id:x})");
        await PushOutOfCollision(player);
    }

    /// <summary>C→S 0x5c (the editor's Delete key) / 0x5d: reclaims a placed custom decoration (core stations and NPCs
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
        var (state, value, version) = Saves.Atomically(() =>
        {
            global::Game.SetAccountHideoutMusic(player, player.Layout.Id, musicRow);
            return SetAreaMusicValue(area, musicRow);
        });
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

    internal static async Task MoveHideoutObject(Player player, InstanceHideoutEditing.Move move)
    {
        if (!player.Connection.PlayerSent || player.PendingTransfer is not null) return;
        if (!InEditableHideout(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout move 0x{move.ObjectId:x}: {player.Layout.Id} is not the character's selected hideout");
            return;
        }
        if (!float.IsFinite(move.Rotation) || !PlacementInBounds(player.Layout, move.X, move.Y)
            || !player.HideoutEditor.TryGet(move.ObjectId, out var current))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused hideout move 0x{move.ObjectId:x} to ({move.X},{move.Y})");
            return;
        }
        var areaDecorations = DecorationsOf(player);
        HideoutCatalog.Doodad? previous;
        lock (areaDecorations) previous = areaDecorations.GetValueOrDefault(move.ObjectId);
        if (previous is not null && StationVariation(previous.Hash, move.Variation) != move.Variation)
            move = move with { Flags = (byte)(move.Flags & 1) };
        if (previous is not null && current.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)
            && HideoutCatalog.DoodadByHash(previous.Hash) is not null
            && (previous.Variation != move.Variation || previous.Mirrored != move.Mirrored))
        {
            var instance = player.Instance;
            var position = new HideoutPlacement(move.X, move.Y, move.Rotation);
            var replacement = new global::Game.SavedHideoutDecoration(current.Key, previous.Hash,
                position.X, position.Y, position.Rotation, move.Variation, move.Mirrored);
            bool SaveReplacement()
            {
                if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                    || !ReferenceEquals(player.Instance, instance)) return false;
                lock (areaDecorations)
                    if (!ReferenceEquals(areaDecorations.GetValueOrDefault(move.ObjectId), previous)) return false;
                return global::Game.UpdateAccountHideoutDecoration(player, player.Layout.Id, current.Key,
                    position, move.Variation, move.Mirrored);
            }
            if (await SpawnDecorationObject(player, replacement, "hideout decoration appearance", SaveReplacement) is null)
                return;
            lock (areaDecorations) areaDecorations.Remove(move.ObjectId);
            await ForgetDecoration(player, move.ObjectId);
            await global::Game.SendWorldRemoval(player, move.ObjectId, "replace previous hideout decoration appearance");
            player.Furniture = null;
            await SyncStations(player);
            await BroadcastRebuildCollision(player, "rebuild collision after hideout decoration appearance");
            await PushOutOfCollision(player);
            return;
        }
        if (!player.HideoutEditor.TryMove(move, walkable: null, (key, position) =>
            {
                if (key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
                    global::Game.UpdateAccountHideoutDecoration(player, player.Layout.Id, key, position, move.Variation, move.Mirrored);
                else
                    global::Game.SetAccountHideoutPlacement(player, player.Layout.Id, key, position);
            }, out var entry)) return;
        var p = entry!.Position;
        lock (areaDecorations)
            if (areaDecorations.TryGetValue(move.ObjectId, out var areaDoodad))
                areaDecorations[move.ObjectId] = areaDoodad with { X = p.X, Y = p.Y, Rotation = p.Rotation, Mirrored = move.Mirrored };
        bool isSharedMove = global::Game.HasSharedStationaryCollision(player, move.ObjectId);
        foreach (var member in AreaPlayers(player))
        {
            bool ownsDoodad;
            lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(move.ObjectId);
            bool ownsNpc;
            lock (member.Npcs) ownsNpc = member.Npcs.ContainsKey(move.ObjectId);
            if (!ReferenceEquals(member, player) && (isSharedMove || ownsDoodad || ownsNpc))
                member.HideoutEditor.Register(move.ObjectId, entry.Key, p.X, p.Y, p.Rotation, entry.BlockerSize, entry.CollisionRadius);
            if (move.ObjectId == member.StashObject) member.StashAt = (p.X, p.Y);
            if (move.ObjectId == member.GuildStashObject) member.GuildStashAt = (p.X, p.Y);
            if (move.ObjectId == member.CraftingBenchObject) member.CraftingBenchAt = (p.X, p.Y);
            lock (member.Npcs)
                if (member.Npcs.TryGetValue(move.ObjectId, out var npc))
                    member.Npcs[move.ObjectId] = npc with { X = p.X, Y = p.Y };
            lock (member.HideoutDoodads)
                if (member.HideoutDoodads.TryGetValue(move.ObjectId, out var doodad))
                    member.SetHideoutDoodad(move.ObjectId, doodad with { X = p.X, Y = p.Y, Rotation = p.Rotation, Mirrored = move.Mirrored });
            if (move.ObjectId == WaypointCatalog.ObjectId && member.Layout.Waypoint is { } waypoint)
                member.MoveWaypoint(waypoint with { GridX = p.X, GridY = p.Y, Rotation = p.Rotation });
            member.Furniture = null;
        }
        bool updatedCollision = false;
        if (previous?.Type is { } movedType && global::Game.HideoutStationSkin(movedType) is not null)
        {
            await RegisterStationaryCollision(player, move.ObjectId, movedType, p.X, p.Y, p.Rotation,
                entry.Key, previous.Model, move.Mirrored);
            await SyncStations(player);
            updatedCollision = true;
        }
        else
        {
            SpawnedNpc? npcForMove = null;
            lock (player.Npcs) player.Npcs.TryGetValue(move.ObjectId, out npcForMove);
            if (npcForMove is not null)
            {
                var sharedNpcHull = StationaryCollision.ResolveHull(npcForMove.Npc.Id, p.X, p.Y, p.Rotation,
                    npcForMove.Npc.Model, mirrored: move.Mirrored);
                foreach (var member in AreaPlayers(player))
                {
                    bool hasNpc;
                    lock (member.Npcs) hasNpc = member.Npcs.ContainsKey(move.ObjectId);
                    if (!hasNpc) continue;
                    await global::Game.RegisterPlayerCollisionCore(member, move.ObjectId, npcForMove.Npc.Id, p.X, p.Y,
                        p.Rotation, entry.Key, npcForMove.Npc.Model, move.Mirrored, sharedNpcHull);
                }
                updatedCollision = true;
            }
            else
            {
                HideoutCatalog.Doodad? knownDoodad;
                lock (player.HideoutDoodads) knownDoodad = player.HideoutDoodads.GetValueOrDefault(move.ObjectId);
                updatedCollision = await global::Game.MoveStationaryCollision(player, move.ObjectId, p.X, p.Y, p.Rotation,
                    move.Mirrored, knownDoodad?.Type ?? previous?.Type, knownDoodad?.Model ?? previous?.Model, entry.Key);
                if (knownDoodad is not null && HideoutCatalog.IsPlaced(knownDoodad))
                {
                    if (isSharedMove)
                        foreach (var member in AreaPlayers(player))
                            global::Game.ApplyMapDeviceFallbackCap(member, move.ObjectId, knownDoodad);
                    else
                        global::Game.ApplyMapDeviceFallbackCap(player, move.ObjectId, knownDoodad);
                }
            }
        }
        if (!updatedCollision && entry.BlockerSize >= 0)
            foreach (var member in AreaPlayers(player))
            {
                bool ownsDoodad;
                lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(move.ObjectId);
                bool ownsNpc;
                lock (member.Npcs) ownsNpc = member.Npcs.ContainsKey(move.ObjectId);
                if (ReferenceEquals(member, player) || isSharedMove || ownsDoodad || ownsNpc)
                    member.SetBlocker(move.ObjectId, p.X, p.Y, entry.BlockerSize, entry.CollisionRadius);
            }
        HideoutCatalog.Doodad? device;
        lock (player.HideoutDoodads)
            device = player.HideoutDoodads.GetValueOrDefault(move.ObjectId) is { } moved && HideoutCatalog.IsPlaced(moved) ? moved : null;
        await global::Game.SendWorldRecord(player, move.ObjectId, InstanceProtocol.Teleport(move.ObjectId, p.X, p.Y, 0x7fffffff, InstanceProtocol.FollowTerrainZ),
            $"hideout move {entry.Key} 0x{move.ObjectId:x} to ({p.X},{p.Y}), saved");
        await global::Game.SendWorldRecord(player, move.ObjectId, InstanceHideoutEditing.Rotation(move.ObjectId, p.Rotation),
            $"hideout rotation {p.Rotation:0.###}");
        if (device is not null) await global::Game.MoveMapDeviceButton(player, move.ObjectId, device);
        // The map portals standing at the device stand again where it now puts them.
        if (device is not null && MapDevice.AtEntrance(player.Layout.Hash, player.InstanceNumber) is { PortalsLeft: > 0 } open)
        {
            foreach (var member in AreaPlayers(player))
            {
                await PortalsRules.RemoveMapPortals(member);
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = member;
                try { await PortalsRules.SpawnMapPortals(member, open, standing: true); }
                finally { Program.ViewOf.Value = previousView; }
            }
        }
        await BroadcastRebuildCollision(player, "rebuild hideout model collision from current placements");
        await PushOutOfCollision(player);
        await GameEvents.RunHideoutObjectMoved(player, move.ObjectId, p);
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
        var objectIdByKey = new Dictionary<string, (uint Id, HideoutEditing.Entry Entry)>(StringComparer.Ordinal);
        foreach (var (id, entry) in player.HideoutEditor.All())
            if (!entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal))
                objectIdByKey.TryAdd(entry.Key, (id, entry));

        var importedPlacements = new Dictionary<string, HideoutPlacement>(StringComparer.Ordinal);
        var importedDecorations = new List<global::Game.SavedHideoutDecoration>();
        global::Game.SavedHideoutDecoration? importedDevice = null;
        int skipped = 0;
        var owned = GameEvents.OwnedCosmetics.Any ? global::Game.OwnedCosmeticHashes(player) : null;
        foreach (var d in layout.Doodads)
        {
            if (!PlacementInBounds(player.Layout, d.X, d.Y)) { skipped++; continue; }
            float rot = d.RotationRadians;
            if (!float.IsFinite(rot)) { skipped++; continue; }
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } deviceType, _) && HideoutCatalog.IsMapDevice(deviceType))
            {
                if (importedDevice is not null || !global::Game.ServableMapDevice(deviceType)) { skipped++; continue; }
                importedDevice = new(global::Game.MapDeviceKey, d.Hash, d.X, d.Y, rot, d.Variation, d.Mirrored);
                importedPlacements[global::Game.MapDeviceKey] = new(d.X, d.Y, rot);
                continue;
            }
            if (functionalByHash.TryGetValue(d.Hash, out string? key) && !importedPlacements.ContainsKey(key))
            {
                importedPlacements[key] = new HideoutPlacement(d.X, d.Y, rot);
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
                StationVariation(d.Hash, d.Variation), d.Mirrored));
        }
        ushort? musicRow = HideoutCatalog.HideoutMusicRowByHash16(layout.MusicHash);

        uint? previousDeviceHash = global::Game.AccountMapDevice(player)?.Hash;
        var musicArea = player.Area;
        var musicFrames = player.Frames;
        var musicInstance = player.Instance;
        (long[] State, int Value, long Version)? importedMusic = null;
        bool replaced = Saves.Atomically(() =>
        {
            if (!global::Game.ReplaceAccountHideoutLayout(player, player.Layout.Id, importedPlacements, importedDecorations, musicRow, importedDevice))
                return false;
            if (musicRow is not null)
                importedMusic = SetAreaMusicValue(musicArea, musicRow);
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
            if (importedDevice is not null && previousDeviceHash is uint prevDev && prevDev != importedDevice.Hash)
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

            // Move matched functional objects in place and broadcast teleport + rotation.
            foreach (var (key, p) in importedPlacements)
            {
                if (key == global::Game.MapDeviceKey || !objectIdByKey.TryGetValue(key, out var target)) continue;
                var (objId, entry) = target;
                lock (areaDecorations)
                    if (areaDecorations.TryGetValue(objId, out var areaDoodad))
                        areaDecorations[objId] = areaDoodad with { X = p.X, Y = p.Y, Rotation = p.Rotation };
                bool isSharedImport = global::Game.HasSharedStationaryCollision(player, objId);
                foreach (var member in AreaPlayers(player))
                {
                    bool ownsDoodad;
                    lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(objId);
                    bool ownsNpc;
                    lock (member.Npcs) ownsNpc = member.Npcs.ContainsKey(objId);
                    if (ReferenceEquals(member, player) || isSharedImport || ownsDoodad || ownsNpc)
                        member.HideoutEditor.Register(objId, entry.Key, p.X, p.Y, p.Rotation, entry.BlockerSize, entry.CollisionRadius);
                    if (objId == member.StashObject) member.StashAt = (p.X, p.Y);
                    if (objId == member.GuildStashObject) member.GuildStashAt = (p.X, p.Y);
                    if (objId == member.CraftingBenchObject) member.CraftingBenchAt = (p.X, p.Y);
                    lock (member.Npcs)
                        if (member.Npcs.TryGetValue(objId, out var npc))
                            member.Npcs[objId] = npc with { X = p.X, Y = p.Y };
                    lock (member.HideoutDoodads)
                        if (member.HideoutDoodads.TryGetValue(objId, out var memberDoodad))
                            member.SetHideoutDoodad(objId, memberDoodad with { X = p.X, Y = p.Y, Rotation = p.Rotation });
                    if (objId == WaypointCatalog.ObjectId && member.Layout.Waypoint is { } waypoint)
                        member.MoveWaypoint(waypoint with { GridX = p.X, GridY = p.Y, Rotation = p.Rotation });
                }
                if (objId == player.StashObject) global::Game.SetAreaStash(player, objId, (p.X, p.Y));
                if (objId == player.GuildStashObject) global::Game.SetAreaGuildStash(player, objId, (p.X, p.Y));
                if (objId == player.CraftingBenchObject) global::Game.SetAreaBench(player, objId, (p.X, p.Y));
                bool updatedCollision = false;
                SpawnedNpc? npcForImport = null;
                lock (player.Npcs) player.Npcs.TryGetValue(objId, out npcForImport);
                if (npcForImport is not null)
                {
                    var sharedNpcHull = StationaryCollision.ResolveHull(npcForImport.Npc.Id, p.X, p.Y, p.Rotation,
                        npcForImport.Npc.Model, mirrored: false);
                    foreach (var member in AreaPlayers(player))
                    {
                        bool hasNpc;
                        lock (member.Npcs) hasNpc = member.Npcs.ContainsKey(objId);
                        if (!hasNpc) continue;
                        await global::Game.RegisterPlayerCollisionCore(member, objId, npcForImport.Npc.Id, p.X, p.Y,
                            p.Rotation, entry.Key, npcForImport.Npc.Model, mirrored: false, sharedNpcHull);
                    }
                    updatedCollision = true;
                }
                else
                {
                    HideoutCatalog.Doodad? knownDoodad;
                    lock (player.HideoutDoodads) knownDoodad = player.HideoutDoodads.GetValueOrDefault(objId);
                    updatedCollision = await global::Game.MoveStationaryCollision(player, objId, p.X, p.Y, p.Rotation,
                        knownDoodad?.Mirrored ?? false, knownDoodad?.Type, knownDoodad?.Model, entry.Key);
                }
                if (!updatedCollision && entry.BlockerSize >= 0)
                    foreach (var member in AreaPlayers(player))
                    {
                        bool ownsDoodad;
                        lock (member.HideoutDoodads) ownsDoodad = member.HideoutDoodads.ContainsKey(objId);
                        bool ownsNpc;
                        lock (member.Npcs) ownsNpc = member.Npcs.ContainsKey(objId);
                        if (ReferenceEquals(member, player) || isSharedImport || ownsDoodad || ownsNpc)
                            member.SetBlocker(objId, p.X, p.Y, entry.BlockerSize, entry.CollisionRadius);
                    }
                await global::Game.SendWorldRecord(player, objId, InstanceProtocol.Teleport(objId, p.X, p.Y, InstanceProtocol.FollowTerrain, InstanceProtocol.FollowTerrainZ),
                    $"hideout import move {entry.Key} 0x{objId:x} to ({p.X},{p.Y})");
                await global::Game.SendWorldRecord(player, objId, InstanceHideoutEditing.Rotation(objId, p.Rotation),
                    $"hideout import rotation {entry.Key} {p.Rotation:0.###}");
            }

            if (importedDevice is not null) await RefreshMapDevice(player);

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
            if (importedDevice is null && previousDeviceHash is uint keptDev && keptDev != 0)
                removedHashes.Remove(keptDev);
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
