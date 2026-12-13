using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

static class HideoutEditingFeature
{
    const string DecorationKeyPrefix = "deco:";
    const int MaxUncapturedCoordinate = 2048;
    static readonly ConditionalWeakTable<GameArea, Dictionary<uint, HideoutCatalog.Doodad>> AreaDecorations = new();
    static readonly ConditionalWeakTable<GameArea, SemaphoreSlim> ImportGates = new();

    static Dictionary<uint, HideoutCatalog.Doodad> DecorationsOf(Player player) =>
        AreaDecorations.GetValue(player.Area, _ => []);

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
            byte[] packet = InstanceHideoutEditing.RebuildCollision();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6), uint.MaxValue);
            await SendOwnWorldRecord(member, packet, reason);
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

    // A personal Stash Skin is a Hideout doodad whose object type replaces the default Stash (Crucible, Sentinel, ...).
    static bool IsPersonalStashSkin(uint hash) =>
        HideoutCatalog.DoodadByHash(hash) is ({ } type, _)
        && type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
        && !type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase);

    static uint FirstPersonalStashSkin(IEnumerable<uint> hashes)
    {
        foreach (uint hash in hashes)
            if (IsPersonalStashSkin(hash)) return hash;
        return 0;
    }

    // A Guild Stash Skin is the guild-flavoured doodad that replaces the default Guild Stash on retail.
    static bool IsGuildStashSkin(uint hash) =>
        HideoutCatalog.DoodadByHash(hash) is ({ } type, _)
        && type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
        && type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase);

    static uint FirstGuildStashSkin(IEnumerable<uint> hashes)
    {
        foreach (uint hash in hashes)
            if (IsGuildStashSkin(hash)) return hash;
        return 0;
    }

    // A Waypoint Skin is a Hideout doodad whose object type replaces the hideout's default Waypoint. Default waypoints
    // use Metadata/MiscellaneousObjects/Waypoint (singular); skins use .../Waypoints/<Name>Waypoint (plural + suffix).
    static bool IsWaypointSkin(uint hash) =>
        HideoutCatalog.DoodadByHash(hash) is ({ } type, _)
        && type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.OrdinalIgnoreCase);

    static uint FirstWaypointSkin(IEnumerable<uint> hashes)
    {
        foreach (uint hash in hashes)
            if (IsWaypointSkin(hash)) return hash;
        return 0;
    }

    // When the last personal Stash Skin leaves the hideout, the default Stash returns (retail: no skin -> normal chest).
    static async Task RestoreStashIfUnskinned(Player player, uint removedHash)
    {
        if (!IsPersonalStashSkin(removedHash) || global::Game.HideoutHasPersonalStashSkin(player)) return;
        foreach (var member in AreaPlayers(player))
            await global::Game.SpawnPersonalStash(member);
    }

    // Placing the first personal Stash Skin hides the default Stash at once, as on retail where the skin is the chest.
    static async Task HideDefaultStashIfSkinned(Player player, uint placedHash)
    {
        if (!IsPersonalStashSkin(placedHash)) return;
        foreach (var member in AreaPlayers(player))
        {
            if (member.StashObject == 0) continue;
            uint stash = member.StashObject;
            member.HideoutEditor.Unregister(stash);
            member.RemoveBlocker(stash);
            await global::Game.SendWorldRemoval(member, stash, $"0x02bd hide default stash 0x{stash:x} behind a Stash Skin");
            member.StashObject = 0;
            global::Game.SetAreaStash(member, 0, (0, 0));
        }
    }

    // When the last Guild Stash Skin leaves the hideout, the default Guild Stash returns.
    static async Task RestoreGuildStashIfUnskinned(Player player, uint removedHash)
    {
        if (!IsGuildStashSkin(removedHash) || global::Game.HideoutHasGuildStashSkin(player)) return;
        foreach (var member in AreaPlayers(player))
            await global::Game.SpawnGuildStash(member);
    }

    // Placing the first Guild Stash Skin hides the default Guild Stash at once.
    static async Task HideDefaultGuildStashIfSkinned(Player player, uint placedHash)
    {
        if (!IsGuildStashSkin(placedHash)) return;
        foreach (var member in AreaPlayers(player))
        {
            if (member.GuildStashObject == 0) continue;
            uint guild = member.GuildStashObject;
            member.HideoutEditor.Unregister(guild);
            member.RemoveBlocker(guild);
            await global::Game.SendWorldRemoval(member, guild, $"0x02bd hide default guild stash 0x{guild:x} behind a Guild Stash Skin");
            member.GuildStashObject = 0;
            global::Game.SetAreaGuildStash(member, 0, (0, 0));
        }
    }

    // When the last Waypoint Skin leaves the hideout, the default Waypoint object returns.
    static async Task RestoreWaypointIfUnskinned(Player player, uint removedHash)
    {
        if (!IsWaypointSkin(removedHash) || global::Game.HideoutHasWaypointSkin(player)) return;
        foreach (var member in AreaPlayers(player))
            await global::Game.SpawnDefaultWaypoint(member);
    }

    // The default Waypoint is created unconditionally in the enter-area messages, on every entry (Player.cs). The
    // previous hook ran from AreaGenerated, which only fires when this player generates the area; re-entering an
    // already-generated hideout instance skipped it and left both the default and the skin visible. Decide from the
    // decorations actually present in the area (the same source SpawnDecorations/SyncAreaDecorations populate, so it
    // cannot disagree with the skin that is visibly there) and run on every PlayerEntered, after the create.
    internal static async Task HideDefaultWaypointOnEntry(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        bool hasSkin = false;
        lock (DecorationsOf(player))
            foreach (var d in DecorationsOf(player).Values)
                if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _)
                    && type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.OrdinalIgnoreCase))
                { hasSkin = true; break; }
        if (!hasSkin) return;
        foreach (var member in AreaPlayers(player))
        {
            if (member.Layout.Waypoint is null) continue;
            member.HideoutEditor.Unregister(WaypointCatalog.ObjectId);
            member.RemoveBlocker(WaypointCatalog.ObjectId);
            await global::Game.SendWorldRemoval(member, WaypointCatalog.ObjectId,
                "0x02bd hide default waypoint behind a Waypoint Skin (on entry)");
        }
    }

    // Removes the hideout's default Waypoint object (fixed id) so the Waypoint Skin stands in its place. Layout.Waypoint
    // is kept for arrival positioning, activation and respawn; only the world object and its editor registration go.
    static async Task HideDefaultWaypointIfSkinned(Player player, uint placedHash)
    {
        if (!IsWaypointSkin(placedHash)) return;
        foreach (var member in AreaPlayers(player))
        {
            if (member.Layout.Waypoint is null) continue;
            member.HideoutEditor.Unregister(WaypointCatalog.ObjectId);
            member.RemoveBlocker(WaypointCatalog.ObjectId);
            await global::Game.SendWorldRemoval(member, WaypointCatalog.ObjectId,
                "0x02bd hide default waypoint behind a Waypoint Skin");
        }
    }

    // A Crafting Bench Skin is a hideout doodad whose type derives from the default bench (Demonic, Arcane, Vaal,
    // Deepwater, Mektul Salvage, ...). It replaces the hideout's default bench on retail: the skin IS the bench.
    static bool IsCraftingBenchSkin(uint hash) =>
        HideoutCatalog.DoodadByHash(hash) is ({ } type, _) && global::Game.IsCraftingBenchSkinType(type);

    static uint FirstCraftingBenchSkin(IEnumerable<uint> hashes)
    {
        foreach (uint hash in hashes)
            if (IsCraftingBenchSkin(hash)) return hash;
        return 0;
    }

    // When the last Crafting Bench Skin leaves the hideout, the default Crafting Bench returns.
    static async Task RestoreBenchIfUnskinned(Player player, uint removedHash)
    {
        if (!IsCraftingBenchSkin(removedHash) || global::Game.HideoutHasCraftingBenchSkin(player)) return;
        foreach (var member in AreaPlayers(player))
            await global::Game.SpawnDefaultBench(member);
    }

    // A Crafting Bench Skin replaces the default bench's object. Rather than clear CraftingBenchObject (crafting needs
    // it non-zero), bind it to the skin doodad itself: clicks then hit BenchModule's existing 0x24 handler, which
    // walks to CraftingBenchAt, opens kind 0x33 and crafts with CraftingBenchObject. Moving/importing the skin already
    // syncs CraftingBenchAt via the shared `objId == CraftingBenchObject` branches.
    static async Task RedirectBenchToSkin(Player player, uint skinHash)
    {
        if (!IsCraftingBenchSkin(skinHash)) return;
        foreach (var member in AreaPlayers(player))
        {
            uint skinId = 0;
            (int X, int Y) at = (0, 0);
            lock (member.HideoutDoodads)
                foreach (var (id, d) in member.HideoutDoodads)
                    if (d.Hash == skinHash && d.Type is { } type && global::Game.IsCraftingBenchSkinType(type))
                    {
                        skinId = id;
                        at = (d.X, d.Y);
                        break;
                    }
            if (skinId == 0) continue;
            uint old = member.CraftingBenchObject;
            if (old != 0 && old != skinId)
            {
                member.HideoutEditor.Unregister(old);
                member.RemoveBlocker(old);
                await global::Game.SendWorldRemoval(member, old,
                    $"0x02bd hide default crafting bench 0x{old:x} behind a Crafting Bench Skin");
            }
            member.CraftingBenchObject = skinId;
            member.CraftingBenchAt = at;
            global::Game.SetAreaBench(member, skinId, at);
        }
    }

    // After decorations spawn on entry, bind the bench to an already-placed skin (the default bench was skipped on
    // HideoutReady when a skin exists), as on retail where the skin replaces the bench.
    internal static async Task HideDefaultBenchOnEntry(Player player)
    {
        if (!global::Game.HideoutHasCraftingBenchSkin(player)) return;
        uint skinHash = 0;
        var saved = global::Game.AccountHideoutDecorations(player);
        foreach (var d in saved)
            if (HideoutCatalog.DoodadByHash(d.Hash) is ({ } type, _) && global::Game.IsCraftingBenchSkinType(type))
            {
                skinHash = d.Hash;
                break;
            }
        if (skinHash != 0) await RedirectBenchToSkin(player, skinHash);
    }

    // Placing the first Crafting Bench Skin hides/redirects the default bench at once.
    static async Task HideDefaultBenchIfSkinned(Player player, uint placedHash) =>
        await RedirectBenchToSkin(player, placedHash);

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
        string? model = models is { Length: > 0 } ? models[Math.Clamp(saved.Variation, 0, models.Length - 1)] : null;
        uint id = player.TakeObjectId();
        byte flags = (byte)(saved.Mirrored ? 1 : 0);
        var obj = new HideoutObject(saved.X, saved.Y, saved.Rotation, components,
            new HideoutDoodad(saved.Hash, saved.Variation, flags),
            [.. states.Select(_ => 0)], model) { SharedTimers = HideoutCatalog.SharedTimers(type) };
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
        await RegisterStationaryCollision(player, id, type, saved.X, saved.Y, saved.Rotation, saved.Key, model);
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
            lock (member.HideoutDoodads) member.HideoutDoodads[id] = doodad;
    }

    /// <summary>Copies the area's spawned custom hideout decorations into an entering player's doodad lookup and
    /// syncs S→C 0x0214 in-use decoration record bits for the hideout owner.</summary>
    internal static async Task SyncAreaDecorations(Player player)
    {
        var inUseHashes = new List<uint>();
        if (AreaDecorations.TryGetValue(player.Area, out var areaDecorations))
        {
            KeyValuePair<uint, HideoutCatalog.Doodad>[] snapshot;
            lock (areaDecorations) snapshot = [.. areaDecorations];
            lock (player.HideoutDoodads)
                foreach (var (id, doodad) in snapshot)
                    if (player.Area.Objects.Has(id))
                    {
                        player.HideoutDoodads[id] = doodad;
                        inUseHashes.Add(doodad.Hash);
                    }
        }
        if (OwnHideout(player))
        {
            if (global::Game.AccountMapDevice(player) is { Hash: not 0 } device)
                inUseHashes.Add(device.Hash);
            if (inUseHashes.Count > 0)
                await SendInUseDecorations(player, inUse: true, inUseHashes);
        }
    }

    /// <summary>Spawns saved custom hideout decorations (placed via C→S 0x59/0x5a) when entering a hideout.</summary>
    internal static async Task SpawnDecorations(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return;
        var savedList = global::Game.AccountHideoutDecorations(player);
        foreach (var saved in savedList)
            await SpawnDecorationObject(player, saved, "saved hideout decoration");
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
        var saved = new global::Game.SavedHideoutDecoration(key, hash, place.X, place.Y, place.Rotation, place.Variation, place.Mirrored);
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
        await HideDefaultStashIfSkinned(player, hash);
        await HideDefaultGuildStashIfSkinned(player, hash);
        await HideDefaultWaypointIfSkinned(player, hash);
        await HideDefaultBenchIfSkinned(player, hash);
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
        foreach (var member in AreaPlayers(player))
        {
            member.HideoutEditor.Unregister(objectId);
            member.RemoveBlocker(objectId);
            lock (member.HideoutDoodads) member.HideoutDoodads.Remove(objectId);
        }
        await global::Game.SendWorldRemoval(player, objectId,
            $"0x02bd reclaim hideout decoration {entry.Key} (0x{objectId:x})");
        if (removedHash is uint cleared && !hashStillInUse)
            await SendInUseDecorations(player, inUse: false, [cleared]);
        if (removedHash is uint skin)
        {
            await RestoreStashIfUnskinned(player, skin);
            await RestoreGuildStashIfUnskinned(player, skin);
            await RestoreWaypointIfUnskinned(player, skin);
            await RestoreBenchIfUnskinned(player, skin);
        }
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
        foreach (var member in members) await PortalsRules.RemoveMapPortals(member);
        var previousView = Program.ViewOf.Value;
        try
        {
            foreach (var member in members)
            {
                Program.ViewOf.Value = member;
                await global::Game.RemoveHideoutDevice(member);
                member.Furniture = null;
                await global::Game.SpawnHideoutDevice(member);
                if (MapDevice.AtEntrance(member.Layout.Hash, member.InstanceNumber) is { PortalsLeft: > 0 } open)
                    await PortalsRules.SpawnMapPortals(member, open);
            }
        }
        finally { Program.ViewOf.Value = previousView; }
        await BroadcastRebuildCollision(player, "rebuild hideout collision after replacing the map device");
        foreach (var member in members) await PushOutOfCollision(member);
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
            foreach (var member in AreaPlayers(player))
            {
                member.HideoutEditor.Unregister(id);
                member.RemoveBlocker(id);
                lock (member.HideoutDoodads) member.HideoutDoodads.Remove(id);
            }
            await global::Game.SendWorldRemoval(player, id,
                $"0x02bd reclaim hideout decoration {entry.Key} (0x{id:x})");
        }
        if (!resetPlacements && previousDeviceHash is uint keptDevice && keptDevice != 0)
            clearedHashes.Remove(keptDevice);
        player.Furniture = null;
        if (clearedHashes.Count > 0) await SendInUseDecorations(player, inUse: false, clearedHashes);
        foreach (var h in clearedHashes)
        {
            if (IsPersonalStashSkin(h)) await RestoreStashIfUnskinned(player, h);
            if (IsGuildStashSkin(h)) await RestoreGuildStashIfUnskinned(player, h);
            if (IsWaypointSkin(h)) await RestoreWaypointIfUnskinned(player, h);
            if (IsCraftingBenchSkin(h)) await RestoreBenchIfUnskinned(player, h);
        }
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after 0x5e mode {mode}");
        if (player.Commands is { } commands)
            await commands.Reply(resetPlacements
                ? $"Hideout reset to default layout ({custom.Count} decoration(s) reclaimed; re-enter hideout to restore default station positions)."
                : $"Reclaimed {custom.Count} hideout decoration(s).");
    }

    /// <summary>C→S 0x255: validates and persists the hideout music box selection (u16 Music.dat row; 0xffff = default).</summary>
    internal static Task SetMusic(Player player, ushort musicRow)
    {
        if (!CanEditHere(player)) return Task.CompletedTask;
        if (HideoutCatalog.HideoutMusicName(musicRow) is not { } track)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} refused 0x0255 hideout music row {musicRow}: not available in hideouts");
            return Task.CompletedTask;
        }
        global::Game.SetAccountHideoutMusic(player, player.Layout.Id, musicRow);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0255 hideout music set to row {musicRow} ({track}), saved");
        return Task.CompletedTask;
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
        if (player.Closed || !PlayerActionCurrent(player, action)
            || !PlayerWalk.InWalkUpRange(stop, (doodad.X, doodad.Y), player.StationaryInteractionSize(use.TargetId)))
            return true;
        await Send(player, InstanceWaypoints.OpenUi(InstanceHideoutEditing.DisplayCaseUi, use.TargetId),
            $"0x007b open Item Display Case 0x{use.TargetId:x} (kind 0x{InstanceHideoutEditing.DisplayCaseUi:x2})",
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    /// <summary>A Stash Skin doodad replaces the default Stash on retail: clicking the chest opens the account's stash.
    /// The panel is bound to the skin object itself and the character walks to it. Returns false for every other object
    /// so other ObjectUse handlers still run.</summary>
    internal static async Task<bool> UseStashSkin(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads)
            doodad = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
        if (doodad?.Type is not { } type
            || !type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
            || type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase)) return false;
        await global::Game.OpenStash(player, use, requestedAt, use.TargetId, (doodad.X, doodad.Y));
        return true;
    }

    /// <summary>A Guild Stash Skin doodad replaces the default Guild Stash on retail: clicking it opens the guild stash,
    /// bound to the skin object, walking to it. Returns false for every other object so other handlers still run.</summary>
    internal static async Task<bool> UseGuildStashSkin(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads)
            doodad = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
        if (doodad?.Type is not { } type
            || !type.StartsWith("Metadata/MiscellaneousObjects/StashSkins/", StringComparison.OrdinalIgnoreCase)
            || !type.Contains("GuildStash", StringComparison.OrdinalIgnoreCase)) return false;
        await global::Game.OpenGuildStash(player, use, requestedAt, use.TargetId, (doodad.X, doodad.Y));
        return true;
    }

    /// <summary>A Waypoint Skin doodad replaces the hideout's default Waypoint: clicking it walks over, activates the
    /// area's waypoint and opens the World travel panel, exactly like the default waypoint. Returns false otherwise.</summary>
    internal static async Task<bool> UseWaypointSkin(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads)
            doodad = player.HideoutDoodads.GetValueOrDefault(use.TargetId);
        if (doodad?.Type is not { } type
            || !type.StartsWith("Metadata/MiscellaneousObjects/Waypoints/", StringComparison.OrdinalIgnoreCase)) return false;
        var at = (doodad.X, doodad.Y);
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, global::Game.WaypointObjectSize, out var objectWalk)) return true;
        var (action, now, _, stop, arrive) = objectWalk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (player.Closed || !PlayerActionCurrent(player, action)) return true;
        if (!PlayerWalk.InWalkUpRange(stop, at, global::Game.WaypointObjectSize)) return true;
        await global::Game.ActivateWaypoint(player, "waypoint skin clicked");
        // Kind 0 ignores its u32 args (16-waypoints.md §0x7b); the skin object's id is a harmless anchor.
        await Send(player, InstanceWaypoints.OpenUi(InstanceWaypoints.WorldPanelUi, use.TargetId),
            "0x007b open the World panel for waypoint travel (Waypoint Skin)", still: () => PlayerActionCurrent(player, action));
        return true;
    }

    /// <summary>C→S 0x67: places or swaps the cursor item into an Item Display Case, persisting per league across hideout visits.</summary>
    internal static async Task PlaceDisplayCaseItem(Player player, InstanceHideoutEditing.DisplayCasePlace place)
    {
        if (!CanEditHere(player) || player.Character.Account is null) return;
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads) doodad = player.HideoutDoodads.GetValueOrDefault(place.ObjectId);
        if (doodad?.Type != HideoutCatalog.ItemDisplayCaseType || !player.HideoutEditor.TryGet(place.ObjectId, out var entry))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0067 display case 0x{place.ObjectId:x}: not a placed Item Display Case");
            return;
        }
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
            if (entry.Key.StartsWith(DecorationKeyPrefix, StringComparison.Ordinal)
                && !global::Game.AccountHideoutDecorations(player).Any(d => d.Key == entry.Key)) return false;
            var held = items.Items(PlayerInventories.Cursor).FirstOrDefault(i => i.Id == place.ItemId);
            if (held is null) return false;
            if (held.Item.Components.Contains("Quest") || catalog.Stash.IsQuestItem(held.Item.TypeHash)) return false;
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
    }

    /// <summary>C→S 0x68: toggles an Item Display Case; when turning off with a stored item, returns it to cursor or inventory.</summary>
    internal static async Task ToggleDisplayCase(Player player, InstanceHideoutEditing.DisplayCaseToggle toggle)
    {
        if (!CanEditHere(player) || player.Character.Account is null) return;
        HideoutCatalog.Doodad? doodad;
        lock (player.HideoutDoodads) doodad = player.HideoutDoodads.GetValueOrDefault(toggle.ObjectId);
        if (doodad?.Type != HideoutCatalog.ItemDisplayCaseType || !player.HideoutEditor.TryGet(toggle.ObjectId, out var entry))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0068 display case 0x{toggle.ObjectId:x}: not a placed Item Display Case");
            return;
        }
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
            foreach (var member in AreaPlayers(player))
            {
                member.HideoutEditor.Unregister(move.ObjectId);
                member.RemoveBlocker(move.ObjectId);
                lock (member.HideoutDoodads) member.HideoutDoodads.Remove(move.ObjectId);
            }
            await global::Game.SendWorldRemoval(player, move.ObjectId, "replace previous hideout decoration appearance");
            player.Furniture = null;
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
                areaDecorations[move.ObjectId] = areaDoodad with { X = p.X, Y = p.Y, Rotation = p.Rotation };
        foreach (var member in AreaPlayers(player))
        {
            if (!ReferenceEquals(member, player))
                member.HideoutEditor.Register(move.ObjectId, entry.Key, p.X, p.Y, p.Rotation, entry.BlockerSize, entry.CollisionRadius);
            if (entry.BlockerSize >= 0) member.SetBlocker(move.ObjectId, p.X, p.Y, entry.BlockerSize, entry.CollisionRadius);
            if (move.ObjectId == member.StashObject) member.StashAt = (p.X, p.Y);
            if (move.ObjectId == member.GuildStashObject) member.GuildStashAt = (p.X, p.Y);
            if (move.ObjectId == member.CraftingBenchObject) member.CraftingBenchAt = (p.X, p.Y);
            lock (member.Npcs)
                if (member.Npcs.TryGetValue(move.ObjectId, out var npc))
                    member.Npcs[move.ObjectId] = npc with { X = p.X, Y = p.Y };
            lock (member.HideoutDoodads)
                if (member.HideoutDoodads.TryGetValue(move.ObjectId, out var doodad))
                    member.HideoutDoodads[move.ObjectId] = doodad with { X = p.X, Y = p.Y, Rotation = p.Rotation };
            if (move.ObjectId == WaypointCatalog.ObjectId && member.Layout.Waypoint is { } waypoint)
                member.MoveWaypoint(waypoint with { GridX = p.X, GridY = p.Y, Rotation = p.Rotation });
            member.Furniture = null;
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
        if (player.CurrentHideoutScene is { } scene)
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
            if (!CanPlaceDecoration(d.Hash))
            {
                skipped++;
                continue;
            }
            string decoKey = DecorationKeyPrefix + Guid.NewGuid().ToString("N")[..12];
            importedDecorations.Add(new(decoKey, d.Hash, d.X, d.Y, rot, d.Variation, d.Mirrored));
        }
        ushort? musicRow = HideoutCatalog.HideoutMusicRowByHash16(layout.MusicHash);

        uint? previousDeviceHash = global::Game.AccountMapDevice(player)?.Hash;
        if (!global::Game.ReplaceAccountHideoutLayout(player, player.Layout.Id, importedPlacements, importedDecorations, musicRow, importedDevice))
            return;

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
            foreach (var member in AreaPlayers(player))
            {
                member.HideoutEditor.Unregister(oldId);
                member.RemoveBlocker(oldId);
                lock (member.HideoutDoodads) member.HideoutDoodads.Remove(oldId);
            }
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
            foreach (var member in AreaPlayers(player))
            {
                member.HideoutEditor.Register(objId, entry.Key, p.X, p.Y, p.Rotation, entry.BlockerSize, entry.CollisionRadius);
                if (entry.BlockerSize >= 0) member.SetBlocker(objId, p.X, p.Y, entry.BlockerSize, entry.CollisionRadius);
                if (objId == member.StashObject) member.StashAt = (p.X, p.Y);
                if (objId == member.GuildStashObject) member.GuildStashAt = (p.X, p.Y);
                if (objId == member.CraftingBenchObject) member.CraftingBenchAt = (p.X, p.Y);
                lock (member.HideoutDoodads)
                    if (member.HideoutDoodads.TryGetValue(objId, out var memberDoodad))
                        member.HideoutDoodads[objId] = memberDoodad with { X = p.X, Y = p.Y, Rotation = p.Rotation };
                if (objId == WaypointCatalog.ObjectId && member.Layout.Waypoint is { } waypoint)
                    member.MoveWaypoint(waypoint with { GridX = p.X, GridY = p.Y, Rotation = p.Rotation });
            }
            if (objId == player.StashObject) global::Game.SetAreaStash(player, objId, (p.X, p.Y));
            if (objId == player.GuildStashObject) global::Game.SetAreaGuildStash(player, objId, (p.X, p.Y));
            if (objId == player.CraftingBenchObject) global::Game.SetAreaBench(player, objId, (p.X, p.Y));
            await global::Game.SendWorldRecord(player, objId, InstanceProtocol.Teleport(objId, p.X, p.Y, InstanceProtocol.FollowTerrain, InstanceProtocol.FollowTerrainZ),
                $"hideout import move {entry.Key} 0x{objId:x} to ({p.X},{p.Y})");
            await global::Game.SendWorldRecord(player, objId, InstanceHideoutEditing.Rotation(objId, p.Rotation),
                $"hideout import rotation {entry.Key} {p.Rotation:0.###}");
        }

        if (importedDevice is not null) await RefreshMapDevice(player);

        // Spawn newly imported custom decorations.
        int spawned = 0;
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
        // Keep the default Stash in sync with the imported layout's Stash Skin, as on retail.
        if (global::Game.HideoutHasPersonalStashSkin(player))
        {
            uint skinHash = FirstPersonalStashSkin(importedDecorations.Select(d => d.Hash));
            await HideDefaultStashIfSkinned(player, skinHash);
        }
        else
        {
            uint wasSkin = FirstPersonalStashSkin(removedHashes);
            if (wasSkin > 0) await RestoreStashIfUnskinned(player, wasSkin);
        }
        if (global::Game.HideoutHasGuildStashSkin(player))
        {
            uint skinHash = FirstGuildStashSkin(importedDecorations.Select(d => d.Hash));
            await HideDefaultGuildStashIfSkinned(player, skinHash);
        }
        else
        {
            uint wasSkin = FirstGuildStashSkin(removedHashes);
            if (wasSkin > 0) await RestoreGuildStashIfUnskinned(player, wasSkin);
        }
        if (global::Game.HideoutHasWaypointSkin(player))
        {
            uint skinHash = FirstWaypointSkin(importedDecorations.Select(d => d.Hash));
            await HideDefaultWaypointIfSkinned(player, skinHash);
        }
        else
        {
            uint wasSkin = FirstWaypointSkin(removedHashes);
            if (wasSkin > 0) await RestoreWaypointIfUnskinned(player, wasSkin);
        }
        if (global::Game.HideoutHasCraftingBenchSkin(player))
        {
            uint skinHash = FirstCraftingBenchSkin(importedDecorations.Select(d => d.Hash));
            if (skinHash != 0) await RedirectBenchToSkin(player, skinHash);
        }
        else
        {
            uint wasSkin = FirstCraftingBenchSkin(removedHashes);
            if (wasSkin > 0) await RestoreBenchIfUnskinned(player, wasSkin);
        }

        player.Furniture = null;
        await BroadcastRebuildCollision(player, $"rebuild hideout collision after 0x0213 import ({spawned} decoration(s))");
        await PushOutOfCollision(player);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0213 hideout import {hideout.Name}: {spawned} decoration(s), {importedPlacements.Count} station(s), {skipped} skipped");
        if (player.Commands is { } cmd)
            await cmd.Reply($"Imported hideout layout \"{hideout.Name}\" ({spawned} decoration(s), {importedPlacements.Count} station(s)" +
                (skipped > 0 ? $", {skipped} skipped" : "") + ").");
    }
}
